using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

sealed record AuctionTier(int ItemId, string? Variant, long StackCopper, int StackSize, int ListingCount)
{
    [JsonIgnore]
    public decimal UnitCopper => (decimal)StackCopper / StackSize;
}

sealed record AuctionScan(int Version, string Market, long StartedAtUnix, int RowsReported, int RowsRead,
    [property: JsonRequired] bool Partial, int[] RequestedItems, AuctionTier[] Tiers, QueuedAuctionScan[]? Backlog = null,
    string[]? PackedTiers = null, int? TierCount = null);

sealed record QueuedAuctionScan(long ObservedAtUnix, AuctionScan Data);

static class AuctionContract
{
    public static AuctionScan Read(JsonElement data) => Decode(data.Deserialize<AuctionScan>(Contract.Json) ??
        throw new JsonException("Missing auction scan."));

    static AuctionScan Decode(AuctionScan scan)
    {
        if (scan.Version is not (2 or 3)) return scan;
        if (scan.Tiers is not { Length: 0 } || scan.PackedTiers is not { } packed ||
            packed.Length > 2_000_000 || packed.Sum(row => (long)(row?.Length ?? 0) + 3) > 32L * 1024 * 1024 ||
            (scan.Version == 3 && (scan.TierCount is null or < 0 or > 2_000_000 || packed.Length > 20000)))
            throw new JsonException("Invalid packed auction tiers.");
        var tiers = new List<AuctionTier>();
        var buffer = scan.Version == 3 ? new byte[256 * 1024 + 1] : [];
        foreach (var block in packed)
        {
            if (scan.Version == 2) tiers.Add(ParseTier(block));
            else
            {
                if (block is null || block.Length > 512 * 1024) throw new JsonException("Invalid compressed auction block.");
                try
                {
                    using var input = new MemoryStream(Convert.FromBase64String(block));
                    using var inflater = new DeflateStream(input, CompressionMode.Decompress);
                    var length = inflater.ReadAtLeast(buffer, buffer.Length, false);
                    if (length == 0 || length == buffer.Length) throw new JsonException("Invalid compressed auction block size.");
                    var text = new UTF8Encoding(false, true).GetString(buffer, 0, length);
                    foreach (var row in text.Split('\n'))
                    {
                        if (tiers.Count >= scan.TierCount) throw new JsonException("Too many auction tiers.");
                        tiers.Add(ParseTier(row));
                    }
                }
                catch (Exception error) when (error is FormatException or InvalidDataException or DecoderFallbackException)
                { throw new JsonException("Invalid compressed auction block.", error); }
            }
            if (tiers.Count > scan.RowsReported) throw new JsonException("Too many auction tiers.");
        }
        if (scan.Version == 3 && tiers.Count != scan.TierCount) throw new JsonException("Incomplete compressed auction tiers.");
        return scan with { Tiers = tiers.ToArray() };
    }

