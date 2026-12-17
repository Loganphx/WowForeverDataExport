param([string]$Installer = (Join-Path $PSScriptRoot '../../deploy/packages/ForeverPool-Companion-Setup.exe'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$assembly = [Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $Installer).Path)
$type = $assembly.GetType('Installer', $true)
$flags = [Reflection.BindingFlags]'NonPublic, Static'
$installFiles = $type.GetMethod('InstallFiles', $flags)
$setStartup = $type.GetMethod('SetStartup', $flags)

$key = [guid]::NewGuid().ToString('N')
$bin = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'bin'))
$root = [IO.Path]::GetFullPath((Join-Path $bin "installer-test-$key"))
if (!$root.StartsWith($bin + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw "The test directory would be outside $bin."
}
$registryPath = "Software\ForeverPoolInstallerTest-$key"
$registry = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($registryPath)
try {
    $app = $installFiles.Invoke($null, [object[]]@($root))
    $folder = Split-Path -Parent $app
    if (!(Test-Path -LiteralPath $app -PathType Leaf) -or
        !(Test-Path -LiteralPath (Join-Path $folder 'engine/Companion.exe') -PathType Leaf) -or
        (Get-Content -LiteralPath (Join-Path $folder 'dashboard-url.txt') -Raw) -ne 'https://stood-in-fire-pool.onrender.com') {
        throw 'Installer did not extract the expected companion payload.'
    }
    $icon = [Drawing.Icon]::ExtractAssociatedIcon($app)
    if (!$icon) { throw 'The installed companion has no executable icon.' }
    $icon.Dispose()

    $windowType = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($app)).GetType('CompanionWindow', $true)
    $instanceFlags = [Reflection.BindingFlags]'NonPublic, Instance'
    $window = $windowType.GetConstructor($instanceFlags, $null, [type[]]@([bool]), $null).Invoke([object[]]@($false))
    try {
        $guildCategories = $windowType.GetMethod('GuildCategories', $instanceFlags)
        $categories = $guildCategories.Invoke($window, $null)
        $expected = 'bags,bank,gold,xp,professions,equipment,reputations,quests,recipes,market,auction,presence,loot,travel'
        if (($categories -join ',') -ne $expected) { throw 'A new profile must preselect every category, including exact travel.' }
        $saved = [object[]]::new(1)
        $saved[0] = [string[]]@('xp', 'presence')
        $windowType.GetMethod('RestoreGuildCategories', $instanceFlags).Invoke($window, $saved)
        if (($guildCategories.Invoke($window, $null) -join ',') -ne 'xp,presence') {
            throw 'The companion replaced saved category choices with defaults.'
        }
    }
    finally {
        $window.Dispose()
    }

    $before = (Get-FileHash -LiteralPath $app).Hash
    $again = $installFiles.Invoke($null, [object[]]@($root))
    if ($again -ne $app -or (Get-FileHash -LiteralPath $again).Hash -ne $before -or
        @(Get-ChildItem -LiteralPath $root).Count -ne 1) {
        throw 'An upgrade did not replace the application cleanly.'
    }

    $setStartup.Invoke($null, [object[]]@($registry, $app, $true))
    if ($registry.GetValue('Forever Pool Companion') -ne ('"{0}" --startup' -f $app)) {
        throw 'The startup command did not quote the install path.'
    }
    $setStartup.Invoke($null, [object[]]@($registry, $app, $false))
    if ($null -ne $registry.GetValue('Forever Pool Companion')) { throw 'Startup opt-out left an entry.' }
    Write-Output 'PASS installer payload, icon, category defaults, saved choices, reinstall and startup opt-out'
}
finally {
    $registry.Dispose()
    [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($registryPath, $false)
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
