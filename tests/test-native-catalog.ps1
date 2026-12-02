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
$jsonAssembly = Join-Path $FrameworkDir 'System.Web.Extensions.dll'
if (-not (Test-Path -LiteralPath $jsonAssembly)) { throw 'System.Web.Extensions reference assembly was not found.' }
$exe = Join-Path $OutputDir 'NativeVehicleCatalogHarness.exe'
& $csc /nologo /target:exe /optimize+ "/out:$exe" "/reference:$jsonAssembly" `
  (Join-Path $ProjectRoot 'bridge\NativeVehicleCatalog.cs') `
  (Join-Path $ProjectRoot 'bridge\NativeRageCli.cs') `
  (Join-Path $ProjectRoot 'bridge\OpenIvEditMode.cs') `
  (Join-Path $PSScriptRoot 'NativeVehicleCatalogHarness.cs')
if ($LASTEXITCODE -ne 0) { throw "Native catalog harness compilation failed with exit code $LASTEXITCODE" }

& $exe
if ($LASTEXITCODE -ne 0) { throw "Native catalog harness failed with exit code $LASTEXITCODE" }
