using System.Text.Json;
using System.Text.Json.Serialization;

record Member(string Guild, string Id, string Token, bool ReadOnly = false);
record Character(string Guild, string Owner, string Id, string Name, string Realm);
record Section(DateTimeOffset ObservedAt, JsonElement Data);
record Snapshot(int Version, long Generation, Dictionary<string, Section> Sections);
record Observation(DateTimeOffset ObservedAt, DateTimeOffset SyncedAt, JsonElement Data);
record CharacterState
{
    public long Generation { get; set; }
    public HashSet<string> Decided { get; init; } = new();
    public HashSet<string> Shared { get; init; } = new();
    public Dictionary<string, Observation> Sections { get; init; } = new();
    public List<MarketQuote> MarketHistory { get; set; } = new();
    public List<Observation> AuctionHistory { get; set; } = new();
    public DateTimeOffset? AuctionRevokedAt { get; set; }
}

static class Contract
{
    public static readonly string[] Categories = ReportCategories.Shareable;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static bool Valid(string category, Section? section, DateTimeOffset now)
    {
        if (section is null || section.ObservedAt <= DateTimeOffset.UnixEpoch ||
            section.ObservedAt > now.AddMinutes(5)) return false;
        var data = section.Data;
        if (ReportCategories.Progress.Contains(category)) return ReportContract.Valid(category, data);
        if (category == "gold") return Integer(data, 0);
        if (category == "market") return MarketContract.Valid(data, section.ObservedAt);
        if (category == "auction") return AuctionContract.Valid(data, section.ObservedAt);
        if (category == "presence") return PresenceContract.Valid(data, section.ObservedAt);
        if (category == "loot") return LootContract.Valid(data);
        if (!Categories.Contains(category) ||
            data.ValueKind != JsonValueKind.Array) return false;
        if (category == "recipes") return data.EnumerateArray().All(Recipe);
        var slots = new HashSet<(long Bag, long Slot)>();
        return data.EnumerateArray().All(row => InventoryItem(row, slots));
    }

    static bool Item(JsonElement row) =>
        Fields(row, ["itemId", "quantity"]) &&
        Positive(row, "itemId") && Positive(row, "quantity");

    static bool InventoryItem(JsonElement row, HashSet<(long, long)> slots)
    {
        if (!Fields(row, ["itemId", "quantity", "name", "bag", "slot", "capacity", "iconId"]) ||
            !Positive(row, "itemId") || !Positive(row, "quantity") || !OptionalPositive(row, "iconId") ||
            (row.TryGetProperty("name", out var name) &&
             name.ValueKind != JsonValueKind.Null &&
             (name.ValueKind != JsonValueKind.String || name.GetString()!.Length > 256)))
            return false;

        if (!row.TryGetProperty("bag", out var bag) || bag.ValueKind == JsonValueKind.Null)
            return !row.TryGetProperty("slot", out var unset) || unset.ValueKind == JsonValueKind.Null;

        if (!Integer(bag, -1) || bag.GetInt64() > 100 || !Positive(row, "slot") ||
            row.GetProperty("slot").GetInt64() > 200 || !OptionalPositive(row, "capacity"))
            return false;
        var slot = row.GetProperty("slot").GetInt64();
        if (row.TryGetProperty("capacity", out var capacity) && capacity.ValueKind != JsonValueKind.Null &&
            (capacity.GetInt64() < slot || capacity.GetInt64() > 200)) return false;
        return slots.Add((bag.GetInt64(), slot));
    }

    static bool Recipe(JsonElement row) =>
        Fields(row, ["name", "recipeId", "outputItemId", "reagents", "observedAtUnix"]) &&
        row.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(name.GetString()) &&
        OptionalPositive(row, "recipeId") && OptionalPositive(row, "outputItemId") &&
        OptionalPositive(row, "observedAtUnix") &&
        (!row.TryGetProperty("reagents", out var reagents) || reagents.ValueKind == JsonValueKind.Null ||
            (reagents.ValueKind == JsonValueKind.Array && reagents.EnumerateArray().All(Item)));

    static bool Fields(JsonElement row, string[] fields) =>
        row.ValueKind == JsonValueKind.Object && row.EnumerateObject().All(p => fields.Contains(p.Name)) &&
        row.EnumerateObject().Select(p => p.Name).Distinct().Count() == row.EnumerateObject().Count();

    static bool OptionalPositive(JsonElement row, string name) =>
        !row.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null || Integer(value, 1);
    static bool Positive(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && Integer(value, 1);
    static bool Integer(JsonElement value, int min) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) && number >= min;
}

