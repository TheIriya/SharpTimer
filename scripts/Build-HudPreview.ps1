#requires -Version 7.0
<#
.SYNOPSIS
Build the local HUD movement preview after running Build-Panorama.ps1.
.DESCRIPTION
Uses the installed Workshop Tools template on first run. Existing hud_test.vmap
edits are retained. Only the local addon gets the preview map and its script.
Launch with Start-HudPreview.ps1 after compiling.
#>
param(
    [string]$Cs2Root = $env:CS2_ROOT,
    [ValidatePattern('^[a-zA-Z0-9_]+$')]
    [string]$AddonName = 'HUD'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function New-PreviewEntity {
    param([string]$Prototype, [int]$Node, [int]$X, [System.Collections.IDictionary]$Properties)

    # Preserve Hammer's entity structure, with fresh identifiers for every subobject.
    $entity = $Prototype -replace '"elementid" "[\w-]+"', { '"elementid" "' + [guid]::NewGuid() + '"' }
    $entity = $entity -replace '"referenceID" "uint64" "[^"]+"', ('"referenceID" "uint64" "0x' + [guid]::NewGuid().ToString('N').Substring(0,16) + '"')
    $entity = $entity -replace '"nodeID" "int" "\d+"', ('"nodeID" "int" "' + $Node + '"')
    $entity = $entity -replace '"origin" "vector3" "[^"]+"', ('"origin" "vector3" "' + $X + ' -320 96"')
    $entity = $entity -replace '"angles" "qangle" "[^"]+"', '"angles" "qangle" "0 0 0"'
    $fields = foreach ($pair in $Properties.GetEnumerator()) {
        ("`t" * 5) + ('"{0}" "string" "{1}"' -f $pair.Key, $pair.Value)
    }
    $entity = $entity -replace '(?s)\t{5}"classname".*?(?=\n\t{4}\})', ($fields -join "`n")
    if (!$entity.Contains($Properties.targetname) -or $entity.Contains('info_player_start')) {
        throw 'The installed Hammer template uses an unsupported entity format.'
    }
    return $entity + "`n"
}

function New-PreviewMap {
    param([string]$Converter, [string]$Template, [string]$Destination)

    $work = Join-Path ([IO.Path]::GetTempPath()) ('st-hud-' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($work)
    try {
        & $Converter -i $Template -o "$work/template.dmx" -oe keyvalues2
        if ($LASTEXITCODE -ne 0) { throw 'Cannot read the installed Valve map template.' }
        $text = [IO.File]::ReadAllText("$work/template.dmx").Replace("`r`n", "`n")
        # Only clone the ungrouped, childless start marker from the template.
        $marker = $text.IndexOf('"classname" "string" "info_player_start"', [StringComparison]::Ordinal)
        if ($marker -lt 0) { throw 'Missing info_player_start in the Valve template.' }
        $prefix = "`t`t`t`"CMapEntity`"`n"
        $suffix = "`n`t`t`t},"
        $start = $text.LastIndexOf($prefix, $marker, [StringComparison]::Ordinal)
        $end = $text.IndexOf($suffix, $marker, [StringComparison]::Ordinal)
        if ($start -lt 0 -or $end -lt 0) { throw 'Cannot locate a complete point entity in the template.' }
        $prototype = $text.Substring($start, $end + $suffix.Length - $start)
        if ($prototype -notmatch '"children" "element_array"\s*\[\s*\]' -or
            [regex]::Matches($prototype, '"nodeID" "int"').Count -ne 1) {
            throw 'Unexpected point entity structure. No preview map was written.'
        }
        $ids = [regex]::Matches($text, '"nodeID" "int" "(\d+)"') | ForEach-Object { [int]$_.Groups[1].Value }
        $last = ($ids | Measure-Object -Maximum).Maximum
        $extra = New-PreviewEntity $prototype ($last + 1) 512 ([ordered]@{
            classname = 'custom_hud_layout'
            targetname = 'st_hud_preview'
            layout = 'panorama/layout/custom_game/sharptimer_hud.vxml'
            observable = '0'
        })
        $extra += New-PreviewEntity $prototype ($last + 2) 544 ([ordered]@{
            classname = 'point_script'
            targetname = 'st_hud_driver'
            cs_script = 'maps/scripts/st_hud_preview.vjs'
        })
        $text = $text.Insert($start, $extra)
        # Exclude signs, objectives and probes requiring baked textures in this unlit build.
        $text = $text -replace '"message" "string" "[^\n]*"', '"message" "string" ""'
        $exclude = '(?s)("classname" "string" "(?:point_worldtext|func_bomb_target|func_buyzone|info_map_parameters|env_cubemap_fog|env_combined_light_probe_volume)"(?:(?!"classname").)*?"editorOnly" "bool" )"0"'
        $text = $text -replace $exclude, '$1"1"'
        [IO.File]::WriteAllText("$work/preview.dmx", $text)
        & $Converter -i "$work/preview.dmx" -o "$work/hud_test.vmap" -oe binary
        if ($LASTEXITCODE -ne 0) { throw 'Cannot generate the binary preview map.' }
        [IO.File]::Copy("$work/hud_test.vmap", $Destination, $false)
    } finally {
        foreach ($name in 'template.dmx', 'preview.dmx', 'hud_test.vmap') {
            [IO.File]::Delete((Join-Path $work $name))
        }
        [IO.Directory]::Delete($work, $false)
    }
}

if (!$Cs2Root) {
    $steam = Get-ItemPropertyValue -LiteralPath 'HKCU:\Software\Valve\Steam' -Name SteamPath -ErrorAction SilentlyContinue
    if ($steam) { $Cs2Root = Join-Path $steam 'steamapps/common/Counter-Strike Global Offensive' }
}
if (!$Cs2Root) { throw 'Specify the CS2 installation with -Cs2Root or CS2_ROOT.' }
$Cs2Root = [IO.Path]::GetFullPath($Cs2Root)
$compiler = Join-Path $Cs2Root 'game/bin/win64/resourcecompiler.exe'
$converter = Join-Path $Cs2Root 'game/bin/win64/dmxconvert.exe'
$template = Join-Path $Cs2Root 'content/csgo_addons/addon_template/maps/xxx_mapname_xxx.vmap'
$game = Join-Path $Cs2Root 'game/csgo'
$contentDir = Join-Path $Cs2Root "content/csgo_addons/$AddonName"
$gameDir = Join-Path $Cs2Root "game/csgo_addons/$AddonName"
$map = "$contentDir/maps/hud_test.vmap"
$script = "$contentDir/maps/scripts/st_hud_preview.js"
$driver = "$PSScriptRoot/preview/st_hud_preview.js"
$vpk = "$gameDir/maps/hud_test.vpk"
$vjs = "$gameDir/maps/scripts/st_hud_preview.vjs_c"
$info = "$gameDir/addoninfo.txt"
foreach ($dependency in $compiler, "$game/gameinfo.gi", $driver) {
    if (![IO.File]::Exists($dependency)) { throw "Missing preview prerequisite $dependency" }
}
foreach ($file in $info, "$gameDir/panorama/layout/custom_game/sharptimer_hud.vxml_c",
                    "$gameDir/panorama/styles/custom_game/sharptimer_hud.vcss_c") {
    if (![IO.File]::Exists($file)) { throw "Run Build-Panorama.ps1 for $AddonName first. Missing $file" }
}

# Never replace an independently edited source or a compiled file without a matching source.
if ([IO.File]::Exists($script)) {
    if ([IO.File]::ReadAllText($script).Replace("`r`n","`n") -cne [IO.File]::ReadAllText($driver).Replace("`r`n","`n")) {
        throw "Preserving modified preview script $script. Reconcile it with $driver before rebuilding."
    }
} elseif ([IO.File]::Exists($vjs)) {
    throw "Preserving existing compiled script without its source at $vjs."
}
if (![IO.File]::Exists($map)) {
    if ([IO.File]::Exists($vpk)) { throw "Preserving existing map package without its source at $vpk." }
    if (![IO.File]::Exists($template) -or ![IO.File]::Exists($converter)) {
        throw 'Install the CS2 Workshop Tools with addon_template and dmxconvert to generate the preview.'
    }
}
$manifest = [IO.File]::ReadAllText($info)
$stock = $manifest -match '^\s*"AddonInfo"\s*\{\s*"IsTemplate"\s*"0"\s*"IsPlayable"\s*"0"\s*\}\s*$'
if (!$stock -and $manifest -notmatch '"maps"\s*"hud_test"') {
    Write-Warning "Keeping your custom addoninfo.txt unchanged. Load hud_test from the console."
}

[void][IO.Directory]::CreateDirectory("$contentDir/maps/scripts")
if (![IO.File]::Exists($map)) { New-PreviewMap $converter $template $map }
if (![IO.File]::Exists($script)) { [IO.File]::Copy($driver, $script, $false) }
& $compiler -game $game -addon $AddonName -nop4 -fshallow -i $script
if ($LASTEXITCODE -ne 0 -or ![IO.File]::Exists($vjs)) { throw 'Preview script compilation failed.' }
# Explicit partial build stages avoid the full compiler's GPU ray-tracing pass.
& $compiler -game $game -addon $AddonName -nop4 -fshallow -world -phys -entities -vis -nav -nolightmaps `
    -noassert -threads 4 -skiptype 'vxml,vcss,vjs' -i $map
if ($LASTEXITCODE -ne 0 -or ![IO.File]::Exists($vpk)) { throw 'Preview map compilation failed.' }
$bytes = [IO.File]::ReadAllBytes($vpk)
if ($bytes.Length -lt 28 -or [BitConverter]::ToUInt32($bytes, 0) -ne 0x55aa1234 -or
    ![Text.Encoding]::ASCII.GetString($bytes).Contains('maps/scripts/st_hud_preview.vjs') -or
    ![Text.Encoding]::ASCII.GetString($bytes).Contains('panorama/layout/custom_game/sharptimer_hud.vxml')) {
    throw "Invalid preview VPK or missing HUD dependencies in $vpk. Inspect the existing hud_test.vmap in Hammer."
}
if ($stock -and [IO.File]::ReadAllText($info) -ceq $manifest) {
    $playable = $manifest -replace '"IsPlayable"\s*"0"', ('"IsPlayable" "1"' + [Environment]::NewLine + '    "maps" "hud_test"')
    [IO.File]::WriteAllText($info, $playable)
}
Write-Host "Local preview ready. Run Start-HudPreview.ps1 -AddonName $AddonName with Steam open."
