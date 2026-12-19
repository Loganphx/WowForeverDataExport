using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

sealed class LiveScreen
{
    const int Columns = 48, Rows = 24, LegacyHeader = 14, Header = 18;
    const int SearchWidth = 640, SearchHeight = 360;
    const int MaxBytes = 32 * 1024 * 1024;
    const int MaxDecodedBytes = 128 * 1024 * 1024;
    readonly Dictionary<uint, Assembly> receiving = new();
    readonly Queue<uint> completed = new();
    readonly ConcurrentQueue<Dictionary<object, object?>> received = new();
    readonly UTF8Encoding utf8 = new(false, true);
    uint? lastMessage;
    ushort lastPage;

    public bool TryTake(out Dictionary<object, object?>? export) => received.TryDequeue(out export);

    public async Task Watch(CancellationToken stop)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(75));
        var diagnostic = Stopwatch.GetTimestamp();
        var samples = 0;
        var frames = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                var packet = ReadScreen(out var foreground);
                if (foreground) samples++;
                if (packet is not null) { frames++; Accept(packet); }
                if (Stopwatch.GetElapsedTime(diagnostic) >= TimeSpan.FromSeconds(30))
                {
                    if (samples > 0) Console.WriteLine($"Trace sync: live relay detected {frames}/{samples} foreground samples");
                    diagnostic = Stopwatch.GetTimestamp();
                    samples = frames = 0;
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    internal void Accept(byte[] packet)
    {
        if (packet.Length != Columns * (Rows - 1)) return;
        var id = BinaryPrimitives.ReadUInt32LittleEndian(packet);
        var currentProtocol = (id & 0x80000000) != 0;
        var header = currentProtocol ? Header : LegacyHeader;
        var chunkSize = packet.Length - header;
        var page = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(4));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(6));
        var length = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(8));
        var hash = BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(10));
        if (count == 0 || count > (MaxBytes + chunkSize - 1) / chunkSize || page >= count ||
            length == 0 || length > chunkSize || (page < count - 1 && length != chunkSize) ||
            completed.Contains(id) || (lastMessage == id && lastPage == page)) return;
        var chunk = packet.AsSpan(header, length);
        if (currentProtocol && Checksum(chunk) != BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(14))) return;
        lastMessage = id;
        lastPage = page;
        if (!receiving.TryGetValue(id, out var assembly))
        {
            if (receiving.Count >= 8) receiving.Remove(receiving.MinBy(pair => pair.Value.LastUpdated).Key);
            receiving[id] = assembly = new Assembly(count, hash);
            Console.WriteLine($"Trace sync: live relay receiving {count} pages");
        }
        if (assembly.Chunks.Length != count || assembly.Hash != hash || assembly.Chunks[page] is not null) return;
        if (assembly.Bytes + length > MaxBytes)
        {
            receiving.Remove(id);
            return;
        }
        assembly.Chunks[page] = chunk.ToArray();
        assembly.Bytes += length;
        assembly.Received++;
        assembly.LastUpdated = Stopwatch.GetTimestamp();
        if (assembly.Received < count)
        {
            if (assembly.Received % Math.Max(1, count / 10) == 0)
                Console.WriteLine($"Trace sync: live relay {assembly.Received}/{count} pages received");
            return;
        }
        receiving.Remove(id);
        var content = new byte[assembly.Bytes];
        var offset = 0;
        foreach (var part in assembly.Chunks) { part!.CopyTo(content, offset); offset += part.Length; }
        if (Checksum(content) != hash) { Console.WriteLine("Trace sync: live relay checksum mismatch; awaiting repeat"); return; }
        try
        {
            var transfer = Stopwatch.GetElapsedTime(assembly.Started);
            var parse = Stopwatch.StartNew();
            var export = new SavedVariables(utf8.GetString(Decode(content))).Read();
            if (export is null) return;
            completed.Enqueue(id);
            while (completed.Count > 512) completed.Dequeue();
            Console.WriteLine($"Trace sync: live relay {content.Length} bytes, {count} pages, {transfer.TotalMilliseconds:F0} ms transfer, {parse.ElapsedMilliseconds} ms parse");
            while (received.Count >= 128) received.TryDequeue(out _);
            received.Enqueue(export);
        }
        catch (Exception error) when (error is FormatException or DecoderFallbackException or InvalidDataException or
            System.Text.RegularExpressions.RegexMatchTimeoutException)
        { Console.WriteLine($"Trace sync: live relay decode failed: {error.GetType().Name}"); }
    }

    static uint Checksum(ReadOnlySpan<byte> bytes)
    {
        uint a = 1, b = 0;
        foreach (var value in bytes) { a = (a + value) % 65521; b = (b + a) % 65521; }
        return b << 16 | a;
    }

    static byte[] Decode(byte[] bytes)
    {
        if (!bytes.AsSpan().StartsWith("FPZ1"u8)) return bytes;
        using var input = new MemoryStream(bytes, 4, bytes.Length - 4);
        using var inflater = new DeflateStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[65536];
        int count;
        while ((count = inflater.Read(buffer)) > 0)
        {
            if (output.Length + count > MaxDecodedBytes) throw new InvalidDataException("Relay is too large.");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    sealed class Assembly(int count, uint hash)
    {
        public byte[]?[] Chunks { get; } = new byte[count][];
        public uint Hash { get; } = hash;
        public long Started { get; } = Stopwatch.GetTimestamp();
        public long LastUpdated { get; set; } = Stopwatch.GetTimestamp();
        public int Bytes, Received;
    }

    static byte[]? ReadScreen(out bool foreground)
    {
        foreground = false;
        var window = GetForegroundWindow();
        GetWindowThreadProcessId(window, out var pid);
        if (pid == 0) return null;
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!process.ProcessName.Equals("Wow", StringComparison.OrdinalIgnoreCase)) return null;
        }
        catch (ArgumentException) { return null; }
        foreground = true;
        var previous = SetThreadDpiAwarenessContext((nint)(-4));
        try
        {
            var origin = new Point();
            if (!ClientToScreen(window, ref origin) || !GetClientRect(window, out var bounds)) return null;
            var screen = GetDC(0);
            if (screen == 0) return null;
            try
            {
                var width = Math.Min(bounds.Right, SearchWidth);
                var height = Math.Min(bounds.Bottom, SearchHeight);
                var corner = new Point { X = origin.X + bounds.Right - width, Y = origin.Y + bounds.Bottom - height };
                var packet = CompactSnapshot(screen, corner, width, height);
                if (packet is null)
                {
                    var client = GetDC(window);
                    if (client != 0)
                    {
                        try { packet = CompactSnapshot(client, new Point { X = bounds.Right - width, Y = bounds.Bottom - height }, width, height); }
                        finally { ReleaseDC(window, client); }
                    }
                }
                packet ??= Snapshot(screen, origin, Math.Min(bounds.Right, Columns * 16), Math.Min(bounds.Bottom, Rows * 16));
                return GetForegroundWindow() == window ? packet : null;
            }
            finally { ReleaseDC(0, screen); }
        }
        finally
        {
            if (previous != 0) SetThreadDpiAwarenessContext(previous);
        }
    }

    static byte[]? CompactSnapshot(nint screen, Point origin, int width, int height)
    {
        if (width < Columns * 2 || height < Rows * 2) return null;
        var info = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
        var bitmap = CreateDIBSection(screen, ref info, 0, out var pixels, 0, 0);
        if (bitmap == 0) return null;
        var buffer = CreateCompatibleDC(screen);
        var previous = buffer == 0 ? 0 : SelectObject(buffer, bitmap);
        try
        {
            if (pixels == 0 || previous == 0 ||
                !BitBlt(buffer, 0, 0, width, height, screen, origin.X, origin.Y, 0x00CC0020)) return null;
            if (!GdiFlush()) return null;
            var colors = new int[width * height];
            Marshal.Copy(pixels, colors, 0, colors.Length);
            return SampleCompact(colors, width, height);
        }
        finally
        {
            if (previous != 0) SelectObject(buffer, previous);
            if (buffer != 0) DeleteDC(buffer);
            DeleteObject(bitmap);
        }
    }

    internal static byte[]? SampleCompact(int[] colors, int width, int height)
    {
        foreach (var pitch in new[] { 3, 2, 4 })
        for (var y = height - (Rows - 1) * pitch - 1; y >= 0; y--)
        {
            var row = y * width;
            for (var x = width - (Columns - 1) * pitch - 1; x >= 0; x--)
            {
                if (!Marker(colors[row + x], true) || !Marker(colors[row + x + pitch], false))
                    continue;
                var matches = true;
                for (var column = 2; column < Columns && matches; column++)
                    matches = Marker(colors[row + x + column * pitch], column % 2 == 0);
                if (!matches) continue;

                var packet = new byte[Columns * (Rows - 1)];
                var valid = true;
                for (var i = 0; i < packet.Length; i++)
                {
                    var color = colors[(y + (i / Columns + 1) * pitch) * width + x + i % Columns * pitch];
                    if (Math.Abs((color & 255) - 102) > 8) { valid = false; break; }
                    var red = ((color >> 16 & 255) + 8) / 17;
                    var green = ((color >> 8 & 255) + 8) / 17;
                    packet[i] = (byte)(red * 16 + green);
                }
                if (valid) return packet;
            }
        }
        return null;
    }

    static bool Marker(int color, bool white)
    {
        var red = color >> 16 & 255;
        var green = color >> 8 & 255;
        var blue = color & 255;
        return white ? Math.Min(red, Math.Min(green, blue)) >= 238 : Math.Max(red, Math.Max(green, blue)) <= 17;
    }

    static byte[]? Snapshot(nint screen, Point origin, int width, int height)
    {
        if (width < Columns || height < Rows) return null;
        var buffer = CreateCompatibleDC(screen);
        if (buffer == 0) return null;
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        if (bitmap == 0)
        {
            DeleteDC(buffer);
            return null;
        }
        var previous = SelectObject(buffer, bitmap);
        try
        {
            return previous != 0 && BitBlt(buffer, 0, 0, width, height, screen, origin.X, origin.Y, 0x00CC0020)
                ? Sample(buffer, width, height) : null;
        }
        finally
        {
            SelectObject(buffer, previous);
            DeleteObject(bitmap);
            DeleteDC(buffer);
        }
    }

    static byte[]? Sample(nint screen, int width, int height)
    {
        // Sample the top-left corner only. The alternating first row identifies the panel and cell scale.
        var maxPitch = Math.Min(width / (double)Columns, height / (double)Rows);
        for (var step = 50; step <= maxPitch * 50; step++)
        {
            var pitch = step / 50.0;
            int Pixel(int column, int row) => GetPixel(screen,
                (int)((column + 0.5) * pitch), (int)((row + 0.5) * pitch));
            var match = true;
            for (var column = 0; column < Columns && match; column++)
            {
                var color = Pixel(column, 0);
                var red = color & 255;
                var green = color >> 8 & 255;
                var blue = color >> 16 & 255;
                match = color >= 0 && (column % 2 == 0
                    ? Math.Min(red, Math.Min(green, blue)) >= 238
                    : Math.Max(red, Math.Max(green, blue)) <= 17);
            }
            if (!match) continue;
            var packet = new byte[Columns * (Rows - 1)];
            for (var i = 0; i < packet.Length; i++)
            {
                var color = Pixel(i % Columns, i / Columns + 1);
                if (color < 0 || Math.Abs((color >> 16) - 102) > 8) return null;
                var red = ((color & 255) + 8) / 17;
                var green = ((color >> 8 & 255) + 8) / 17;
                packet[i] = (byte)(red * 16 + green);
            }
            return packet;
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo
    {
        public int Size, Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int PixelsPerMeterX, PixelsPerMeterY;
        public uint ColorsUsed, ColorsImportant;
    }

    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint window, ref Point point);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")] static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] static extern nint GetDC(nint window);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] static extern int GetPixel(nint dc, int x, int y);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits,
        nint section, uint offset);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool BitBlt(nint destination, int x, int y, int width, int height,
        nint source, int sourceX, int sourceY, uint operation);
}
