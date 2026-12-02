param(
  [string]$GameRoot = $env:GTA_ROOT,
  [switch]$UseEmbedded
)

$ErrorActionPreference = 'Stop'
$directory = Join-Path $env:LOCALAPPDATA 'LSPDFRMobileCommand\dev'
$target = Join-Path $directory 'LSPDFRMobileCommandLogic.dll'

if ($UseEmbedded) {
  if (Test-Path -LiteralPath $target -PathType Leaf) {
    Remove-Item -LiteralPath $target
  }
  Write-Host 'Le bridge reviendra à sa version intégrée.'
  return
}

& (Join-Path $PSScriptRoot 'build.ps1') -GameRoot $GameRoot -DevLogicOnly
$project = Split-Path -Parent $PSScriptRoot
$source = Join-Path $project 'build\out\LSPDFRMobileCommandLogic.dll'
$hash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
New-Item -Path $directory -ItemType Directory -Force | Out-Null
$staged = Join-Path $directory ([guid]::NewGuid().ToString('N') + '.tmp')
$previous = $staged + '.bak'
try {
  Copy-Item -LiteralPath $source -Destination $staged
  if (Test-Path -LiteralPath $target -PathType Leaf) {
    [IO.File]::Replace($staged, $target, $previous)
  } else {
    [IO.File]::Move($staged, $target)
  }
} finally {
  foreach ($file in $staged, $previous) {
    if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file }
  }
}
Write-Host ('Module publié : ' + $hash.Substring(0, 12))
Write-Host 'Le bridge chargé dans LSPDFR le prend en compte à la prochaine mise à jour en service.'
