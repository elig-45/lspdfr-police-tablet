'use strict';

const { execFile } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { promisify } = require('node:util');
const sharp = require('sharp');
const catalog = require('../src/catalog');
const { assertOpenIVNotEditing } = require('../src/openiv-safety');

const execFileAsync = promisify(execFile);
const PROJECT_DIR = path.resolve(__dirname, '..');
const APP_HOME = path.join(process.env.LOCALAPPDATA || path.join(os.homedir(), 'AppData', 'Local'), 'LSPDFRMobileCommand');
const DATA_DIR = path.join(APP_HOME, 'data');
const EMBLEM_DIR = path.join(DATA_DIR, 'emblems');
const BOUNDSAFE = path.resolve(DATA_DIR) + path.sep;

function gameRoot() {
  if (process.env.GTA_ROOT) return path.resolve(process.env.GTA_ROOT);
  try {
    const config = JSON.parse(fs.readFileSync(path.join(APP_HOME, 'config.json'), 'utf8'));
    if (config.gamePath) return path.resolve(config.gamePath);
  } catch (_) {}
  return 'D:\\Jeux\\Epic Games\\GTAV';
}

function findFile(root, filename) {
  const stack = [root];
  while (stack.length) {
    const directory = stack.pop();
    let entries;
    try { entries = fs.readdirSync(directory, { withFileTypes: true }); } catch (_) { continue; }
    for (const entry of entries) {
      const full = path.join(directory, entry.name);
      if (entry.isFile() && entry.name.toLowerCase() === filename.toLowerCase()) return full;
      if (entry.isDirectory()) stack.push(full);
    }
  }
  return null;
}

function exactTextureCandidates(entries, gamePath, ref) {
  return entries.filter(entry => {
    const resource = String(entry.key || '').replace(/\\/g, '/').toLowerCase();
    const archive = entry.archive && entry.archive.path;
    if (!archive || !fs.existsSync(archive)) return false;
    const relative = path.relative(gamePath, path.resolve(archive));
    if (relative === '..' || relative.startsWith('..' + path.sep) || path.isAbsolute(relative)) return false;
    const source = path.posix.basename(resource).split('#');
    const extension = path.posix.extname(source[0]);
    const basename = path.posix.basename(source[0], extension);
    return source.length === 2 && ['.ytd', '.ydd', '.ydr', '.yft'].includes(extension) &&
      basename === ref.dictionary && source[1] === ref.textureName;
  });
}

async function rage(rageExe, gamePath, keyCache, args) {
  return execFileAsync(rageExe, args, {
    cwd: PROJECT_DIR,
    env: Object.assign({}, process.env, {
      GTAV_PATH: gamePath,
      RAGE_KEYS_CACHE: keyCache,
      RAGE_NO_UPDATE_CHECK: '1'
    }),
    windowsHide: true,
    timeout: 180000,
    maxBuffer: 8 * 1024 * 1024
  });
}

async function exportTexture(rageExe, gamePath, keyCache, scaleformArchive, workRoot, ref, scaleformSourceArchive) {
  const output = path.join(workRoot, 'textures', ref.dictionary, ref.textureName);
  fs.mkdirSync(output, { recursive: true });
  if (scaleformArchive) {
    try {
      await rage(rageExe, gamePath, keyCache, [
        'textures', scaleformArchive, ref.dictionary + '.ytd', '--output', output, '--format', 'webp', '--no-update-check'
      ]);
      const file = findFile(output, ref.textureName + '.webp');
      if (file) return {
        imagePath: file,
        resourceKey: 'x64/data/cdimages/scaleform_generic.rpf//' + ref.dictionary + '.ytd#' + ref.textureName,
        archive: scaleformSourceArchive || 'scaleform_generic.rpf',
        itemId: null
      };
    } catch (_) {}
  }
  // Existing vehicle-preview index: exact dictionary + texture only. Never index the whole game here.
  const db = path.join(DATA_DIR, 'rage-catalog', 'catalog.sqlite');
  const key = findFile(keyCache, 'gtav_aes_key.dat');
  if (!key || !fs.existsSync(db)) return null;
  const keys = path.dirname(key);
  const queries = [[ref.dictionary, ref.textureName], [ref.textureName]];
  let candidates = [];
  for (const terms of queries) {
    let search;
    try {
      search = await rage(rageExe, gamePath, keyCache, [
        'catalog', 'search', '--kind', 'texture', ...terms,
        '--db', db, '--keys', keys, '--json', '--limit', '20000', '--no-update-check'
      ]);
    } catch (error) {
      if (terms.length === 1) throw error;
      continue;
    }
    const start = search.stdout.indexOf('{');
    if (start < 0) continue;
    const results = JSON.parse(search.stdout.slice(start)).results || [];
    candidates = exactTextureCandidates(results, gamePath, ref);
    if (candidates.length) break;
  }
  const selected = candidates.find(entry => entry.winner === true) || (candidates.length === 1 ? candidates[0] : null);
  if (!selected) return null;
  const resourceKey = String(selected.key || '').replace(/\\/g, '/');
  const sourcePart = resourceKey.split('#')[0];
  const extension = path.posix.extname(sourcePart);
  const resourceName = path.posix.basename(sourcePart);
  if (path.posix.basename(resourceName, extension).toLowerCase() !== ref.dictionary) return null;
  const indexed = path.join(workRoot, 'indexed', ref.dictionary, ref.textureName);
  fs.mkdirSync(indexed, { recursive: true });
  await rage(rageExe, gamePath, keyCache, ['catalog', 'get', String(selected.id), '--db', db, '--keys', keys, '--output', indexed, '--no-update-check']);
  const dictionary = findFile(indexed, resourceName);
  if (!dictionary) return null;
  await rage(rageExe, gamePath, keyCache, ['textures', dictionary, '--output', output, '--format', 'webp', '--no-update-check']);
  const imagePath = findFile(output, ref.textureName + '.webp');
  return imagePath ? { imagePath, resourceKey, archive: selected.archive.path, itemId: selected.id } : null;
}

