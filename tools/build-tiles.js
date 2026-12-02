'use strict';

const fs = require('fs');
const os = require('os');
const path = require('path');
const sharp = require('sharp');

const APP_HOME = path.join(process.env.LOCALAPPDATA || path.join(os.homedir(), 'AppData', 'Local'), 'LSPDFRMobileCommand');
const DATA_DIR = path.join(APP_HOME, 'data');
const MAP_DIR = path.join(DATA_DIR, 'map');
const TILE_ROOT = path.join(DATA_DIR, 'map-tiles');

function argsOf(argv) {
  const values = {};
  for (let i = 0; i < argv.length; i++) {
    if (argv[i].startsWith('--')) values[argv[i].slice(2)] = argv[++i];
  }
  return values;
}

function fail(message) {
  process.stderr.write(message + '\n');
  process.exitCode = 1;
}

async function main() {
  const args = argsOf(process.argv.slice(2));
  if (!args.input || !args.bounds) {
    return fail('Usage: npm run tiles -- --input <local-image.png> --bounds <bounds.json> [--style satellite] [--source-label \"local game image\"]');
  }
  const input = path.resolve(args.input);
  if (!fs.existsSync(input)) return fail('Source image not found: ' + input);

  let bounds;
  try {
    bounds = JSON.parse(fs.readFileSync(path.resolve(args.bounds), 'utf8'));
  } catch (error) {
    return fail('Bounds file could not be read: ' + error.message);
  }
  const required = ['minX', 'maxX', 'minY', 'maxY'];
  if (!required.every(key => Number.isFinite(bounds[key])) || bounds.minX >= bounds.maxX || bounds.minY >= bounds.maxY) {
    return fail('Bounds must define finite minX, maxX, minY and maxY values in GTA world coordinates.');
  }

  const image = sharp(input, { limitInputPixels: 110000000 });
  const metadata = await image.metadata();
  if (!metadata.width || !metadata.height || metadata.width < 256 || metadata.height < 256 ||
      metadata.width % 256 !== 0 || metadata.height % 256 !== 0 ||
      !Number.isInteger(Math.log2(metadata.width / 256))) {
    return fail('The local map image must be divisible by 256 and have a power-of-two tile width (for example 8192x12288).');
  }
  const maxZoom = Math.log2(metadata.width / 256);
  if (maxZoom > 8) return fail('Maximum supported map source is 65536x65536.');
  const aspect = metadata.height / metadata.width;

  const style = String(args.style || 'satellite').toLowerCase();
  if (!/^[a-z0-9_-]{1,32}$/.test(style)) return fail('Invalid style name.');
  const styleDir = path.join(TILE_ROOT, style);
  fs.mkdirSync(styleDir, { recursive: true });

  for (let zoom = maxZoom; zoom >= 0; zoom--) {
    const width = 256 * Math.pow(2, zoom);
    const height = Math.round(width * aspect);
    const tileCountX = Math.pow(2, zoom);
    const tileCountY = Math.ceil(height / 256);
    const resized = (width === metadata.width && height === metadata.height) ? null :
      await sharp(input, { limitInputPixels: 110000000 }).resize(width, height, { fit: 'fill' }).toBuffer();
    const source = resized || input;
    const directory = path.join(styleDir, String(zoom));
    fs.mkdirSync(directory, { recursive: true });
    const batch = [];
    for (let y = 0; y < tileCountY; y++) {
      for (let x = 0; x < tileCountX; x++) {
        const tilePath = path.join(directory, x + '-' + y + '.webp');
        const left = x * 256;
        const top = y * 256;
        const extractWidth = Math.min(256, width - left);
        const extractHeight = Math.min(256, height - top);
        const operation = sharp(source).extract({ left, top, width: extractWidth, height: extractHeight })
          .extend({ top: 0, bottom: 256 - extractHeight, left: 0, right: 256 - extractWidth, background: '#101511' })
          .webp({ quality: 92, effort: 5 }).toFile(tilePath);
        batch.push(operation);
        if (batch.length >= 12) {
          await Promise.all(batch);
          batch.length = 0;
        }
      }
    }
    if (batch.length) await Promise.all(batch);
    process.stdout.write('Generated zoom ' + zoom + ' (' + tileCountX + ' x ' + tileCountY + ' tiles)\n');
  }

  const mapFile = path.join(MAP_DIR, 'map.json');
  fs.mkdirSync(MAP_DIR, { recursive: true });
  let prior = {};
  try { prior = JSON.parse(fs.readFileSync(mapFile, 'utf8')); } catch (_) {}
  const styles = new Set(prior.styles || []);
  styles.add(style);
  const output = {
    source: path.basename(input),
    sourceLabel: String(args['source-label'] || 'Local map image'),
    attribution: String(args.attribution || 'Use only imagery you are entitled to use.'),
    width: metadata.width,
    height: metadata.height,
    imageAspect: aspect,
    minZoom: 0,
    maxZoom,
    styles: Array.from(styles),
    bounds,
    calibrated: true,
    generatedAt: new Date().toISOString()
  };
  fs.writeFileSync(mapFile, JSON.stringify(output, null, 2), 'utf8');
  process.stdout.write('Tiles stored in ' + styleDir + '\n');
  process.stdout.write('Map calibration metadata stored in ' + mapFile + '\n');
}

main().catch(error => fail(error.stack || error.message));
