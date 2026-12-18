using System.Text.Json;

sealed class OpportunityAnalysis(IEnumerable<AuctionObservation> scans, DateTimeOffset now)
{
    public const int FreshHours = 24;
    public const int HistoryDays = 7;
    public const int MinimumSamples = 3;
    public const int AlertPercent = 20;

    readonly Dictionary<int, ItemScan[]> items = scans.Where(scan => scan.ObservedAt <= now)
        .SelectMany(scan =>
        {
            var tiers = scan.Scan.Tiers.ToLookup(tier => tier.ItemId);
            return scan.Scan.RequestedItems.Select(itemId => new
            {
                ItemId = itemId,
                Sample = new ItemScan(scan.ObservedAt, scan.Scan.Partial, tiers[itemId].ToArray())
            });
        })
        .GroupBy(row => row.ItemId, row => row.Sample)
        .ToDictionary(group => group.Key, group => group.OrderByDescending(scan => scan.ObservedAt).ToArray());

    public IReadOnlyList<MarketAlert> Alerts()
    {
        var alerts = new List<MarketAlert>();
        foreach (var (itemId, series) in items)
        {
            var latest = series[0];
            if (latest.Partial || latest.ObservedAt < now.AddHours(-FreshHours)) continue;
            var history = series.Skip(1).Where(sample => !sample.Partial &&
                Hour(sample.ObservedAt) < Hour(latest.ObservedAt) && sample.ObservedAt >= latest.ObservedAt.AddDays(-HistoryDays));
            foreach (var variant in latest.Tiers.GroupBy(tier => tier.Variant))
            {
                var lows = history.Select(sample => new { sample.ObservedAt,
                        Low = sample.Tiers.Where(tier => tier.Variant == variant.Key).Min(tier => (decimal?)tier.UnitCopper) })
                    .Where(sample => sample.Low.HasValue).DistinctBy(sample => Hour(sample.ObservedAt))
                    .Select(sample => sample.Low!.Value).Order().ToArray();
                if (lows.Length < MinimumSamples) continue;
                var median = (lows[(lows.Length - 1) / 2] + lows[lows.Length / 2]) / 2;
                var low = variant.Min(tier => tier.UnitCopper);
                var change = 100 * (low - median) / median;
                if (Math.Abs(change) < AlertPercent) continue;
                var units = variant.Where(tier => change > 0 || tier.UnitCopper <= median * (100 - AlertPercent) / 100)
                    .Sum(tier => (long)tier.StackSize * tier.ListingCount);
                alerts.Add(new MarketAlert(itemId, variant.Key, latest.ObservedAt, low, median, change, units, lows.Length));
            }
        }
        return alerts.OrderByDescending(row => Math.Abs(row.ChangePercent)).ThenBy(row => row.ItemId)
            .ThenBy(row => row.Variant, StringComparer.Ordinal).Take(30).ToArray();
    }

    public CraftOpportunity Craft(JsonElement recipe)
    {
        var name = recipe.GetProperty("name").GetString()!;
        var outputId = recipe.GetProperty("outputItemId").GetInt64();
        var reagents = Reagents(recipe)?.Select(row => Price(row.ItemId, row.Quantity)).ToArray();
        var output = Price(outputId, 1);
        var materialCost = reagents is { Length: > 0 } && reagents.All(row => row.Status == "priced")
            ? reagents.Sum(row => row.Estimate!.Copper) : (decimal?)null;
        return new CraftOpportunity(name, outputId, output, reagents, materialCost);
    }

    public static ReagentQuantity[]? Reagents(JsonElement recipe) =>
        recipe.TryGetProperty("reagents", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().GroupBy(row => row.GetProperty("itemId").GetInt64()).Select(group =>
                new ReagentQuantity(group.Key, group.Sum(row => (decimal)row.GetProperty("quantity").GetInt64()))).ToArray()
            : null;

    ItemPrice Price(long itemId, decimal quantity)
    {
        var latest = itemId <= int.MaxValue && items.TryGetValue((int)itemId, out var series) ? series[0] : null;
        if (latest is null) return new(itemId, quantity, "unobserved", null);
        if (latest.ObservedAt < now.AddHours(-FreshHours)) return new(itemId, quantity, "stale", latest.ObservedAt);
        if (latest.Partial) return new(itemId, quantity, "partial", latest.ObservedAt);
        if (latest.Tiers.Length == 0) return new(itemId, quantity, "unobserved", latest.ObservedAt);
        if (latest.Tiers.Select(tier => tier.Variant).Distinct().Skip(1).Any())
            return new(itemId, quantity, "ambiguous", latest.ObservedAt);
        if (quantity > 100_000) return new(itemId, quantity, "unpricedQuantity", latest.ObservedAt);

        var estimate = AuctionContract.Estimate(latest.Tiers, (int)quantity);
        return new(itemId, quantity, estimate.MissingUnits == 0 ? "priced" : "insufficient", latest.ObservedAt,
            estimate, latest.Tiers.Min(tier => tier.UnitCopper));
    }

    static long Hour(DateTimeOffset observedAt) => observedAt.ToUnixTimeSeconds() / 3600;

    sealed record ItemScan(DateTimeOffset ObservedAt, bool Partial, AuctionTier[] Tiers);
}

sealed record MarketAlert(int ItemId, string? Variant, DateTimeOffset ObservedAt, decimal LowCopper,
    decimal BaselineCopper, decimal ChangePercent, long Units, int Samples);
sealed record ReagentQuantity(long ItemId, decimal Quantity);
sealed record ItemPrice(long ItemId, decimal Quantity, string Status, DateTimeOffset? ObservedAt,
    AuctionEstimate? Estimate = null, decimal? LowUnitCopper = null);
sealed record CraftOpportunity(string Name, long OutputItemId, ItemPrice Output, ItemPrice[]? Reagents, decimal? MaterialCost);
