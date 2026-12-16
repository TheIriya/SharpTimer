#requires -Version 5.1
<#
.SYNOPSIS
Run hud_test locally with Steam open. Exit CS2 normally to remove the temporary files.
#>
param(
    [string]$Cs2Root = $env:CS2_ROOT,
    [ValidatePattern('^[a-zA-Z0-9_]+$')]
    [string]$AddonName = 'HUD',
    [switch]$Diagnostic
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$Cs2Root) {
    $steam = Get-ItemPropertyValue -LiteralPath 'HKCU:\Software\Valve\Steam' -Name SteamPath -ErrorAction SilentlyContinue
    if ($steam) { $Cs2Root = Join-Path $steam 'steamapps/common/Counter-Strike Global Offensive' }
}
if (!$Cs2Root) { throw 'Specify the CS2 installation with -Cs2Root or CS2_ROOT.' }
$Cs2Root = [IO.Path]::GetFullPath($Cs2Root)
$exe = Join-Path $Cs2Root 'game/bin/win64/cs2.exe'
$game = Join-Path $Cs2Root 'game/csgo'
$addon = Join-Path $Cs2Root "game/csgo_addons/$AddonName"
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Cannot find $exe" }
if (!(Get-Process -Name steam -ErrorAction SilentlyContinue)) { throw 'Start Steam first.' }
if (Get-Process -Name cs2 -ErrorAction SilentlyContinue) { throw 'Close CS2 and Workshop Tools before running this preview.' }

# Some game builds only look for the map in the base game during startup.
$files = @(
    'maps/hud_test.vpk',
    'maps/scripts/st_hud_preview.vjs_c',
    'panorama/layout/custom_game/sharptimer_hud.vxml_c',
    'panorama/styles/custom_game/sharptimer_hud.vcss_c'
)
foreach ($relative in $files) {
    if (!(Test-Path -LiteralPath "$addon/$relative" -PathType Leaf)) {
        throw "Missing $addon/$relative. Build the Panorama addon and preview first."
    }
    if (Test-Path -LiteralPath "$game/$relative") { throw "Preserving existing file $game/$relative." }
}

$staged = @{}
$dirs = [Collections.Generic.List[string]]::new()
try {
    foreach ($relative in $files) {
        $source = Join-Path $addon $relative
        $dest = Join-Path $game $relative
        $parent = Split-Path -Parent $dest
        while (!(Test-Path -LiteralPath $parent)) {
            $dirs.Add($parent)
            $parent = Split-Path -Parent $parent
        }
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $dest))
        $hash = (Get-FileHash -LiteralPath $source).Hash
        [IO.File]::Copy($source, $dest, $false)
        $staged[$dest] = $hash
    }
    # Run the unsigned local test map offline, with no persistent Steam launch options.
    $options = '-steam -insecure -novid -ip 127.0.0.1 +sv_lan 1 +map hud_test'
    if ($Diagnostic) { $options = '-windowed -w 1024 -h 576 -nosound -condebug ' + $options }
    Write-Host 'Leave this window open. Exit CS2 to clean up the four temporary preview files.'
    $client = Start-Process -FilePath $exe -WorkingDirectory (Split-Path -Parent $exe) -ArgumentList $options -PassThru
    $client.WaitForExit()
    if ($client.ExitCode -ne 0) { throw "CS2 exited with code $($client.ExitCode)." }
} finally {
    foreach ($path in $staged.Keys) {
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { continue }
        if ((Get-FileHash -LiteralPath $path).Hash -eq $staged[$path]) {
            Remove-Item -LiteralPath $path
        } else { Write-Warning "Preserving changed file $path." }
    }
    foreach ($dir in ($dirs | Sort-Object Length -Descending)) {
        if ((Test-Path -LiteralPath $dir) -and !(Get-ChildItem -LiteralPath $dir -Force)) {
            [IO.Directory]::Delete($dir, $false)
        }
    }
}
