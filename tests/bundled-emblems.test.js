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

test('native texture references accept GTA resource names with plus signs and reject path segments', () => {
  const { nativeEmblemReference } = require('../src/catalog');
  assert.deepEqual(nativeEmblemReference({ emblemDictionary: 'v_33_cur_of3_deta001+hidr', emblemTextureName: 'dm_iaa_01' }),
    { dictionary: 'v_33_cur_of3_deta001+hidr', textureName: 'dm_iaa_01' });
  assert.equal(nativeEmblemReference({ emblemDictionary: '../outside', emblemTextureName: 'badge' }), null);
  assert.equal(nativeEmblemReference({ emblemDictionary: 'dict', emblemTextureName: '..' }), null);
});

test('native texture extraction selects only the exact dictionary and texture inside this game folder', t => {
  const fs = require('node:fs');
  const os = require('node:os');
  const path = require('node:path');
  const { exactTextureCandidates } = require('../tools/build-agency-emblems');
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'police-native-texture-'));
  t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  const game = path.join(root, 'game');
  const archive = path.join(game, 'update.rpf');
  const other = path.join(root, 'other.rpf');
  fs.mkdirSync(game, { recursive: true });
  fs.writeFileSync(archive, '');
  fs.writeFileSync(other, '');
  const reference = { dictionary: 's_m_y_hwaycop_01', textureName: 'decl_diff_001_a_uni' };
  const entries = [
    { id: 1, key: 'update.rpf//models/s_m_y_hwaycop_01.ytd#decl_diff_001_a_uni', archive: { path: archive } },
    { id: 2, key: 'update.rpf//models/s_m_y_hwaycop_01.ytd#another_texture', archive: { path: archive } },
    { id: 3, key: 'update.rpf//models/other.ytd#decl_diff_001_a_uni', archive: { path: archive } },
    { id: 4, key: 'outside/s_m_y_hwaycop_01.ytd#decl_diff_001_a_uni', archive: { path: other } },
    { id: 5, key: 'update.rpf//models/s_m_y_hwaycop_01.ydd#decl_diff_001_a_uni', archive: { path: archive } }
  ];
  assert.deepEqual(exactTextureCandidates(entries, game, reference).map(entry => entry.id), [1, 5]);
});

test('a native texture atlas is retained as source metadata while the matching versioned SASPA crest is displayed', t => {
  const { scan } = require('../src/catalog');
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'police-atlas-emblem-'));
  t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  const game = path.join(root, 'game'), data = path.join(root, 'data');
  fs.mkdirSync(path.join(game, 'lspdfr', 'data'), { recursive: true });
  fs.mkdirSync(path.join(data, 'emblems'), { recursive: true });
  fs.writeFileSync(path.join(game, 'lspdfr', 'data', 'agency.xml'),
    '<Agencies><Agency><Name>San Andreas State Prison Authority</Name><ShortName>SASPA</ShortName><ScriptName>saspa</ScriptName><TextureDictionary>dia_security</TextureDictionary><TextureName>dia_security</TextureName></Agency></Agencies>');
  fs.writeFileSync(path.join(data, 'emblems', 'saspa.webp'), 'native texture atlas');
  fs.writeFileSync(path.join(data, 'emblems', 'manifest.json'), JSON.stringify({ schema: 2, gamePath: game,
    entries: [{ agencyId: 'saspa', dictionary: 'dia_security', textureName: 'dia_security', file: 'saspa.webp' }] }));
  const agency = buildFleet(scan(game, data), data).agencies[0];
  assert.equal(agency.visual.image, '/garage-emblems/saspa.webp');
  assert.equal(agency.visual.credit, 'Écusson fourni');
});
