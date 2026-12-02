param(
  [string]$GameRoot = $env:GTA_ROOT,
  [string]$SdkArchive = 'D:\Downloads\GTA V LSPDFR\RAGEPluginHook_1_130_1406_17682.zip'
)

$ErrorActionPreference = 'Continue'
$AppHome = Join-Path $env:LOCALAPPDATA 'LSPDFRMobileCommand'
$ConfigFile = Join-Path $AppHome 'config.json'
if (-not $GameRoot -and (Test-Path -LiteralPath $ConfigFile)) {
  try { $GameRoot = (Get-Content -LiteralPath $ConfigFile -Raw | ConvertFrom-Json).gamePath } catch { }
}
if (-not $GameRoot) { $GameRoot = 'D:\Jeux\Epic Games\GTAV' }
$GameRoot = [IO.Path]::GetFullPath($GameRoot)

function Get-FileVersion([string]$Path) {
  if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return 'absent' }
  try {
    $item = Get-Item -LiteralPath $Path
    $version = $item.VersionInfo.FileVersion
    if ($version) { return $version }
    return 'présent · version non déclarée'
  } catch { return 'présent · version illisible' }
}

function Add-FileCheck([string]$Name, [string]$Path) {
  $script:Checks.Add([PSCustomObject]@{
    Élément = $Name
    État = Get-FileVersion $Path
    Chemin = $Path
  })
}

$Checks = [Collections.Generic.List[object]]::new()
Add-FileCheck 'GTA V Legacy' (Join-Path $GameRoot 'GTA5.exe')
Add-FileCheck 'RAGE Plugin Hook runtime' (Join-Path $GameRoot 'RAGEPluginHook.exe')
Add-FileCheck 'LSPDFR' (Join-Path $GameRoot 'plugins\LSPD First Response.dll')
Add-FileCheck 'RAGENativeUI (racine)' (Join-Path $GameRoot 'RAGENativeUI.dll')
Add-FileCheck 'RAGENativeUI (plugins)' (Join-Path $GameRoot 'plugins\RAGENativeUI.dll')
Add-FileCheck 'CompuLite' (Join-Path $GameRoot 'plugins\LSPDFR\CompuLite.dll')
Add-FileCheck 'Stop The Ped' (Join-Path $GameRoot 'plugins\LSPDFR\StopThePed.dll')
Add-FileCheck 'Ultimate Backup' (Join-Path $GameRoot 'plugins\LSPDFR\UltimateBackup.dll')

Write-Host 'LSPDFR Mobile Command · prédiagnostic en lecture seule' -ForegroundColor Yellow
Write-Host "Dossier du jeu : $GameRoot"
Write-Host 'Aucun fichier du jeu ne sera créé, modifié ou supprimé; GTA V ne sera pas lancé.'
Write-Host ''
$Checks | Format-Table -AutoSize

$rph = $Checks | Where-Object Élément -eq 'RAGE Plugin Hook runtime' | Select-Object -First 1
if ($rph -and $rph.État -ne 'absent') {
  Write-Host "SDK RPH local : $(if (Test-Path -LiteralPath $SdkArchive -PathType Leaf) { Split-Path -Leaf $SdkArchive } else { 'archive absente: ' + $SdkArchive })"
  if ($SdkArchive -match '1\.130' -and $rph.État -match '^1\.131') {
    Write-Warning "SDK local 1.130 et runtime $($rph.État) : vérifier la compatibilité RPH avant de charger le pont."
  }
}

$calloutDirectory = Join-Path $GameRoot 'plugins\LSPDFR'
$plugins = @()
if (Test-Path -LiteralPath $calloutDirectory -PathType Container) {
  $plugins = Get-ChildItem -LiteralPath $calloutDirectory -Filter '*.dll' -File -ErrorAction SilentlyContinue |
    Sort-Object Name | Select-Object -ExpandProperty BaseName
}
Write-Host ''
Write-Host "Plugins DLL sous plugins\LSPDFR : $($plugins.Count)"
if ($plugins.Count) { $plugins | ForEach-Object { Write-Host "  $_" } }

$bridgeOutput = Join-Path (Split-Path -Parent $PSScriptRoot) 'build\out\LSPDFRMobileCommandBridge.dll'
$mapFile = Join-Path $AppHome 'data\map\map.json'
$tileRoot = Join-Path $AppHome 'data\map-tiles'
Write-Host ''
Write-Host "Pont compilé dans le projet : $(if (Test-Path -LiteralPath $bridgeOutput -PathType Leaf) { 'oui' } else { 'non' })"
Write-Host "Carte locale GTA disponible : $(if ((Test-Path -LiteralPath $mapFile -PathType Leaf) -and (Test-Path -LiteralPath $tileRoot -PathType Container)) { 'oui' } else { 'non' })"
