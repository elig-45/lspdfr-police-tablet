'use strict';

const crypto = require('crypto');
const fs = require('fs');
const http = require('http');
const os = require('os');
const path = require('path');
const sharp = require('sharp');
const { WebSocketServer, WebSocket } = require('ws');
const catalogScanner = require('./src/catalog');
const { buildFleet, saveDecision } = require('./src/fleet');
const { readStations } = require('./src/map-stations');
const { assertOpenIVNotEditing, isOpenIVSafetyError } = require('./src/openiv-safety');
const { listenWithFallback } = require('./src/runtime-ports');
const { Pairing, pairingPage } = require('./src/managed-pairing');
const { spawn } = require('child_process');
const MANAGED = process.env.POLICE_TABLET_MANAGED === '1';

const APP_NAME = 'LSPDFRMobileCommand';
const APP_HOME = path.join(process.env.LOCALAPPDATA || path.join(os.homedir(), 'AppData', 'Local'), APP_NAME);
const DATA_DIR = path.join(APP_HOME, 'data');
const CONFIG_FILE = path.join(APP_HOME, 'config.json');
const PROJECT_DIR = __dirname;
const WEB_DIR = path.join(PROJECT_DIR, 'web');
const MAX_JSON_BYTES = 1024 * 1024;
const MAX_CAPTURE_BYTES = 6 * 1024 * 1024;
const VALID_ACTIONS = new Set([
  'dispatch.code2', 'dispatch.code3', 'dispatch.k9', 'dispatch.swat', 'dispatch.air',
  'dispatch.panic', 'dispatch.openStopThePed', 'dispatch.openCompuLite',
  'dispatch.state', 'dispatch.ambulance', 'dispatch.fire', 'dispatch.spikes', 'dispatch.roadblock',
  'vehicle.repair', 'vehicle.spawn', 'map.waypoint', 'callout.start', 'duty.start',
  'control.inspect', 'control.plate', 'control.cuff', 'control.exit', 'control.release',
  'control.alcohol', 'control.drugs'
]);

fs.mkdirSync(DATA_DIR, { recursive: true });
fs.mkdirSync(path.join(DATA_DIR, 'captures'), { recursive: true });
fs.mkdirSync(path.join(DATA_DIR, 'logs'), { recursive: true });

function loadConfig() {
  let config = {};
  try { config = JSON.parse(fs.readFileSync(CONFIG_FILE, 'utf8')); } catch (_) {}
  if (!config.localBridgeSecret) config.localBridgeSecret = crypto.randomBytes(32).toString('hex');
  if (process.env.GTA_ROOT) config.gamePath = process.env.GTA_ROOT;
  if (!config.gamePath) config.gamePath = 'D:\\Jeux\\Epic Games\\GTAV';
  if (!Number.isInteger(config.uiPort)) config.uiPort = 8787;
  if (!Number.isInteger(config.bridgePort)) config.bridgePort = 8788;
  if (!config.map) config.map = {};
  config.map.tilesRoot = path.join(DATA_DIR, 'map-tiles');
  config.map.metadataFile = path.join(DATA_DIR, 'map', 'map.json');
  fs.mkdirSync(path.dirname(config.map.metadataFile), { recursive: true });
  if (!MANAGED) saveConfig(config);
  return config;
}

function saveConfig(value) {
  const temporary = CONFIG_FILE + '.' + process.pid + '.tmp';
  fs.writeFileSync(temporary, JSON.stringify(value, null, 2), 'utf8');
  fs.renameSync(temporary, CONFIG_FILE);
}

const config = loadConfig();
const pairing = MANAGED ? new Pairing(DATA_DIR) : null;
const commandQueue = [];
const clients = new Set();
const lastCommandResults = [];
let catalogCache = null;
const bridgeStates = new Map();
let lastPublishedSource = null;

function log(message) {
  const line = new Date().toISOString() + ' ' + message + '\n';
  fs.appendFile(path.join(DATA_DIR, 'logs', 'terminal.log'), line, () => {});
  process.stdout.write(line);
}

function normalizeAddress(address) {
  if (!address) return '';
  return address.startsWith('::ffff:') ? address.slice(7) : address;
}

function isLoopback(address) {
  const ip = normalizeAddress(address);
  return ip === '127.0.0.1' || ip === '::1';
}

function isPrivateLan(address) {
  const ip = normalizeAddress(address);
  if (isLoopback(ip)) return true;
  if (ip.startsWith('10.') || ip.startsWith('192.168.') || ip.startsWith('169.254.')) return true;
  if (ip.startsWith('172.')) {
    const octet = Number(ip.split('.')[1]);
    return octet >= 16 && octet <= 31;
  }
  return ip.startsWith('fc') || ip.startsWith('fd') || ip.startsWith('fe80:');
}

