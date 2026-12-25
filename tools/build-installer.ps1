#Requires -Version 5.1
param(
    [string]$Version = "1.2.0",
    [switch]$SkipFfmpegDownload,
    [switch]$FrameworkDependent,
    [string]$FfmpegSha256 = "",
    # Official SHA-256 from jrsoftware/issrc release is-6_7_3 asset digest.
    [string]$InnoSetupSha256 = "9c73c3bae7ed48d44112a0f48e66742c00090bdb5bef71d9d3c056c66e97b732"
)

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$publishDir = Join-Path $root "artifacts\publish"
$installerOut = Join-Path $root "artifacts\installer"
$iss = Join-Path $root "installer\Karu.iss"
$appProj = Join-Path $root "src\Karu.App\Karu.App.csproj"

Write-Host "==> Karu installer build v$Version" -ForegroundColor Cyan

if (-not $SkipFfmpegDownload) {
    $dlScript = Join-Path $PSScriptRoot "download-ffmpeg.ps1"
    if (-not [string]::IsNullOrWhiteSpace($FfmpegSha256)) {
        & $dlScript -ExpectedSha256 $FfmpegSha256
    } else {
        & $dlScript
    }
}

$ffmpeg = Join-Path $PSScriptRoot "ffmpeg\ffmpeg.exe"
if (-not (Test-Path $ffmpeg)) {
    throw "ffmpeg.exe missing. Run tools/download-ffmpeg.ps1"
}

if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $publishDir | Out-Null
New-Item -ItemType Directory -Force -Path $installerOut | Out-Null

$selfContained = if ($FrameworkDependent) { "false" } else { "true" }
Write-Host "==> dotnet publish (self-contained=$selfContained)" -ForegroundColor Cyan

$asmVersion = "$Version.0"
dotnet publish $appProj `
    -c Release `
    -r win-x64 `
    --self-contained $selfContained `
    -p:PublishSingleFile=false `
    -p:Version=$Version `
    -p:AssemblyVersion=$asmVersion `
    -p:FileVersion=$asmVersion `
    -p:InformationalVersion=$Version `
    -o $publishDir

if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

if (-not (Test-Path (Join-Path $publishDir "Karu.exe"))) {
    throw "Karu.exe not found in $publishDir"
}

$publishedFfmpeg = Join-Path $publishDir "ffmpeg\ffmpeg.exe"
if (-not (Test-Path $publishedFfmpeg)) {
    $publishedFfmpegDir = Join-Path $publishDir "ffmpeg"
    New-Item -ItemType Directory -Force -Path $publishedFfmpegDir | Out-Null
    Copy-Item $ffmpeg $publishedFfmpeg -Force
    $lic = Join-Path $root "third_party\ffmpeg\LICENSE.txt"
    if (Test-Path $lic) {
        Copy-Item $lic (Join-Path $publishedFfmpegDir "LICENSE.txt") -Force
    }
    $upstreamLicenses = Get-ChildItem (Join-Path $PSScriptRoot "ffmpeg") -File -ErrorAction SilentlyContinue |
        Where-Object { ($_.Name -like "COPYING*" -or $_.Name -like "LICENSE*") -and $_.Name -ine "LICENSE.txt" }
    foreach ($f in $upstreamLicenses) {
        Copy-Item $f.FullName (Join-Path $publishedFfmpegDir $f.Name) -Force
    }
}

function Normalize-Sha256 {
    param([string]$Value, [string]$Label)
    $normalized = $Value.Trim().ToLowerInvariant()
    if ($normalized.StartsWith("sha256:")) {
        $normalized = $normalized.Substring(7)
    }
    if (-not ($normalized -match '^[0-9a-f]{64}$')) {
        throw "Invalid SHA-256 hash for ${Label}: '$Value'"
    }
    return $normalized
}

function Get-Iscc {
    $candidates = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        (Join-Path $root "tools\innosetup\ISCC.exe")
    )
    foreach ($c in $candidates) {
        if ($c -and (Test-Path $c)) { return $c }
    }
    return $null
}

$iscc = Get-Iscc
if (-not $iscc) {
    Write-Host "==> Downloading Inno Setup 6" -ForegroundColor Cyan
    $expectedInnoHash = Normalize-Sha256 -Value $InnoSetupSha256 -Label "-InnoSetupSha256"
    $innoUrl = "https://github.com/jrsoftware/issrc/releases/download/is-6_7_3/innosetup-6.7.3.exe"
    $innoSetup = Join-Path $env:TEMP "innosetup-karu-install.exe"
    $innoDir = Join-Path $root "tools\innosetup"
    curl.exe -fsSL --retry 3 -o $innoSetup $innoUrl
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $innoSetup) -or (Get-Item $innoSetup).Length -lt 1MB) {
        if (Test-Path $innoSetup) { Remove-Item $innoSetup -Force -ErrorAction SilentlyContinue }
        throw "Inno Setup download failed (exit=$LASTEXITCODE)"
    }
    $actualInnoHash = (Get-FileHash -Path $innoSetup -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualInnoHash -ne $expectedInnoHash) {
        Remove-Item $innoSetup -Force -ErrorAction SilentlyContinue
        throw "Inno Setup SHA-256 verification failed (expected=$expectedInnoHash, actual=$actualInnoHash)"
    }
    Write-Host "Verified Inno Setup SHA-256: $actualInnoHash" -ForegroundColor DarkGreen
    New-Item -ItemType Directory -Force -Path $innoDir | Out-Null
    $p = Start-Process -FilePath $innoSetup -ArgumentList @(
        "/VERYSILENT",
        "/SUPPRESSMSGBOXES",
        "/NORESTART",
        "/DIR=`"$innoDir`""
    ) -Wait -PassThru
    if ($p.ExitCode -ne 0 -and $p.ExitCode -ne 3010) {
        Write-Warning "Inno installer exit $($p.ExitCode)"
    }
    $iscc = Get-Iscc
    if (-not $iscc) {
        throw "ISCC.exe not found. Install Inno Setup 6 from https://jrsoftware.org/isinfo.php"
    }
}

Write-Host "==> Compiling Inno Setup" -ForegroundColor Cyan
& $iscc `
    "/DAppVersion=$Version" `
    "/DPublishDir=$publishDir" `
    "/DOutputDir=$installerOut" `
    $iss

if ($LASTEXITCODE -ne 0) { throw "ISCC failed" }

$setup = Get-ChildItem $installerOut -Filter "Karu-Setup-*.exe" |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1
if (-not $setup) { throw "Setup exe not found in $installerOut" }

$sizeMb = [math]::Round($setup.Length / 1MB, 1)
Write-Host ""
Write-Host "OK: $($setup.FullName)" -ForegroundColor Green
Write-Host "Size: $sizeMb MB"
