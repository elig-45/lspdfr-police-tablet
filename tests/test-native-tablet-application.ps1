param()

$ErrorActionPreference = 'Stop'
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$FrameworkDir = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$OutputDir = Join-Path $ProjectRoot 'build\out'
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$cscCandidates = @(
  (Join-Path $FrameworkDir 'csc.exe'),
  (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'),
  'C:\Program Files\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe'
)
$csc = $cscCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $csc) { throw 'C# compiler csc.exe was not found.' }
$references = @(
  (Join-Path $FrameworkDir 'System.Web.Extensions.dll'),
  (Join-Path $FrameworkDir 'System.Drawing.dll'),
  (Join-Path $FrameworkDir 'System.Xml.dll')
)
$referenceArgs = $references | ForEach-Object { '/reference:' + $_ }
$exe = Join-Path $OutputDir 'NativeTabletApplicationHarness.exe'
& $csc /nologo /target:exe /optimize+ "/out:$exe" $referenceArgs `
  (Join-Path $ProjectRoot 'bridge\NativeTabletHttpServer.cs') `
  (Join-Path $ProjectRoot 'bridge\NativeBridgeCoordinator.cs') `
  (Join-Path $ProjectRoot 'bridge\NativeTabletApplication.cs') `
  (Join-Path $ProjectRoot 'bridge\NativeVehicleCatalog.cs') `
  (Join-Path $ProjectRoot 'bridge\NativeGameMapBuilder.cs') `
  (Join-Path $ProjectRoot 'bridge\NativeRageCli.cs') `
  (Join-Path $ProjectRoot 'bridge\OpenIvEditMode.cs') `
  (Join-Path $PSScriptRoot 'NativeTabletApplicationHarness.cs')
if ($LASTEXITCODE -ne 0) { throw "Native application harness compilation failed with exit code $LASTEXITCODE" }
& $exe
if ($LASTEXITCODE -ne 0) { throw "Native application harness failed with exit code $LASTEXITCODE" }
