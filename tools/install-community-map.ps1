param(
    [string]$DataRoot = (Join-Path $env:LOCALAPPDATA 'LSPDFRMobileCommand\data'),
    [switch]$StageOnly
)

$ErrorActionPreference = 'Stop'

$DataRoot = [System.IO.Path]::GetFullPath($DataRoot).TrimEnd('\')
$gameRoot = 'D:\Jeux\Epic Games\GTAV'
if ($DataRoot.Equals($gameRoot, [System.StringComparison]::OrdinalIgnoreCase) -or
    $DataRoot.StartsWith($gameRoot + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
    throw 'La carte doit rester dans le cache du terminal; le dossier GTA V est interdit.'
}

$repositoryUrl = 'https://github.com/rolux/gtadb.org.git'
$repositoryCommit = 'ab8ea601dbdd5ff508eabf9d54e5f336aa244d00'
$repositoryPath = Join-Path $DataRoot 'map-source\gtadb.org'
$sourceTiles = Join-Path $repositoryPath 'maps\tiles\5\roadmap'
$targetTiles = Join-Path $DataRoot 'map-tiles\roadmap'
$mapDirectory = Join-Path $DataRoot 'map'
$metadataPath = Join-Path $mapDirectory 'map.json'
$communityMetadataPath = Join-Path $mapDirectory 'community-map.json'
$nativeMetadataPath = Join-Path $mapDirectory 'native-map.json'

if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    throw 'Git est requis pour récupérer les tuiles publiées par gtadb.org.'
}

New-Item -ItemType Directory -Force -Path (Split-Path -Parent $repositoryPath) | Out-Null
if (-not (Test-Path -LiteralPath (Join-Path $repositoryPath '.git'))) {
    git clone --filter=blob:none --depth 1 --sparse --branch main $repositoryUrl $repositoryPath
    if ($LASTEXITCODE -ne 0) { throw 'Échec du clonage sparse de gtadb.org.' }
}

git -C $repositoryPath fetch --depth 1 origin $repositoryCommit
if ($LASTEXITCODE -ne 0) { throw 'Échec de récupération de la révision cartographique épinglée.' }
git -C $repositoryPath sparse-checkout set maps/tiles/5/roadmap
if ($LASTEXITCODE -ne 0) { throw 'Échec du checkout limité aux tuiles roadmap et à leur licence.' }
git -C $repositoryPath checkout --detach $repositoryCommit
if ($LASTEXITCODE -ne 0) { throw 'Échec du checkout de la révision cartographique épinglée.' }

$licenseText = & git -C $repositoryPath show "${repositoryCommit}:LICENSE-DATA"
if ($LASTEXITCODE -ne 0) { throw 'Échec de lecture de la licence cartographique épinglée.' }
[System.IO.File]::WriteAllText(
    (Join-Path $repositoryPath 'LICENSE-DATA'),
    (($licenseText -join [Environment]::NewLine) + [Environment]::NewLine),
    [System.Text.UTF8Encoding]::new($false)
)

if (-not (Test-Path -LiteralPath $sourceTiles -PathType Container)) {
    throw "Tuiles absentes dans le checkout: $sourceTiles"
}
$tileFiles = @(Get-ChildItem -LiteralPath $sourceTiles -Recurse -File -Filter '*.jpg')
if ($tileFiles.Count -lt 100) {
    throw "Inventaire incomplet: seulement $($tileFiles.Count) tuiles JPG ont été trouvées."
}

New-Item -ItemType Directory -Force -Path $targetTiles, $mapDirectory | Out-Null
Copy-Item -Path (Join-Path $sourceTiles '*') -Destination $targetTiles -Recurse -Force
Copy-Item -LiteralPath (Join-Path $repositoryPath 'LICENSE-DATA') -Destination (Join-Path $DataRoot 'GTADB-LICENSE-DATA') -Force

if ((Test-Path -LiteralPath $metadataPath) -and -not (Test-Path -LiteralPath $nativeMetadataPath)) {
    Copy-Item -LiteralPath $metadataPath -Destination $nativeMetadataPath
}

$metadata = [ordered]@{
    source = 'gtadb.org/maps/tiles/5/roadmap'
    sourceLabel = 'Plan routier GTA V · gtadb.org'
    attribution = 'Tuiles cartographiques : gtadb.org et contributeurs · CC BY 4.0'
    attributionUrl = 'https://github.com/rolux/gtadb.org'
    license = 'CC BY 4.0'
    sourceCommit = $repositoryCommit
    width = 32768
    height = 32768
    imageAspect = 1.0
    minZoom = 0
    maxZoom = 5
    tileMatrixScale = 4
    tileScheme = 'gtadb'
    tileExtension = 'jpg'
    styles = @('roadmap')
    bounds = [ordered]@{ minX = -16384; maxX = 16384; minY = -16384; maxY = 16384 }
    viewBounds = [ordered]@{ minX = -4140; maxX = 4860; minY = -5100; maxY = 8400 }
    calibrated = $true
    inGameValidated = $false
    generatedAt = (Get-Date).ToUniversalTime().ToString('o')
}

$json = $metadata | ConvertTo-Json -Depth 6
$outputMetadataPath = if ($StageOnly) { $communityMetadataPath } else { $metadataPath }
[System.IO.File]::WriteAllText($outputMetadataPath, $json + [Environment]::NewLine, [System.Text.UTF8Encoding]::new($false))

$totalBytes = ($tileFiles | Measure-Object -Property Length -Sum).Sum
if ($StageOnly) {
    Write-Host "Carte locale préparée sans activation: $($tileFiles.Count) tuiles, $([math]::Round($totalBytes / 1MB, 1)) Mo."
    Write-Host "Métadonnées prêtes: $communityMetadataPath"
} else {
    Write-Host "Carte locale installée et activée: $($tileFiles.Count) tuiles, $([math]::Round($totalBytes / 1MB, 1)) Mo."
}
Write-Host "Source: gtadb.org @ $repositoryCommit (CC BY 4.0)."
Write-Host 'Seuls les caches du terminal ont été modifiés; le dossier GTA V reste intact.'
