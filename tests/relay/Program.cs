using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

const int width = 420, height = 240, columns = 48, rows = 24;
var packet = Enumerable.Range(0, columns * (rows - 1)).Select(index => (byte)(index % 256)).ToArray();

foreach (var (left, top, pitch) in new[] { (324, 192, 2), (189, 137, 2), (0, 0, 2), (276, 168, 3), (93, 42, 3), (212, 130, 4) })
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

// A long auction transfer starts midway, skips a damaged page and completes from a repeated cycle.
var randomBytes = new byte[64000];
new Random(42).NextBytes(randomBytes);
var largeText = "ForeverPoolExport = { [\"name\"] = \"" + Convert.ToHexString(randomBytes) + "\" }";
var plain = Encoding.UTF8.GetBytes(largeText);
using var compressed = new MemoryStream();
compressed.Write("FPZ1"u8);
using (var deflate = new DeflateStream(compressed, CompressionLevel.Fastest, leaveOpen: true)) deflate.Write(plain);
var wire = compressed.ToArray();
const int header = 18;
var payloadSize = packet.Length - header;
var pages = (wire.Length + payloadSize - 1) / payloadSize;
var relay = new LiveScreen();
const uint messageId = 0x8000002A;
byte[] Page(int page)
{
    var result = new byte[packet.Length];
    var chunk = wire.AsSpan(page * payloadSize, Math.Min(payloadSize, wire.Length - page * payloadSize));
    BinaryPrimitives.WriteUInt32LittleEndian(result, messageId);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(4), (ushort)page);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(6), (ushort)pages);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(8), (ushort)chunk.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(10), Checksum(wire));
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(14), Checksum(chunk));
    chunk.CopyTo(result.AsSpan(header));
    return result;
}

// Actual Forever display palette measured on a three-pixel relay. The row's
// first pixel is blended with the adjacent cell, while its interior is exact.
var gamePalette = new[] { 0, 13, 27, 43, 59, 75, 92, 109, 127, 144, 162, 181, 199, 217, 236, 255 };
var gamePixels = Enumerable.Repeat(0x3E3023, 640 * 360).ToArray();
var gamePage = Page(0);
for (var row = 0; row < rows; row++)
for (var column = 0; column < columns; column++)
{
    var value = row == 0 ? 0 : gamePage[(row - 1) * columns + column];
    var rgb = row == 0 ? (column % 2 == 0 ? 0xFFFFFF : 0) :
        (gamePalette[value >> 4] << 16) | (gamePalette[value & 15] << 8) | 92;
    for (var y = 264 + row * 3; y < 267 + row * 3; y++)
    for (var x = 433 + column * 3; x < 436 + column * 3; x++)
        gamePixels[y * 640 + x] = y == 264 + row * 3 ? (rgb & 0xffff00) | 144 : rgb;
}
if (LiveScreen.SampleCompact(gamePixels, 640, 360, validateFrame: true) is not { } recovered || !recovered.SequenceEqual(gamePage))
    throw new InvalidOperationException("The game color palette did not decode to the original page.");
Console.WriteLine("PASS measured Forever color palette and blended cell boundaries");
for (var page = 1; page < pages; page++)
{
    var frame = Page(page);
    if (page == 3) frame[header] ^= 1;
    relay.Accept(frame);
}
if (relay.TryTake(out _)) throw new InvalidOperationException("An incomplete relay was accepted.");
relay.Accept(Page(0));
relay.Accept(Page(3));
if (!relay.TryTake(out var assembled) || assembled?["name"] as string != largeText.Split('"')[3])
    throw new InvalidOperationException("A repeated relay did not recover missed pages.");
for (var page = 0; page < pages; page++) relay.Accept(Page(page));
if (relay.TryTake(out _)) throw new InvalidOperationException("A completed relay was processed twice.");
Console.WriteLine("PASS compressed relay recovers missing, corrupt and out-of-order pages across repeats");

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

static uint Checksum(ReadOnlySpan<byte> text)
{
    uint a = 1, b = 0;
    foreach (var value in text) { a = (a + value) % 65521; b = (b + a) % 65521; }
    return b << 16 | a;
}