function safeEqual(a, b) {
  const left = Buffer.from(String(a || ''));
  const right = Buffer.from(String(b || ''));
  return left.length === right.length && crypto.timingSafeEqual(left, right);
}

function sendJson(res, status, value) {
  const body = Buffer.from(JSON.stringify(value));
  res.writeHead(status, {
    'Content-Type': 'application/json; charset=utf-8',
    'Content-Length': body.length,
    'Cache-Control': 'no-store',
    'X-Content-Type-Options': 'nosniff'
  });
  res.end(body);
}

function readBody(req, limit) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let length = 0;
    req.on('data', chunk => {
      length += chunk.length;
      if (length > limit) {
        reject(new Error('request body too large'));
        req.destroy();
      } else chunks.push(chunk);
    });
    req.on('end', () => resolve(Buffer.concat(chunks)));
    req.on('error', reject);
  });
}

function acceptsLocalHost(req) {
  const address = normalizeAddress(req.socket.localAddress);
  const port = req.socket.localPort;
  const host = String(req.headers.host || '').toLowerCase();
  return host === address + ':' + port ||
    (isLoopback(address) && host === 'localhost:' + port);
}

function originMatchesHost(req) {
  const origin = req.headers.origin;
  if (!origin) {
    if (req.headers['sec-fetch-site'] === 'same-origin') return true;
    try {
      const referer = new URL(req.headers.referer || '');
      return referer.host === req.headers.host && referer.protocol === 'http:';
    } catch (_) { return false; }
  }
  try {
    const parsed = new URL(origin);
    return parsed.host === req.headers.host && parsed.protocol === 'http:';
  } catch (_) {
    return false;
  }
}

function activeBridge() {
  const now = Date.now();
  for (const source of ['lspdfr', 'rage']) {
    const bridge = bridgeStates.get(source);
    if (bridge && bridge.game.readyForCommands !== false && now - bridge.receivedAt < 2500) return bridge;
  }
  return null;
}

function requiresLspdfr(action) {
  return action === 'callout.start' || action.startsWith('control.') || action.startsWith('dispatch.');
}

function forceDutyAvailable(bridge) {
  if (bridge?.source !== 'rage' || bridge.game.forceDutyReady !== true || !bridge.game.gameSession) return false;
  const lspdfr = bridgeStates.get('lspdfr')?.game;
  return !(lspdfr?.gameSession === bridge.game.gameSession && lspdfr.onDuty);
}

function currentStatus(bridge = activeBridge()) {
  return {
    service: 'online',
    gameConnected: Boolean(bridge),
    bridgeSource: bridge?.source ?? null,
    forceDutyAvailable: forceDutyAvailable(bridge),
    lastGameHeartbeat: bridge ? new Date(bridge.receivedAt).toISOString() : null,
    game: bridge?.game ?? null,
    map: readMapMetadata()
  };
}

function readMapMetadata() {
  try {
    const metadata = JSON.parse(fs.readFileSync(config.map.metadataFile, 'utf8'));
    const tileRoot = config.map.tilesRoot;
    const styles = Array.isArray(metadata.styles) ? metadata.styles : [];
    const available = !!metadata.source && styles.some(style => {
      const segment = safeSegment(style);
      return segment && fs.existsSync(path.join(tileRoot, segment));
    });
    return Object.assign({}, metadata, { available });
  } catch (_) {
    return {
      available: false,
      message: MANAGED ? 'Carte locale indisponible ou en préparation. Consulte le journal en cas de problème.' : 'Carte absente. Génère les tuiles locales depuis les textures de GTA V avec npm run map:game.'
    };
  }
}

function broadcast(type, data) {
  const packet = JSON.stringify({ type, data, at: Date.now() });
  for (const client of clients) {
    if (client.readyState === WebSocket.OPEN) client.send(packet);
  }
}

function refreshCatalog() {
  catalogCache = buildFleet(catalogScanner.scanWithCachedDlc(config.gamePath || '', DATA_DIR), DATA_DIR);
  return catalogCache;
}

// Serialize the initial map extraction and DLC scan (shared RAGE CLI key cache).
let resourcePreparation = Promise.resolve();
let installedScan = null;
function scanInstalledCatalog() {
  if (!installedScan) {
    installedScan = resourcePreparation.then(async () => {
      await assertOpenIVNotEditing();
      catalogCache = buildFleet(await catalogScanner.scanInstalled(config.gamePath || '', DATA_DIR), DATA_DIR);
      return catalogCache;
    }).finally(() => { installedScan = null; });
  }
  return installedScan;
}

