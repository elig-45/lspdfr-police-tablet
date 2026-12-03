param(
  [string]$GameRoot = $env:GTA_ROOT,
  [string]$SdkArchive,
  [switch]$AllowUnverifiedSdk
)

$ErrorActionPreference = 'Stop'
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$BuildScript = Join-Path $PSScriptRoot 'build.ps1'
$OutputRoot = Join-Path $ProjectRoot 'build\out'
$ReleaseRoot = Join-Path $ProjectRoot 'build\release'
if (-not $SdkArchive) { $SdkArchive = Join-Path $ProjectRoot 'build\references\lspdfr_049_9695_dev.zip' }
if (-not $GameRoot) { $GameRoot = 'D:\Jeux\Epic Games\GTAV' }
& $BuildScript -GameRoot $GameRoot -SdkArchive $SdkArchive
if ($LASTEXITCODE -ne 0) { throw "Plugin build failed with exit code $LASTEXITCODE" }

$RphRuntime = Join-Path $GameRoot 'RAGEPluginHook.exe'
$SdkReference = Join-Path $ProjectRoot 'build\references\RagePluginHookSDK.dll'
if (-not (Test-Path -LiteralPath $RphRuntime) -or -not (Test-Path -LiteralPath $SdkReference)) {
  throw 'The local RPH runtime and the SDK used by bridge/build.ps1 are both required before packaging.'
}
$RuntimeVersion = (Get-Item -LiteralPath $RphRuntime).VersionInfo.FileVersion
$SdkVersion = (Get-Item -LiteralPath $SdkReference).VersionInfo.FileVersion
if ($RuntimeVersion -ne $SdkVersion -and -not $AllowUnverifiedSdk) {
  throw "Refusing to package an unverified build: SDK $SdkVersion differs from installed RPH $RuntimeVersion. Supply the matching SDK archive; -AllowUnverifiedSdk is for development review only."
}

foreach ($required in @(
  (Join-Path $OutputRoot 'LSPDFRMobileCommandBridge.dll'),
  (Join-Path $OutputRoot 'LSPDFRMobileCommandLspdfr.dll'),
  (Join-Path $ProjectRoot 'web\index.html'),
  (Join-Path $ProjectRoot 'web\tablet\index.html'),
  (Join-Path $ProjectRoot 'web\vendor\leaflet.js'),
  (Join-Path $ProjectRoot 'data\garage-sources.json'),
  (Join-Path $ProjectRoot 'data\vanilla-emergency-vehicles.json'),
  (Join-Path $PSScriptRoot '.env.example'),
  (Join-Path $ProjectRoot 'tools\rage.exe'),
  (Join-Path $ProjectRoot 'tools\third-party\RAGE-CLI-LICENSE')
)) {
  if (-not (Test-Path -LiteralPath $required)) { throw "Required runtime file is missing: $required" }
}

New-Item -ItemType Directory -Force -Path $ReleaseRoot | Out-Null
$Stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$PackageRoot = Join-Path (Join-Path $ProjectRoot 'build') ('package-' + $Stamp)
$PluginRoot = Join-Path $PackageRoot 'Plugins'
$LspdfrRoot = Join-Path $PluginRoot 'LSPDFR'
New-Item -ItemType Directory -Force -Path $PluginRoot, $LspdfrRoot | Out-Null
Copy-Item -LiteralPath (Join-Path $OutputRoot 'LSPDFRMobileCommandBridge.dll') -Destination $PluginRoot
Copy-Item -LiteralPath (Join-Path $OutputRoot 'LSPDFRMobileCommandLspdfr.dll') -Destination $LspdfrRoot
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '.env.example') -Destination (Join-Path $PluginRoot '.env')
Copy-Item -LiteralPath (Join-Path $ProjectRoot 'web') -Destination $PluginRoot -Recurse
New-Item -ItemType Directory -Force -Path (Join-Path $PluginRoot 'data\garage-emblems'), (Join-Path $PluginRoot 'tools\third-party') | Out-Null
Copy-Item -LiteralPath (Join-Path $ProjectRoot 'data\garage-sources.json') -Destination (Join-Path $PluginRoot 'data')
Copy-Item -LiteralPath (Join-Path $ProjectRoot 'data\vanilla-emergency-vehicles.json') -Destination (Join-Path $PluginRoot 'data')
Get-ChildItem -LiteralPath (Join-Path $ProjectRoot 'data\garage-emblems') -Force | Copy-Item -Destination (Join-Path $PluginRoot 'data\garage-emblems') -Recurse
Copy-Item -LiteralPath (Join-Path $ProjectRoot 'tools\rage.exe') -Destination (Join-Path $PluginRoot 'tools')
Copy-Item -LiteralPath (Join-Path $ProjectRoot 'tools\third-party\RAGE-CLI-LICENSE') -Destination (Join-Path $PluginRoot 'tools\third-party')
Copy-Item -LiteralPath (Join-Path $ProjectRoot 'README.fr.md') -Destination $PackageRoot
Copy-Item -LiteralPath (Join-Path $ProjectRoot 'docs\installation.fr.md') -Destination (Join-Path $PackageRoot 'INSTALLATION.fr.md')

$InstallNote = @"
LSPDFR Police Tablet

Copiez le dossier Plugins de cette archive dans le dossier racine de GTA V Legacy, puis lancez le jeu avec RAGE Plugin Hook. Le plugin doit être chargé par votre configuration RPH habituelle.

L'interface web, son hôte HTTP/WebSocket C#, le catalogue et les outils locaux sont inclus. Node.js et un runtime serveur séparé ne sont pas requis pendant le jeu. Aucun fichier GTA, RPH ou LSPDFR n'est fourni.

Depuis un appareil sur le même réseau privé, ouvrez : http://IP-DU-PC:8787/tablet/index.html

Configuration et données utilisateur : %LOCALAPPDATA%\LSPDFRMobileCommand
Journal : %LOCALAPPDATA%\LSPDFRMobileCommand\data\logs\terminal.log
"@
Set-Content -LiteralPath (Join-Path $PackageRoot 'INSTALLATION.txt') -Value $InstallNote -Encoding UTF8

$ZipPath = Join-Path $ReleaseRoot ('LSPDFR-Police-Tablet-' + $Stamp + '.zip')
Compress-Archive -Path (Join-Path $PackageRoot '*') -DestinationPath $ZipPath -CompressionLevel Optimal
Write-Host "Runtime package created: $ZipPath"
Write-Host "SDK FileVersion: $SdkVersion; installed RPH FileVersion: $RuntimeVersion"
Write-Host 'The GTA folder was read for version verification only; no game files were changed.'
