# Installs Z3 to %USERPROFILE%\.verifiable\z3 (or -Destination).
# The version is pinned to the one the Verifiable.Z3 package ships and `verifiable-query tools install` downloads
# (src/Verifiable.Query/NativeTools.cs), and the download is checked against its SHA-256 there. A new Z3 release can
# change which proofs succeed, so it is adopted on purpose, by changing the version and hashes in both places.
[CmdletBinding()]
param(
    [string]$Destination = (Join-Path $env:USERPROFILE ".verifiable\z3")
)

$ErrorActionPreference = "Stop"

$versionNumber = "5.3.3"
$version = "z3-$versionNumber"

$arch = $env:PROCESSOR_ARCHITECTURE
if ($arch -eq "ARM64") {
    $asset = "$version-arm64-win.zip"
    $sha256 = "af442c9a8ac995ae0be789e33e60a5670d5e3895fd4f19d333b242b1b8afff24"
} else {
    $asset = "$version-x64-win.zip"
    $sha256 = "4e48624a6895b49606b3cf91ca4fbcc069fb2973b9706532170a144baa3fd798"
}

$z3Exe = Join-Path $Destination "z3.exe"
if (Test-Path $z3Exe) {
    $ver = & $z3Exe --version 2>&1
    if ("$ver" -like "Z3 version $versionNumber *") {
        Write-Host "Z3 already installed at $z3Exe ($ver)"
        Write-Host "VERIFIABLE_Z3_PATH=$z3Exe"
        exit 0
    }
    Write-Host "Replacing $ver at $z3Exe with Z3 $versionNumber."
}

New-Item -ItemType Directory -Force -Path $Destination | Out-Null

$assetUrl = "https://github.com/Z3Prover/z3/releases/download/$version/$asset"

$tmpRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("verifiable-z3-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $tmpRoot | Out-Null
$zipPath = Join-Path $tmpRoot "z3.zip"
$extractPath = Join-Path $tmpRoot "extract"

try {
    Write-Host "Downloading Z3 from $assetUrl ..."
    $ProgressPreference = "SilentlyContinue"
    Invoke-WebRequest -Uri $assetUrl -OutFile $zipPath -UseBasicParsing

    $actual = (Get-FileHash -Algorithm SHA256 -Path $zipPath).Hash.ToLowerInvariant()
    if ($actual -ne $sha256) {
        throw "Checksum mismatch for ${asset}: expected $sha256, got $actual. Nothing was installed."
    }

    # tar.exe (bsdtar, part of Windows 10 and later) unpacks a zip much faster than Expand-Archive.
    New-Item -ItemType Directory -Force -Path $extractPath | Out-Null
    $tar = Get-Command tar.exe -ErrorAction SilentlyContinue
    if ($tar) {
        & $tar.Source -xf $zipPath -C $extractPath
        if ($LASTEXITCODE -ne 0) { throw "tar.exe could not unpack $zipPath (exit code $LASTEXITCODE)." }
    } else {
        Expand-Archive -Path $zipPath -DestinationPath $extractPath -Force
    }

    $foundExe = Get-ChildItem -Path $extractPath -Recurse -Filter "z3.exe" | Select-Object -First 1
    if (-not $foundExe) {
        throw "Could not find z3.exe inside downloaded archive."
    }

    $binDir = $foundExe.Directory.FullName
    Copy-Item -Path (Join-Path $binDir "*") -Destination $Destination -Recurse -Force

    $ver = & $z3Exe --version 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "z3.exe verification failed with exit code $LASTEXITCODE`: $ver"
    }

    Write-Host "Successfully installed $ver to $z3Exe"
    Write-Host "VERIFIABLE_Z3_PATH=$z3Exe"
} finally {
    if (Test-Path $tmpRoot) {
        Remove-Item -Path $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
