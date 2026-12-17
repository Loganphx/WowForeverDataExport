using System.Text.Json;
using System.Text.Json.Serialization;

record LootReport(string Guid, LootMob[] Mobs);
record LootMob(int NpcId, string? Name, int Kills, [property: JsonRequired] int Inspected, LootDrop[] Drops);
record LootDrop(int ItemId, string? Name, int Corpses, int Quantity);

static class LootContract
{
    public static bool Valid(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object) return false;
        LootReport? report;
        try { report = json.Deserialize<LootReport>(Contract.Json); }
        catch (JsonException) { return false; }

        return report is { Guid.Length: > 7 and <= 80, Mobs.Length: <= 4000 } &&
            report.Guid.StartsWith("Player-", StringComparison.Ordinal) &&
            report.Guid.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-') &&
            report.Mobs.All(ValidMob) &&
            report.Mobs.Select(mob => mob.NpcId).Distinct().Count() == report.Mobs.Length;
    }

    static bool ValidMob(LootMob? mob) =>
        mob is { NpcId: > 0, Kills: > 0, Inspected: >= 0, Drops.Length: <= 256 } &&
        mob.Inspected <= mob.Kills && ValidName(mob.Name) &&
        mob.Drops.All(drop => drop is { ItemId: > 0, Corpses: > 0 } &&
            drop.Corpses <= mob.Inspected && drop.Quantity >= drop.Corpses && ValidName(drop.Name)) &&
        mob.Drops.Select(drop => drop.ItemId).Distinct().Count() == mob.Drops.Length;

    static bool ValidName(string? name) => name is null || (name.Length <= 256 && !name.Any(char.IsControl));

    public static LootReport Read(JsonElement json) => json.Deserialize<LootReport>(Contract.Json)!;

    public static object Pool(IEnumerable<Observation> reports, string? query, int offset)
    {
        const int pageSize = 20;
        var idQuery = int.TryParse(query, out var parsed) ? parsed : (int?)null;
        bool Matches(int id, string? name) => query is null || id == idQuery ||
            (name?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);

        // Each character contributes its latest cumulative report even if it changed uploader tokens.
        var mobs = reports.OrderByDescending(report => report.ObservedAt).ThenByDescending(report => report.SyncedAt)
            .Select(report => Read(report.Data)).DistinctBy(report => report.Guid).SelectMany(report => report.Mobs)
            .GroupBy(mob => mob.NpcId)
            .Where(mobs => mobs.Any(mob => Matches(mob.NpcId, mob.Name) ||
                mob.Drops.Any(drop => Matches(drop.ItemId, drop.Name))))
            .Select(mobs => new
            {
                mobs.Key,
                Name = mobs.Select(mob => mob.Name).FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)),
                Inspected = mobs.Sum(mob => (long)mob.Inspected),
                Mobs = mobs
            })
            .OrderByDescending(mob => mob.Inspected).ThenBy(mob => mob.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(mob => mob.Key).Skip(offset).Take(pageSize + 1).ToArray();
        return new
        {
            nextOffset = mobs.Length > pageSize ? offset + pageSize : (int?)null,
            mobs = mobs.Take(pageSize).Select(mob => new
            {
                npcId = mob.Key,
                mob.Name,
                kills = mob.Mobs.Sum(report => (long)report.Kills),
                mob.Inspected,
                drops = mob.Mobs.SelectMany(report => report.Drops).GroupBy(drop => drop.ItemId)
                    .Select(drops => new
                    {
                        itemId = drops.Key,
                        name = drops.Select(drop => drop.Name).FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)),
                        corpses = drops.Sum(drop => (long)drop.Corpses),
                        quantity = drops.Sum(drop => (long)drop.Quantity)
                    })
                    .OrderByDescending(drop => drop.corpses).ThenBy(drop => drop.itemId).ToArray()
            }).ToArray()
        };
    }
}
