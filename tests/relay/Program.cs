const int width = 420, height = 240, columns = 48, rows = 24, pitch = 2;
var packet = Enumerable.Range(0, columns * (rows - 1)).Select(index => (byte)(index % 256)).ToArray();

foreach (var (left, top) in new[] { (324, 192), (189, 137), (0, 0) })
{
    var colors = new int[width * height];
    Array.Fill(colors, 0x3E3023);
    for (var row = 0; row < rows; row++)
    {
        for (var column = 0; column < columns; column++)
        {
            var value = row == 0 ? 0 : packet[(row - 1) * columns + column];
            var rgb = row == 0 ? (column % 2 == 0 ? 0xFFFFFF : 0) :
                ((value >> 4) * 17 << 16) | ((value & 15) * 17 << 8) | 102;
            for (var y = top + row * pitch; y < top + (row + 1) * pitch; y++)
                for (var x = left + column * pitch; x < left + (column + 1) * pitch; x++)
                    colors[y * width + x] = rgb;
        }
    }

    var decoded = LiveScreen.SampleCompact(colors, width, height);
    if (decoded is null || !decoded.SequenceEqual(packet))
        throw new InvalidOperationException($"Missed or corrupted the relay at {left},{top}.");

    for (var y = top + pitch; y < top + 2 * pitch; y++)
        for (var x = left; x < left + pitch; x++)
            colors[y * width + x] = 0x3E3023;
    if (LiveScreen.SampleCompact(colors, width, height) is not null)
        throw new InvalidOperationException("An occluded relay was accepted.");
}

Console.WriteLine("PASS compact relay decoding at the corner and at dragged offsets");

const string export = """ForeverPoolExport = { ["name"] = "Fixture", ["version"] = 1 }""";
const string loot = """ForeverPoolLoot = { [10] = { ["kills"] = 1, ["items"] = {} } }""";
foreach (var contents in new[] { export, export + "\n" + loot, loot + "\n" + export })
    if (new SavedVariables(contents).Read(allowLootTable: true)?["name"] is not "Fixture")
        throw new InvalidOperationException("Could not read the export alongside the loot table.");

Reject(export + "\n" + loot, false);
Reject(export + "\n" + loot + "\n" + loot, true);
Reject(export + "\nForeverPoolLoot = GetOtherData()", true);
Reject(export + "\nUnrelated = {}", true);
Console.WriteLine("PASS disk exports tolerate only the expected separate loot table");

static void Reject(string contents, bool allowLootTable)
{
    try
    {
        new SavedVariables(contents).Read(allowLootTable);
    }
    catch (FormatException)
    {
        return;
    }
    throw new InvalidOperationException("Unexpected SavedVariables content was accepted.");
}
