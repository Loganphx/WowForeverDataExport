using System.Text.Json;
using System.Text.Json.Serialization;

sealed record PresenceChange(string Name, long At, [property: JsonRequired] bool Online);
sealed record GuildMember(string Name, int? Level, string? Class, [property: JsonRequired] bool Online);
sealed record GuildPresence(string Guild, string Realm, string[] Online, PresenceChange[] Changes, GuildMember[]? Members = null);

static class PresenceContract
{
    public static GuildPresence Read(JsonElement value) => value.Deserialize<GuildPresence>(Contract.Json)!;

    public static bool Valid(JsonElement value, DateTimeOffset observedAt)
    {
        GuildPresence? presence;
        try { presence = Read(value); }
        catch (JsonException) { return false; }
        if (presence is not { Online.Length: <= 1500, Changes.Length: <= 200 } ||
            !Text(presence.Guild) || !Text(presence.Realm) || !presence.Online.All(Text) ||
            presence.Online.Distinct(StringComparer.OrdinalIgnoreCase).Count() != presence.Online.Length) return false;
        if (presence.Members is { } members && (members.Length is < 1 or > 1500 ||
            members.Any(member => member is null || !Text(member.Name) || member.Level is < 1 ||
                (member.Class is not null && !Text(member.Class))) ||
            members.Select(member => member.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != members.Length ||
            !presence.Online.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(
                members.Where(member => member.Online).Select(member => member.Name)))) return false;
        var stamp = observedAt.ToUnixTimeSeconds();
        return presence.Changes.All(change => change is not null && Text(change.Name) &&
            change.At > 0 && change.At <= stamp && change.At >= stamp - 86400);
    }

    static bool Text(string? value) => value is { Length: > 0 and <= 120 } &&
        !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);

    public static IEnumerable<PresenceChange> Merge(IEnumerable<PresenceChange> changes)
    {
        foreach (var character in changes.GroupBy(change => change.Name, StringComparer.OrdinalIgnoreCase))
        {
            PresenceChange? previous = null;
            foreach (var change in character.OrderBy(change => change.At))
            {
                if (previous is not null && previous.Online == change.Online && change.At - previous.At <= 90) continue;
                previous = change;
                yield return change;
            }
        }
    }
}
