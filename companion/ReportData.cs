static class ReportData
{
    public static object Loot(string guid, Dictionary<object, object?> table) => new
    {
        guid,
        mobs = table.Select(entry =>
        {
            var mob = Table(entry.Value);
            return new
            {
                npcId = LootId(entry.Key),
                name = mob.GetValueOrDefault("name") as string,
                kills = Integer(mob, "kills"),
                inspected = Integer(mob, "inspected"),
                drops = Table(mob.GetValueOrDefault("items")).Select(item =>
                {
                    var drop = Table(item.Value);
                    return new
                    {
                        itemId = LootId(item.Key),
                        name = drop.GetValueOrDefault("name") as string,
                        corpses = Integer(drop, "corpses"),
                        quantity = Integer(drop, "quantity")
                    };
                }).ToArray()
            };
        }).ToArray()
    };

    static long LootId(object key) => key is long id and > 0 ? id : throw new FormatException("Invalid loot table ID.");

    public static object Map(string category, object? data) => category switch
    {
        "xp" => Experience(Table(data)),
        "travel" => Entries(data, Breadcrumb),
        "equipment" => Gear(Table(data)),
        "professions" => Collection(Table(data), Profession),
        "reputations" => Collection(Table(data), Reputation),
        "quests" => Collection(Table(data), Quest),
        "market" => Table(data).Values.Select(row => Market(Table(row))).ToArray(),
        "recipes" => Entries(data, Recipe),
        _ => throw new FormatException("Unsupported character report category.")
    };

    public static object Presence(object? data, string? fallbackRealm)
    {
        var report = Table(data);
        var realm = report.GetValueOrDefault("realm") as string;
        return new
        {
            guild = Text(report, "guild"),
            realm = string.IsNullOrWhiteSpace(realm) ? fallbackRealm ?? throw new FormatException("Missing guild roster realm.") : realm,
            online = Table(report.GetValueOrDefault("online")).Values.Select(value => value as string ??
                throw new FormatException("Invalid guild character name.")).ToArray(),
            members = report.TryGetValue("members", out var members) ? Entries(members, row => new
            {
                name = Text(row, "name"),
                level = row.GetValueOrDefault("level") as long?,
                @class = row.GetValueOrDefault("class") as string,
                online = row.GetValueOrDefault("online") is bool online ? online : throw new FormatException("Invalid guild presence state.")
            }) : null,
            changes = Entries(report.GetValueOrDefault("changes"), row => new
            {
                name = Text(row, "name"),
                at = Integer(row, "at"),
                online = row.GetValueOrDefault("online") is bool online ? online : throw new FormatException("Invalid guild presence state.")
            })
        };
    }

    public static object Auction(object? data, object? backlog) => AuctionPayload(Table(data), backlog is null ? null :
        Entries(backlog, entry => new
        {
            observedAtUnix = Integer(entry, "observedAtUnix"),
            data = AuctionPayload(Table(entry.GetValueOrDefault("data")), null)
        }));

    static object AuctionPayload(Dictionary<object, object?> scan, object[]? backlog) => new
    {
        version = Integer(scan, "version"),
        market = Text(scan, "market"),
        startedAtUnix = Integer(scan, "startedAtUnix"),
        rowsReported = Integer(scan, "rowsReported"),
        rowsRead = Integer(scan, "rowsRead"),
        partial = scan.GetValueOrDefault("partial") is bool partial ? partial : throw new FormatException("Missing scan coverage."),
        tierCount = scan.GetValueOrDefault("tierCount") as long?,
        packedTiers = scan.GetValueOrDefault("packedTiers") is { } packed ? Table(packed).Values.Select(row =>
            row as string ?? throw new FormatException("Invalid packed auction tier.")).ToArray() : null,
        requestedItems = Table(scan.GetValueOrDefault("requestedItems")).Values.Select(item =>
            item is long id ? id : throw new FormatException("Invalid scan item ID.")).ToArray(),
        backlog,
        tiers = Entries(scan.GetValueOrDefault("tiers"), tier => new
        {
            itemId = Integer(tier, "itemId"),
            variant = tier.GetValueOrDefault("variant") as string,
            stackCopper = Integer(tier, "stackCopper"),
            stackSize = Integer(tier, "stackSize"),
            listingCount = Integer(tier, "listingCount")
        })
    };

    static object Recipe(Dictionary<object, object?> row) => new
    {
        name = Text(row, "name"),
        recipeId = row.GetValueOrDefault("recipeId") as long?,
        outputItemId = row.GetValueOrDefault("outputItemId") as long?,
        observedAtUnix = row.GetValueOrDefault("observedAtUnix") as long?,
        reagents = row.TryGetValue("reagents", out var reagents) ? Entries(reagents, reagent => new
        {
            itemId = Integer(reagent, "itemId"),
            quantity = Integer(reagent, "quantity")
        }) : null
    };

    static MarketLine Market(Dictionary<object, object?> row) => new(
        Integer(row, "itemId"), Text(row, "market"), Text(row, "source"), Text(row, "kind"),
        Integer(row, "copper"), row.GetValueOrDefault("priceObservedAtUnix") as long?);

    static object Breadcrumb(Dictionary<object, object?> row) => new
    {
        mapId = Integer(row, "mapId"),
        zone = row.GetValueOrDefault("zone") as string,
        at = Integer(row, "at"),
        x = row.GetValueOrDefault("x") as long?,
        y = row.GetValueOrDefault("y") as long?,
        art = row.GetValueOrDefault("art") is Dictionary<object, object?> art ? MapArt(art) : null,
        explored = row.TryGetValue("explored", out var explored) ? Entries(explored, ExploredTile) : null,
        landmarks = row.TryGetValue("landmarks", out var landmarks) ? Entries(landmarks, Landmark) : null
    };

    static object ExploredTile(Dictionary<object, object?> row) => new
    {
        id = Integer(row, "id"),
        x = Integer(row, "x"),
        y = Integer(row, "y"),
        width = Integer(row, "width"),
        height = Integer(row, "height")
    };

    static object Landmark(Dictionary<object, object?> row) => new
    {
        name = Text(row, "name"),
        x = Integer(row, "x"),
        y = Integer(row, "y")
    };

    static object MapArt(Dictionary<object, object?> row) => new
    {
        width = Integer(row, "width"),
        height = Integer(row, "height"),
        tileWidth = Integer(row, "tileWidth"),
        tileHeight = Integer(row, "tileHeight"),
        tiles = Table(row.GetValueOrDefault("tiles")).Values.Cast<long>().ToArray()
    };

    static object Experience(Dictionary<object, object?> row) => new
    {
        level = Integer(row, "level"),
        current = Integer(row, "current"),
        maximum = Integer(row, "maximum"),
        rested = row.GetValueOrDefault("rested") as long?
    };

    static object Gear(Dictionary<object, object?> row) => new
    {
        armor = row.GetValueOrDefault("armor") as long?,
        entries = Entries(row.GetValueOrDefault("entries"), Equipment)
    };

    static object Equipment(Dictionary<object, object?> row) => new
    {
        slot = Integer(row, "slot"),
        itemId = Integer(row, "itemId"),
        iconId = row.GetValueOrDefault("iconId") as long?,
        enchantId = row.GetValueOrDefault("enchantId") as long?,
        name = row.GetValueOrDefault("name") as string
    };

    static object Profession(Dictionary<object, object?> row) => new
    {
        name = Text(row, "name"),
        rank = Integer(row, "rank"),
        maximum = row.GetValueOrDefault("maximum") as long?
    };

    static object Reputation(Dictionary<object, object?> row) => new
    {
        name = Text(row, "name"),
        factionId = row.GetValueOrDefault("factionId") as long?,
        standing = Integer(row, "standing"),
        standingName = row.GetValueOrDefault("standingName") as string,
        current = Integer(row, "current"),
        minimum = Integer(row, "minimum"),
        maximum = Integer(row, "maximum")
    };

    static object Quest(Dictionary<object, object?> row) => new
    {
        questId = Integer(row, "questId"),
        title = Text(row, "title"),
        ready = row.GetValueOrDefault("ready") as bool?,
        objectives = row.TryGetValue("objectives", out var objectives) ? Entries(objectives, Objective) : null
    };

    static object Objective(Dictionary<object, object?> row) => new
    {
        text = Text(row, "text"),
        fulfilled = row.GetValueOrDefault("fulfilled") as long?,
        required = row.GetValueOrDefault("required") as long?,
        complete = row.GetValueOrDefault("complete") as bool?
    };

    static object Collection(Dictionary<object, object?> row, Func<Dictionary<object, object?>, object> map) => new
    {
        partial = row.GetValueOrDefault("partial") is bool partial ? partial : throw new FormatException("Missing report coverage."),
        entries = Entries(row.GetValueOrDefault("entries"), map)
    };

    static object[] Entries(object? data, Func<Dictionary<object, object?>, object> map) =>
        Table(data).Values.Select(row => map(Table(row))).ToArray();

    static Dictionary<object, object?> Table(object? data) =>
        data as Dictionary<object, object?> ?? throw new FormatException("Invalid report data table.");

    static long Integer(Dictionary<object, object?> row, string name) =>
        row.GetValueOrDefault(name) is long value ? value : throw new FormatException($"Invalid report field {name}.");

    static string Text(Dictionary<object, object?> row, string name) =>
        row.GetValueOrDefault(name) is string value ? value : throw new FormatException($"Invalid report field {name}.");
}

record MarketLine(long ItemId, string Market, string Source, string Kind, long Copper, long? PriceObservedAtUnix);
