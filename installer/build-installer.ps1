# Builds the RubiksTrans Windows installer.
# 1. Publishes the app self-contained for win-x64 (no .NET runtime needed on the target PC).
# 2. Compiles installer\RubiksTrans.iss with Inno Setup 6 (ISCC.exe).
# Output: build-check\release\RubiksTrans-Setup-<ReleaseName>.exe (build-check is gitignored).
param(
    [string]$Version = "1.0.0-Alpha1",
    [string]$ReleaseName = "v1.0.0-Alpha1-Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $root "build-check\release"
$publishDir = Join-Path $outDir "publish"

$iscc = @(
    (Get-Command iscc.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source),
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 (ISCC.exe) not found. Install it with: winget install JRSoftware.InnoSetup" }

if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }

dotnet publish (Join-Path $root "RubiksTrans\RubiksTrans.csproj") `
    -c Release -r win-x64 --self-contained true `
    -p:Version=$Version -p:PublishReadyToRun=true `
    -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

& $iscc "/DAppVersion=$Version" "/DReleaseName=$ReleaseName" "/DPublishDir=$publishDir" "/DOutputDir=$outDir" (Join-Path $PSScriptRoot "RubiksTrans.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC failed" }

Get-Item (Join-Path $outDir "RubiksTrans-Setup-$ReleaseName.exe")
