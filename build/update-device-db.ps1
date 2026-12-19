<#
.SYNOPSIS
    Regenerates the bundled device database from AppleDB at the pinned commit.

.DESCRIPTION
    Source: https://github.com/littlebyteorg/appledb (MIT, see THIRD-PARTY-NOTICES.md).
    The pin (repository + commit + folders) lives in build/device-db.json. Never point it at a
    branch: bump the commit deliberately, run this script, review the diff of the generated file
    and commit both. The app never downloads device data at runtime.

    Output: src/IDeviceStudio.Core/Devices/Data/devices.json, one device per line:
      id     ProductType, e.g. iPhone10,1
      name   AppleDB name, e.g. "iPhone 8 (CDMA)"
      short  display name without carrier/connectivity/storage variants, e.g. "iPhone 8"
      soc    chip, e.g. A11
      year   first release year (null if unreleased)

    Works with Windows PowerShell 5.1 and PowerShell 7.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$repoRoot = Split-Path -Parent $PSScriptRoot
$pin      = Get-Content -Raw -Path (Join-Path $PSScriptRoot 'device-db.json') | ConvertFrom-Json
$outFile  = Join-Path $repoRoot 'src/IDeviceStudio.Core/Devices/Data/devices.json'
$headers  = @{ 'User-Agent' = 'iDeviceStudio-build'; 'Accept' = 'application/vnd.github+json' }

if ($pin.commit -notmatch '^[0-9a-f]{40}$') {
    throw "build/device-db.json: 'commit' must be a full 40-character commit SHA, not a branch or tag."
}

# Variant suffixes that do not change what the device is called in everyday use.
# Chip suffixes like "(M5)" are kept: they are the only thing that tells those models apart.
$dropSuffixes = @(
    ' Wi-Fi + Cellular', ' Wi-Fi + 3G', ' Wi-Fi',
    ' (GSM)', ' (CDMA)', ' (GSM, 2012)', ' (Global)', ' (US)', ' (China mainland)',
    ' (VZ)', ' (MM)', ' (TD-LTE)', ' (1TB)', ' (1 or 2 TB)', ' (Mid 2012)'
)

function Get-ShortName([string]$name) {
    $short = $name
    foreach ($suffix in $dropSuffixes) {
        $short = $short.Replace($suffix, '')
    }
    return $short.Trim()
}

function Get-FirstYear($released) {
    if ($null -eq $released) { return $null }
    $first = @($released)[0]
    if ($first -match '^(\d{4})') { return [int]$Matches[1] }
    return $null
}

# "iPhone10,1" -> sortable key (family, major, minor) so the output order is stable and readable.
function Get-SortKey([string]$id) {
    if ($id -match '^([A-Za-z]+)(\d+),(\d+)$') {
        return '{0}-{1:D4}-{2:D4}' -f $Matches[1], [int]$Matches[2], [int]$Matches[3]
    }
    return $id
}

$devices = New-Object System.Collections.Generic.List[object]
foreach ($folder in $pin.folders) {
    $path = 'deviceFiles/' + [Uri]::EscapeDataString($folder)
    $listing = Invoke-RestMethod -Headers $headers -Uri "https://api.github.com/repos/$($pin.repository)/contents/$path`?ref=$($pin.commit)"
    $files = @($listing | Where-Object { $_.type -eq 'file' -and $_.name -like '*.json' })
    Write-Host "$folder`: $($files.Count) files"

    foreach ($file in $files) {
        $rawUrl = "https://raw.githubusercontent.com/$($pin.repository)/$($pin.commit)/deviceFiles/$([Uri]::EscapeDataString($folder))/$([Uri]::EscapeDataString($file.name))"
        $json = Invoke-RestMethod -Headers @{ 'User-Agent' = 'iDeviceStudio-build' } -Uri $rawUrl
        $id = [string]$json.identifier
        if ($id -notmatch '^[A-Za-z]+\d+,\d+$') {
            Write-Warning "Skipping $($file.name): unexpected identifier '$id'"
            continue
        }

        $name = [string]$json.name
        $soc = if ($json.PSObject.Properties['soc']) { [string]$json.soc } else { $null }
        $released = if ($json.PSObject.Properties['released']) { $json.released } else { $null }
        $devices.Add([pscustomobject][ordered]@{
            id    = $id
            name  = $name
            short = Get-ShortName $name
            soc   = $soc
            year  = Get-FirstYear $released
        })
    }
}

$duplicates = @($devices | Group-Object id | Where-Object Count -gt 1)
if ($duplicates.Count -gt 0) {
    throw "Duplicate identifiers: $(($duplicates | ForEach-Object Name) -join ', ')"
}

$sorted = $devices | Sort-Object { Get-SortKey $_.id }
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add('{')
$lines.Add("  ""source"": ""https://github.com/$($pin.repository)"",")
$lines.Add("  ""commit"": ""$($pin.commit)"",")
$lines.Add('  "license": "MIT, see THIRD-PARTY-NOTICES.md",')
$lines.Add('  "devices": [')
$i = 0
foreach ($device in $sorted) {
    $i++
    $comma = if ($i -lt $devices.Count) { ',' } else { '' }
    $lines.Add('    ' + ($device | ConvertTo-Json -Compress) + $comma)
}
$lines.Add('  ]')
$lines.Add('}')

New-Item -ItemType Directory -Force -Path (Split-Path -Parent $outFile) | Out-Null
# UTF-8 without BOM, LF line endings, on both PowerShell editions.
[IO.File]::WriteAllText($outFile, (($lines -join "`n") + "`n"), (New-Object System.Text.UTF8Encoding($false)))
Write-Host "Wrote $($devices.Count) devices to $outFile"
