'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { buildFleet } = require('../src/fleet');
const vanillaEmergency = require('../data/vanilla-emergency-vehicles.json');

test('garage keeps agency fleets and all verified vanilla emergency models only', t => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'police-emergency-fleet-'));
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));

  const fleet = buildFleet({
    agencies: [{ id: 'lspd', name: 'Los Santos Police Department', shortName: 'LSPD' }],
    vehicles: [
      { id: 'lspd|police', model: 'police', spawnId: 'police', agencyId: 'lspd', source: 'lspdfr/data/agency.xml', categories: ['patrol'], loadouts: [], liveries: [], extras: [] },
      { id: 'civilian|adder', model: 'adder', spawnId: 'adder', agencyId: null, package: 'unknown_test_pack', source: 'DLC vehicles*.meta', categories: ['patrol'], loadouts: [], liveries: [], extras: [] },
      { id: 'unknown|polbuffalo', model: 'polbuffalo', spawnId: 'polbuffalo', agencyId: null, package: 'unknown_test_pack', source: 'DLC vehicles*.meta', categories: ['patrol'], loadouts: [], liveries: [], extras: [] }
    ]
  }, dir);

  const models = new Set(fleet.vehicles.map(vehicle => vehicle.spawnId.toLowerCase()));
  for (const model of vanillaEmergency.models) assert.ok(models.has(model), `Missing vanilla emergency model ${model}`);
  assert.equal(fleet.vehicles.length, vanillaEmergency.models.length);
  assert.ok(fleet.vehicles.every(vehicle => vehicle.agencyId), 'The public catalog must not expose unassigned civilian vehicles.');
  assert.equal(models.has('adder'), false);
  assert.equal(fleet.vehicles.find(vehicle => vehicle.spawnId === 'lguard').agencyId, 'lslg_ems');
  assert.equal(fleet.vehicles.find(vehicle => vehicle.spawnId === 'polbuffalo').agencyId, 'gtav_emergency');
  assert.ok(fleet.agencies.some(agency => agency.id === 'gtav_emergency'));
});
