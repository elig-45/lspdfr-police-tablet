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
$exe = Join-Path $OutputDir 'LspdfrLookupSubscriptionHarness.exe'
& $csc /nologo /target:exe /optimize+ "/out:$exe" `
  (Join-Path $ProjectRoot 'bridge\LspdfrLookupSubscription.cs') `
  (Join-Path $PSScriptRoot 'LspdfrLookupSubscriptionHarness.cs')
if ($LASTEXITCODE -ne 0) { throw "LSPDFR lookup event harness compilation failed with exit code $LASTEXITCODE" }

& $exe
if ($LASTEXITCODE -ne 0) { throw "LSPDFR lookup event harness failed with exit code $LASTEXITCODE" }
