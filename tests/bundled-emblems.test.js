'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { buildFleet, resolveAgencyEmblem } = require('../src/fleet');

test('versioned emblems load with an empty user profile and take precedence over legacy imports', t => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'police-emblem-'));
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  const emblem = resolveAgencyEmblem('lspd', dir);
  assert.equal(emblem.bundled, true);
  assert.ok(fs.statSync(emblem.file).size > 0);
  const local = path.join(dir, 'garage-emblems');
  fs.mkdirSync(local);
  fs.writeFileSync(path.join(local, 'lspd.webp'), 'old import');
  assert.equal(resolveAgencyEmblem('lspd', dir).file, emblem.file);
  const fleet = buildFleet({ agencies: [{ id: 'lspd', name: 'LSPD' }], vehicles: [] }, dir);
  assert.deepEqual(fleet.agencies[0].visual, { state: 'approved', image: '/garage-emblems/lspd.webp', credit: 'Écusson fourni' });
});

test('legacy imports remain readable, missing and invalid ids do not resolve', t => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'police-emblem-'));
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  const local = path.join(dir, 'garage-emblems');
  fs.mkdirSync(local);
  const file = path.join(local, 'legacy-test-agency.webp');
  fs.writeFileSync(file, 'old import');
  assert.deepEqual(resolveAgencyEmblem('legacy-test-agency', dir), { file, bundled: false });
  assert.equal(resolveAgencyEmblem('nonexistent-test-agency', dir), null);
  assert.equal(resolveAgencyEmblem('../lspd', dir), null);
});