function prepareManagedResources() {
  if (!readMapMetadata().available) {
    resourcePreparation = new Promise(resolve => {
      log('Preparing the native map from the local game installation.');
      const task = spawn(process.execPath, [path.join(PROJECT_DIR, 'tools', 'build-game-map.js')], {
        cwd: PROJECT_DIR, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe']
      });
      for (const stream of [task.stdout, task.stderr]) stream.on('data', data => log('Map: ' + String(data).trim().slice(0, 4000)));
      task.on('error', error => { log('Map preparation failed: ' + error.message); resolve(); });
      task.on('close', code => {
        log('Map preparation exited with code ' + code);
        broadcast('state', currentStatus());
        resolve();
      });
    });
  }
  let cached = false;
  try {
    const inventory = JSON.parse(fs.readFileSync(path.join(DATA_DIR, 'dlc-inventory.json'), 'utf8'));
    cached = Array.isArray(inventory.vehicles) && path.resolve(inventory.gamePath).toLowerCase() === path.resolve(config.gamePath).toLowerCase();
  } catch (_) {}
  if (!cached) scanInstalledCatalog().then(value => {
    broadcast('catalog', { updatedAt: value.updatedAt, agencies: value.agencies.length, vehicles: value.vehicles.length });
  }).catch(error => log('Initial DLC scan skipped: ' + error.message));
}

function safeSegment(value) {
  const text = String(value || '');
  if (!/^[a-zA-Z0-9_-]{1,64}$/.test(text)) return null;
  return text.toLowerCase();
}

function contentTypeFor(file) {
  const ext = path.extname(file).toLowerCase();
  return ({ '.html': 'text/html; charset=utf-8', '.css': 'text/css; charset=utf-8', '.js': 'application/javascript; charset=utf-8',
    '.svg': 'image/svg+xml', '.png': 'image/png', '.jpg': 'image/jpeg', '.jpeg': 'image/jpeg', '.webp': 'image/webp',
    '.ico': 'image/x-icon', '.json': 'application/json; charset=utf-8' })[ext] || 'application/octet-stream';
}

function serveFile(res, file, cacheControl) {
  if (!fs.existsSync(file) || !fs.statSync(file).isFile()) {
    res.writeHead(404, { 'Content-Type': 'text/plain; charset=utf-8' });
    res.end('Not found');
    return;
  }
  res.writeHead(200, {
    'Content-Type': contentTypeFor(file),
    'Cache-Control': cacheControl || 'no-store',
    'X-Content-Type-Options': 'nosniff'
  });
  fs.createReadStream(file).pipe(res);
}

function serveTile(res, segments) {
  const style = safeSegment(segments[0]);
  const z = Number(segments[1]);
  const x = Number(segments[2]);
  const y = Number(String(segments[3] || '').replace(/\.(?:webp|png|jpe?g)$/i, ''));
  const metadata = readMapMetadata();
  const maxZoom = Number.isInteger(metadata.maxZoom) ? metadata.maxZoom : 9;
  const bounds = metadata.bounds || {};
  const worldRatio = Number.isFinite(bounds.maxX) && Number.isFinite(bounds.minX) &&
    Number.isFinite(bounds.maxY) && Number.isFinite(bounds.minY) && bounds.maxX > bounds.minX
    ? (bounds.maxY - bounds.minY) / (bounds.maxX - bounds.minX) : 1;
  const matrixScale = Number.isInteger(metadata.tileMatrixScale) && metadata.tileMatrixScale > 0 ? metadata.tileMatrixScale : 1;
  const tileCountX = Number.isInteger(z) && z >= 0 ? matrixScale * Math.pow(2, z) : 0;
  const tileCountY = Number.isInteger(z) && z >= 0 ? Math.ceil(worldRatio * tileCountX) : 0;
  if (!style || !Array.isArray(metadata.styles) || !metadata.styles.includes(style) ||
      !Number.isInteger(z) || z < 0 || z > maxZoom ||
      !Number.isInteger(x) || !Number.isInteger(y) || x < 0 || x >= tileCountX || y < 0 || y >= tileCountY) {
    return sendJson(res, 400, { error: 'invalid tile address' });
  }
  const file = metadata.tileScheme === 'gtadb'
    ? path.join(config.map.tilesRoot, style, String(z), z + ',' + y + ',' + x + '.jpg')
    : path.join(config.map.tilesRoot, style, String(z), x + '-' + y + '.webp');
  serveFile(res, file, 'private, max-age=86400, immutable');
}

