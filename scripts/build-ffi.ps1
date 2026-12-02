<#
.SYNOPSIS
    Builds crates/swiftsub-ffi into swiftsub_ffi.dll, generates UniFFI 0.32 C# bindings
    (SwiftSubFfi.g.cs), and stages the native DLL/PDB for SwiftSub.Native.

.PARAMETER Configuration
    Debug or Release (default: Debug).

.PARAMETER Arch
    Target architecture: x64 or ARM64 (default: x64).

.PARAMETER Force
    Reserved flag for explicit rebuilds; always runs Cargo + bindgen when invoked directly.

.PARAMETER CheckDrift
    Fails with non-zero exit code if SwiftSubFfi.g.cs differs from the working tree before generation.
#>
[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Debug",

    [ValidateSet("x64", "ARM64", "arm64")]
    [string]$Arch = "x64",

    [switch]$Force,

    [switch]$CheckDrift
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$CargoMsvc = Join-Path $PSScriptRoot "cargo-msvc.bat"
$UniffiConfig = Join-Path $RepoRoot "crates\swiftsub-ffi\uniffi.toml"
$GeneratedDir = Join-Path $RepoRoot "windows\SwiftSub.Native\Generated"
$GeneratedTarget = Join-Path $GeneratedDir "SwiftSubFfi.g.cs"

$NormalizedArch = if ($Arch -ieq "arm64") { "ARM64" } else { "x64" }
$RustTarget = if ($NormalizedArch -eq "ARM64") { "aarch64-pc-windows-msvc" } else { "x86_64-pc-windows-msvc" }
$ProfileDir = if ($Configuration -eq "Release") { "release" } else { "debug" }

$NativeOutDir = Join-Path $RepoRoot "windows\SwiftSub.Native\Native\$NormalizedArch"

if (-not (Get-Command uniffi-bindgen-cs -ErrorAction SilentlyContinue)) {
    throw "uniffi-bindgen-cs not found in PATH. Install with: cargo install uniffi-bindgen-cs --git https://github.com/NordSecurity/uniffi-bindgen-cs --tag v0.12.0+v0.32.0 --locked"
}

Write-Host "[build-ffi] Building swiftsub-ffi ($Configuration / $RustTarget)..." -ForegroundColor Cyan

$CargoArgs = @("build", "--locked", "-p", "swiftsub-ffi", "--target", $RustTarget)
if ($Configuration -eq "Release") {
    $CargoArgs += "--release"
}

Push-Location $RepoRoot
try {
    & $CargoMsvc @CargoArgs
    if ($LASTEXITCODE -ne 0) {
        throw "cargo build failed with exit code $LASTEXITCODE"
    }

    $TargetArtifactDir = Join-Path $RepoRoot "target\$RustTarget\$ProfileDir"
    $DllSource = Join-Path $TargetArtifactDir "swiftsub_ffi.dll"
    $PdbSource = Join-Path $TargetArtifactDir "swiftsub_ffi.pdb"

    if (-not (Test-Path $DllSource)) {
        throw "Expected DLL not found at $DllSource"
    }

    New-Item -ItemType Directory -Force -Path $GeneratedDir | Out-Null
    New-Item -ItemType Directory -Force -Path $NativeOutDir | Out-Null

    $TempGenDir = Join-Path ([System.IO.Path]::GetTempPath()) ("swiftsub-uniffi-" + [System.Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path $TempGenDir | Out-Null

    try {
        Write-Host "[build-ffi] Generating C# bindings via uniffi-bindgen-cs..." -ForegroundColor Cyan
        & uniffi-bindgen-cs --library --crate swiftsub_ffi --no-format --config $UniffiConfig --out-dir $TempGenDir $DllSource
        if ($LASTEXITCODE -ne 0) {
            throw "uniffi-bindgen-cs failed with exit code $LASTEXITCODE"
        }

        $RawGenerated = Join-Path $TempGenDir "swiftsub_ffi.cs"
        if (-not (Test-Path $RawGenerated)) {
            throw "uniffi-bindgen-cs did not produce $RawGenerated"
        }

        # Remove stale legacy filename if present
        $LegacyPath = Join-Path $GeneratedDir "swiftsub_ffi.cs"
        if (Test-Path $LegacyPath) {
            Remove-Item -Force $LegacyPath
        }

        $NewContent = [System.IO.File]::ReadAllText($RawGenerated)
        $NeedsWrite = $true
        if (Test-Path $GeneratedTarget) {
            $OldContent = [System.IO.File]::ReadAllText($GeneratedTarget)
            $OldNormalized = $OldContent.Replace("`r`n", "`n")
            $NewNormalized = $NewContent.Replace("`r`n", "`n")
            if ($OldNormalized -ceq $NewNormalized) {
                $NeedsWrite = $false
            }
            elseif ($CheckDrift) {
                throw "SwiftSubFfi.g.cs is out of date with swiftsub_ffi.dll. Run scripts/build-ffi.ps1 and commit the updated binding."
            }
        }
        elseif ($CheckDrift) {
            throw "SwiftSubFfi.g.cs is missing. Run scripts/build-ffi.ps1 and commit the generated binding."
        }

        if ($NeedsWrite) {
            [System.IO.File]::WriteAllText($GeneratedTarget, $NewContent, [System.Text.UTF8Encoding]::new($false))
            Write-Host "[build-ffi] Updated $GeneratedTarget" -ForegroundColor Green
        }
        else {
            Write-Host "[build-ffi] $GeneratedTarget is already up to date." -ForegroundColor DarkGray
        }
    }
    finally {
        if (Test-Path $TempGenDir) {
            Remove-Item -Recurse -Force $TempGenDir
        }
    }

    Copy-Item -Force $DllSource (Join-Path $NativeOutDir "swiftsub_ffi.dll")
    if ($Configuration -eq "Debug" -and (Test-Path $PdbSource)) {
        Copy-Item -Force $PdbSource (Join-Path $NativeOutDir "swiftsub_ffi.pdb")
    }

    Write-Host "[build-ffi] Staged native binary to $NativeOutDir\swiftsub_ffi.dll" -ForegroundColor Green
}
finally {
    Pop-Location
}
