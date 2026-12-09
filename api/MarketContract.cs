using System.Text.Json;

static class MarketContract
{
    public static bool Valid(JsonElement value, DateTimeOffset exportedAt)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > 1500) return false;
        return value.EnumerateArray().All(row =>
        {
            if (row.ValueKind != JsonValueKind.Object || row.EnumerateObject().Any(p =>
                p.Name is not ("itemId" or "market" or "source" or "kind" or "copper" or "priceObservedAtUnix")) ||
                row.EnumerateObject().Select(p => p.Name).Distinct().Count() != row.EnumerateObject().Count() ||
                !Positive(row, "itemId") || !Positive(row, "copper") ||
                !row.TryGetProperty("market", out var market) || market.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(market.GetString()) || market.GetString()!.Length > 150 ||
                !row.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.String ||
                !row.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String)
                return false;
            var timestamp = row.TryGetProperty("priceObservedAtUnix", out var age) && age.ValueKind != JsonValueKind.Null;
            return (source.GetString(), kind.GetString()) switch
            {
                ("Mastercraft", "lowest-listing" or "last-seen-listing") => timestamp && age.ValueKind == JsonValueKind.Number &&
                    age.TryGetInt64(out var seconds) && seconds > 0 && seconds <= exportedAt.ToUnixTimeSeconds(),
                ("TSM", "lowest-listing" or "market-average") => !timestamp,
                _ => false
            };
        });
    }

    public static MarketQuote Quote(JsonElement row, Observation observation) => new(
        row.GetProperty("itemId").GetInt64(), row.GetProperty("market").GetString()!,
        row.GetProperty("source").GetString()!, row.GetProperty("kind").GetString()!, row.GetProperty("copper").GetInt64(),
        row.TryGetProperty("priceObservedAtUnix", out var stamp) && stamp.ValueKind == JsonValueKind.Number
            ? DateTimeOffset.FromUnixTimeSeconds(stamp.GetInt64()) : null,
        observation.ObservedAt, observation.SyncedAt);

    public static IEnumerable<MarketQuote> Quotes(Observation observation) =>
        observation.Data.EnumerateArray().Select(row => Quote(row, observation));

    // Timestamped listings can be repeated by uploads and by different reporters.
    // Cached values only have export precision. Keep a daily sample per distinct value.
    public static object HistoryKey(MarketQuote quote) => (quote.ItemId, quote.Market, quote.Source,
        quote.Kind, quote.Copper, quote.PriceObservedAt ?? new DateTimeOffset(quote.ExportedAt.UtcDateTime.Date, TimeSpan.Zero));

    public static void RecordHistory(CharacterState state, Observation observation)
    {
        var prior = state.Sections.TryGetValue("market", out var previous) ? Quotes(previous) : [];
        state.MarketHistory = state.MarketHistory.Concat(prior).Concat(Quotes(observation))
            .DistinctBy(HistoryKey)
            .OrderByDescending(quote => quote.PriceObservedAt ?? quote.ExportedAt)
            .Take(12_000).ToList();
    }

    static bool Positive(JsonElement row, string key) => row.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) && number > 0;
}

record MarketQuote(long ItemId, string Market, string Source, string Kind, long Copper,
    DateTimeOffset? PriceObservedAt, DateTimeOffset ExportedAt, DateTimeOffset SyncedAt, string? Name = null);