function serveCapture(res, segments) {
  const agency = safeSegment(segments[0]);
  const model = safeSegment(String(segments[1] || '').replace(/\.webp$/i, ''));
  if (!agency || !model || segments.length !== 2) return sendJson(res, 400, { error: 'invalid capture path' });
  serveFile(res, path.join(DATA_DIR, 'captures', agency, model + '.webp'), 'private, no-cache');
}

function servePreview(res, segments) {
  const agency = safeSegment(segments[0]);
  const model = safeSegment(String(segments[1] || '').replace(/\.webp$/i, ''));
  if (!agency || !model || segments.length !== 2) return sendJson(res, 400, { error: 'invalid preview path' });
  serveFile(res, path.join(DATA_DIR, 'previews', agency, model + '.webp'), 'private, max-age=3600');
}

function serveEmblem(res, segments) {
  const agency = safeSegment(String(segments[0] || '').replace(/\.webp$/i, ''));
  if (!agency || segments.length !== 1) return sendJson(res, 400, { error: 'invalid emblem path' });
  serveFile(res, path.join(DATA_DIR, 'emblems', agency + '.webp'), 'private, max-age=3600');
}

function serveGarageImage(res, pathname, folder) {
  const key = safeSegment(pathname.slice(folder.length + 2).replace(/\.webp$/i, ''));
  if (!key) return sendJson(res, 400, { error: 'invalid garage image' });
  return serveFile(res, path.join(DATA_DIR, folder, key + '.webp'), 'private, no-cache');
}

