'use strict';

const crypto = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { execFile } = require('node:child_process');
const { promisify } = require('node:util');
const catalogScanner = require('../src/catalog');

const execFileAsync = promisify(execFile);
const APP_NAME = 'LSPDFRMobileCommand';
const APP_HOME = path.join(process.env.LOCALAPPDATA || path.join(os.homedir(), 'AppData', 'Local'), APP_NAME);
const DATA_DIR = path.join(APP_HOME, 'data');
const PROJECT_DIR = path.resolve(__dirname, '..');
const RAGE = path.join(PROJECT_DIR, 'tools', 'rage.exe');
const RAGE_CATALOG = path.join(DATA_DIR, 'rage-catalog', 'catalog.sqlite');
const KEY_CACHE = path.join(APP_HOME, 'rage-cli-key-cache');
let KEY_DIR = '';
const CACHE_ROOT = path.join(DATA_DIR, 'work', 'vehicle-preview-cache');
const PREVIEW_ROOT = path.join(DATA_DIR, 'previews');
const GAME_PATH = resolveGamePath();

function resolveGamePath() {
  if (process.env.GTA_ROOT) return path.resolve(process.env.GTA_ROOT);
  try {
    const config = JSON.parse(fs.readFileSync(path.join(APP_HOME, 'config.json'), 'utf8'));
    if (config.gamePath) return path.resolve(config.gamePath);
  } catch (_) {}
  return 'D:\\Jeux\\Epic Games\\GTAV';
}

function safeId(value) {
  return String(value || '').toLowerCase().replace(/[^a-z0-9_-]+/g, '-').replace(/^-+|-+$/g, '') || 'unknown';
}

function hash(value) {
  return crypto.createHash('sha256').update(String(value)).digest('hex').slice(0, 20);
}

function findFiles(root, expression, depthLimit = 8) {
  const found = [];
  const stack = [{ directory: root, depth: 0 }];
  while (stack.length) {
    const current = stack.pop();
    let entries;
    try { entries = fs.readdirSync(current.directory, { withFileTypes: true }); } catch (_) { continue; }
    for (const entry of entries) {
      const full = path.join(current.directory, entry.name);
      if (entry.isFile() && expression.test(entry.name)) found.push(full);
      else if (entry.isDirectory() && current.depth < depthLimit) stack.push({ directory: full, depth: current.depth + 1 });
    }
  }
  return found;
}

function findKeyDirectory(root) {
  const stack = [root];
  while (stack.length) {
    const directory = stack.pop();
    try {
      if (fs.existsSync(path.join(directory, 'gtav_aes_key.dat'))) return directory;
      for (const entry of fs.readdirSync(directory, { withFileTypes: true })) {
        if (entry.isDirectory()) stack.push(path.join(directory, entry.name));
      }
    } catch (_) {}
  }
  throw new Error('Clés RAGE absentes du cache local. Relance le prévol pour les extraire.');
}

async function rage(args, timeout = 180000) {
  const result = await execFileAsync(RAGE, args, {
    env: Object.assign({}, process.env, {
      GTAV_PATH: GAME_PATH,
      RAGE_KEYS_CACHE: KEY_CACHE,
      RAGE_CATALOG,
      RAGE_NO_UPDATE_CHECK: '1'
    }),
    windowsHide: true,
    timeout,
    maxBuffer: 64 * 1024 * 1024
  });
  return { stdout: result.stdout || '', stderr: result.stderr || '' };
}

function parseJson(output, label) {
  const start = output.indexOf('{');
  if (start < 0) throw new Error(label + ' n’a renvoyé aucun JSON.');
  return JSON.parse(output.slice(start));
}

function sourceFingerprint(entry) {
  const archive = entry && entry.archive && entry.archive.path;
  if (!archive) return entry.key || String(entry.id);
  try {
    const stat = fs.statSync(archive);
    return [entry.key || entry.id, archive.toLowerCase(), stat.size, stat.mtimeMs].join('|');
  } catch (_) {
    return [entry.key || entry.id, archive.toLowerCase()].join('|');
  }
}

