# Maintainer-only packaging. Players receive the generated ZIP, not this build workflow.
param(
  [Parameter(Mandatory=$true)][string]$GameRoot,
  [Parameter(Mandatory=$true)][string]$SdkArchive,
  [Parameter(Mandatory=$true)][string]$NodeDistribution,
  [string]$OutputZip
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$GameRoot = (Resolve-Path -LiteralPath $GameRoot).Path
$SdkArchive = (Resolve-Path -LiteralPath $SdkArchive).Path
$NodeDistribution = (Resolve-Path -LiteralPath $NodeDistribution).Path
$node = Join-Path $NodeDistribution 'node.exe'
$npm = Join-Path $NodeDistribution 'npm.cmd'
foreach ($file in @($node, $npm, (Join-Path $NodeDistribution 'LICENSE'))) {
  if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Use an extracted official Windows x64 Node.js ZIP (missing $file)." }
}
$version = & $node -p 'process.versions.node'
if ($LASTEXITCODE -ne 0 -or [version]$version -lt [version]'20.9') { throw 'Node.js 20.9+ required by the existing project.' }
if ((& $node -p 'process.arch') -ne 'x64') { throw 'Use the official Windows x64 Node.js distribution.' }
if (-not $OutputZip) { $OutputZip = Join-Path $root 'build\release\LSPDFR-Police-Tablet.zip' }
$OutputZip = [IO.Path]::GetFullPath($OutputZip)
$stage = Join-Path $root ('build\release\stage-' + [Guid]::NewGuid().ToString('N'))
$app = Join-Path $stage 'Plugins\PoliceTablet'
$runtime = Join-Path $app 'runtime'
New-Item -ItemType Directory -Force -Path $runtime,(Join-Path $stage 'Plugins\LSPDFR'),(Split-Path -Parent $OutputZip) | Out-Null
try {
  & (Join-Path $root 'bridge\build.ps1') -GameRoot $GameRoot -SdkArchive $SdkArchive
  if (-not $?) { throw 'Bridge build failed.' }
  Push-Location $root
  try {
    # Copy tracked application assets only; never ship local config, logs, caches or game-derived imagery.
    $files = @(& git -c core.quotepath=false ls-files -- server.js runtime-entry.js package.json package-lock.json src web tools data)
    if ($LASTEXITCODE -ne 0) { throw 'git ls-files failed.' }
    foreach ($relative in $files) {
      if ($relative -eq 'tools/package-release.ps1') { continue }
      $destination = Join-Path $app $relative
      New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
      Copy-Item -LiteralPath (Join-Path $root $relative) -Destination $destination
    }
  } finally { Pop-Location }
  if (-not (Test-Path -LiteralPath (Join-Path $app 'runtime-entry.js'))) { throw 'Commit or stage the runtime changes before packaging.' }
  # Compile the exact existing safety probe so no PowerShell runs on a player's PC.
  $probeScript = Get-Content -LiteralPath (Join-Path $root 'tools\check-openiv-edit.ps1') -Raw
  $probeMatch = [regex]::Match($probeScript, "(?s)Add-Type -TypeDefinition @'\r?\n(.*?)\r?\n'@ -ErrorAction Stop")
  if (-not $probeMatch.Success) { throw 'Cannot locate the existing OpenIV safety probe.' }
  $probeSource = Join-Path $stage 'OpenIVWindowProbe.cs'
  Set-Content -LiteralPath $probeSource -Value $probeMatch.Groups[1].Value -Encoding UTF8
  $csc = @("$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe", "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe") | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
  if (-not $csc) { throw 'C# compiler required for the OpenIV safety probe.' }
  $probeOutput = Join-Path $app 'tools\OpenIVProbe.exe'
  & $csc /nologo /target:exe /optimize+ /out:$probeOutput $probeSource (Join-Path $root 'tools\OpenIVProbeEntry.cs')
  if ($LASTEXITCODE -ne 0) { throw 'OpenIV safety probe compilation failed.' }
  Remove-Item -LiteralPath $probeSource
  Copy-Item -LiteralPath $node -Destination (Join-Path $runtime 'node.exe')
  Copy-Item -LiteralPath (Join-Path $NodeDistribution 'LICENSE') -Destination (Join-Path $runtime 'NODE-LICENSE.txt')
  $oldPath = $env:PATH
  Push-Location $app
  try {
    $env:PATH = "$NodeDistribution;$oldPath"
    & $npm ci --omit=dev --no-audit --no-fund
    if ($LASTEXITCODE -ne 0) { throw 'Locked production dependency installation failed.' }
    & (Join-Path $runtime 'node.exe') -e "require('sharp'); require('ws'); require('./src/runtime-ports'); require('./src/managed-pairing'); if (!require('fs').existsSync('node_modules/leaflet/dist/leaflet.js')) process.exit(1)"
    if ($LASTEXITCODE -ne 0) { throw 'Packaged runtime smoke test failed.' }
  } finally { $env:PATH = $oldPath; Pop-Location }
  Copy-Item -LiteralPath (Join-Path $root 'build\out\LSPDFRMobileCommandBridge.dll') -Destination (Join-Path $stage 'Plugins')
  Copy-Item -LiteralPath (Join-Path $root 'build\out\LSPDFRMobileCommandLspdfr.dll') -Destination (Join-Path $stage 'Plugins\LSPDFR')
  Copy-Item -LiteralPath (Join-Path $root 'docs\plug-and-play.md') -Destination (Join-Path $stage 'INSTALL.md')
  if (Test-Path -LiteralPath $OutputZip) { throw "Output already exists: $OutputZip (choose a new path)." }
  Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $OutputZip -CompressionLevel Optimal
  Write-Host "Release archive: $OutputZip"
  Get-FileHash -LiteralPath $OutputZip -Algorithm SHA256
} finally { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
