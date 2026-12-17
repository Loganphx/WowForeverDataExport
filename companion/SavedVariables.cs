using System.Globalization;
using System.Text.RegularExpressions;

sealed class SavedVariables(string text)
{
    static readonly Regex Tokens = new(
        """\G(?:\s+|--[^\r\n]*|(?<token>"(?:[^"\\]|\\.)*"|-?\d+|[A-Za-z_]\w*|[{}\[\]=,;]))""",
        RegexOptions.Singleline, TimeSpan.FromSeconds(2));

    int position;
    string? current;

    public Dictionary<object, object?>? Read(bool allowLootTable = false)
    {
        Advance();
        if (allowLootTable && current == "ForeverPoolLoot") ReadLootTable();
        Expect("ForeverPoolExport");
        Expect("=");
        var value = Value(0);
        if (allowLootTable && current == "ForeverPoolLoot") ReadLootTable();
        if (current is not null) throw new FormatException("Extra SavedVariables content.");
        return value switch
        {
            null => null,
            Dictionary<object, object?> table => table,
            _ => throw new FormatException("Expected an export table.")
        };
    }

    bool readLoot;
    public Dictionary<object, object?>? Loot { get; private set; }

    void ReadLootTable()
    {
        if (readLoot) throw new FormatException("Duplicate loot table in SavedVariables.");
        readLoot = true;
        Expect("ForeverPoolLoot");
        Expect("=");
        Loot = Value(0) switch
        {
            null => null,
            Dictionary<object, object?> table => table,
            _ => throw new FormatException("Expected a loot table.")
        };
    }

    object? Value(int depth)
    {
        if (depth > 16) throw new FormatException("SavedVariables nesting is too deep.");
        if (current == "{")
        {
            Advance();
            var table = new Dictionary<object, object?>();
            long index = 1;
            while (current != "}")
            {
                object key = index++;
                if (current == "[")
                {
                    Advance();
                    key = Value(depth + 1) ?? throw new FormatException("Missing table key.");
                    Expect("]");
                    Expect("=");
                    index--;
                }
                if (key is not (string or long) || !table.TryAdd(key, Value(depth + 1)))
                    throw new FormatException("Invalid table key.");
                if (current == "}") break;
                if (current != "," && current != ";") throw new FormatException("Missing table separator.");
                Advance();
            }
            Expect("}");
            return table;
        }

        var token = current ?? throw new FormatException("Unexpected end of SavedVariables.");
        Advance();
        if (token.StartsWith('"'))
            return Regex.Replace(token[1..^1], """\\(\d{1,3}|.)""", match => match.Groups[1].Value switch
            {
                "n" => "\n", "r" => "\r", "t" => "\t", "\"" => "\"", "\\" => "\\",
                var number when byte.TryParse(number, out var value) => ((char)value).ToString(),
                _ => throw new FormatException("Unsupported Lua string escape.")
            });
        if (long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
            return integer;
        return token switch
        {
            "nil" => null,
            "true" => true,
            "false" => false,
            _ => throw new FormatException("Unsupported SavedVariables value.")
        };
    }

    void Expect(string token)
    {
        if (current != token) throw new FormatException($"Expected {token} in SavedVariables.");
        Advance();
    }

    void Advance()
    {
        current = null;
        while (position < text.Length)
        {
            var match = Tokens.Match(text, position);
            if (!match.Success) throw new FormatException("Unsupported SavedVariables syntax.");
            position += match.Length;
            if (match.Groups["token"].Success)
            {
                current = match.Groups["token"].Value;
                return;
            }
        }
    }
}
