<#
.SYNOPSIS
    Builds Release swiftsub_ffi.dll (with UniFFI drift check), publishes self-contained
    Unpackaged WinUI 3 SwiftSub (swiftsub.exe), prunes unneeded satellite cultures,
    and compiles the Inno Setup 6 Windows installer + SHA256SUMS.txt.
#>
[CmdletBinding()]
param(
    [string]$Version = "2.0.5",
    [ValidateSet("x64", "arm64")]
    [string]$Arch = "x64",
    [switch]$SkipInstaller
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$Rid = "win-$Arch"
$PublishDir = Join-Path $RepoRoot "dist\publish\$Rid"
$DistDir = Join-Path $RepoRoot "dist"

Write-Host "[publish-winui] Step 1/4: Building Release swiftsub_ffi.dll and verifying C# binding drift..."
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "build-ffi.ps1") -Configuration Release -Arch $Arch -CheckDrift
if ($LASTEXITCODE -ne 0) {
    throw "build-ffi.ps1 failed with exit code $LASTEXITCODE"
}

Write-Host "[publish-winui] Step 2/4: Publishing self-contained Unpackaged WinUI 3 ($Rid)..."
if (Test-Path $PublishDir) {
    Remove-Item -Recurse -Force $PublishDir
}
New-Item -ItemType Directory -Force -Path $PublishDir | Out-Null

$winUiProj = Join-Path $RepoRoot "windows\SwiftSub.WinUI\SwiftSub.WinUI.csproj"
& dotnet publish $winUiProj -c Release -r $Rid "-p:Platform=$Arch" --self-contained true -o $PublishDir
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

# WinUI 3 Unpackaged (WindowsPackageType=None) emits compiled *.xbf and swiftsub.pri to bin/<Arch>/Release/.../<Rid>/
# Copy them into PublishDir preserving relative layout so ms-appx:/// XAML resources resolve identically to bin output.
$binDir = Join-Path $RepoRoot "windows\SwiftSub.WinUI\bin\$Arch\Release\net10.0-windows10.0.19041.0\$Rid"
if (Test-Path $binDir) {
    Get-ChildItem -Path $binDir -Recurse -Include *.xbf,swiftsub.pri,resources.pri -File | ForEach-Object {
        $rel = $_.FullName.Substring($binDir.Length).TrimStart('\', '/')
        $target = Join-Path $PublishDir $rel
        $targetParent = Split-Path -Parent $target
        if (-not (Test-Path $targetParent)) {
            New-Item -ItemType Directory -Force -Path $targetParent | Out-Null
        }
        Copy-Item -Path $_.FullName -Destination $target -Force
    }
}

# Step 3: Prune unneeded satellite culture directories (Risk R-04) while keeping zh-CN / zh-Hans / en-US / en
Write-Host "[publish-winui] Step 3/4: Pruning unneeded satellite locale directories..."
$keepCultures = @("en", "en-US", "zh-CN", "zh-Hans", "zh-Hans-CN", "Assets", "Controls", "Dialogs", "Shell", "Styles", "Views")
$localePattern = '^[a-z]{2,3}(-[A-Za-z0-9]{2,8}){0,2}$'
Get-ChildItem -Path $PublishDir -Directory | ForEach-Object {
    if ($_.Name -match $localePattern -and ($keepCultures -notcontains $_.Name)) {
        Remove-Item -Recurse -Force $_.FullName
    }
}

$exePath = Join-Path $PublishDir "swiftsub.exe"
$dllPath = Join-Path $PublishDir "swiftsub_ffi.dll"
$xbfPath = Join-Path $PublishDir "Shell\MainWindow.xbf"
$priPath = Join-Path $PublishDir "swiftsub.pri"
if (-not (Test-Path $exePath)) { throw "Published executable missing: $exePath" }
if (-not (Test-Path $dllPath)) { throw "Published native engine DLL missing: $dllPath" }
if (-not (Test-Path $xbfPath)) { throw "Published XAML binary missing: $xbfPath" }
if (-not (Test-Path $priPath)) { throw "Published PRI resource missing: $priPath" }

$rawBytes = (Get-ChildItem -Path $PublishDir -Recurse -File | Measure-Object -Property Length -Sum).Sum
Write-Host ("[publish-winui] Published directory ready: {0} ({1:N1} MB uncompressed)" -f $PublishDir, ($rawBytes / 1MB))

if ($SkipInstaller) {
    Write-Host "[publish-winui] -SkipInstaller specified; skipping Inno Setup compilation."
    exit 0
}

Write-Host "[publish-winui] Step 4/4: Compiling Inno Setup 6 installer..."
$isccCandidates = @(
    (Get-Command iscc -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source),
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe",
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
) | Where-Object { $_ -and (Test-Path $_) }

$iscc = $isccCandidates | Select-Object -First 1
if (-not $iscc) {
    throw "Inno Setup 6 compiler (ISCC.exe) not found. Install Inno Setup 6 or pass -SkipInstaller."
}

$issPath = Join-Path $RepoRoot "installer\swiftsub.iss"
& $iscc "/DMyAppVersion=$Version" "/DPublishDir=$PublishDir" $issPath
if ($LASTEXITCODE -ne 0) {
    throw "ISCC.exe failed with exit code $LASTEXITCODE"
}

$setupPath = Join-Path $DistDir "SwiftSub-v$Version-windows-$Arch-Setup.exe"
if (-not (Test-Path $setupPath)) {
    throw "Expected installer not found: $setupPath"
}

$setupSizeMb = (Get-Item $setupPath).Length / 1MB
$hash = (Get-FileHash -Algorithm SHA256 $setupPath).Hash.ToLowerInvariant()
$checksumFile = Join-Path $DistDir "SHA256SUMS.txt"
"$hash  $(Split-Path -Leaf $setupPath)" | Out-File -FilePath $checksumFile -Encoding ascii

Write-Host ("[publish-winui] Installer ready: {0} ({1:N2} MB)" -f $setupPath, $setupSizeMb)
Write-Host ("[publish-winui] SHA-256: {0}" -f $hash)