function archiveFingerprint(entry, key) {
  const archive = entry && entry.archive && entry.archive.path;
  if (!archive) return key;
  try {
    const stat = fs.statSync(archive);
    return [archive.toLowerCase(), stat.size, stat.mtimeMs, key].join('|');
  } catch (_) {
    return [archive.toLowerCase(), key].join('|');
  }
}

function isLiveryNotice(value) {
  const text = String(value || '').toLowerCase().replace(/^warning:\s*/, '');
  return /no colour combination of .* in carvariations allows livery/.test(text) ||
    /references no \*_sign_1 texture; it has no liveries to swap/.test(text) ||
    /carvariations lists no liveries for /.test(text);
}

function isInformationalRenderNotice(value) {
  const text = String(value || '').toLowerCase().replace(/^warning:\s*/, '');
  return isLiveryNotice(text) ||
    /could not update .*'s plate; it was left unchanged: vehicle plate texture 'plate01' is missing/.test(text);
}

function containerKey(entry) {
  const resourceKey = String(entry.key || '').split('#')[0];
  const separator = resourceKey.lastIndexOf('//');
  return separator < 0 ? '' : resourceKey.slice(0, separator);
}

function exactModelEntry(search, model) {
  const expected = String(model).toLowerCase() + '.yft';
  const matches = (search.results || []).filter(entry => {
    const resource = String(entry.key || '').split('#')[0];
    return path.posix.basename(resource).toLowerCase() === expected;
  });
  matches.sort((a, b) => Number(!!b.winner) - Number(!!a.winner));
  return matches[0] || null;
}

async function search(kind, term) {
  const result = await rage([
    'catalog', 'search', '--kind', kind, term,
    '--db', RAGE_CATALOG, '--keys', KEY_DIR, '--json', '--no-update-check'
  ], 120000);
  return parseJson(result.stdout, 'Recherche ' + kind + '/' + term);
}

async function getArchive(entry) {
  const key = containerKey(entry);
  if (!key) throw new Error('Archive RPF introuvable pour ' + entry.key);
  const output = path.join(CACHE_ROOT, 'archives', hash(archiveFingerprint(entry, key)));
  const existing = findFiles(output, /\.rpf$/i);
  if (existing.length) return existing[0];
  fs.mkdirSync(output, { recursive: true });
  await rage(['catalog', 'get', String(entry.id), '--db', RAGE_CATALOG, '--keys', KEY_DIR, '--output', output, '--rpf', '--no-update-check']);
  const extracted = findFiles(output, /\.rpf$/i);
  if (!extracted.length) throw new Error('RAGE CLI n’a pas extrait le RPF de ' + entry.key);
  return extracted[0];
}

async function findTextureDictionary(textureName, modelEntry) {
  const result = await search('texture', textureName);
  const needle = '#' + String(textureName).toLowerCase();
  const modelPack = String(modelEntry.archive && modelEntry.archive.dlc_pack || '').toLowerCase();
  const candidates = (result.results || []).filter(entry => {
    const key = String(entry.key || '').toLowerCase();
    return key.includes('.ytd#') && key.endsWith(needle);
  });
  candidates.sort((a, b) => {
    const sameA = modelPack && String(a.archive && a.archive.dlc_pack || '').toLowerCase() === modelPack ? 1 : 0;
    const sameB = modelPack && String(b.archive && b.archive.dlc_pack || '').toLowerCase() === modelPack ? 1 : 0;
    return sameB - sameA || Number(!!b.winner) - Number(!!a.winner);
  });
  return candidates[0] || null;
}

async function getTextureDictionary(entry) {
  const output = path.join(CACHE_ROOT, 'textures', hash(sourceFingerprint(entry) + '|' + entry.key));
  const existing = findFiles(output, /\.ytd$/i);
  if (existing.length) return existing[0];
  fs.mkdirSync(output, { recursive: true });
  await rage(['catalog', 'get', String(entry.id), '--db', RAGE_CATALOG, '--keys', KEY_DIR, '--output', output, '--no-update-check']);
  const extracted = findFiles(output, /\.ytd$/i);
  if (!extracted.length) throw new Error('Dictionnaire de textures absent après extraction: ' + entry.key);
  return extracted[0];
}

