using System.Text.Json;

static class ReportContract
{
    const int MaxRows = 500;
    const int MaxTravelRows = 1001;

    public static bool Valid(string category, JsonElement value) => category switch
    {
        "xp" => Shape(value, "level", "current", "maximum", "rested") &&
            Number(value, "level", 1, 255) && Number(value, "current", 0) &&
            Number(value, "maximum", 0) && OptionalNumber(value, "rested", 0),
        "professions" => Collection(value, Profession),
        "equipment" => Shape(value, "armor", "entries") && OptionalNumber(value, "armor", int.MinValue) &&
            value.TryGetProperty("entries", out var gear) && ArrayOf(gear, Equipment, 19) &&
            gear.EnumerateArray().Select(item => item.GetProperty("slot").GetInt64()).Distinct().Count() ==
            gear.GetArrayLength(),
        "reputations" => Collection(value, Reputation),
        "quests" => Collection(value, Quest),
        "travel" => ArrayOf(value, Breadcrumb, MaxTravelRows),
        _ => false
    };

    public static JsonElement MergeTravel(JsonElement previous, JsonElement current, DateTimeOffset now)
    {
        static long At(JsonElement point) => point.GetProperty("at").GetInt64();
        var cutoff = now.AddDays(-7).ToUnixTimeSeconds();
        return JsonSerializer.SerializeToElement(current.EnumerateArray().Concat(previous.EnumerateArray())
            .Where(point => At(point) >= cutoff)
            .GroupBy(point => (At(point), point.GetProperty("mapId").GetInt64()))
            .Select(points => points.MaxBy(point => point.EnumerateObject()
                .Count(property => property.Value.ValueKind != JsonValueKind.Null)))
            .OrderByDescending(At).Take(MaxTravelRows).Reverse().ToArray());
    }

    static bool Profession(JsonElement row) =>
        Shape(row, "name", "rank", "maximum") && Text(row, "name") &&
        Number(row, "rank", 0) && OptionalNumber(row, "maximum", 0);

    static bool Equipment(JsonElement row) =>
        Shape(row, "slot", "itemId", "name", "iconId", "enchantId") && Number(row, "slot", 1, 19) &&
        Number(row, "itemId", 1) && OptionalText(row, "name") && OptionalNumber(row, "iconId", 1) && OptionalNumber(row, "enchantId", 0);

    static bool Reputation(JsonElement row) =>
        Shape(row, "name", "factionId", "standing", "standingName", "current", "minimum", "maximum") &&
        Text(row, "name") && OptionalNumber(row, "factionId", 1) && Number(row, "standing", 1, 8) &&
        OptionalText(row, "standingName") && Number(row, "current") &&
        Number(row, "minimum") && Number(row, "maximum");

    static bool Quest(JsonElement row) =>
        Shape(row, "questId", "title", "ready", "objectives") &&
        Number(row, "questId", 1) && Text(row, "title") && Optional(row, "ready", Boolean) &&
        Optional(row, "objectives", value => ArrayOf(value, Objective, 50));

    static bool Breadcrumb(JsonElement row) =>
        Shape(row, "mapId", "zone", "at", "x", "y", "art", "explored", "landmarks") &&
        Optional(row, "explored", value => ArrayOf(value, ExploredTile, 256)) &&
        Optional(row, "landmarks", value => ArrayOf(value, Landmark, 100)) && Optional(row, "art", MapArt) && Number(row, "mapId", 1) &&
        OptionalText(row, "zone") && Number(row, "at", 1, 253402300799L) &&
        Optional(row, "x", value => IsNumber(value, 0, 10000)) &&
        Optional(row, "y", value => IsNumber(value, 0, 10000));

    static bool ExploredTile(JsonElement tile) =>
        Shape(tile, "id", "x", "y", "width", "height") && Number(tile, "id", 1) &&
        Number(tile, "x", -8192, 8192) && Number(tile, "y", -8192, 8192) &&
        Number(tile, "width", 1, 8192) && Number(tile, "height", 1, 8192);

    static bool Landmark(JsonElement point) =>
        Shape(point, "name", "x", "y") && Text(point, "name") &&
        Number(point, "x", 0, 10000) && Number(point, "y", 0, 10000);

    static bool MapArt(JsonElement art) =>
        Shape(art, "width", "height", "tileWidth", "tileHeight", "tiles") &&
        Number(art, "width", 1, 8192) && Number(art, "height", 1, 8192) &&
        Number(art, "tileWidth", 1, 8192) && Number(art, "tileHeight", 1, 8192) &&
        art.TryGetProperty("tiles", out var tiles) && ArrayOf(tiles, tile => IsNumber(tile, 1, int.MaxValue), 64) &&
        Math.Ceiling((double)art.GetProperty("width").GetInt32() / art.GetProperty("tileWidth").GetInt32()) *
        Math.Ceiling((double)art.GetProperty("height").GetInt32() / art.GetProperty("tileHeight").GetInt32()) ==
        tiles.GetArrayLength();

    static bool Objective(JsonElement row) =>
        Shape(row, "text", "fulfilled", "required", "complete") && Text(row, "text", 1000) &&
        OptionalNumber(row, "fulfilled", 0) && OptionalNumber(row, "required", 0) &&
        Optional(row, "complete", Boolean);

    static bool Collection(JsonElement value, Func<JsonElement, bool> validate) =>
        Shape(value, "entries", "partial") &&
        value.TryGetProperty("partial", out var partial) && Boolean(partial) &&
        value.TryGetProperty("entries", out var entries) && ArrayOf(entries, validate);

    static bool Shape(JsonElement value, params string[] fields) =>
        value.ValueKind == JsonValueKind.Object &&
        value.EnumerateObject().All(property => fields.Contains(property.Name)) &&
        value.EnumerateObject().Select(property => property.Name).Distinct().Count() == value.EnumerateObject().Count();

    static bool ArrayOf(JsonElement value, Func<JsonElement, bool> validate, int limit = MaxRows) =>
        value.ValueKind == JsonValueKind.Array && value.GetArrayLength() <= limit &&
        value.EnumerateArray().All(validate);

    static bool Boolean(JsonElement value) => value.ValueKind is JsonValueKind.True or JsonValueKind.False;

    static bool Text(JsonElement row, string key, int max = 256) =>
        row.TryGetProperty(key, out var value) && IsText(value, max);

    static bool IsText(JsonElement value, int max) => value.ValueKind == JsonValueKind.String &&
        value.GetString() is { } text && text.Length <= max && !string.IsNullOrWhiteSpace(text);

    static bool OptionalText(JsonElement row, string key) => Optional(row, key, value => IsText(value, 256));

    static bool Number(JsonElement row, string key, long min = int.MinValue, long max = int.MaxValue) =>
        row.TryGetProperty(key, out var value) && IsNumber(value, min, max);

    static bool IsNumber(JsonElement value, long min, long max) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) && number >= min && number <= max;

    static bool OptionalNumber(JsonElement row, string key, long min) =>
        Optional(row, key, value => IsNumber(value, min, int.MaxValue));

    static bool Optional(JsonElement row, string key, Func<JsonElement, bool> validate) =>
        !row.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null || validate(value);
}
