param([switch]$SelfTest)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function Read-Packet($image, [double]$pitch) {
    $bytes = [byte[]]::new(22)
    for ($row = 0; $row -lt 22; $row++) {
        $byte = 0
        for ($column = 0; $column -lt 8; $column++) {
            $pixel = $image.GetPixel([int][Math]::Floor(($column + 0.5) * $pitch),
                [int][Math]::Floor(($row + 0.5) * $pitch))
            $byte *= 2
            if ($pixel.R -ge 210 -and $pixel.G -ge 210 -and $pixel.B -ge 210) { $byte++ }
            elseif ($pixel.R -gt 45 -or $pixel.G -gt 45 -or $pixel.B -gt 45) { return }
        }
        if ($row -lt 3 -and $byte -ne @(170, 85, 1)[$row]) { return }
        $bytes[$row] = $byte
    }
    $checksum = 0
    for ($i = 0; $i -lt 21; $i++) { $checksum = ($checksum + ($i + 1) * $bytes[$i]) % 256 }
    if ($checksum -ne $bytes[21]) { return }
    $at = [DateTimeOffset]::FromUnixTimeSeconds([BitConverter]::ToUInt32($bytes, 3))
    if ([Math]::Abs(([DateTimeOffset]::UtcNow - $at).TotalSeconds) -gt 120) { return }
    $copper = [BitConverter]::ToUInt32($bytes, 7) + 4294967296L * [BitConverter]::ToUInt16($bytes, 11)
    $map = [BitConverter]::ToUInt32($bytes, 13)
    $x = [BitConverter]::ToUInt16($bytes, 17)
    $y = [BitConverter]::ToUInt16($bytes, 19)
    if ($x -gt 10000 -or $y -gt 10000) { return }
    [pscustomobject]@{
        Observed = $at.ToLocalTime()
        Copper = $copper
        MapId = $(if ($map) { $map })
        X = $(if ($map) { $x / 100 })
        Y = $(if ($map) { $y / 100 })
    }
}

if ($SelfTest) {
    $fixture = [byte[]](170, 85, 1)
    $fixture += [BitConverter]::GetBytes([uint32][DateTimeOffset]::UtcNow.ToUnixTimeSeconds())
    $fixture += [byte[]](255, 255, 255, 255, 1, 0)
    $fixture += [BitConverter]::GetBytes([uint32]1429)
    $fixture += [BitConverter]::GetBytes([uint16]5342)
    $fixture += [BitConverter]::GetBytes([uint16]1917)
    $checksum = 0
    for ($i = 0; $i -lt $fixture.Count; $i++) { $checksum = ($checksum + ($i + 1) * $fixture[$i]) % 256 }
    $fixture += [byte]$checksum
    $image = [Drawing.Bitmap]::new(48, 132)
    try {
        for ($row = 0; $row -lt 22; $row++) {
            for ($column = 0; $column -lt 8; $column++) {
                $color = if ($fixture[$row] -band (128 -shr $column)) { [Drawing.Color]::White } else { [Drawing.Color]::Black }
                $image.SetPixel($column * 6 + 3, $row * 6 + 3, $color)
            }
        }
        $result = Read-Packet $image 6
        if ($result.Copper -ne 8589934591 -or $result.MapId -ne 1429 -or
            $result.X -ne 53.42 -or $result.Y -ne 19.17) { throw 'Valid packet failed.' }
        $image.SetPixel(3, 129, $(if ($checksum -band 128) { [Drawing.Color]::Black } else { [Drawing.Color]::White }))
        if (Read-Packet $image 6) { throw 'Corrupt packet was accepted.' }
        'Screen packet decoder passed valid and corrupt packet checks.'
    } finally { $image.Dispose() }
    return
}

Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class ForeverPoolScreen {
    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X, Y; }
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    public static extern bool ClientToScreen(IntPtr window, ref Point point);
    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll")]
    public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
}
'@

Write-Host 'Waiting for the probe in the foreground WoW window. Press Ctrl+C to stop.'
$image = [Drawing.Bitmap]::new(128, 352)
$graphics = [Drawing.Graphics]::FromImage($image)
$last = $null
try {
    while ($true) {
        Start-Sleep -Milliseconds 500
        $window = [ForeverPoolScreen]::GetForegroundWindow()
        if ($window -eq [IntPtr]::Zero) { continue }
        $processId = 0
        $null = [ForeverPoolScreen]::GetWindowThreadProcessId($window, [ref]$processId)
        $game = Get-Process -Id $processId -ErrorAction SilentlyContinue
        if ($game.ProcessName -notmatch '^Wow(?:Forever|-64)?$') { continue }
        $origin = [ForeverPoolScreen+Point]::new()
        $dpi = [ForeverPoolScreen]::SetThreadDpiAwarenessContext([IntPtr](-4))
        try {
            if (![ForeverPoolScreen]::ClientToScreen($window, [ref]$origin)) { continue }
            $graphics.CopyFromScreen($origin.X, $origin.Y, 0, 0, $image.Size)
        } finally {
            if ($dpi -ne [IntPtr]::Zero) { $null = [ForeverPoolScreen]::SetThreadDpiAwarenessContext($dpi) }
        }
        for ($step = 20; $step -le 160; $step++) {
            $reading = Read-Packet $image ($step / 10)
            if ($reading) {
                if ($reading.Observed -ne $last) {
                    Write-Host ($reading | ConvertTo-Json -Compress)
                    $last = $reading.Observed
                }
                break
            }
        }
    }
} finally {
    $graphics.Dispose()
    $image.Dispose()
}
