param([string]$OutputPath, [switch]$GuildOnly)
$ErrorActionPreference = 'Stop'
$companion = Split-Path -Parent $PSScriptRoot
$output = if ($OutputPath) { [IO.Path]::GetFullPath($OutputPath) } else { Join-Path $companion 'desktop/bin' }
$dotnet = "$env:ProgramFiles\dotnet\dotnet.exe"
$compiler = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if ($GuildOnly) {
    & $dotnet publish (Join-Path $companion 'Companion.csproj') -c Release -r win-x64 --self-contained true -p:UseAppHost=true -p:PublishSingleFile=true -p:NuGetAudit=false -o (Join-Path $output 'engine')
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
} else {
    & $dotnet build (Join-Path $companion 'Companion.csproj') -c Release -o $output -p:NuGetAudit=false --ignore-failed-sources
    if ($LASTEXITCODE) { exit $LASTEXITCODE }

    $api = Join-Path (Split-Path -Parent $companion) 'api/ForeverPool.csproj'
    & $dotnet publish $api -c Release -o (Join-Path $output 'local-api') --self-contained false -p:NuGetAudit=false --ignore-failed-sources
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}

$icon = Join-Path (Split-Path -Parent $companion) 'api/wwwroot/favicon.ico'
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.Security.dll "/win32icon:$icon" "/out:$output\Forever Pool Companion.exe" (Join-Path $PSScriptRoot 'CompanionWindow.cs')
if ($LASTEXITCODE) { exit $LASTEXITCODE }

