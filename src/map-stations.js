'use strict';

const fs = require('node:fs');
const path = require('node:path');

function readStations(gamePath) {
  const root = path.join(gamePath, 'lspdfr', 'data');
  const customRoot = path.join(root, 'custom');
  const files = [path.join(root, 'stations.xml')];
  try {
    for (const name of fs.readdirSync(customRoot).sort()) {
      if (/^stations(?:[_-].+)?\.xml$/i.test(name)) files.push(path.join(customRoot, name));
    }
  } catch { /* Custom stations are optional. */ }
  const stations = new Map();
  for (const file of files) {
    let xml;
    try { xml = fs.readFileSync(file, 'utf8').replace(/<!--[\s\S]*?-->/g, ''); } catch { continue; }
    for (const [, block] of xml.matchAll(/<Station\b[^>]*>([\s\S]*?)<\/Station>/gi)) {
      const field = tag => (block.match(new RegExp('<' + tag + '>([^<]*)<\\/' + tag + '>', 'i'))?.[1] || '')
        .trim().replace(/&amp;/g, '&').replace(/&apos;/g, "'");
      const id = field('ScriptName').toLowerCase();
      const name = field('Name');
      const coordinates = field('Position').split(',').map(part => part.trim().replace(/f$/i, ''));
      if (!id || !name || coordinates.length !== 3 || coordinates.some(part => !part)) continue;
      const [x, y, z] = coordinates.map(Number);
      if (![x, y, z].every(Number.isFinite)) continue;
      const agency = field('Agency');
      const fire = /fire station/i.test(name) || /^(ls(fd|cofd)|bcfd|saf)(?:_|$)/i.test(agency);
      stations.set(id, { id, name, agency, x, y, kind: fire ? 'fire' : 'station' });
    }
  }
  return [...stations.values()];
}

module.exports = { readStations };
