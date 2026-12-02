param(
  [string]$GameRoot = $env:GTA_ROOT
)

$ErrorActionPreference = 'Stop'
$ProjectRoot = $PSScriptRoot
$AppHome = Join-Path $env:LOCALAPPDATA 'LSPDFRMobileCommand'
$ConfigFile = Join-Path $AppHome 'config.json'
$UiPort = 8787

if (Test-Path -LiteralPath $ConfigFile) {
  try {
    $ExistingConfig = Get-Content -LiteralPath $ConfigFile -Raw | ConvertFrom-Json
    if ($ExistingConfig.uiPort -is [int] -and $ExistingConfig.uiPort -ge 1024 -and $ExistingConfig.uiPort -le 65535) {
      $UiPort = $ExistingConfig.uiPort
    }
  } catch { }
}

$ExistingListener = @(Get-NetTCPConnection -LocalPort $UiPort -State Listen -ErrorAction SilentlyContinue)
$TerminalAlreadyRunning = $false
if ($ExistingListener.Count -gt 0) {
  $Health = $null
  try {
    $Health = Invoke-RestMethod -Uri "http://127.0.0.1:$UiPort/api/ping" -TimeoutSec 2
  } catch { }
  if ($Health.service -eq 'online') {
    $addresses = Get-NetIPConfiguration -ErrorAction SilentlyContinue |
      Where-Object { $_.IPv4DefaultGateway -and $_.IPv4Address -and $_.IPv4Address.IPAddress -notmatch '^(127\.|169\.254\.)' } |
      ForEach-Object { $_.IPv4Address.IPAddress } | Select-Object -Unique
    Write-Host 'LSPDFR Mobile Command est déjà lancé.' -ForegroundColor Yellow
    Write-Host "PC : http://127.0.0.1:$UiPort"
    if ($addresses) { foreach ($address in $addresses) { Write-Host "Tablette : http://${address}:$UiPort" -ForegroundColor Green } }
    $ServerSourceTime = (Get-Item -LiteralPath (Join-Path $ProjectRoot 'server.js')).LastWriteTime
    foreach ($ownerId in ($ExistingListener | Select-Object -ExpandProperty OwningProcess -Unique)) {
      $ServerProcess = Get-CimInstance Win32_Process -Filter "ProcessId = $ownerId" -ErrorAction SilentlyContinue
      if ($ServerProcess -and $ServerProcess.CreationDate -lt $ServerSourceTime) {
        Write-Warning 'Le serveur deja en memoire precede les derniers changements de server.js. Il faudra le relancer pour appliquer les corrections, sans toucher a GTA V.'
        break
      }
    }
    $TerminalAlreadyRunning = $true
  } else {
    $ownerIds = ($ExistingListener | Select-Object -ExpandProperty OwningProcess -Unique) -join ', '
    throw "Le port $UiPort est deja utilise par le processus $ownerIds, mais ce n'est pas le terminal LSPDFR attendu. Aucun processus n'a ete arrete."
  }
}
if ($TerminalAlreadyRunning) { return }

if (-not $GameRoot) {
  if (Test-Path -LiteralPath $ConfigFile) {
    try { $GameRoot = (Get-Content -LiteralPath $ConfigFile -Raw | ConvertFrom-Json).gamePath } catch { }
  }
}
if (-not $GameRoot) { $GameRoot = 'D:\Jeux\Epic Games\GTAV' }
$env:GTA_ROOT = $GameRoot
if (-not (Get-Command node -ErrorAction SilentlyContinue)) { throw 'Node.js 20.9 ou plus récent est requis.' }
$NodeVersion = [version]((node --version).TrimStart('v'))
if ($NodeVersion -lt [version]'20.9') { throw "Node.js 20.9+ requis; version trouvée: $NodeVersion" }

Push-Location $ProjectRoot
try {
  if (-not (Test-Path -LiteralPath (Join-Path $ProjectRoot 'node_modules\leaflet\dist\leaflet.js'))) {
    Write-Host 'Installation des dépendances locales depuis package-lock.json…' -ForegroundColor Cyan
    npm ci
    if ($LASTEXITCODE -ne 0) { throw 'npm ci a échoué.' }
  }

  $MapMetadata = Join-Path $AppHome 'data\map\map.json'
  $MapNeedsRebuild = -not (Test-Path -LiteralPath $MapMetadata)
  if (-not $MapNeedsRebuild) {
    try {
      $MapInfo = Get-Content -LiteralPath $MapMetadata -Raw | ConvertFrom-Json
      $MapNeedsRebuild = $true
      foreach ($style in @($MapInfo.styles)) {
        if ($style -notmatch '^[A-Za-z0-9_-]{1,48}$') { continue }
        $TileDirectory = Join-Path (Join-Path $AppHome 'data\map-tiles') $style
        if (Test-Path -LiteralPath $TileDirectory -PathType Container) {
          $FirstTile = Get-ChildItem -LiteralPath $TileDirectory -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 1
          if ($FirstTile) { $MapNeedsRebuild = $false; break }
        }
      }
    } catch { $MapNeedsRebuild = $true }
  }

  $OpenIVCheckScript = Join-Path $ProjectRoot 'tools\check-openiv-edit.ps1'
  $OpenIVEditWindows = @(& powershell.exe -NoProfile -NonInteractive -File $OpenIVCheckScript)
  $OpenIVCheckCode = $LASTEXITCODE
  if ($OpenIVCheckCode -eq 9) {
    Write-Warning ('OpenIV modifie une archive GTA V (' + ($OpenIVEditWindows -join ' · ') + '). Génération de carte et extraction des écussons ignorées; le serveur utilisera le cache local.')
  } elseif ($OpenIVCheckCode -ne 0) {
    throw 'Verification OpenIV impossible; scan GTA bloque.'
  } else {
    if ($MapNeedsRebuild) {
      Write-Host 'Création de la carte à partir des six tuiles minimap_sea locales de GTA V…' -ForegroundColor Cyan
      npm run map:game
      if ($LASTEXITCODE -ne 0) { Write-Warning 'Carte locale indisponible; le serveur démarrera sans Live Map.' }
    }

    Write-Host 'Extraction des écussons réellement référencés par les agences installées…' -ForegroundColor Cyan
    npm run emblems
    if ($LASTEXITCODE -ne 0) { Write-Warning 'Aucun nouvel écusson exporté; les initiales restent affichées pour les agences sans image vérifiée.' }
  }

  $addresses = Get-NetIPConfiguration -ErrorAction SilentlyContinue |
    Where-Object { $_.IPv4DefaultGateway -and $_.IPv4Address -and $_.IPv4Address.IPAddress -notmatch '^(127\.|169\.254\.)' } |
    ForEach-Object { $_.IPv4Address.IPAddress } | Select-Object -Unique
  Write-Host ''
  Write-Host 'LSPDFR Mobile Command · réseau local' -ForegroundColor Yellow
  Write-Host "Jeu en lecture seule : $GameRoot"
  if ($addresses) { foreach ($address in $addresses) { Write-Host "Tablette : http://${address}:8787" -ForegroundColor Green } }
  else { Write-Host 'Adresse LAN non détectée; consulte les adresses IPv4 de ce PC.' -ForegroundColor DarkYellow }
  Write-Host 'Laisse cette fenêtre ouverte pendant la patrouille.' -ForegroundColor Cyan
  Write-Host 'Aucune règle pare-feu ni aucun fichier du jeu ne sera modifié.'
  Write-Host ''
  npm start
  if ($LASTEXITCODE -ne 0) { throw ('Serveur arrêté, code : ' + $LASTEXITCODE) }
} finally {
  Pop-Location
}