async function externalRequest(req, res) {
  if (!isPrivateLan(req.socket.remoteAddress) || !acceptsLocalHost(req)) {
    return sendJson(res, 403, { error: 'LAN access only' });
  }
  const url = new URL(req.url, 'http://' + req.headers.host);
  const pathname = url.pathname;

  if (req.method === 'GET' && pathname === '/api/ping') {
    return sendJson(res, 200, { service: 'online', gameConnected: Boolean(activeBridge()) });
  }

  if (pairing) {
    if (req.method === 'GET' && pathname === '/pairing' && isLoopback(req.socket.remoteAddress)) {
      const body = pairingPage(pairing.issue(config.uiPort));
      res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store', 'Referrer-Policy': 'no-referrer', 'Content-Security-Policy': "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'" });
      return res.end(body);
    }
    if (req.method === 'GET' && pathname === '/pair') {
      const cookie = pairing.redeem(url.searchParams.get('code'));
      if (!cookie) return sendJson(res, 401, { error: 'Pairing code expired or invalid. Run PoliceTablet again.' });
      res.writeHead(303, { Location: '/tablet/index.html', 'Set-Cookie': cookie, 'Cache-Control': 'no-store', 'Referrer-Policy': 'no-referrer' });
      return res.end();
    }
    if (!isLoopback(req.socket.remoteAddress) && !pairing.authorize(req.headers.cookie)) {
      if (req.method === 'GET' && !pathname.startsWith('/api/')) {
        res.writeHead(401, { 'Content-Type': 'text/plain; charset=utf-8', 'Cache-Control': 'no-store' });
        return res.end('Pair this device first: run PoliceTablet in the RAGE console on your game PC and scan the QR code.');
      }
      return sendJson(res, 401, { error: 'Device pairing required' });
    }
  }

  if (pathname.startsWith('/api/')) {
    if (req.method === 'POST' && !originMatchesHost(req)) return sendJson(res, 403, { error: 'origin rejected' });
    if (req.method === 'GET' && pathname === '/api/status') return sendJson(res, 200, currentStatus());
    if (req.method === 'GET' && pathname === '/api/map/stations') return sendJson(res, 200, readStations(config.gamePath || ''));

    if (req.method === 'GET' && pathname === '/api/callouts') {
      const bridge = activeBridge();
      return sendJson(res, 200, {
        revision: bridge?.game.calloutCatalogRevision ?? null,
        callouts: bridge?.callouts ?? []
      });
    }

    if (req.method === 'GET' && pathname === '/api/catalog') {
      if (!catalogCache) refreshCatalog();
      return sendJson(res, 200, catalogCache);
    }

    if (req.method === 'POST' && pathname === '/api/catalog/refresh') {
      try {
        await scanInstalledCatalog();
      } catch (error) {
        if (isOpenIVSafetyError(error)) {
          return sendJson(res, 409, { error: error.message, code: error.code });
        }
        log('DLC catalog scan failed: ' + error.message);
        catalogCache = refreshCatalog();
        catalogCache.dlcWarnings = (catalogCache.dlcWarnings || []).concat(error.message);
      }
      broadcast('catalog', { updatedAt: catalogCache.updatedAt, agencies: catalogCache.agencies.length, vehicles: catalogCache.vehicles.length });
      return sendJson(res, 200, catalogCache);
    }

    if (req.method === 'POST' && pathname === '/api/catalog/media-review') {
      let body;
      try { body = JSON.parse((await readBody(req, 4096)).toString('utf8')); }
      catch { return sendJson(res, 400, { error: 'Révision illisible.' }); }
      const { kind, id, decision } = body || {};
      if (!['agency', 'vehicle'].includes(kind) || !['approved', 'rejected'].includes(decision))
        return sendJson(res, 400, { error: 'Révision invalide.' });
      if (!catalogCache) refreshCatalog();
      const entry = catalogCache[kind === 'agency' ? 'agencies' : 'vehicles'].find(item => item.id === id);
      if (!entry || !['candidate', 'approved'].includes(entry.visual?.state) || !entry.visual.image)
        return sendJson(res, 404, { error: 'Aucun visuel à valider.' });
      if (entry.visual.credit === 'Image importée')
        return sendJson(res, 409, { error: 'Les fichiers importés sont validés par leur import.' });
      saveDecision(DATA_DIR, kind + ':' + id, decision);
      catalogCache = null;
      broadcast('catalog', { mediaUpdated: true });
      return sendJson(res, 200, { saved: true });
    }

    if (req.method === 'POST' && ['/api/catalog/photo', '/api/catalog/emblem'].includes(pathname)) {
      const agency = safeSegment(url.searchParams.get('agency'));
      const model = safeSegment(url.searchParams.get('model'));
      const isEmblem = pathname.endsWith('/emblem');
      const contentType = String(req.headers['content-type'] || '').toLowerCase();
      if (!agency || (!isEmblem && !model) || !['image/jpeg', 'image/png', 'image/webp'].includes(contentType)) {
        return sendJson(res, 415, { error: 'photo must be JPEG, PNG or WebP' });
      }
      if (!catalogCache) refreshCatalog();
      const valid = isEmblem ? catalogCache.agencies.some(item => item.id === agency)
        : catalogCache.vehicles.some(item => (item.agencyId || 'unassigned') === agency && item.spawnId.toLowerCase() === model);
      if (!valid) return sendJson(res, 404, { error: 'Agence ou véhicule absent du catalogue.' });
      try {
        const image = await readBody(req, MAX_CAPTURE_BYTES);
        if (!image.length) return sendJson(res, 400, { error: 'empty image' });
        const targetDir = isEmblem ? path.join(DATA_DIR, 'garage-emblems') : path.join(DATA_DIR, 'captures', agency);
        const file = (isEmblem ? agency : model) + '.webp';
        fs.mkdirSync(targetDir, { recursive: true });
        const buffer = await sharp(image, { limitInputPixels: 45000000 }).rotate().resize({ width: isEmblem ? 480 : 1400, height: isEmblem ? 480 : 900, fit: 'inside', withoutEnlargement: true }).webp({ quality: 84 }).toBuffer();
        fs.writeFileSync(path.join(targetDir, file), buffer);
        catalogCache = null;
        broadcast('catalog', { mediaUpdated: true });
        return sendJson(res, 201, { saved: true });
      } catch (error) {
        log('Photo import failed: ' + error.message);
        return sendJson(res, 400, { error: 'image could not be decoded' });
      }
    }

    if (req.method === 'POST' && pathname === '/api/commands') {
      let body;
      try { body = JSON.parse((await readBody(req, 16 * 1024)).toString('utf8')); } catch (_) { return sendJson(res, 400, { error: 'invalid request' }); }
      if (!body || !VALID_ACTIONS.has(body.action)) return sendJson(res, 400, { error: 'unknown action' });
      const bridge = activeBridge();
      if (!bridge) return sendJson(res, 503, { error: 'game bridge not connected' });
      if (body.action === 'duty.start') {
        if (!forceDutyAvailable(bridge))
          return sendJson(res, 409, { error: 'Force Duty indisponible dans cet état du jeu.' });
        if (commandQueue.some(command => command.action === 'duty.start'))
          return sendJson(res, 409, { error: 'Une prise de service est déjà demandée.' });
      }
      if (body.action.startsWith('dispatch.') && (bridge.source !== 'lspdfr' || !bridge.game.lspdfrApiAvailable)) {
        return sendJson(res, 503, { error: 'Dispatch attend la prise de service LSPDFR.' });
      }
      if (body.action === 'dispatch.k9' && !bridge.game.trafficStopActive) {
        return sendJson(res, 409, { error: 'Le renfort K9 exige un contrôle routier actif.' });
      }
      if (body.action.startsWith('control.')) {
        if (bridge.source !== 'lspdfr' || !bridge.game.onDuty || !bridge.game.trafficControl) {
          return sendJson(res, 503, { error: 'Contrôles directs indisponibles. Prends ton service dans LSPDFR.' });
        }
        if (body.action !== 'control.inspect' && !/^[0-9]{1,10}$/.test(body.payload?.subjectId ?? '')) {
          return sendJson(res, 422, { error: 'Relève d’abord l’identité de l’individu contrôlé.' });
        }
      }
      if (body.action === 'callout.start') {
        if (bridge.source !== 'lspdfr' || !bridge.game.onDuty || !bridge.callouts) {
          return sendJson(res, 503, { error: 'Catalogue d’interventions indisponible. Prends ton service dans LSPDFR.' });
        }
        if (bridge.game.callout?.active || bridge.game.pursuit?.active ||
            commandQueue.some(command => command.action === 'callout.start')) {
          return sendJson(res, 409, { error: 'Une intervention ou une poursuite est déjà en cours.' });
        }
        if (!bridge.callouts.some(row => row.name === body.payload?.name)) {
          return sendJson(res, 404, { error: 'Intervention non enregistrée dans LSPDFR.' });
        }
      }
      if (body.action === 'vehicle.spawn') {
        const payload = body.payload || {};
        const model = String(payload.model || '');
        if (!/^[a-zA-Z0-9_]{1,48}$/.test(model)) return sendJson(res, 400, { error: 'invalid spawn ID' });
        if (!catalogCache) refreshCatalog();
        const modelMatches = catalogCache.vehicles.filter(item => item.spawnId.toLowerCase() === model.toLowerCase());
        const vehicle = modelMatches.find(item => item.id === payload.vehicleId || item.previousIds.includes(payload.vehicleId)) || modelMatches[0];
        if (!vehicle && payload.manual !== true) return sendJson(res, 404, { error: 'vehicle is not indexed in the local catalog' });
        if (!vehicle && bridge.game.manualVehicleSpawn !== true)
          return sendJson(res, 409, { error: 'Le spawn direct par ID exige le pont GTA à jour.' });
        if (vehicle?.spawnable === false) return sendJson(res, 409, { error: 'DLC installé mais absent de dlclist.xml' });
        if (payload.livery !== undefined && !(vehicle?.liveries || []).includes(Number(payload.livery))) {
          return sendJson(res, 400, { error: 'livery is not verified for this vehicle' });
        }
        const allowedExtras = vehicle?.extras || [];
        if (payload.extras !== undefined && (!Array.isArray(payload.extras) || payload.extras.some(extra => !allowedExtras.includes(Number(extra))))) {
          return sendJson(res, 400, { error: 'extras are not verified for this vehicle' });
        }
        if (payload.mode !== undefined && !['front', 'driver'].includes(payload.mode)) return sendJson(res, 400, { error: 'invalid spawn mode' });
      }
      if (body.action === 'map.waypoint') {
        const p = body.payload || {};
        if (![p.x, p.y].every(value => Number.isFinite(value)) || Math.abs(p.x) > 10000 || Math.abs(p.y) > 10000) {
          return sendJson(res, 400, { error: 'invalid map coordinate' });
        }
        for (let i = commandQueue.length - 1; i >= 0; i--) {
          if (commandQueue[i].action === 'map.waypoint') commandQueue.splice(i, 1);
        }
      }
      const command = {
        id: crypto.randomUUID(),
        action: body.action,
        payload: body.action === 'duty.start' ? {} : body.payload || {},
        requestedAt: new Date().toISOString()
      };
      if (body.action === 'duty.start') command.gameSession = bridge.game.gameSession;
      commandQueue.push(command);
      log('Command queued: ' + command.action);
      return sendJson(res, 202, { queued: true, id: command.id });
    }
    return sendJson(res, 404, { error: 'unknown API route' });
  }

  if (pathname.startsWith('/tiles/')) return serveTile(res, pathname.slice('/tiles/'.length).split('/'));
  if (pathname.startsWith('/captures/')) return serveCapture(res, pathname.slice('/captures/'.length).split('/'));
  if (pathname.startsWith('/previews/')) return servePreview(res, pathname.slice('/previews/'.length).split('/'));
  if (pathname.startsWith('/emblems/')) return serveEmblem(res, pathname.slice('/emblems/'.length).split('/'));
  if (pathname.startsWith('/garage-photos/')) return serveGarageImage(res, pathname, 'garage-photos');
  if (pathname.startsWith('/garage-emblems/')) return serveGarageImage(res, pathname, 'garage-emblems');

  let file = pathname === '/' ? path.join(WEB_DIR, 'index.html') : path.resolve(WEB_DIR, '.' + pathname);
  const relative = path.relative(WEB_DIR, file);
  if (relative.startsWith('..') || path.isAbsolute(relative)) return sendJson(res, 403, { error: 'path rejected' });
  if (pathname === '/vendor/leaflet.js') file = path.join(PROJECT_DIR, 'node_modules', 'leaflet', 'dist', 'leaflet.js');
  if (pathname === '/vendor/leaflet.css') file = path.join(PROJECT_DIR, 'node_modules', 'leaflet', 'dist', 'leaflet.css');
  res.setHeader('Content-Security-Policy', "default-src 'self'; img-src 'self' data: blob:; style-src 'self' 'unsafe-inline'; script-src 'self'; connect-src 'self' ws:; object-src 'none'; base-uri 'self'; frame-ancestors 'none'");
  serveFile(res, file, 'no-store');
}