    static AuctionTier ParseTier(string? row)
    {
        var parts = row?.Split('/', 5);
        if (parts is not { Length: 5 } || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
            !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var copper) ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var size) ||
            !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var count))
            throw new JsonException("Invalid packed auction tier.");
        return new AuctionTier(id, parts[4].Length == 0 ? null : parts[4], copper, size, count);
    }

    public static bool Valid(JsonElement data, DateTimeOffset observedAt)
    {
        AuctionScan? scan;
        try
        {
            scan = Read(data);
            if (!ValidScan(scan, observedAt.ToUnixTimeSeconds()) || scan?.Backlog?.Length > 2) return false;
            return scan?.Backlog is not { } backlog || (backlog.All(entry => entry is not null &&
                entry.ObservedAtUnix > 0 && entry.ObservedAtUnix < observedAt.ToUnixTimeSeconds() &&
                entry.Data is { Backlog: null } && ValidScan(Decode(entry.Data), entry.ObservedAtUnix)) &&
                backlog.Select(entry => entry.ObservedAtUnix).Distinct().Count() == backlog.Length);
        }
        catch (JsonException) { return false; }
    }

    static bool ValidScan(AuctionScan? scan, long observedAtUnix)
    {
        if (scan is not { Version: 1 or 2 or 3, Market.Length: > 0 and <= 150, RequestedItems.Length: > 0 and <= 50000,
                Tiers.Length: <= 2_000_000, RowsReported: > 0 and <= 2_000_000 } ||
            (scan.Version == 1 && (scan.RequestedItems.Length > 12 || scan.Tiers.Length > 2000 || scan.PackedTiers is not null)) ||
            string.IsNullOrWhiteSpace(scan.Market) || scan.Market.Any(char.IsControl) ||
            scan.StartedAtUnix <= 0 || scan.StartedAtUnix > observedAtUnix ||
            scan.RowsRead < 0 || scan.RowsRead > scan.RowsReported ||
            (scan.RowsRead < scan.RowsReported && !scan.Partial) || scan.RequestedItems.Any(id => id <= 0) ||
            scan.RequestedItems.Distinct().Count() != scan.RequestedItems.Length) return false;

        var items = scan.RequestedItems.ToHashSet();
        var seen = new HashSet<(int, string?, long, int)>();
        long listings = 0;
        foreach (var tier in scan.Tiers)
        {
            if (tier is null || !items.Contains(tier.ItemId) ||
                tier.StackCopper is < 1 or > 9_007_199_254_740_991 || tier.StackSize is < 1 or > 100_000 ||
                tier.ListingCount <= 0 || !ValidVariant(tier) ||
                !seen.Add((tier.ItemId, tier.Variant, tier.StackCopper, tier.StackSize))) return false;
            listings += tier.ListingCount;
        }
        return listings <= scan.RowsRead;
    }

    public static Observation Record(CharacterState state, Observation current, Observation? previous)
    {
        var scan = Read(current.Data);
        var history = (scan.Backlog ?? []).Select(entry => new
            { ObservedAt = DateTimeOffset.FromUnixTimeSeconds(entry.ObservedAtUnix), entry.Data })
            .Where(entry => entry.ObservedAt > (previous?.ObservedAt ?? DateTimeOffset.UnixEpoch) &&
                entry.ObservedAt > (state.AuctionRevokedAt ?? DateTimeOffset.UnixEpoch))
            .Select(entry => new Observation(entry.ObservedAt, current.SyncedAt, JsonSerializer.SerializeToElement(entry.Data, Contract.Json)));
        if (previous is not null) history = history.Append(previous);
        state.AuctionHistory = history.Concat(state.AuctionHistory)
            .DistinctBy(observation => observation.ObservedAt).OrderByDescending(observation => observation.ObservedAt).Take(23).ToList();
        return current with { Data = JsonSerializer.SerializeToElement(scan with { Backlog = null,
            Tiers = scan.Version >= 2 ? [] : scan.Tiers }, Contract.Json) };
    }

    static bool ValidVariant(AuctionTier tier)
    {
        if (tier.Variant is null) return true;
        var parts = tier.Variant.Split(':');
        return tier.Variant.Length <= 128 && parts.Length >= 2 && parts[0] == "item" &&
            parts[1] == tier.ItemId.ToString(CultureInfo.InvariantCulture) &&
            parts.Skip(2).All(part => part.All(ch => char.IsAsciiDigit(ch) || ch == '-'));
    }

    public static AuctionEstimate Estimate(AuctionTier[] tiers, int quantity)
    {
        long units = 0;
        decimal copper = 0;
        foreach (var tier in tiers.OrderBy(tier => tier.UnitCopper).ThenBy(tier => tier.StackSize))
        {
            var remaining = quantity - units;
            if (remaining <= 0) break;
            var stacks = Math.Min(tier.ListingCount, (remaining + tier.StackSize - 1) / tier.StackSize);
            units += stacks * tier.StackSize;
            copper += (decimal)stacks * tier.StackCopper;
        }
        return new AuctionEstimate(quantity, units, copper, Math.Max(0, quantity - units));
    }
}

sealed record AuctionEstimate(int RequestedUnits, long PurchasedUnits, decimal Copper, long MissingUnits);
