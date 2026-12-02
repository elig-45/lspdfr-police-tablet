param(
  [string]$GameRoot = 'D:\Jeux\Epic Games\GTAV'
)

$ErrorActionPreference = 'Stop'
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$node = (Get-Command node -ErrorAction Stop).Source
$probe = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
$probe.Start()
$uiPort = ([System.Net.IPEndPoint]$probe.LocalEndpoint).Port
$probe.Stop()
if ($uiPort -gt 65000) { $uiPort = 60000 }
$bridgePort = $uiPort + 1
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('LSPDFRTabletNodeReference-' + [guid]::NewGuid().ToString('N'))
$appHome = Join-Path $tempRoot 'LSPDFRMobileCommand'
$outputLog = Join-Path $tempRoot 'server.stdout.log'
$errorLog = Join-Path $tempRoot 'server.stderr.log'
$server = $null
$oldLocalAppData = $env:LOCALAPPDATA
$oldGameRoot = $env:GTA_ROOT

function Require([bool]$condition, [string]$message) {
  if (-not $condition) { throw $message }
}

function Read-ErrorStatus([string]$uri, [string]$method, [string]$origin, [string]$body) {
  $request = [System.Net.HttpWebRequest]::Create($uri)
  $request.Method = $method
  $request.Proxy = $null
  if ($origin) { $request.Headers['Origin'] = $origin }
  if ($null -ne $body) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($body)
    $request.ContentType = 'application/json; charset=utf-8'
    $request.ContentLength = $bytes.Length
    $stream = $request.GetRequestStream()
    $stream.Write($bytes, 0, $bytes.Length)
    $stream.Dispose()
  }
  try { $null = $request.GetResponse(); return 200 }
  catch [System.Net.WebException] {
    if ($_.Exception.Response) { return [int]$_.Exception.Response.StatusCode }
    throw
  }
}

try {
  New-Item -ItemType Directory -Force -Path $appHome | Out-Null
  $configPath = Join-Path $appHome 'config.json'
  @{ uiPort = $uiPort; bridgePort = $bridgePort; gamePath = $GameRoot } |
    ConvertTo-Json | Set-Content -LiteralPath $configPath -Encoding utf8

  $env:LOCALAPPDATA = $tempRoot
  $env:GTA_ROOT = $GameRoot
  $server = Start-Process -FilePath $node -ArgumentList @('server.js') -WorkingDirectory $ProjectRoot `
    -WindowStyle Hidden -PassThru -RedirectStandardOutput $outputLog -RedirectStandardError $errorLog

  $base = 'http://127.0.0.1:' + $uiPort
  $ready = $false
  for ($attempt = 0; $attempt -lt 40; $attempt++) {
    try {
      $ping = Invoke-RestMethod -Uri ($base + '/api/ping') -TimeoutSec 2
      if ($ping.service -eq 'online') { $ready = $true; break }
    } catch { Start-Sleep -Milliseconds 250 }
  }
  Require $ready 'Node reference server did not start.'

  $html = Invoke-WebRequest -Uri ($base + '/tablet/index.html') -TimeoutSec 5
  Require ($html.StatusCode -eq 200 -and $html.Content.Contains('LSPDFR')) 'Tablet static route failed.'
  $status = Invoke-RestMethod -Uri ($base + '/api/status') -TimeoutSec 5
  Require (-not $status.gameConnected) 'Isolated profile unexpectedly connected to a game bridge.'
  $stations = Invoke-RestMethod -Uri ($base + '/api/map/stations') -TimeoutSec 10
  Require ($stations -is [array]) 'Stations endpoint did not return an array.'
  $callouts = Invoke-RestMethod -Uri ($base + '/api/callouts') -TimeoutSec 5
  Require ($null -ne $callouts.callouts) 'Callouts endpoint shape changed.'
  $catalog = Invoke-RestMethod -Uri ($base + '/api/catalog') -TimeoutSec 30
  Require ($catalog.agencies -is [array] -and $catalog.vehicles -is [array]) 'Catalog endpoint shape changed.'
  $commandBody = '{"action":"vehicle.repair","payload":{}}'
  $guardStatus = Read-ErrorStatus ($base + '/api/commands') 'POST' 'http://attacker.invalid' $commandBody
  Require ($guardStatus -eq 403) 'Cross-origin command was not rejected.'
  $offlineStatus = Read-ErrorStatus ($base + '/api/commands') 'POST' $base $commandBody
  Require ($offlineStatus -eq 503) 'Command without a game bridge did not return 503.'

  $socket = [System.Net.WebSockets.ClientWebSocket]::new()
  $socket.Options.SetRequestHeader('Origin', $base)
  $null = $socket.ConnectAsync([Uri]('ws://127.0.0.1:' + $uiPort + '/ws'), [Threading.CancellationToken]::None).GetAwaiter().GetResult()
  $buffer = [byte[]]::new(8192)
  $received = $socket.ReceiveAsync([ArraySegment[byte]]::new($buffer), [Threading.CancellationToken]::None).GetAwaiter().GetResult()
  $frame = [Text.Encoding]::UTF8.GetString($buffer, 0, $received.Count) | ConvertFrom-Json
  Require ($frame.type -eq 'snapshot') 'WebSocket did not send its initial snapshot.'
  $null = $socket.CloseAsync([System.Net.WebSockets.WebSocketCloseStatus]::NormalClosure, 'test', [Threading.CancellationToken]::None).GetAwaiter().GetResult()
  $socket.Dispose()

  Write-Output ('Node API/WebSocket reference: PASS; stations=' + $stations.Count + '; agencies=' + $catalog.agencies.Count + '; vehicles=' + $catalog.vehicles.Count)
}
finally {
  if ($server -and -not $server.HasExited) {
    Stop-Process -Id $server.Id -Force -ErrorAction SilentlyContinue
    $server.WaitForExit()
  }
  $env:LOCALAPPDATA = $oldLocalAppData
  $env:GTA_ROOT = $oldGameRoot
  $resolvedTemp = [IO.Path]::GetFullPath($tempRoot)
  $tempPrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
  if ($resolvedTemp.StartsWith($tempPrefix, [StringComparison]::OrdinalIgnoreCase) -and
      (Split-Path -Leaf $resolvedTemp).StartsWith('LSPDFRTabletNodeReference-', [StringComparison]::OrdinalIgnoreCase)) {
    Remove-Item -LiteralPath $resolvedTemp -Recurse -Force -ErrorAction SilentlyContinue
  }
}
