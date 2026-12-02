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

test('native HUD emblems must match both configured texture fields before overriding bundled fallback', t => {
  const { scan } = require('../src/catalog');
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'police-native-emblem-'));
  t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  const game = path.join(root, 'game'), data = path.join(root, 'data');
  fs.mkdirSync(path.join(game, 'lspdfr', 'data'), { recursive: true });
  fs.mkdirSync(path.join(data, 'emblems'), { recursive: true });
  fs.writeFileSync(path.join(game, 'lspdfr', 'data', 'agency.xml'),
    '<Agencies><Agency><Name>LSPD</Name><ScriptName>lspd</ScriptName><TextureDictionary>hud_dict</TextureDictionary><TextureName>police_logo</TextureName></Agency></Agencies>');
  fs.writeFileSync(path.join(data, 'emblems', 'lspd.webp'), 'native image');
  const manifest = path.join(data, 'emblems', 'manifest.json');
  const writeManifest = textureName => fs.writeFileSync(manifest, JSON.stringify({ schema: 2, gamePath: game,
    entries: [{ agencyId: 'lspd', dictionary: 'hud_dict', textureName, file: 'lspd.webp' }] }));
  const visual = () => buildFleet(scan(game, data), data).agencies[0].visual;
  writeManifest('other_logo');
  assert.equal(visual().credit, 'Écusson fourni');
  writeManifest('police_logo');
  assert.deepEqual(visual(), { state: 'approved', image: '/emblems/lspd.webp', credit: 'Texture LSPDFR locale' });
});
