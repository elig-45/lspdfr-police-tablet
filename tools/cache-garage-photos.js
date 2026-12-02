'use strict';

const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const sharp = require('sharp');
const { photoCandidates } = require('../data/garage-sources.json');

async function main() {
  const local = process.env.LOCALAPPDATA || path.join(os.homedir(), 'AppData', 'Local');
  const target = path.join(local, 'LSPDFRMobileCommand', 'data', 'garage-photos');
  await fs.mkdir(target, { recursive: true });
  for (const { file, url } of Object.values(photoCandidates)) {
    if (!/^[a-z0-9_-]+$/.test(file)) throw new Error('Invalid photo key');
    const destination = path.join(target, file + '.webp');
    try { await fs.access(destination); continue; } catch {}
    try {
      const response = await fetch(url, { signal: AbortSignal.timeout(15000), redirect: 'error' });
      if (!response.ok || !response.headers.get('content-type')?.startsWith('image/')) {
        throw new Error('HTTP ' + response.status);
      }
      const bytes = Buffer.from(await response.arrayBuffer());
      if (bytes.length > 6 * 1024 * 1024) throw new Error('Image trop volumineuse');
      const thumbnail = await sharp(bytes, { limitInputPixels: 16000000 })
        .resize({ width: 650, height: 480, fit: 'inside', withoutEnlargement: true }).webp({ quality: 83 }).toBuffer();
      await fs.writeFile(destination, thumbnail);
      console.log('Photo source mise en cache : ' + file);
    } catch (error) {
      console.error(file + ' : ' + error.message);
      process.exitCode = 1;
    }
  }
}

main().catch(error => { console.error(error.message); process.exitCode = 1; });
