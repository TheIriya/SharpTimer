#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('build', 'create', 'update', 'setup')]
    [string]$Action = 'build',
    [Parameter(Position = 1)]
    [ValidatePattern('^[1-9][0-9]{0,18}$')]
    [string]$WorkshopId
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$tools = Join-Path $env:LOCALAPPDATA 'SharpTimer\WorkshopCLI'
$python = Join-Path $tools 'venv\Scripts\python.exe'
$cli = Join-Path $tools 'WorkshopUploader-0.4.1\workshop_uploader_cli.py'
$source = Join-Path $repo 'Build\panorama-addon'
$output = Join-Path $repo 'Build\hud-workshop'
$idFile = Join-Path $repo 'panorama\.workshop-id'
if ($WorkshopId -and $Action -ne 'update') { throw 'Only update accepts an existing Workshop ID.' }

if ($Action -eq 'setup') {
    [IO.Directory]::CreateDirectory($tools) | Out-Null
    if (-not (Test-Path -LiteralPath $cli -PathType Leaf)) {
        $zip = Join-Path $tools 'source-v0.4.1.zip'
        & curl.exe -fsSL --retry 2 'https://codeload.github.com/sj58320/WorkshopUploader/zip/refs/tags/v0.4.1' -o $zip
        if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $zip).Hash -ne '303D85FDC1A6EBD20D49011863B6888D51039F3C009F16B215EFB65A12457BAA') {
            throw 'WorkshopUploader download failed or archive did not match v0.4.1.'
        }
        Expand-Archive -LiteralPath $zip -DestinationPath $tools
    }
    if (-not (Test-Path -LiteralPath $python -PathType Leaf)) {
        & python.exe -m venv --without-pip (Join-Path $tools 'venv')
        if ($LASTEXITCODE -ne 0) { throw 'Could not set up the Python environment.' }
    }
    & python.exe -m pip --python $python --disable-pip-version-check install --only-binary=:all: blake3==1.0.12
    if ($LASTEXITCODE -ne 0) { throw 'Could not install blake3.' }
    & $python -X utf8 $cli --help
    exit $LASTEXITCODE
}
if (-not (Test-Path -LiteralPath $cli -PathType Leaf) -or -not (Test-Path -LiteralPath $python -PathType Leaf)) {
    throw 'Run hud.cmd setup once before using this tool.'
}

# The uploader shares one packing cache across invocations.
$lock = [IO.File]::Open((Join-Path $tools 'hud.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
try {
    $saved = ''
    if ($Action -ne 'build' -and (Test-Path -LiteralPath $idFile)) {
        $saved = [IO.File]::ReadAllText($idFile).Trim()
        if ($saved -notmatch '^[1-9][0-9]{0,18}$') { throw "Check the Workshop ID in $idFile." }
        if ($Action -eq 'create') { throw "Already linked to $saved. Run hud.cmd update instead." }
        if ($WorkshopId -and $WorkshopId -ne $saved) { throw "This checkout is linked to $saved. Check $idFile." }
    }
    $targetId = '0'
    if ($Action -eq 'update') {
        $targetId = if ($WorkshopId) { $WorkshopId } else { $saved }
        if (-not $targetId) { throw 'Missing Workshop ID. Run hud.cmd update ID or hud.cmd create for a new item.' }
    }

    # The CLI packs its entire input directory. Refuse extra files and links.
    $assets = @{
        'panorama\layout\custom_game\sharptimer_hud.vxml_c' = 'panorama\layout\custom_game\sharptimer_hud.xml'
        'panorama\styles\custom_game\sharptimer_hud.vcss_c' = 'panorama\styles\custom_game\sharptimer_hud.css'
    }
    foreach ($file in $assets.Keys) {
        $path = Join-Path $source $file
        $src = Get-Item -LiteralPath (Join-Path $repo $assets[$file])
        if (-not (Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).LastWriteTimeUtc -lt $src.LastWriteTimeUtc) {
            throw 'Missing or outdated HUD. Run scripts\Build-Panorama.ps1 in PowerShell 7 first.'
        }
        $bytes = [IO.File]::ReadAllBytes($path)
        if ($bytes.Length -lt 32 -or [BitConverter]::ToUInt32($bytes, 0) -ne $bytes.Length) {
            throw "Invalid compiled resource $file"
        }
    }
    $items = @(Get-Item -Force -LiteralPath $source) + @(Get-ChildItem -LiteralPath $source -Recurse -Force)
    if (@($items | Where-Object { -not $_.PSIsContainer }).Count -ne $assets.Count -or
        ($items | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint })) {
        throw "Unexpected files or links in $source. Only the two compiled HUD files are allowed."
    }
    # Pass the parent so the VPK retains panorama/ as its top-level directory.
    $cliArgs = @('--local-folder', $source, '--output-folder', $output, '--addon-id', $targetId, '--title', 'HUD')
    $command = if ($Action -eq 'build') { 'build' } else { 'upload' }
    if ($Action -eq 'create') {
        # Steam allocates an ID before packaging. Check the packer first.
        & $python -X utf8 $cli --no-browser build @cliArgs
        if ($LASTEXITCODE -ne 0) { throw 'Local build failed. No Workshop item created.' }
    }
    if ($command -eq 'upload') {
        Write-Host "Steam Workshop $Action (unlisted, tags Custom/Map/Cs2)."
    }
    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
    $result = $null
    & $python -X utf8 -u $cli --no-browser --json $command @cliArgs | ForEach-Object {
        if ($_.StartsWith('{"ok":')) {
            $result = $_ | ConvertFrom-Json
        } else {
            Write-Host $_
        }
        if ($Action -eq 'create' -and $_ -match '\[WORKSHOP_CREATE\] result=1 publishedFileId=([1-9][0-9]{0,18})\s') {
            $targetId = $Matches[1]
            [IO.File]::WriteAllText($idFile, $targetId)
            Write-Host "Saved ID $targetId. If submission fails, retry with hud.cmd update."
        }
        if ($_ -match 'legalAgreementRequired=True') { Write-Warning 'Review the Workshop agreement in Steam.' }
    }
    if ($result -and -not $result.ok) { throw $result.error }
    if ($LASTEXITCODE -ne 0 -or -not $result -or $result.command -ne $command) {
        throw 'No confirmation from WorkshopUploader. Check Steam before retrying a create.'
    }
    if ($command -eq 'upload') {
        $confirmed = [string]$result.workshop_id
        if ($confirmed -notmatch '^[1-9][0-9]{0,18}$' -or ($targetId -ne '0' -and $confirmed -ne $targetId)) {
            throw 'Unexpected Workshop ID. Check Steam before retrying.'
        }
        [IO.File]::WriteAllText($idFile, $confirmed)
        Write-Host "Steam confirmed Workshop ID $confirmed"
        Write-Host "https://steamcommunity.com/sharedfiles/filedetails/?id=$confirmed"
    }
} finally {
    $lock.Dispose()
}