async function bridgeRequest(req, res) {
  if (!isLoopback(req.socket.remoteAddress)) return sendJson(res, 403, { error: 'loopback only' });
  if (!safeEqual(req.headers.authorization && req.headers.authorization.replace(/^Bearer /, ''), config.localBridgeSecret)) {
    return sendJson(res, 401, { error: 'bridge authentication failed' });
  }
  const url = new URL(req.url, 'http://127.0.0.1');
  const source = req.headers['x-lspdfr-bridge-source'] || 'rage';
  if (source !== 'rage' && source !== 'lspdfr') return sendJson(res, 400, { error: 'unknown bridge source' });
  if (req.method === 'GET' && url.pathname === '/health') return sendJson(res, 200, { service: 'online', managed: MANAGED });
  if (req.method === 'GET' && url.pathname === '/pairing' && pairing)
    return sendJson(res, 200, Object.assign(pairing.issue(config.uiPort), { connectedClients: clients.size }));
  if (req.method === 'POST' && url.pathname === '/pairing/reset' && pairing) {
    pairing.reset();
    for (const client of clients) client.terminate();
    return sendJson(res, 200, { reset: true });
  }
  if (req.method === 'GET' && url.pathname === '/poll') {
    for (let i = commandQueue.length - 1; i >= 0; i--) {
      if ((requiresLspdfr(commandQueue[i].action) || ['duty.start', 'map.waypoint'].includes(commandQueue[i].action)) &&
          Date.now() - Date.parse(commandQueue[i].requestedAt) >= 3000) {
        commandQueue.splice(i, 1);
      }
    }
    const bridge = activeBridge();
    const index = bridge?.source === source
      ? commandQueue.findIndex(command => command.action === 'duty.start'
        ? command.gameSession === bridge.game.gameSession && forceDutyAvailable(bridge)
        : !requiresLspdfr(command.action) || source === 'lspdfr') : -1;
    const command = index >= 0 ? commandQueue.splice(index, 1)[0] : null;
    return sendJson(res, 200, { command });
  }
  if (req.method === 'POST' && url.pathname === '/state') {
    try {
      const body = JSON.parse((await readBody(req, 512 * 1024)).toString('utf8'));
      const { registeredCallouts, ...snapshot } = body;
      const receivedAt = Date.now();
      const callouts = source === 'lspdfr' && Array.isArray(registeredCallouts)
        ? registeredCallouts.filter(row => typeof row?.name === 'string' && typeof row.pack === 'string') : null;
      const calloutKey = callouts && JSON.stringify(callouts);
      const previous = bridgeStates.get(source);
      const calloutCatalogRevision = callouts
        ? (previous?.calloutKey === calloutKey ? previous.game.calloutCatalogRevision : crypto.randomUUID())
        : null;
      const game = Object.assign({ pluginLoaded: true, onDuty: false, pursuit: { active: false }, entities: [] },
        snapshot, { receivedAt: new Date(receivedAt).toISOString(), calloutCatalogRevision });
      const bridge = { source, receivedAt, game, callouts, calloutKey };
      bridgeStates.set(source, bridge);
      if (activeBridge() === bridge) {
        lastPublishedSource = source;
        broadcast('state', currentStatus(bridge));
      }
      return sendJson(res, 200, { accepted: true });
    } catch (error) {
      return sendJson(res, 400, { error: 'invalid state: ' + error.message });
    }
  }
  if (req.method === 'POST' && url.pathname === '/result') {
    try {
      const result = JSON.parse((await readBody(req, 16 * 1024)).toString('utf8'));
      lastCommandResults.unshift(result);
      if (lastCommandResults.length > 20) lastCommandResults.pop();
      broadcast('command-result', result);
      if (result.ok) log('Command completed: ' + String(result.action || 'unknown'));
      else log('Command failed: ' + String(result.action || 'unknown') + ' ' + String(result.error || ''));
      return sendJson(res, 200, { accepted: true });
    } catch (_) {
      return sendJson(res, 400, { error: 'invalid result' });
    }
  }
  return sendJson(res, 404, { error: 'unknown bridge route' });
}

