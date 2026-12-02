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

function assetFor(agency) {
  const shortName = String(agency.shortName || '').toUpperCase();
  const agencyId = String(agency.id || '').toLowerCase();
  const emblemDictionary = String(agency.emblemDictionary || '').toLowerCase();
  if (agency.badgeModel === 'prop_fib_badge') return { kind: 'badge', model: 'prop_fib_badge' };
  if (emblemDictionary === 'web_lossantospolicedept') return { kind: 'texture', name: emblemDictionary };
  if (emblemDictionary === 'web_doa') return { kind: 'texture', name: emblemDictionary };
  if (emblemDictionary === 'dia_police' && /^lssd(?:_|$)/.test(agencyId)) return { kind: 'texture', name: emblemDictionary };
  if (shortName === 'NOOSE') return { kind: 'texture', name: 'web_nationalofficeofsecurityenforcement' };
  if (shortName === 'LSPD' && agencyId.startsWith('lspd_')) return { kind: 'texture', name: 'web_lossantospolicedept' };
  if (shortName === 'LSSD' && agencyId.startsWith('lssd_')) return { kind: 'texture', name: 'dia_police' };
  return null;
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

async function exportTexture(rageExe, gamePath, keyCache, scaleformArchive, workRoot, textureName) {
  const output = path.join(workRoot, 'textures', textureName);
  fs.mkdirSync(output, { recursive: true });
  await rage(rageExe, gamePath, keyCache, [
    'textures', scaleformArchive, textureName + '.ytd', '--output', output, '--format', 'webp', '--no-update-check'
  ]);
  return findFile(output, textureName + '.webp');
}

async function exportFibBadge(rageExe, gamePath, keyCache, workRoot) {
  const rootArchive = path.join(gamePath, 'x64c.rpf');
  const nestedArchivePath = 'levels/gta5/props/lev_des/v_minigame.rpf';
  const archiveOutput = path.join(workRoot, 'fib-archive');
  fs.mkdirSync(archiveOutput, { recursive: true });
  await rage(rageExe, gamePath, keyCache, ['extract', rootArchive, nestedArchivePath, '-o', archiveOutput, '--no-update-check']);
  const archive = findFile(archiveOutput, 'v_minigame.rpf');
  if (!archive) throw new Error('archive FIB de GTA V introuvable après extraction');

  const output = path.join(workRoot, 'badges');
  fs.mkdirSync(output, { recursive: true });
  await rage(rageExe, gamePath, keyCache, [
    'screenshot', archive, 'prop_fib_badge.ydr', '--views', 'iso', '--size', '256x256',
    '--format', 'webp', '--background', 'transparent', '--output', output, '--no-update-check'
  ]);
  return findFile(output, 'prop_fib_badge.webp');
}

async function main() {
  await assertOpenIVNotEditing();
  const gamePath = gameRoot();
  const agencyFile = path.join(gamePath, 'lspdfr', 'data', 'agency.xml');
  const updateRpf = path.join(gamePath, 'mods', 'update', 'update.rpf');
  const rageExe = path.join(PROJECT_DIR, 'tools', 'rage.exe');
  const keyCache = path.join(APP_HOME, 'rage-cli-key-cache');
  if (!fs.existsSync(agencyFile)) throw new Error('agency.xml introuvable; le catalogue reste utilisable sans écussons extraits.');
  if (!fs.existsSync(updateRpf)) throw new Error('mods/update/update.rpf introuvable; aucune image d’écusson n’a été générée.');
  if (!fs.existsSync(rageExe)) throw new Error('RAGE CLI absent du projet.');

  const parsed = catalog.parseAgencyXml(fs.readFileSync(agencyFile, 'utf8'));
  const workRoot = path.join(DATA_DIR, 'work', 'emblems-' + Date.now() + '-' + process.pid);
  const scaleformOutput = path.join(workRoot, 'scaleform');
  fs.mkdirSync(scaleformOutput, { recursive: true });
  fs.mkdirSync(keyCache, { recursive: true });
  fs.mkdirSync(EMBLEM_DIR, { recursive: true });

  const entries = [];
  const warnings = [];
  try {
    await rage(rageExe, gamePath, keyCache, [
      'extract', updateRpf, 'x64/data/cdimages/scaleform_generic.rpf', '-o', scaleformOutput, '--no-update-check'
    ]);
    const scaleformArchive = findFile(scaleformOutput, 'scaleform_generic.rpf');
    if (!scaleformArchive) throw new Error('scaleform_generic.rpf absent après extraction');

    const exportedTextures = new Map();
    let fibBadge = null;
    for (const agency of parsed.agencies) {
      const source = assetFor(agency);
      if (!source) continue;
      try {
        let imagePath;
        if (source.kind === 'texture') {
          if (!exportedTextures.has(source.name)) {
            exportedTextures.set(source.name, await exportTexture(rageExe, gamePath, keyCache, scaleformArchive, workRoot, source.name));
          }
          imagePath = exportedTextures.get(source.name);
        } else {
          if (!fibBadge) fibBadge = await exportFibBadge(rageExe, gamePath, keyCache, workRoot);
          imagePath = fibBadge;
        }
        if (!imagePath || !fs.existsSync(imagePath)) throw new Error('image source absente');
        const imageBuffer = fs.readFileSync(imagePath);
        const metadata = await sharp(imageBuffer).metadata();
        if (!metadata.width || !metadata.height || metadata.width > 2048 || metadata.height > 2048) throw new Error('dimensions d’image invalides');
        const outputName = agency.id.replace(/[^a-z0-9_-]/gi, '_') + '.webp';
        const outputPath = path.join(EMBLEM_DIR, outputName);
        fs.writeFileSync(outputPath, imageBuffer);
        entries.push({ agencyId: agency.id, agencyName: agency.name, source: source.kind === 'badge' ? source.model + '.ydr' : source.name + '.ytd', file: outputName });
      } catch (error) {
        warnings.push(agency.id + ': ' + error.message);
      }
    }

    const manifestPath = path.join(EMBLEM_DIR, 'manifest.json');
    let previous = { entries: [] };
    try { previous = JSON.parse(fs.readFileSync(manifestPath, 'utf8')); } catch (_) {}
    const currentFiles = new Set(entries.map(entry => entry.file));
    for (const entry of previous.entries || []) {
      if (!currentFiles.has(entry.file)) {
        const candidate = path.resolve(EMBLEM_DIR, entry.file);
        if (candidate.startsWith(path.resolve(EMBLEM_DIR) + path.sep) && fs.existsSync(candidate)) fs.rmSync(candidate, { force: true });
      }
    }
    fs.writeFileSync(manifestPath, JSON.stringify({
      gamePath,
      generatedAt: new Date().toISOString(),
      source: 'Textures et modèles GTA V Legacy locaux; aucun visuel générique ni image synthétique.',
      entries,
      warnings
    }, null, 2), 'utf8');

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

main().catch(error => {
  process.stderr.write('Échec export des écussons locaux: ' + (error.stack || error.message) + '\n');
  process.exitCode = 1;
});
