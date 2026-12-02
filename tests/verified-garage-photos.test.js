'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { buildFleet } = require('../src/fleet');

function catalog() {
  return {
    agencies: [{ id: 'lspd', name: 'Los Santos Police Department', shortName: 'LSPD' }],
    vehicles: [{
      id: 'centurionlspd', model: 'centurionlspd', spawnId: 'centurionlspd', agencyId: 'lspd',
      package: 'JMbearcat', source: 'DLC vehicles*.meta', categories: [], loadouts: [], liveries: [], extras: []
    }]
  };
}

test('a verified pack photo is shown after its source image is cached locally', t => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'police-garage-photo-'));
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  const photos = path.join(dir, 'garage-photos');
  fs.mkdirSync(photos);
  fs.writeFileSync(path.join(photos, 'jmbearcat-centurionlspd.webp'), 'verified test image');

  const vehicle = buildFleet(catalog(), dir).vehicles[0];
  assert.equal(vehicle.photoAvailable, true);
  assert.equal(vehicle.visual.state, 'approved');
  assert.equal(vehicle.photoUrl, '/garage-photos/jmbearcat-centurionlspd.webp');
  assert.match(vehicle.visual.source, /gta5-mods\.com/);
});

test('an explicit rejection still hides a verified source photo', t => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'police-garage-photo-'));
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  const photos = path.join(dir, 'garage-photos');
  fs.mkdirSync(photos);
  fs.writeFileSync(path.join(photos, 'jmbearcat-centurionlspd.webp'), 'verified test image');
  fs.writeFileSync(path.join(dir, 'garage-media-decisions.json'), JSON.stringify({ 'vehicle:lspd|centurionlspd': 'rejected' }));

  const vehicle = buildFleet(catalog(), dir).vehicles[0];
  assert.equal(vehicle.photoAvailable, false);
  assert.equal(vehicle.visual.state, 'missing');
});

test('a stale cached image is ignored when the exact agency livery was not verified', t => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'police-garage-photo-'));
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  const photos = path.join(dir, 'garage-photos');
  fs.mkdirSync(photos);
  fs.writeFileSync(path.join(photos, 'jmbearcat-centurionfib.webp'), 'wrong LSPD livery');
  const input = {
    agencies: [{ id: 'fib', name: 'FIB', shortName: 'FIB' }],
    vehicles: [{
      id: 'centurionfib', model: 'centurionfib', spawnId: 'centurionfib', agencyId: 'fib',
      package: 'JMbearcat', source: 'DLC vehicles*.meta', categories: [], loadouts: [], liveries: [], extras: []
    }]
  };

  const vehicle = buildFleet(input, dir).vehicles[0];
  assert.equal(vehicle.photoAvailable, false);
  assert.equal(vehicle.visual.state, 'missing');
});
