param(
    [string]$OutputPath = (Join-Path $PSScriptRoot '../../deploy/packages'),
    [uri]$Dashboard = 'https://stood-in-fire-pool.onrender.com/'
)

$ErrorActionPreference = 'Stop'
if (!$Dashboard.IsAbsoluteUri -or $Dashboard.Scheme -ne 'https' -or $Dashboard.UserInfo -or
    $Dashboard.AbsolutePath -ne '/' -or $Dashboard.Query -or $Dashboard.Fragment) {
    throw 'Use an HTTPS dashboard address without a path, query or fragment.'
}

$output = New-Item -ItemType Directory -Force -Path $OutputPath
$stage = Join-Path $PSScriptRoot ('bin/installer-' + [guid]::NewGuid().ToString('N'))
& (Join-Path $PSScriptRoot 'Build.ps1') -GuildOnly -OutputPath $stage
if ($LASTEXITCODE) { exit $LASTEXITCODE }

$settings = Join-Path $stage 'dashboard-url.txt'
[IO.File]::WriteAllText($settings, $Dashboard.GetLeftPart([System.UriPartial]::Authority))
$compiler = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$icon = Join-Path $PSScriptRoot '../../api/wwwroot/favicon.ico'
$installer = Join-Path $output.FullName 'ForeverPool-Companion-Setup.exe'
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:Microsoft.CSharp.dll "/win32icon:$icon" "/resource:$stage\Forever Pool Companion.exe,ForeverPool.App" "/resource:$stage\engine\Companion.exe,ForeverPool.Engine" "/resource:$settings,ForeverPool.Dashboard" "/out:$installer" (Join-Path $PSScriptRoot 'Installer.cs')
if ($LASTEXITCODE) { exit $LASTEXITCODE }
Write-Output $installer
