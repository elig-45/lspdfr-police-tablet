param(
  [string]$GameRoot = $env:GTA_ROOT,
  [string]$SdkArchive,
  [switch]$DevLogicOnly
)
$ErrorActionPreference = 'Stop'
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$ReferenceDir = Join-Path $ProjectRoot 'build\references'
$OutputDir = Join-Path $ProjectRoot 'build\out'
if (-not $SdkArchive) { $SdkArchive = Join-Path $ReferenceDir 'lspdfr_049_9695_dev.zip' }
if (-not $GameRoot) { $GameRoot = 'D:\Jeux\Epic Games\GTAV' }
if (-not (Test-Path -LiteralPath (Join-Path $GameRoot 'plugins\LSPD First Response.dll'))) {
  throw "LSPDFR assembly not found under the read-only game path: $GameRoot"
}
if (-not (Test-Path -LiteralPath $SdkArchive)) { throw "Local RPH SDK archive not found: $SdkArchive" }
New-Item -ItemType Directory -Force -Path $ReferenceDir, $OutputDir | Out-Null

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($SdkArchive)
try {
  $entry = $zip.Entries | Where-Object { $_.Name -ieq 'RagePluginHookSDK.dll' } | Select-Object -First 1
  if (-not $entry) { throw 'RagePluginHookSDK.dll is absent from the local SDK archive.' }
  $sdkPath = Join-Path $ReferenceDir 'RagePluginHookSDK.dll'
  [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $sdkPath, $true)
} finally { $zip.Dispose() }

$rphExe = Join-Path $GameRoot 'RAGEPluginHook.exe'
$sdkFileVersion = (Get-Item -LiteralPath $sdkPath).VersionInfo.FileVersion
if (Test-Path -LiteralPath $rphExe) {
  $runtimeVersion = (Get-Item -LiteralPath $rphExe).VersionInfo.FileVersion
  if ($sdkFileVersion -ne $runtimeVersion) {
    Write-Warning "SDK archive '$([IO.Path]::GetFileName($SdkArchive))' contains RagePluginHookSDK.dll FileVersion $sdkFileVersion; installed RPH runtime is $runtimeVersion. Build output stays in this workspace; in-game compatibility is unverified."
  } else {
    Write-Host "RPH SDK/runtime versions match: $runtimeVersion. In-game behavior has not been tested."
  }
}
$cscCandidates = @(
  "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
  "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe",
  'C:\Program Files\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe'
)
$csc = $cscCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $csc) { throw 'C# compiler csc.exe was not found.' }
$source = Join-Path $PSScriptRoot 'Main.cs'
$assemblyInfo = Join-Path $PSScriptRoot 'AssemblyInfo.cs'
$output = Join-Path $OutputDir 'LSPDFRMobileCommandBridge.dll'
$lspdfrOutput = Join-Path $OutputDir 'LSPDFRMobileCommandLspdfr.dll'
$devOutput = Join-Path $OutputDir 'LSPDFRMobileCommandLogic.dll'
$references = @(
  (Join-Path $ReferenceDir 'RagePluginHookSDK.dll'),
  (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\System.Web.Extensions.dll'),
  (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\System.Drawing.dll'),
  (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\System.Xml.dll')
)
$slimDx = Join-Path $GameRoot 'SlimDX.dll'
if (-not (Test-Path -LiteralPath $slimDx)) { throw "RAGE's SlimDX runtime was not found: $slimDx" }
$references += $slimDx
$references = $references | Where-Object { Test-Path -LiteralPath $_ }
if (-not ($references | Where-Object { $_ -like '*System.Web.Extensions.dll' })) {
  $references += (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\System.Web.Extensions.dll')
}
$referenceArgs = $references | ForEach-Object { '/reference:' + $_ }
$compileInputs = @($source)
if (Test-Path -LiteralPath $assemblyInfo) { $compileInputs += $assemblyInfo }
$lspdfrReference = '/reference:' + (Join-Path $GameRoot 'plugins\LSPD First Response.dll')
$lspdfrEntryPoint = Join-Path $PSScriptRoot 'LspdfrEntryPoint.cs'
$calloutCatalog = Join-Path $PSScriptRoot 'CalloutCatalog.cs'
$trafficControl = Join-Path $PSScriptRoot 'TrafficControl.cs'
$lookupSubscription = Join-Path $PSScriptRoot 'LspdfrLookupSubscription.cs'
$stopThePedIdentitySubscription = Join-Path $PSScriptRoot 'StopThePedIdentitySubscription.cs'
$pedPortraitCapture = Join-Path $PSScriptRoot 'PedPortraitCapture.cs'
if (-not $DevLogicOnly) {
  $gameBridgeInputs = $compileInputs + (Join-Path $PSScriptRoot 'WaypointTracking.cs') + (Join-Path $PSScriptRoot 'NativeGameServer.cs')
  $hostInputs = $gameBridgeInputs + @(
    (Join-Path $PSScriptRoot 'NativeTabletHttpServer.cs'),
    (Join-Path $PSScriptRoot 'NativeBridgeCoordinator.cs'),
    (Join-Path $PSScriptRoot 'NativeTabletApplication.cs'),
    (Join-Path $PSScriptRoot 'NativeVehicleCatalog.cs'),
    (Join-Path $PSScriptRoot 'NativeGameMapBuilder.cs'),
    (Join-Path $PSScriptRoot 'NativeRageCli.cs'),
    (Join-Path $PSScriptRoot 'OpenIvEditMode.cs')
  )
  & $csc /nologo /target:library /optimize+ /debug- /out:$output $referenceArgs $hostInputs
  if ($LASTEXITCODE -ne 0) { throw "Bridge compilation failed with exit code $LASTEXITCODE" }
  Write-Host "Built: $output"
  $reloadHost = Join-Path $PSScriptRoot 'DevelopmentReload.cs'
  & $csc /nologo /target:library /optimize+ /debug- /define:LSPDFR_PLUGIN /out:$lspdfrOutput $referenceArgs $lspdfrReference $gameBridgeInputs $lspdfrEntryPoint $lookupSubscription $stopThePedIdentitySubscription $pedPortraitCapture $calloutCatalog $trafficControl $reloadHost
  if ($LASTEXITCODE -ne 0) { throw "LSPDFR bridge compilation failed with exit code $LASTEXITCODE" }
  Write-Host "Built: $lspdfrOutput"
}
$reloadableLogic = Join-Path $PSScriptRoot 'ReloadableLogic.cs'
& $csc /nologo /target:library /optimize+ /debug- '/define:LSPDFR_PLUGIN,RELOADABLE_MODULE' /out:$devOutput $referenceArgs $lspdfrReference $compileInputs $stopThePedIdentitySubscription $pedPortraitCapture $calloutCatalog $trafficControl $reloadableLogic
if ($LASTEXITCODE -ne 0) { throw "Development module compilation failed with exit code $LASTEXITCODE" }
Write-Host "Built: $devOutput"
Write-Host 'No game files were changed or copied.'
