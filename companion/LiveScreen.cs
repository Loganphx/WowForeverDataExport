using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

sealed class LiveScreen
{
    const int Columns = 48, Rows = 24, Header = 14;
    const int ChunkSize = Columns * (Rows - 1) - Header;
    const int MaxBytes = 2 * 1024 * 1024;
    readonly Dictionary<uint, Assembly> receiving = new();
    readonly ConcurrentQueue<Dictionary<object, object?>> received = new();
    readonly UTF8Encoding utf8 = new(false, true);
    uint? lastMessage;
    ushort lastPage;

    public bool TryTake(out Dictionary<object, object?>? export) => received.TryDequeue(out export);

    public async Task Watch(CancellationToken stop)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(75));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                var packet = ReadScreen();
                if (packet is not null) Accept(packet);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    void Accept(byte[] packet)
    {
        var id = BinaryPrimitives.ReadUInt32LittleEndian(packet);
        var page = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(4));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(6));
        var length = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(8));
        var hash = BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(10));
        if (count == 0 || count > (MaxBytes + ChunkSize - 1) / ChunkSize || page >= count ||
            length == 0 || length > ChunkSize || (page < count - 1 && length != ChunkSize) ||
            (lastMessage == id && lastPage == page)) return;
        lastMessage = id;
        lastPage = page;
        if (page == 0)
        {
            if (receiving.Count >= 4) receiving.Clear();
            receiving[id] = new Assembly(new MemoryStream(), count, hash, 0);
        }
        if (!receiving.TryGetValue(id, out var assembly)) return;
        if (assembly.NextPage != page || assembly.Pages != count || assembly.Hash != hash ||
            assembly.Bytes.Length + length > MaxBytes)
        {
            receiving.Remove(id);
            return;
        }
        assembly.Bytes.Write(packet, Header, length);
        if (page + 1 < count)
        {
            receiving[id] = assembly with { NextPage = page + 1 };
            return;
        }
        receiving.Remove(id);
        var content = assembly.Bytes.ToArray();
        uint a = 1, b = 0;
        foreach (var value in content)
        {
            a = (a + value) % 65521;
            b = (b + a) % 65521;
        }
        if ((b << 16 | a) != hash) return;
        try
        {
            var export = new SavedVariables(utf8.GetString(content)).Read();
            if (export is null) return;
            while (received.Count >= 128) received.TryDequeue(out _);
            received.Enqueue(export);
        }
        catch (Exception error) when (error is FormatException or DecoderFallbackException or
            System.Text.RegularExpressions.RegexMatchTimeoutException) { }
    }

    record Assembly(MemoryStream Bytes, int Pages, uint Hash, int NextPage);

    static byte[]? ReadScreen()
    {
        var window = GetForegroundWindow();
        GetWindowThreadProcessId(window, out var pid);
        if (pid == 0) return null;
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!process.ProcessName.Equals("Wow", StringComparison.OrdinalIgnoreCase)) return null;
        }
        catch (ArgumentException) { return null; }
        var previous = SetThreadDpiAwarenessContext((nint)(-4));
        try
        {
            var origin = new Point();
            if (!ClientToScreen(window, ref origin) || !GetClientRect(window, out var bounds)) return null;
            var screen = GetDC(0);
            if (screen == 0) return null;
            try
            {
                var packet = Snapshot(screen, origin, Math.Min(bounds.Right, Columns * 16),
                    Math.Min(bounds.Bottom, Rows * 16));
                return GetForegroundWindow() == window ? packet : null;
            }
            finally { ReleaseDC(0, screen); }
        }
        finally
        {
            if (previous != 0) SetThreadDpiAwarenessContext(previous);
        }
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
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool BitBlt(nint destination, int x, int y, int width, int height,
        nint source, int sourceX, int sourceY, uint operation);
}