const externalServer = http.createServer((req, res) => {
  Promise.resolve(externalRequest(req, res)).catch(error => {
    log('HTTP error: ' + error.message);
    if (!res.headersSent) sendJson(res, 500, { error: 'internal error' });
    else res.destroy();
  });
});

const bridgeServer = http.createServer((req, res) => {
  Promise.resolve(bridgeRequest(req, res)).catch(error => {
    log('Bridge error: ' + error.message);
    if (!res.headersSent) sendJson(res, 500, { error: 'internal bridge error' });
    else res.destroy();
  });
});

const wss = new WebSocketServer({ noServer: true, perMessageDeflate: false, maxPayload: 16 * 1024 });
externalServer.on('upgrade', (req, socket, head) => {
  if (req.url !== '/ws' || !isPrivateLan(req.socket.remoteAddress) || !acceptsLocalHost(req) || !originMatchesHost(req) ||
      (pairing && !isLoopback(req.socket.remoteAddress) && !pairing.authorize(req.headers.cookie))) {
    socket.destroy();
    return;
  }
  wss.handleUpgrade(req, socket, head, client => wss.emit('connection', client, req));
});

wss.on('connection', client => {
  clients.add(client);
  const cleanup = () => clients.delete(client);
  client.on('close', cleanup);
  client.on('error', cleanup);
  client.send(JSON.stringify({ type: 'snapshot', data: currentStatus(), at: Date.now() }));
});

