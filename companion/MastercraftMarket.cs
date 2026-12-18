using System.Text.RegularExpressions;
using System.Diagnostics;

sealed class MastercraftMarket(bool trace = false)
{
    // Scan only SavedVariables structure to locate the root price table. Never execute Lua.
    static readonly Regex Structure = new(
        """\[\s*"(?<key>prices|pricesUnitFixed)"\s*\]\s*=\s*(?<value>\{|true\b|false\b)|"(?:[^"\\]|\\.)*"|--[^\r\n]*|[{}]""",
        RegexOptions.Singleline, TimeSpan.FromSeconds(3));
    static readonly Regex MarketKey = new("""^[\p{L}\p{N}].+-[\p{L}\p{N}]+$""", RegexOptions.CultureInvariant);
    readonly Dictionary<string, PriceBook> books = new(StringComparer.OrdinalIgnoreCase);

    public void Merge(string exportPath, Dictionary<object, object?> export, Dictionary<string, Section> sections)
    {
        var account = Directory.GetParent(exportPath)?.Parent?.Parent?.Parent;
        if (account is null) return;
        var path = Path.Combine(account.FullName, "SavedVariables", "Mastercraft.lua");
        try
        {
            var book = Read(path);
            if (book is null || book.Rows.Length == 0) return;

            var present = sections.GetValueOrDefault("market");
            var existing = present?.Data as MarketLine[] ?? [];
            var stamp = (present?.ObservedAt >= book.WrittenAt ? present.ObservedAt : book.WrittenAt).AddTicks(1);
            if (stamp > DateTimeOffset.UtcNow.AddMinutes(5)) return;

            var watched = new HashSet<long> { 12359, 3858, 3860 }; // Thorium Bar, Mithril Ore, Mithril Bar
            foreach (var key in new[] { "bags", "bank" })
                if (export.GetValueOrDefault(key) is Dictionary<object, object?> inventory &&
                    inventory.GetValueOrDefault("data") is Dictionary<object, object?> items)
                    foreach (var item in items.Values.OfType<Dictionary<object, object?>>())
                        if (item.GetValueOrDefault("itemId") is long id) watched.Add(id);

            var mastercraft = book.Rows.Concat(existing.Where(row => row.Source == "Mastercraft"))
                .Where(row => row.PriceObservedAtUnix <= stamp.ToUnixTimeSeconds())
                .GroupBy(row => (row.ItemId, row.Market))
                .Select(rows => rows.OrderByDescending(row => row.PriceObservedAtUnix).First())
                .OrderByDescending(row => watched.Contains(row.ItemId))
                .ThenByDescending(row => row.Kind == "lowest-listing")
                .ThenByDescending(row => row.PriceObservedAtUnix)
                .ThenBy(row => row.ItemId)
                .ThenBy(row => row.Market, StringComparer.Ordinal)
                .Take(1200);
            var combined = mastercraft.Concat(existing.Where(row => row.Source != "Mastercraft").Take(300)).ToArray();
            if (combined.Length > 0) sections["market"] = new Section(stamp, combined);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or RegexMatchTimeoutException)
        {
            Console.Error.WriteLine("Saved Mastercraft prices could not be read. Keeping any prices from the character export.");
        }
    }

    PriceBook? Read(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length > 16 * 1024 * 1024) return null;
        var stamp = new DateTimeOffset(file.LastWriteTimeUtc);
        if (books.TryGetValue(path, out var previous) && previous.WrittenAt == stamp) return previous;

        var clock = Stopwatch.StartNew();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var contents = reader.ReadToEnd();
        var section = ExtractPriceTable(contents);
        var rows = section is null ? [] : ParseRows(section);
        if (trace) Console.WriteLine($"Trace sync: Mastercraft cache parse: {file.Length} bytes, {rows.Length} quotes, {clock.ElapsedMilliseconds} ms");
        return books[path] = new PriceBook(stamp, rows);
    }

    static string? ExtractPriceTable(string text)
    {
        var depth = 0;
        var start = -1;
        var end = -1;
        var unitFixed = false;
        foreach (Match match in Structure.Matches(text))
        {
            if (match.Groups["key"].Success)
            {
                var value = match.Groups["value"];
                if (depth == 1 && match.Groups["key"].Value == "pricesUnitFixed")
                    unitFixed = value.Value == "true";
                if (value.Value == "{")
                {
                    if (depth == 1 && match.Groups["key"].Value == "prices") start = value.Index;
                    depth++;
                }
            }
            else if (match.Value == "{") depth++;
            else if (match.Value == "}" && --depth == 1 && start >= 0 && end < 0) end = match.Index + 1;

            if (unitFixed && end >= 0) return text[start..end];
        }
        return null;
    }

    static MarketLine[] ParseRows(string serialized)
    {
        var books = new SavedVariables("ForeverPoolExport = " + serialized).Read();
        if (books is null) return [];
        var rows = new List<MarketLine>();
        foreach (var (key, value) in books)
        {
            if (key is not string { Length: > 0 and <= 150 } market || !MarketKey.IsMatch(market) ||
                value is not Dictionary<object, object?> book ||
                book.GetValueOrDefault("items") is not Dictionary<object, object?> items) continue;
            foreach (var (item, raw) in items)
            {
                var id = item is long number ? number : long.TryParse(item as string, out var parsed) ? parsed : 0;
                if (id <= 0 || raw is not Dictionary<object, object?> quote ||
                    quote.GetValueOrDefault("p") is not long copper || copper <= 0 ||
                    quote.GetValueOrDefault("t") is not long when || when <= 0) continue;

                var kind = quote.GetValueOrDefault("gone") is true ? "last-seen-listing" : "lowest-listing";
                rows.Add(new MarketLine(id, market, "Mastercraft", kind, copper, when));
            }
        }
        return rows.ToArray();
    }

    sealed record PriceBook(DateTimeOffset WrittenAt, MarketLine[] Rows);
}
