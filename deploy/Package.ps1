$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $PSScriptRoot 'packages'
$stage = Join-Path (Join-Path $PSScriptRoot '.build') ([guid]::NewGuid().ToString('N'))
$member = Join-Path $stage 'Guild'
$hostSource = Join-Path $stage 'Host'
$addon = Join-Path $member 'AddOns/ForeverPool'
$memberApp = Join-Path $member 'Companion'
New-Item -ItemType Directory -Force $addon,$memberApp,(Join-Path $hostSource 'api'),(Join-Path $hostSource 'shared'),(Join-Path $hostSource 'deploy'),$output | Out-Null

Push-Location -LiteralPath $PSScriptRoot
try {
    $addonFiles = python -B -c 'from curseforge_release import manifest; print(*manifest()[2], sep=chr(10))'
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
} finally {
    Pop-Location
}
foreach ($name in $addonFiles) {
    $target = Join-Path $addon $name
    New-Item -ItemType Directory -Force (Split-Path -Parent $target) | Out-Null
    Copy-Item -LiteralPath (Join-Path $root $name) -Destination $target
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'GUILD-QUICKSTART.txt') -Destination (Join-Path $member 'START HERE.txt')
& (Join-Path $root 'companion/desktop/Build.ps1') -OutputPath $memberApp -GuildOnly
if ($LASTEXITCODE) { exit $LASTEXITCODE }

foreach ($name in @('Dockerfile','.dockerignore','.gitignore','render.yaml')) {
    Copy-Item -LiteralPath (Join-Path $root $name) -Destination $hostSource
}
Get-ChildItem -LiteralPath (Join-Path $root 'api') -File | Where-Object Extension -In '.cs','.csproj' |
    Copy-Item -Destination (Join-Path $hostSource 'api')
Copy-Item -Recurse -LiteralPath (Join-Path $root 'api/wwwroot') -Destination (Join-Path $hostSource 'api')
Copy-Item -LiteralPath (Join-Path $root 'shared/ReportCategories.cs') -Destination (Join-Path $hostSource 'shared')
foreach ($name in @('roster.py','HOSTING.md','GUILD-QUICKSTART.txt')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination (Join-Path $hostSource 'deploy')
}
$env:FOREVER_POOL_PACKAGE_STAGE = $stage
$env:FOREVER_POOL_PACKAGE_OUTPUT = $output
@"
import os
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile

stage = Path(os.environ["FOREVER_POOL_PACKAGE_STAGE"])
output = Path(os.environ["FOREVER_POOL_PACKAGE_OUTPUT"])
for directory, filename in (("Host", "ForeverPool-Render-Source.zip"), ("Guild", "ForeverPool-Guild-Windows.zip")):
    source = stage / directory
    with ZipFile(output / filename, mode="w", compression=ZIP_DEFLATED) as archive:
        for path in sorted(source.rglob("*")):
            if path.is_file() and path.suffix != ".pdb":
                archive.write(path, path.relative_to(source))
    print(output / filename)
"@ | python -
exit $LASTEXITCODE
