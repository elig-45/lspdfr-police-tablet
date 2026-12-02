'use strict';

const { execFile } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { promisify } = require('node:util');
const sharp = require('sharp');
const { assertOpenIVNotEditing } = require('../src/openiv-safety');

const execFileAsync = promisify(execFile);
const PROJECT_DIR = path.resolve(__dirname, '..');
const APP_HOME = path.join(process.env.LOCALAPPDATA || path.join(os.homedir(), 'AppData', 'Local'), 'LSPDFRMobileCommand');
const DATA_DIR = path.join(APP_HOME, 'data');
const MAP_DIR = path.join(DATA_DIR, 'map');
const BOUNDS = { minX: -4140, maxX: 4860, minY: -5100, maxY: 8400 };

function readGamePath() {
  if (process.env.GTA_ROOT) return path.resolve(process.env.GTA_ROOT);
  try {
    const config = JSON.parse(fs.readFileSync(path.join(APP_HOME, 'config.json'), 'utf8'));
    if (config.gamePath) return path.resolve(config.gamePath);
  } catch (_) {}
  return 'D:\\Jeux\\Epic Games\\GTAV';
}

async function run(executable, args, env) {
  const result = await execFileAsync(executable, args, {
    cwd: PROJECT_DIR,
    env: Object.assign({}, process.env, env),
    windowsHide: true,
    timeout: 600000,
    maxBuffer: 16 * 1024 * 1024
  });
  if (result.stdout) process.stdout.write(result.stdout);
  if (result.stderr) process.stderr.write(result.stderr);
  return result;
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

async function main() {
  await assertOpenIVNotEditing();
  const gamePath = readGamePath();
  const updateRpf = [
    path.join(gamePath, 'mods', 'update', 'update.rpf'),
    path.join(gamePath, 'update', 'update.rpf')
  ].find(candidate => fs.existsSync(candidate));
  const rage = path.join(PROJECT_DIR, 'tools', 'rage.exe');
  if (!updateRpf) throw new Error('Aucune archive update.rpf trouvée (lecture seule) dans mods\\update ou update.');
  if (!fs.existsSync(rage)) throw new Error('Outil RAGE CLI absent: ' + rage);

  const workRoot = path.join(DATA_DIR, 'work', 'map-' + Date.now() + '-' + process.pid);
  const extractedRoot = path.join(workRoot, 'archive');
  const textureRoot = path.join(workRoot, 'textures');
  const keyCache = path.join(APP_HOME, 'rage-cli-key-cache');
  fs.mkdirSync(extractedRoot, { recursive: true });
  fs.mkdirSync(textureRoot, { recursive: true });
  fs.mkdirSync(keyCache, { recursive: true });
  fs.mkdirSync(MAP_DIR, { recursive: true });

  const cliEnv = { GTAV_PATH: gamePath, RAGE_KEYS_CACHE: keyCache, RAGE_NO_UPDATE_CHECK: '1' };
  const completed = { workRoot, mapPath: path.join(MAP_DIR, 'gta-v-legacy-local-map.png') };
  try {
    process.stdout.write('Lecture seule de ' + updateRpf + '; aucun fichier du jeu ne sera modifié.\n');
    await run(rage, ['extract', updateRpf, 'x64/data/cdimages/scaleform_generic.rpf', '-o', extractedRoot], cliEnv);
    const scaleform = findFile(extractedRoot, 'scaleform_generic.rpf');
    if (!scaleform) throw new Error('scaleform_generic.rpf introuvable après extraction locale.');

    const tileNames = [];
    for (let row = 0; row < 3; row++) {
      for (let column = 0; column < 2; column++) {
        const name = 'minimap_sea_' + row + '_' + column + '.ytd';
        const output = path.join(textureRoot, row + '-' + column);
        fs.mkdirSync(output, { recursive: true });
        await run(rage, ['textures', scaleform, name, '--output', output, '--format', 'webp'], cliEnv);
        const imagePath = findFile(output, name.replace(/\.ytd$/i, '.webp'));
        if (!imagePath) throw new Error('Tuile originale de la carte GTA V manquante: ' + name);
        const info = await sharp(imagePath).metadata();
        if (!info.width || info.width !== info.height) throw new Error('Tuile de carte non carrée: ' + name);
        tileNames.push({ imagePath, row, column, size: info.width });
      }
    }

    const tileSize = tileNames[0].size;
    if (tileNames.some(tile => tile.size !== tileSize)) throw new Error('Les six tuiles minimap_sea originales n’ont pas la même résolution.');
    const mapWidth = tileSize * 2;
    const mapHeight = tileSize * 3;
    const mapTileCountX = Math.ceil(mapWidth / 256);
    const targetWidth = 256 * Math.pow(2, Math.ceil(Math.log2(mapTileCountX)));
    const targetHeight = Math.round(targetWidth * mapHeight / mapWidth);
    if (targetHeight % 256 !== 0) throw new Error('Le rapport de la carte ne permet pas de produire une grille de tuiles Leaflet entière.');
    await sharp({ create: { width: mapWidth, height: mapHeight, channels: 3, background: '#111310' } })
      .composite(tileNames.map(tile => ({ input: tile.imagePath, left: tile.column * tileSize, top: tile.row * tileSize })))
      .resize(targetWidth, targetHeight, { fit: 'fill', kernel: 'lanczos3' })
      .png().toFile(completed.mapPath);
    process.stdout.write('Tuiles du jeu: ' + mapWidth + '×' + mapHeight + ' px; grille Leaflet: ' + targetWidth + '×' + targetHeight + ' px.\n');

    const boundsFile = path.join(workRoot, 'bounds.json');
    fs.writeFileSync(boundsFile, JSON.stringify(BOUNDS, null, 2), 'utf8');
    await run(process.execPath, [
      path.join(PROJECT_DIR, 'tools', 'build-tiles.js'),
      '--input', completed.mapPath,
      '--bounds', boundsFile,
      '--style', 'game',
      '--source-label', 'GTA V Legacy · six tuiles minimap_sea natives',
      '--attribution', 'Carte assemblée depuis les textures minimap locales de GTA V Legacy'
    ], process.env);
    process.stdout.write('Carte GTA V locale prête: ' + completed.mapPath + '\n');
  } finally {
    const dataRoot = path.resolve(DATA_DIR) + path.sep;
    const target = path.resolve(workRoot);
    if (target.startsWith(dataRoot) && fs.existsSync(target)) fs.rmSync(target, { recursive: true, force: true });
  }
}

main().catch(error => {
  process.stderr.write('Échec génération carte locale: ' + (error.stack || error.message) + '\n');
  process.exitCode = 1;
});
