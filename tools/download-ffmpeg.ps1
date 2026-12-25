param(
    [string]$ExpectedSha256 = ""
)

$ErrorActionPreference = "Stop"
$destDir = Join-Path $PSScriptRoot "ffmpeg"
$exe = Join-Path $destDir "ffmpeg.exe"
$licenseDest = Join-Path $destDir "LICENSE.txt"
$noticeSrc = Join-Path $PSScriptRoot "..\third_party\ffmpeg\LICENSE.txt"

function Normalize-Sha256 {
    param([string]$Value, [string]$Label)
    $normalized = $Value.Trim().ToLowerInvariant()
    if ($normalized.StartsWith("sha256:")) {
        $normalized = $normalized.Substring(7)
    }
    if (-not ($normalized -match '^[0-9a-f]{64}$')) {
        throw "Empreinte SHA-256 invalide pour ${Label}: '$Value'"
    }
    return $normalized
}

function Get-ExpectedFfmpegSha256 {
    param(
        [string]$BaseUrl,
        [string]$ArchiveName,
        [string]$PinnedSha256
    )
    if (-not [string]::IsNullOrWhiteSpace($PinnedSha256)) {
        return Normalize-Sha256 -Value $PinnedSha256 -Label "-ExpectedSha256"
    }

    $checksumUrl = "$BaseUrl/checksums.sha256"
    $checksumFile = Join-Path $PSScriptRoot "ffmpeg-checksums.sha256"
    try {
        Write-Output "Downloading $checksumUrl"
        curl.exe -fsSL --retry 3 --retry-delay 2 -o $checksumFile $checksumUrl
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path $checksumFile) -or (Get-Item $checksumFile).Length -eq 0) {
            throw "Telechargement de checksums.sha256 echoue (exit=$LASTEXITCODE)."
        }

        $escapedName = [regex]::Escape($ArchiveName)
        $matchesFound = @()
        foreach ($line in Get-Content -Path $checksumFile) {
            if ($line -match "^\s*([0-9a-fA-F]{64})\s+\*?${escapedName}\s*$") {
                $matchesFound += $Matches[1].ToLowerInvariant()
            }
        }
        $uniqueHashes = @($matchesFound | Select-Object -Unique)
        if ($uniqueHashes.Count -ne 1) {
            throw "Entree SHA-256 absente ou ambigue pour '$ArchiveName' dans checksums.sha256 (trouve: $($uniqueHashes.Count))."
        }
        return $uniqueHashes[0]
    }
    finally {
        if (Test-Path $checksumFile) {
            Remove-Item $checksumFile -Force -ErrorAction SilentlyContinue
        }
    }
}

New-Item -ItemType Directory -Force -Path $destDir | Out-Null

if (-not (Test-Path $exe)) {
    # Build GPL (BtbN). Redistribute LICENSE/COPYING with the binary.
    $baseUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest"
    $archiveName = "ffmpeg-master-latest-win64-gpl.zip"
    $url = "$baseUrl/$archiveName"
    $zip = Join-Path $PSScriptRoot "ffmpeg-win64.zip"
    $extract = Join-Path $PSScriptRoot "extracted"

    $expectedHash = Get-ExpectedFfmpegSha256 -BaseUrl $baseUrl -ArchiveName $archiveName -PinnedSha256 $ExpectedSha256

    Write-Output "Downloading $url"
    curl.exe -fsSL --retry 3 --retry-delay 2 -o $zip $url
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $zip) -or (Get-Item $zip).Length -lt 1MB) {
        if (Test-Path $zip) { Remove-Item $zip -Force -ErrorAction SilentlyContinue }
        throw "Telechargement FFmpeg echoue (exit=$LASTEXITCODE)."
    }

    $actualHash = (Get-FileHash -Path $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $expectedHash) {
        Remove-Item $zip -Force -ErrorAction SilentlyContinue
        throw "Verification SHA-256 FFmpeg echouee (attendu=$expectedHash, obtenu=$actualHash)."
    }
    Write-Output "Verified FFmpeg SHA-256: $actualHash"

    try {
        if (Test-Path $extract) { Remove-Item $extract -Recurse -Force }
        Expand-Archive -Path $zip -DestinationPath $extract -Force
        $ffmpeg = Get-ChildItem $extract -Recurse -Filter ffmpeg.exe | Select-Object -First 1
        if (-not $ffmpeg) { throw "ffmpeg.exe introuvable dans l'archive." }
        Copy-Item $ffmpeg.FullName $exe -Force

        # Copy all upstream LICENSE* and COPYING* files; rename upstream LICENSE.txt
        # so Karu's FFmpeg notice at ffmpeg/LICENSE.txt does not overwrite it.
        $upstreamLicenses = Get-ChildItem $extract -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -like "LICENSE*" -or $_.Name -like "COPYING*" }
        foreach ($found in $upstreamLicenses) {
            $targetName = if ($found.Name -ieq "LICENSE.txt") { "LICENSE.ffmpeg.txt" } else { $found.Name }
            Copy-Item $found.FullName (Join-Path $destDir $targetName) -Force
        }
    }
    finally {
        if (Test-Path $zip) { Remove-Item $zip -Force -ErrorAction SilentlyContinue }
        if (Test-Path $extract) { Remove-Item $extract -Recurse -Force -ErrorAction SilentlyContinue }
    }
    Write-Output "Installed $exe"
}
else {
    Write-Output "FFmpeg already present: $exe"
}

if (Test-Path $noticeSrc) {
    Copy-Item $noticeSrc $licenseDest -Force
    Write-Output "Copied Karu FFmpeg notice -> $licenseDest"
}