async function main() {
  await assertOpenIVNotEditing();
  const gamePath = gameRoot();
  const agencyFile = path.join(gamePath, 'lspdfr', 'data', 'agency.xml');
  const updateRpf = [path.join(gamePath, 'mods', 'update', 'update.rpf'), path.join(gamePath, 'update', 'update.rpf')].find(file => fs.existsSync(file));
  const rageExe = path.join(PROJECT_DIR, 'tools', 'rage.exe');
  const keyCache = path.join(APP_HOME, 'rage-cli-key-cache');
  if (!fs.existsSync(agencyFile)) throw new Error('agency.xml introuvable; le catalogue reste utilisable sans écussons extraits.');
  if (!fs.existsSync(rageExe)) throw new Error('RAGE CLI absent du projet.');

  const parsed = catalog.scan(gamePath, DATA_DIR);
  const workRoot = path.join(DATA_DIR, 'work', 'emblems-' + Date.now() + '-' + process.pid);
  const scaleformOutput = path.join(workRoot, 'scaleform');
  fs.mkdirSync(scaleformOutput, { recursive: true });
  fs.mkdirSync(keyCache, { recursive: true });
  fs.mkdirSync(EMBLEM_DIR, { recursive: true });

  const entries = [];
  const warnings = [];
  try {
    let scaleformArchive = null;
    if (updateRpf) {
      try {
        await rage(rageExe, gamePath, keyCache, ['extract', updateRpf, 'x64/data/cdimages/scaleform_generic.rpf', '-o', scaleformOutput, '--no-update-check']);
        scaleformArchive = findFile(scaleformOutput, 'scaleform_generic.rpf');
      } catch (error) { warnings.push('scaleform_generic: ' + error.message); }
    }

    const exportedTextures = new Map();
    for (const agency of parsed.agencies) {
      const ref = catalog.nativeEmblemReference(agency);
      if (!ref) continue;
      try {
        const key = ref.dictionary + '#' + ref.textureName;
        if (!exportedTextures.has(key)) exportedTextures.set(key,
          await exportTexture(rageExe, gamePath, keyCache, scaleformArchive, workRoot, ref, updateRpf));
        const exported = exportedTextures.get(key);
        const imagePath = exported && exported.imagePath;
        if (!imagePath || !fs.existsSync(imagePath)) throw new Error('image source absente');
        const imageBuffer = fs.readFileSync(imagePath);
        const metadata = await sharp(imageBuffer).metadata();
        if (!metadata.width || !metadata.height || metadata.width > 2048 || metadata.height > 2048) throw new Error('dimensions d’image invalides');
        const outputName = agency.id.replace(/[^a-z0-9_-]/gi, '_') + '.webp';
        const outputPath = path.join(EMBLEM_DIR, outputName);
        fs.writeFileSync(outputPath, imageBuffer);
        entries.push({ agencyId: agency.id, agencyName: agency.name, dictionary: ref.dictionary,
          textureName: ref.textureName, resourceKey: exported.resourceKey, archive: exported.archive,
          itemId: exported.itemId, file: outputName });
      } catch (error) {
        warnings.push(agency.id + ': ' + error.message);
      }
    }

    const manifestPath = path.join(EMBLEM_DIR, 'manifest.json');
    // Do not delete older cache files; only exact verified exports are advertised.
    const temporary = manifestPath + '.' + process.pid + '.tmp';
    fs.writeFileSync(temporary, JSON.stringify({
      schema: 2,
      gamePath,
      generatedAt: new Date().toISOString(),
      source: 'Textures et modèles GTA V Legacy locaux; aucun visuel générique ni image synthétique.',
      entries,
      warnings
    }, null, 2), 'utf8');
    fs.renameSync(temporary, manifestPath);

    process.stdout.write('Écussons locaux exportés: ' + entries.length + '/' + parsed.agencies.length + '\n');
    for (const warning of warnings) process.stdout.write('Avertissement: ' + warning + '\n');
    const withoutAssets = parsed.agencies.filter(agency => !entries.some(entry => entry.agencyId === agency.id));
    if (withoutAssets.length) process.stdout.write('Agences sans écusson vérifié: ' + withoutAssets.map(agency => agency.shortName).join(', ') + '\n');
  } finally {
    const target = path.resolve(workRoot);
    if (target.startsWith(BOUNDSAFE) && fs.existsSync(target)) {
      try { fs.rmSync(target, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 }); }
      catch (error) { process.stderr.write('Fichiers temporaires conservés pour cause de verrou Windows: ' + error.message + '\n'); }
    }
  }
}

if (require.main === module) {
  main().catch(error => {
    process.stderr.write('Échec export des écussons locaux: ' + (error.stack || error.message) + '\n');
    process.exitCode = 1;
  });
}

module.exports = { exactTextureCandidates };
