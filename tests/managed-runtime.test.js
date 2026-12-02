'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const http = require('node:http');
const { listenWithFallback } = require('../src/runtime-ports');
const { Pairing, pairingPage } = require('../src/managed-pairing');
const { qrRows } = require('../src/pairing-qr');

test('occupied port is skipped, occupied listener is never closed', async t => {
  const occupied = http.createServer(), second = http.createServer();
  t.after(() => { occupied.close(); second.close(); });
  await new Promise(resolve => occupied.listen(0, '127.0.0.1', resolve));
  const original = occupied.address().port;
  const actual = await listenWithFallback(second, original, '127.0.0.1', []);
  assert.notEqual(actual, original);
  assert.equal(occupied.listening, true);
  assert.equal(second.address().port, actual);
});

test('excluded ports and invalid preference are handled', async t => {
  const first = http.createServer();
  t.after(() => first.close());
  const actual = await listenWithFallback(first, -10, '127.0.0.1', [8787, 8788]);
  assert.ok(actual >= 8789 && actual <= 8806);
});

test('pairing code is single-use, persisted credentials survive restart, reset revokes them', t => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'police-tablet-test-'));
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  const options = { addresses: () => ['192.168.123.234'], now: () => 1700000000000 };
  const pairing = new Pairing(dir, options);
  const issue = pairing.issue(65535);
  assert.equal(issue.qr.length, 33);
  assert.equal(issue.urls.length, 1);
  const code = new URL(issue.urls[0]).searchParams.get('code');
  assert.equal(pairing.authorize(''), false);
  assert.equal(pairing.redeem('bad'), null);
  const cookie = pairing.redeem(code);
  assert.ok(cookie.includes('HttpOnly'));
  const header = cookie.split(';')[0];
  assert.equal(pairing.authorize(header), true);
  assert.equal(pairing.redeem(code), null);
  assert.ok(!fs.readFileSync(path.join(dir, 'paired-devices.json'), 'utf8').includes(header.split('=')[1]));
  const restart = new Pairing(dir, options);
  assert.equal(restart.authorize(header), true);
  restart.reset();
  assert.equal(restart.authorize(header), false);
  assert.equal(new Pairing(dir, options).authorize(header), false);
});

test('expired or replaced pairing code cannot be redeemed', t => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'police-tablet-test-'));
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  let now = 0;
  const pairing = new Pairing(dir, { addresses: () => ['10.0.0.12'], now: () => now });
  const code = new URL(pairing.issue(8787).urls[0]).searchParams.get('code');
  now += 120001;
  assert.equal(pairing.redeem(code), null);
  const replaced = new URL(pairing.issue(8787).urls[0]).searchParams.get('code');
  pairing.issue(8787);
  assert.equal(pairing.redeem(replaced), null);
});

test('QR has a fixed 33-module matrix and host pairing page works without an external service', () => {
  const url = 'http://192.168.123.234:65535/pair?code=0123456789abcdef0123456789abcdef';
  const qr = qrRows(url);
  assert.equal(qr.length, 33);
  assert.ok(qr.every(row => /^[01]{33}$/.test(row)));
  assert.equal(qr[0].slice(0, 7), '1111111');
  assert.ok(pairingPage({ qr, urls: [url], pairedDevices: 0 }).includes('viewBox="0 0 41 41"'));
  assert.throws(() => qrRows('a'.repeat(79)), RangeError);
});
