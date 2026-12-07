[CmdletBinding()]
param(
    [string]$Version = "1.1.0",
    [switch]$SelfContained
)

$ErrorActionPreference = "Stop"

$repoRoot   = Resolve-Path (Join-Path $PSScriptRoot "..")
$project    = Join-Path $repoRoot "HyperState.csproj"
$publishDir = Join-Path $repoRoot "publish\win-x64"
$distDir    = Join-Path $repoRoot "dist"
$issScript  = Join-Path $repoRoot "installer\HyperState.iss"

Write-Host "==> Cleaning previous publish output..." -ForegroundColor Cyan
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
New-Item -ItemType Directory -Path $distDir -Force | Out-Null

$scArg = if ($SelfContained) { "true" } else { "false" }
Write-Host "==> Publishing HyperState v$Version (win-x64, self-contained=$scArg)..." -ForegroundColor Cyan

dotnet publish $project `
    -c Release `
    -r win-x64 `
    --self-contained $scArg `
    -p:PublishSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -p:Version=$Version `
    -o $publishDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

$zipName = if ($SelfContained) {
    "HyperState-v$Version-win-x64-standalone-portable.zip"
} else {
    "HyperState-v$Version-win-x64-portable.zip"
}
$zipPath = Join-Path $distDir $zipName
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }

Write-Host "==> Creating portable archive: $zipPath" -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $publishDir "*") -DestinationPath $zipPath -CompressionLevel Optimal

# Locate Inno Setup Compiler (ISCC.exe)
$isccCandidates = @(
    (Get-Command "iscc.exe" -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles}\Inno Setup 6\ISCC.exe",
    "${env:LOCALAPPDATA}\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) }

$iscc = $isccCandidates | Select-Object -First 1

if ($iscc) {
    Write-Host "==> Building Inno Setup installer via $iscc..." -ForegroundColor Cyan
    & $iscc "/DAppVersion=$Version" "/DPublishDir=$publishDir" $issScript
    if ($LASTEXITCODE -ne 0) {
        throw "ISCC failed with exit code $LASTEXITCODE."
    }
    Write-Host "==> Installer built successfully in $distDir" -ForegroundColor Green
} else {
    Write-Warning "Inno Setup 6 (ISCC.exe) was not found. Portable .zip was created, installer skipped."
    Write-Host "    Install Inno Setup 6 with: winget install JRSoftware.InnoSetup" -ForegroundColor Yellow
    Write-Host "    Then re-run: .\scripts\build-release.ps1 -Version $Version" -ForegroundColor Yellow
}

Write-Host "==> Done. Artifacts in ${distDir}:" -ForegroundColor Green
Get-ChildItem $distDir | Format-Table Name, @{Label="Size (KB)"; Expression={[math]::Round($_.Length / 1KB, 1)}}
