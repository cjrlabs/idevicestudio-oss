<#
.SYNOPSIS
    Downloads the pinned libimobiledevice-suite release into native/win-x64 and verifies its SHA-256.

.DESCRIPTION
    The pin (tag + asset + sha256) lives in build/native-libs.json. Never point it at "latest";
    bump it deliberately after a hardware test.
    Works with Windows PowerShell 5.1 and PowerShell 7.

.PARAMETER Force
    Re-download even if the pinned version is already present.
#>
[CmdletBinding()]
param(
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot  = Split-Path -Parent $PSScriptRoot
$pin       = Get-Content -Raw -Path (Join-Path $PSScriptRoot 'native-libs.json') | ConvertFrom-Json
$targetDir = Join-Path $repoRoot 'native/win-x64'
$stampFile = Join-Path $targetDir '.pinned'
$stamp     = "$($pin.repository)@$($pin.tag) sha256:$($pin.sha256)"

function Test-Pinned {
    (Test-Path $stampFile) -and ((Get-Content -Raw $stampFile).Trim() -eq $stamp)
}

if (-not $Force -and (Test-Pinned)) {
    Write-Host "Native libs $($pin.tag) already present in $targetDir"
    return
}

# Several projects import NativeLibs.targets, and a parallel build runs this script once per project. Without the
# lock, one run deletes and re-extracts the folder while another copies from it ("Native file ... not found").
# The mutex is per target folder; after waiting, the next run sees the stamp and stops.
$sha = [System.Security.Cryptography.SHA256]::Create()
try {
    $pathHash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($targetDir.ToLowerInvariant()))).Replace('-', '').Substring(0, 16)
}
finally {
    $sha.Dispose()
}
$mutex = New-Object System.Threading.Mutex($false, "Global\IDeviceStudio-fetch-native-$pathHash")
try {
    try {
        [void]$mutex.WaitOne()
    }
    catch [System.Threading.AbandonedMutexException] {
        # A previous run was killed while holding the lock; we own it now and redo the work.
    }

    if (-not $Force -and (Test-Pinned)) {
        Write-Host "Native libs $($pin.tag) already present in $targetDir"
        return
    }

    $url     = "https://github.com/$($pin.repository)/releases/download/$($pin.tag)/$($pin.asset)"
    $tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("idevicestudio-native-" + [guid]::NewGuid().ToString('N'))
    $zipPath = Join-Path $tempDir $pin.asset

    New-Item -ItemType Directory -Path $tempDir | Out-Null
    try {
        Write-Host "Downloading $url"
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $oldProgress = $ProgressPreference
        $ProgressPreference = 'SilentlyContinue'   # Invoke-WebRequest is very slow with the progress bar in PS 5.1
        try {
            Invoke-WebRequest -Uri $url -OutFile $zipPath -UseBasicParsing
        }
        finally {
            $ProgressPreference = $oldProgress
        }

        # .NET instead of Get-FileHash/Expand-Archive: in Windows PowerShell 5.1 those are script functions from
        # modules, and they were missing on the GitHub runner (5.1 started from pwsh with its PSModulePath).
        $stream = [System.IO.File]::OpenRead($zipPath)
        try {
            $hasher = [System.Security.Cryptography.SHA256]::Create()
            try {
                $actual = [BitConverter]::ToString($hasher.ComputeHash($stream)).Replace('-', '').ToLowerInvariant()
            }
            finally {
                $hasher.Dispose()
            }
        }
        finally {
            $stream.Dispose()
        }
        if ($actual -ne $pin.sha256.ToLowerInvariant()) {
            throw "SHA-256 mismatch for $($pin.asset): expected $($pin.sha256), got $actual. Refusing to use it."
        }
        Write-Host "SHA-256 verified ($actual)"

        if (Test-Path $targetDir) {
            Remove-Item -Recurse -Force $targetDir
        }
        New-Item -ItemType Directory -Path $targetDir | Out-Null
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $targetDir)
        Set-Content -Path $stampFile -Value $stamp -Encoding ascii

        $count = (Get-ChildItem -Path $targetDir -File | Measure-Object).Count
        Write-Host "Extracted $count files to $targetDir"
    }
    finally {
        Remove-Item -Recurse -Force $tempDir -ErrorAction SilentlyContinue
    }
}
finally {
    $mutex.ReleaseMutex()
    $mutex.Dispose()
}