async function render(modelEntry, archivePath, modelFile, livery, dictionaries, outputDir) {
  fs.mkdirSync(outputDir, { recursive: true });
  const args = [
    'screenshot', archivePath, modelFile,
    '--keys', KEY_DIR,
    '--output', outputDir,
    '--size', '1200x900',
    '--views', 'iso',
    '--background', '#252a30',
    '--format', 'webp',
    '--json'
  ];
  if (Number.isInteger(livery)) args.push('--livery', String(livery));
  for (const dictionary of dictionaries) args.push('--ytd', dictionary);
  const result = await rage(args, 180000);
  const report = parseJson(result.stdout, 'Rendu de ' + modelFile);
  const entry = report.entries && report.entries[0];
  if (!entry || !entry.images || !entry.images.length) throw new Error('Aucun rendu pour ' + modelFile);
  return {
    report,
    entry,
    imagePath: entry.images[0].path,
    stderr: result.stderr.trim()
  };
}

async function buildPreview(vehicle, total, index, searchCache, textureCache) {
  const model = String(vehicle.spawnId || vehicle.model || '').trim();
  const modelSearch = searchCache.has(model.toLowerCase())
    ? searchCache.get(model.toLowerCase())
    : await search('yft', model);
  searchCache.set(model.toLowerCase(), modelSearch);
  const modelEntry = exactModelEntry(modelSearch, model);
  if (!modelEntry) return { id: vehicle.id, model, status: 'unavailable', reason: 'YFT exact introuvable dans l’index RAGE.' };

  const archivePath = await getArchive(modelEntry);
  const modelFile = String(modelEntry.inner_path || '').split('/').pop() || path.posix.basename(String(modelEntry.key).split('#')[0]);
  let livery = Array.isArray(vehicle.liveries) && Number.isInteger(vehicle.liveries[0]) ? vehicle.liveries[0] : null;
  const dictionaries = [];
  let latest;
  let previousMissing = '';
  let pass = 0;

  for (;;) {
    process.stdout.write('[' + index + '/' + total + '] ' + model + (pass ? ' · textures ' + pass : '') + '\n');
    const renderDir = path.join(CACHE_ROOT, 'renders', hash(vehicle.id + '|' + pass + '|' + Date.now()));
    latest = await render(modelEntry, archivePath, modelFile, livery, dictionaries, renderDir);
    const renderWarnings = (latest.report.warnings || []).concat(latest.stderr ? [latest.stderr] : []);
    if (livery !== null && renderWarnings.some(isLiveryNotice)) {
      livery = null;
      process.stdout.write('  livrée non déclarée par carvariations; rendu standard relancé\n');
      continue;
    }
    const missing = (latest.entry.missing_textures || []).filter(Boolean);
    if (!missing.length) break;
    const signature = missing.slice().sort().join('|');
    if (signature === previousMissing) break;
    previousMissing = signature;
    let added = 0;
    for (const textureName of missing) {
      const textureKey = textureName.toLowerCase();
      let dictionaryPath = textureCache.get(textureKey);
      if (!dictionaryPath) {
        const textureEntry = await findTextureDictionary(textureName, modelEntry);
        if (!textureEntry) continue;
        try {
          dictionaryPath = await getTextureDictionary(textureEntry);
          textureCache.set(textureKey, dictionaryPath);
        } catch (error) {
          process.stdout.write('  texture ignorée ' + textureName + ': ' + error.message + '\n');
          continue;
        }
      }
      if (!dictionaries.includes(dictionaryPath)) {
        dictionaries.push(dictionaryPath);
        added++;
      }
    }
    if (!added) break;
    pass++;
  }

  const missing = (latest.entry.missing_textures || []).filter(Boolean);
  const notices = (latest.report.warnings || []).concat(latest.stderr ? [latest.stderr] : []);
  const warnings = notices.filter(value => !isInformationalRenderNotice(value));
  if (missing.length || warnings.length || !fs.existsSync(latest.imagePath)) {
    return { id: vehicle.id, model, status: 'incomplete', missingTextures: missing, warnings };
  }

  const agency = safeId(vehicle.agencyId);
  const safeModel = safeId(model);
  const targetDir = path.join(PREVIEW_ROOT, agency);
  fs.mkdirSync(targetDir, { recursive: true });
  const target = path.join(targetDir, safeModel + '.webp');
  fs.copyFileSync(latest.imagePath, target);
  return {
    id: vehicle.id,
    model,
    agencyId: vehicle.agencyId,
    status: 'ready',
    sourceKey: modelEntry.key,
    livery,
    notices: notices.filter(isInformationalRenderNotice),
    path: path.relative(DATA_DIR, target).split(path.sep).join('/')
  };
}

