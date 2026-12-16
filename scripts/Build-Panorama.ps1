#requires -Version 7.0
param(
    [string]$Cs2Root = $env:CS2_ROOT,
    [ValidatePattern('^[a-zA-Z0-9_]+$')]
    [string]$AddonName = 'HUD'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $Cs2Root) {
    $steam = Get-ItemPropertyValue -LiteralPath 'HKCU:\Software\Valve\Steam' -Name SteamPath -ErrorAction SilentlyContinue
    if ($steam) { $Cs2Root = Join-Path $steam 'steamapps/common/Counter-Strike Global Offensive' }
}
if (-not $Cs2Root) { throw 'Specify the CS2 installation directory with -Cs2Root or CS2_ROOT.' }
$Cs2Root = [IO.Path]::GetFullPath($Cs2Root)
$compiler = Join-Path $Cs2Root 'game/bin/win64/resourcecompiler.exe'
$game = Join-Path $Cs2Root 'game/csgo'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf) -or
    -not (Test-Path -LiteralPath "$game/gameinfo.gi" -PathType Leaf)) {
    throw "Cannot find CS2 Workshop Tools under $Cs2Root. Install the tools and check -Cs2Root."
}

$repo = Split-Path -Parent $PSScriptRoot
$contentDir = Join-Path $Cs2Root "content/csgo_addons/$AddonName"
$gameDir = Join-Path $Cs2Root "game/csgo_addons/$AddonName"
$outputDir = Join-Path $repo 'Build/panorama-addon'
$sources = @('panorama/layout/custom_game/sharptimer_hud.xml', 'panorama/styles/custom_game/sharptimer_hud.css')
$compiled = @('panorama/layout/custom_game/sharptimer_hud.vxml_c', 'panorama/styles/custom_game/sharptimer_hud.vcss_c')

# Protect edits made in Workshop Tools. Keep the manifest out of the distributable addon.
$manifest = Join-Path $contentDir '.sharptimer-build.json'
$hashes = @{}
if (Test-Path -LiteralPath $manifest -PathType Leaf) {
    $hashes = Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json -AsHashtable
}
foreach ($file in $sources) {
    if (-not (Test-Path -LiteralPath "$repo/$file" -PathType Leaf)) { throw "Missing source $file" }
}
foreach ($file in ($sources + $compiled)) {
    $dir = if ($file -in $sources) { $contentDir } else { $gameDir }
    $path = Join-Path $dir $file
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { continue }
    $hash = (Get-FileHash -LiteralPath $path).Hash
    if ($hash -eq $hashes[$file]) { continue }
    if ($file -in $sources -and $hash -eq (Get-FileHash -LiteralPath "$repo/$file").Hash) { continue }
    throw "Preserving untracked or modified file $path. Reconcile it with the repository before rebuilding."
}

foreach ($file in $sources) {
    $path = Join-Path $contentDir $file
    [IO.Directory]::CreateDirectory((Split-Path -Parent $path)) | Out-Null
    Copy-Item -LiteralPath "$repo/$file" -Destination $path
    $hashes[$file] = (Get-FileHash -LiteralPath $path).Hash
}
[IO.Directory]::CreateDirectory($gameDir) | Out-Null
if (-not (Test-Path -LiteralPath "$gameDir/addoninfo.txt")) {
    Set-Content -LiteralPath "$gameDir/addoninfo.txt" -Encoding ascii -Value @(
        '"AddonInfo"', '{', '    "IsTemplate" "0"', '    "IsPlayable" "0"', '}'
    )
}

# Even a failed compile may write one of the two files. Remember it for the next attempt.
$inputs = $sources | ForEach-Object { Join-Path $contentDir $_ }
try {
    & $compiler -game $game -addon $AddonName -nop4 -f -i @inputs
    if ($LASTEXITCODE -ne 0) { throw "Panorama compilation failed (exit code $LASTEXITCODE)." }
} finally {
    foreach ($file in $compiled) {
        if (Test-Path -LiteralPath "$gameDir/$file" -PathType Leaf) {
            $hashes[$file] = (Get-FileHash -LiteralPath "$gameDir/$file").Hash
        }
    }
    $hashes | ConvertTo-Json | Set-Content -LiteralPath $manifest -Encoding utf8
}

foreach ($file in $compiled) {
    $bytes = [IO.File]::ReadAllBytes((Join-Path $gameDir $file))
    if ($bytes.Length -lt 32 -or [BitConverter]::ToUInt32($bytes, 0) -ne $bytes.Length -or
        -not [Text.Encoding]::ASCII.GetString($bytes).Contains('DATA')) {
        throw "Invalid compiled Panorama resource $file"
    }
}
foreach ($file in $compiled) {
    $path = Join-Path $outputDir $file
    [IO.Directory]::CreateDirectory((Split-Path -Parent $path)) | Out-Null
    Copy-Item -LiteralPath "$gameDir/$file" -Destination $path
    if ((Get-FileHash -LiteralPath $path).Hash -ne $hashes[$file]) { throw "Copy failed for $file" }
}
Write-Host "Compiled and verified the HUD resources in $outputDir"
