param()

$ErrorActionPreference = 'Stop'
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$OutputDir = Join-Path $ProjectRoot 'build\out'
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

$cscCandidates = @(
  "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
  "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe",
  'C:\Program Files\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe'
)
$csc = $cscCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $csc) { throw 'C# compiler csc.exe was not found.' }

$exe = Join-Path $OutputDir 'NativeGameServerHarness.exe'
$server = Join-Path $ProjectRoot 'bridge\NativeGameServer.cs'
$harness = Join-Path $PSScriptRoot 'NativeGameServerHarness.cs'
& $csc /nologo /target:exe /optimize+ "/out:$exe" '/reference:System.dll' $server $harness
if ($LASTEXITCODE -ne 0) { throw "Native bridge harness compilation failed with exit code $LASTEXITCODE" }

& $exe
if ($LASTEXITCODE -ne 0) { throw "Native bridge harness failed with exit code $LASTEXITCODE" }