async function main() {
  if (!fs.existsSync(RAGE)) throw new Error('tools/rage.exe est absent.');
  if (!fs.existsSync(path.join(GAME_PATH, 'GTA5.exe'))) throw new Error('GTA5.exe introuvable dans ' + GAME_PATH);
  fs.mkdirSync(DATA_DIR, { recursive: true });
  fs.mkdirSync(KEY_CACHE, { recursive: true });
  KEY_DIR = findKeyDirectory(KEY_CACHE);
  fs.mkdirSync(CACHE_ROOT, { recursive: true });
  fs.mkdirSync(PREVIEW_ROOT, { recursive: true });

  process.stdout.write('Lecture des véhicules installés (lecture seule)…\n');
  const catalog = await catalogScanner.scanInstalled(GAME_PATH, DATA_DIR);
  const unique = new Map();
  for (const vehicle of catalog.vehicles || []) unique.set(vehicle.id, vehicle);
  const vehicles = Array.from(unique.values());
  process.stdout.write('Mise à jour de l’index local RAGE (archives GTA en lecture seule)…\n');
  const report = path.join(DATA_DIR, 'rage-catalog', 'catalog-report.json');
  fs.mkdirSync(path.dirname(RAGE_CATALOG), { recursive: true });
  await rage([
    'catalog', 'build', '--game', GAME_PATH, '--keys', KEY_DIR,
    '--db', RAGE_CATALOG, '--report', report,
    '--scope', 'base,update,dlc', '--jobs', '4', '--no-update-check'
  ], 45 * 60 * 1000);

  const searchCache = new Map();
  const textureCache = new Map();
  const outcomes = [];
  for (let index = 0; index < vehicles.length; index++) {
    const vehicle = vehicles[index];
    try {
      outcomes.push(await buildPreview(vehicle, vehicles.length, index + 1, searchCache, textureCache));
    } catch (error) {
      process.stdout.write('  échec ' + (vehicle.spawnId || vehicle.model) + ': ' + error.message + '\n');
      outcomes.push({ id: vehicle.id, model: vehicle.model, status: 'failed', reason: error.message });
    }
  }

  const manifest = {
    gamePath: path.resolve(GAME_PATH),
    generatedAt: new Date().toISOString(),
    source: 'Modèles YFT et textures présents dans l’installation locale GTA V',
    vehicleCount: vehicles.length,
    readyCount: outcomes.filter(item => item.status === 'ready').length,
    outcomes
  };
  fs.writeFileSync(path.join(PREVIEW_ROOT, 'manifest.json'), JSON.stringify(manifest, null, 2), 'utf8');
  process.stdout.write('Aperçus prêts: ' + manifest.readyCount + '/' + manifest.vehicleCount + '. Détails: ' + path.join(PREVIEW_ROOT, 'manifest.json') + '\n');
  if (manifest.readyCount < manifest.vehicleCount) process.exitCode = 2;
}

main().catch(error => {
  process.stderr.write('Génération arrêtée: ' + error.message + '\n');
  process.exitCode = 1;
});
