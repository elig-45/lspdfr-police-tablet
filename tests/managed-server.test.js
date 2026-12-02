'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { spawn } = require('node:child_process');
const { once } = require('node:events');
const { setTimeout: delay } = require('node:timers/promises');
const { WebSocket } = require('ws');
const { lanAddresses } = require('../src/managed-pairing');
const root = path.resolve(__dirname, '..');

test('managed HTTP, bridge and WebSocket retain the existing protocol after pairing', { timeout: 30000 }, async t => {
  const home = fs.mkdtempSync(path.join(os.tmpdir(), 'police-tablet-integration-'));
  const fakeGame = path.join(home, 'game');
  fs.mkdirSync(fakeGame);
  const app = path.join(home, 'LSPDFRMobileCommand');
  const child = spawn(process.execPath, [path.join(root, 'runtime-entry.js')], {
    cwd: root, env: { ...process.env, LOCALAPPDATA: home, GTA_ROOT: fakeGame, POLICE_TABLET_MANAGED: '1' }, stdio: ['pipe', 'pipe', 'pipe']
  });
  let diagnostics = '';
  child.stdout.on('data', data => { diagnostics += String(data); });
  child.stderr.on('data', data => { diagnostics += String(data); });
  t.after(async () => {
    if (child.exitCode === null && child.signalCode === null) {
      child.stdin.end();
      await Promise.race([once(child, 'exit'), delay(3000)]);
      if (child.exitCode === null && child.signalCode === null) child.kill();
    }
    fs.rmSync(home, { recursive: true, force: true });
  });
  let config;
  for (let i = 0; i < 100; i++) {
    try { config = JSON.parse(fs.readFileSync(path.join(app, 'config.json'), 'utf8')); break; } catch (_) {}
    if (child.exitCode !== null) break;
    await delay(100);
  }
  assert.ok(config, diagnostics);
  assert.equal(path.resolve(config.gamePath), fakeGame);
  const bridge = `http://127.0.0.1:${config.bridgePort}`;
  const local = `http://127.0.0.1:${config.uiPort}`;
  const headers = { Authorization: `Bearer ${config.localBridgeSecret}`, 'X-LSPDFR-Bridge-Source': 'rage' };
  assert.equal((await fetch(bridge + '/health')).status, 401);
  assert.equal((await fetch(bridge + '/health', { headers })).status, 200);
  assert.equal((await fetch(local + '/tablet/index.html')).status, 200);
  const game = { readyForCommands: true, gameSession: 'test', onDuty: false, manualVehicleSpawn: true };
  const report = await fetch(bridge + '/state', { method: 'POST', headers: { ...headers, 'Content-Type': 'application/json' }, body: JSON.stringify(game) });
  assert.equal(report.status, 200);
  const state = await (await fetch(local + '/api/status')).json();
  assert.equal(state.gameConnected, true);
  assert.equal(state.bridgeSource, 'rage');
  const addr = lanAddresses()[0];
  if (!addr) { t.diagnostic('No private LAN IPv4: LAN-specific pairing check skipped.'); return; }
  const lan = `http://${addr}:${config.uiPort}`;
  assert.equal((await fetch(lan + '/api/status')).status, 401);
  const issue = await (await fetch(bridge + '/pairing', { headers })).json();
  assert.ok(issue.urls.length);
  const redemption = await fetch(issue.urls[0], { redirect: 'manual' });
  assert.equal(redemption.status, 303);
  const cookie = redemption.headers.get('set-cookie').split(';')[0];
  assert.equal((await fetch(lan + '/api/status', { headers: { Cookie: cookie } })).status, 200);
  assert.equal((await fetch(issue.urls[0], { redirect: 'manual' })).status, 401);
  const socket = new WebSocket(`ws://${addr}:${config.uiPort}/ws`, { headers: { Origin: lan, Cookie: cookie } });
  t.after(() => socket.terminate());
  const [message] = await once(socket, 'message');
  assert.equal(JSON.parse(String(message)).type, 'snapshot');
  await fetch(bridge + '/state', { method: 'POST', headers: { ...headers, 'Content-Type': 'application/json' }, body: JSON.stringify(game) });
  const command = await fetch(lan + '/api/commands', { method: 'POST', headers: { Cookie: cookie, Origin: lan, 'Content-Type': 'application/json' }, body: JSON.stringify({ action: 'vehicle.repair' }) });
  assert.equal(command.status, 202);
  const polled = await (await fetch(bridge + '/poll', { headers })).json();
  assert.equal(polled.command.action, 'vehicle.repair');
  const reset = await fetch(bridge + '/pairing/reset', { method: 'POST', headers });
  assert.equal(reset.status, 200);
  assert.equal((await fetch(lan + '/api/status', { headers: { Cookie: cookie } })).status, 401);
  socket.terminate();
});