function reportWebListener() {
  const addresses = [];
for (const [interfaceName, entries] of Object.entries(os.networkInterfaces())) {
  if (/virtualbox|vEthernet|wsl|hyper-v|tap-windows|bluetooth|loopback/i.test(interfaceName)) continue;
  for (const item of entries || []) {
    const lastOctet = Number(item.address.split('.').pop());
    if (!item.internal && item.family === 'IPv4' && isPrivateLan(item.address) &&
        !item.address.startsWith('169.254.') && lastOctet !== 0 && lastOctet !== 255) addresses.push(item.address);
  }
}
  log('Web terminal listening on http://127.0.0.1:' + config.uiPort);
  for (const address of addresses) log('Tablet URL: http://' + address + ':' + config.uiPort);
  log('Game path: ' + (config.gamePath || 'not configured; set GTA_ROOT or edit config.json'));
  log('Bridge key file: ' + CONFIG_FILE);
}

if (MANAGED) {
  (async () => {
    // Publish the actual ports only after both listeners are ready.
    config.bridgePort = await listenWithFallback(bridgeServer, config.bridgePort, '127.0.0.1');
    config.uiPort = await listenWithFallback(externalServer, config.uiPort, '0.0.0.0', [config.bridgePort]);
    saveConfig(config);
    log('Game bridge listening on 127.0.0.1:' + config.bridgePort);
    reportWebListener();
    log('Pairing page (host only): http://127.0.0.1:' + config.uiPort + '/pairing');
    prepareManagedResources();
  })().catch(error => { log('Managed server startup failed: ' + error.message); process.exit(1); });
} else {
  bridgeServer.listen(config.bridgePort, '127.0.0.1', () => {
    log('Game bridge listening on 127.0.0.1:' + config.bridgePort);
  });
  externalServer.listen(config.uiPort, '0.0.0.0', reportWebListener);
}

const heartbeat = setInterval(() => {
  const bridge = activeBridge();
  const source = bridge?.source ?? null;
  if (source !== lastPublishedSource) {
    lastPublishedSource = source;
    broadcast('state', currentStatus(bridge));
  }
}, 1000);

function shutdown() {
  clearInterval(heartbeat);
  externalServer.close();
  bridgeServer.close();
  wss.close();
  log('Terminal stopped.');
}
process.on('SIGINT', shutdown);
process.on('SIGTERM', shutdown);
