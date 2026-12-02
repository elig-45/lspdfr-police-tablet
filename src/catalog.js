'use strict';

const fs = require('fs');
const path = require('path');
const os = require('os');
const { execFile } = require('node:child_process');
const { promisify } = require('node:util');
const { assertOpenIVNotEditing } = require('./openiv-safety');

const execFileAsync = promisify(execFile);

function textBetween(block, tag) {
  const match = block.match(new RegExp('<' + tag + '>([\\s\\S]*?)<\\/' + tag + '>', 'i'));
  return match ? match[1].trim().replace(/&amp;/g, '&').replace(/&lt;/g, '<').replace(/&gt;/g, '>') : '';
}

function safeId(value) {
  return String(value || '').toLowerCase().replace(/[^a-z0-9_-]+/g, '-').replace(/^-+|-+$/g, '') || 'unknown';
}

function categoryFromLoadout(name) {
  const value = String(name || '').toLowerCase();
  if (/air|heli|helicopter/.test(value)) return 'air';
  if (/swat|tactical|noose|riot/.test(value)) return 'tactical';
  if (/motor|bike/.test(value)) return 'motorcycle';
  if (/\bsuv\b/.test(value)) return 'suv';
  if (/high.?speed|pursuit|interceptor/.test(value)) return 'highspeed';
  if (/transport|prisoner|van/.test(value)) return 'transport';
  if (/off.?road|ranger|utility/.test(value)) return 'offroad';
  if (/unmarked|plain.?clothes|detective/.test(value)) return 'unmarked';
  if (/fire|ems|ambulance|medical/.test(value)) return 'emergency';
  return 'patrol';
}

function parseAgencyXml(xml) {
  const agencies = [];
  const vehicleMap = new Map();
  const agencyBlocks = xml.match(/<Agency\b[\s\S]*?<\/Agency>/gi) || [];

  for (const agencyBlock of agencyBlocks) {
    const name = textBetween(agencyBlock, 'Name');
    const shortName = textBetween(agencyBlock, 'ShortName') || name;
    const scriptName = textBetween(agencyBlock, 'ScriptName');
    const textureDictionary = textBetween(agencyBlock, 'TextureDictionary');
    const textureName = textBetween(agencyBlock, 'TextureName');
    const agencyId = safeId(scriptName || shortName);
    const agency = {
      id: agencyId,
      name: name || shortName,
      shortName,
      scriptName,
      emblem: textureName || textureDictionary,
      emblemDictionary: textureDictionary,
      emblemTextureName: textureName,
      badgeModel: textBetween(agencyBlock, 'BadgeModel'),
      vehicles: []
    };
    const loadoutBlocks = agencyBlock.match(/<Loadout\b[\s\S]*?<\/Loadout>/gi) || [];

    for (const loadoutBlock of loadoutBlocks) {
      const loadoutName = textBetween(loadoutBlock, 'Name') || 'Unclassified';
      const vehicleBlocks = loadoutBlock.match(/<Vehicle\b[^>]*>[\s\S]*?<\/Vehicle>/gi) || [];
      for (const vehicleBlock of vehicleBlocks) {
        const model = vehicleBlock.replace(/<\/?Vehicle\b[^>]*>/gi, '').trim();
        if (!/^[a-zA-Z0-9_]+$/.test(model)) continue;
        const attrs = {};
        const openTag = vehicleBlock.match(/^<Vehicle\b([^>]*)>/i);
        if (openTag) {
          const attrRegex = /([a-zA-Z_][\w-]*)\s*=\s*"([^"]*)"/g;
          let attr;
          while ((attr = attrRegex.exec(openTag[1]))) attrs[attr[1]] = attr[2];
        }
        const liveries = String(attrs.livery_multi || attrs.livery || '')
          .split(/[,\s]+/).filter(Boolean).map(Number).filter(Number.isInteger);
        const extras = String(attrs.extras_multi || attrs.extras || '')
          .split(/[,\s]+/).filter(Boolean).map(Number).filter(Number.isInteger);
        const category = categoryFromLoadout(loadoutName);
        const key = agencyId + '|' + model.toLowerCase();
        let entry = vehicleMap.get(key);
        if (!entry) {
          entry = {
            id: key,
            agencyId,
            agencyName: agency.name,
            agencyShortName: shortName,
            model,
            spawnId: model,
            loadouts: [],
            categories: [],
            liveries: [],
            extras: [],
            spawnable: true,
            availability: 'configured in agency.xml',
            photoUrl: null,
            photoAvailable: false,
            source: 'lspdfr/data/agency.xml'
          };
          vehicleMap.set(key, entry);
          agency.vehicles.push(entry.id);
        }
        if (!entry.loadouts.includes(loadoutName)) entry.loadouts.push(loadoutName);
        if (!entry.categories.includes(category)) entry.categories.push(category);
        for (const livery of liveries) if (!entry.liveries.includes(livery)) entry.liveries.push(livery);
        for (const extra of extras) if (!entry.extras.includes(extra)) entry.extras.push(extra);
      }
    }
    agencies.push(agency);
  }
  return { agencies, vehicles: Array.from(vehicleMap.values()) };
}

function readPluginInventory(gamePath) {
  const pluginDir = path.join(gamePath, 'plugins', 'LSPDFR');
  const files = [];
  try {
    for (const entry of fs.readdirSync(pluginDir, { withFileTypes: true })) {
      if (entry.isFile() && entry.name.toLowerCase().endsWith('.dll')) {
        files.push(entry.name.replace(/\.dll$/i, ''));
      }
    }
  } catch (_) {}
  return files.sort((a, b) => a.localeCompare(b));
}

function parseVehicleMetadata(xml) {
  const vehicles = [];
  const blocks = xml.match(/<Item\b[\s\S]*?<\/Item>/gi) || [];
  for (const block of blocks) {
    const model = textBetween(block, 'modelName');
    if (!/^[a-zA-Z0-9_]{1,48}$/.test(model) || /_(hi|lo)$/i.test(model)) continue;
    vehicles.push({
      model,
      type: textBetween(block, 'type'),
      vehicleClass: textBetween(block, 'vehicleClass')
    });
  }
  return vehicles;
}

function categoryFromVehicleMeta(vehicle) {
  const value = (vehicle.model + ' ' + vehicle.type + ' ' + vehicle.vehicleClass).toLowerCase();
  if (/helicopter|heli|plane|aircraft|vehicle_type_heli|vehicle_type_plane/.test(value) || vehicle.model.toLowerCase().includes('air')) return 'air';
  if (/motorcycle|vehicle_type_bike|vehicle_type_quadbike/.test(value)) return 'motorcycle';
  if (/vc_off_road|offroad|off_road/.test(value)) return 'offroad';
  if (/(?:^|[^a-z])suv(?:$|[^a-z])/.test(value) || /vc_suv/.test(value)) return 'suv';
  if (/noose|riot|bearcat|tactical/.test(value)) return 'tactical';
  if (/ambulance|fire|ems|rescue/.test(value)) return 'emergency';
  if (/van|transport|prisoner/.test(value)) return 'transport';
  if (/unmarked|slicktop|detective/.test(value)) return 'unmarked';
  return 'patrol';
}

function findAgencyForDlc(agencies, packName, model) {
  const pack = packName.toLowerCase();
  const modelKey = model.toLowerCase();
  const targets = [];
  if (pack.includes('noose')) targets.push(/noose/);
  if (pack.includes('bravo') || pack.includes('ranger')) targets.push(/sapr|park|ranger/);
  if (pack.includes('lspd')) targets.push(/lspd/);
  if (pack.includes('lssd')) targets.push(/lssd/);
  if (pack.includes('sahp') || pack.includes('sasp')) targets.push(/sahp|sasp/);
  if (pack.includes('fib')) targets.push(/fib/);
  if (pack.includes('iaa')) targets.push(/iaa/);
  if (pack.includes('lsfd')) targets.push(/lsfd|fire/);
  for (const agency of agencies) {
    const short = agency.shortName.toLowerCase().replace(/[^a-z0-9]/g, '');
    if (short && (modelKey.endsWith(short) || new RegExp(short + '(?:[_-]|$)', 'i').test(modelKey))) {
      targets.push(new RegExp(short, 'i'));
    }
  }
  for (const agencyPattern of targets) {
    const agency = agencies.find(item => agencyPattern.test((item.shortName + ' ' + item.name + ' ' + item.scriptName).toLowerCase()));
    if (agency) return agency;
  }
  return null;
}

function filesNamed(root, expression, depthLimit = 8) {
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

async function rageExtract(rage, archive, pattern, output, gamePath, keyCache) {
  const result = await execFileAsync(rage, ['extract', archive, pattern, '-o', output], {
    env: Object.assign({}, process.env, {
      GTAV_PATH: gamePath,
      RAGE_KEYS_CACHE: keyCache,
      RAGE_NO_UPDATE_CHECK: '1'
    }),
    windowsHide: true,
    timeout: 180000,
    maxBuffer: 8 * 1024 * 1024
  });
  return result.stdout || '';
}

function readInventory(dataPath, gamePath) {
  try {
    const inventory = JSON.parse(fs.readFileSync(path.join(dataPath, 'dlc-inventory.json'), 'utf8'));
    return path.resolve(inventory.gamePath).toLowerCase() === path.resolve(gamePath).toLowerCase() ? inventory : null;
  } catch (_) { return null; }
}

function mergeInventory(base, inventory, dataPath) {
  if (!inventory || !Array.isArray(inventory.vehicles)) return base;
  const agenciesById = new Map(base.agencies.map(agency => [agency.id, agency]));
  const vehiclesById = new Map(base.vehicles.map(vehicle => [vehicle.id, vehicle]));
  const existingByModel = new Map();
  for (const vehicle of base.vehicles) {
    const key = vehicle.model.toLowerCase();
    if (!existingByModel.has(key)) existingByModel.set(key, []);
    existingByModel.get(key).push(vehicle);
  }

  for (const discovered of inventory.vehicles) {
    const matches = existingByModel.get(discovered.model.toLowerCase()) || [];
    const targets = matches.length ? matches : [discovered];
    for (const item of targets) {
      let agency = agenciesById.get(item.agencyId);
      if (!agency && item.id) agency = agenciesById.get(item.agencyId);
      if (!agency) {
        agency = {
          id: item.agencyId,
          name: item.agencyName,
          shortName: item.agencyShortName,
          scriptName: '',
          emblem: '',
          vehicles: []
        };
        agenciesById.set(agency.id, agency);
        base.agencies.push(agency);
      }
      const target = vehiclesById.get(item.id);
      if (target) {
        target.package = discovered.package;
        target.spawnable = discovered.spawnable;
        target.availability = discovered.availability;
        target.isDlc = true;
      } else {
        const vehicle = Object.assign({}, discovered, {
          photoUrl: null,
          photoAvailable: false,
          source: 'DLC vehicles*.meta'
        });
        const agencyId = safeId(vehicle.agencyId);
        const model = safeId(vehicle.model);
        const photoPath = path.join(dataPath, 'captures', agencyId, model + '.webp');
        if (fs.existsSync(photoPath)) {
          vehicle.photoUrl = '/captures/' + encodeURIComponent(agencyId) + '/' + encodeURIComponent(model) + '.webp';
          vehicle.photoAvailable = true;
        }
        vehiclesById.set(vehicle.id, vehicle);
        base.vehicles.push(vehicle);
        if (!agency.vehicles.includes(vehicle.id)) agency.vehicles.push(vehicle.id);
      }
    }
  }
  base.dlcPackages = inventory.packages || [];
  base.dlcUpdatedAt = inventory.scannedAt || null;
  base.dlcWarnings = inventory.warnings || [];
  base.vehicleSource = 'LSPDFR agency.xml + véhicules des archives dlcpacks RPF';
  base.vehicleCoverage = 'Véhicules configurés et modèles trouvés dans les DLC installés; seuls les DLC déclarés dans dlclist.xml sont activables.';
  return base;
}

async function scanInstalled(gamePath, dataPath) {
  await assertOpenIVNotEditing();
  const base = scan(gamePath, dataPath);
  const updateRpfCandidates = [
    path.join(gamePath, 'mods', 'update', 'update.rpf'),
    path.join(gamePath, 'update', 'update.rpf')
  ];
  const updateRpf = updateRpfCandidates.find(file => fs.existsSync(file));
  const packsRoots = [
    path.join(gamePath, 'update', 'x64', 'dlcpacks'),
    path.join(gamePath, 'mods', 'update', 'x64', 'dlcpacks')
  ].filter(root => fs.existsSync(root));
  const rage = path.resolve(__dirname, '..', 'tools', 'rage.exe');
  const inventory = { gamePath: path.resolve(gamePath), scannedAt: new Date().toISOString(), packages: [], vehicles: [], warnings: [] };
  if (!fs.existsSync(rage) || !updateRpf || packsRoots.length === 0) {
    inventory.warnings.push('RAGE CLI, update.rpf ou un dossier x64/dlcpacks est absent.');
    return mergeInventory(base, inventory, dataPath);
  }

  const workRoot = path.join(dataPath, 'work', 'catalog-' + Date.now() + '-' + process.pid);
  const keyCache = path.join(path.dirname(dataPath), 'rage-cli-key-cache');
  fs.mkdirSync(workRoot, { recursive: true });
  fs.mkdirSync(keyCache, { recursive: true });
  try {
    const dlcListOut = path.join(workRoot, 'dlclist');
    fs.mkdirSync(dlcListOut, { recursive: true });
    let activePacks = new Set();
    try {
      await rageExtract(rage, updateRpf, 'common/data/dlclist.xml', dlcListOut, gamePath, keyCache);
      const listFile = filesNamed(dlcListOut, /dlclist\.xml$/i)[0];
      if (listFile) {
        const xml = fs.readFileSync(listFile, 'utf8');
        const entries = xml.match(/dlcpacks:\/[^/<]+\//gi) || [];
        activePacks = new Set(entries.map(value => value.replace(/^dlcpacks:\//i, '').replace(/\/$/, '').toLowerCase()));
      } else inventory.warnings.push('dlclist.xml n’a pas pu être lu; le statut de chargement des DLC reste inconnu.');
    } catch (error) {
      inventory.warnings.push('Lecture de dlclist.xml impossible: ' + error.message);
    }

    const packageDirectories = new Map();
    for (const packsRoot of packsRoots) {
      let entries = [];
      try { entries = fs.readdirSync(packsRoot, { withFileTypes: true }).filter(entry => entry.isDirectory()); } catch (_) {}
      for (const entry of entries) {
        const key = entry.name.toLowerCase();
        if (!packageDirectories.has(key)) packageDirectories.set(key, entry.name);
      }
    }
    for (const packageName of Array.from(packageDirectories.values()).sort((a, b) => a.localeCompare(b))) {
      const archivesByPath = new Map();
      for (const packsRoot of packsRoots) {
        const packageRoot = path.join(packsRoot, packageName);
        for (const archive of filesNamed(packageRoot, /\.rpf$/i, 5)) {
          const relative = path.relative(packageRoot, archive).toLowerCase().replace(/\\/g, '/');
          archivesByPath.set(relative, archive);
        }
      }
      const archives = Array.from(archivesByPath.values());
      const packageInfo = { name: packageName, active: activePacks.has(packageName.toLowerCase()), archiveCount: archives.length, vehicleCount: 0 };
      inventory.packages.push(packageInfo);
      for (let archiveIndex = 0; archiveIndex < archives.length; archiveIndex++) {
        const archive = archives[archiveIndex];
        const output = path.join(workRoot, safeId(packageName) + '-' + archiveIndex);
        fs.mkdirSync(output, { recursive: true });
        try {
          await rageExtract(rage, archive, '*vehicles*.meta', output, gamePath, keyCache);
        } catch (error) {
          inventory.warnings.push(packageName + ': ' + error.message);
          continue;
        }
        const metaFiles = filesNamed(output, /vehicles.*\.meta$/i, 8);
        for (const metaFile of metaFiles) {
          let metadata;
          try { metadata = fs.readFileSync(metaFile, 'utf8'); } catch (_) { continue; }
          for (const record of parseVehicleMetadata(metadata)) {
            const agency = findAgencyForDlc(base.agencies, packageName, record.model);
            const isActive = packageInfo.active;
            inventory.vehicles.push({
              id: (agency ? agency.id : 'dlc-' + safeId(packageName)) + '|' + record.model.toLowerCase(),
              agencyId: agency ? agency.id : 'dlc-' + safeId(packageName),
              agencyName: agency ? agency.name : 'DLC · ' + packageName,
              agencyShortName: agency ? agency.shortName : packageName,
              model: record.model,
              spawnId: record.model,
              loadouts: [],
              categories: [categoryFromVehicleMeta(record)],
              liveries: [],
              extras: [],
              package: packageName,
              isDlc: true,
              spawnable: isActive,
              availability: isActive ? 'DLC déclaré dans dlclist.xml' : 'DLC installé mais absent de dlclist.xml'
            });
          }
        }
      }
      const packageModels = new Set(inventory.vehicles.filter(item => item.package === packageName).map(item => item.model.toLowerCase()));
      packageInfo.vehicleCount = packageModels.size;
    }
    const unique = new Map();
    for (const vehicle of inventory.vehicles) unique.set(vehicle.id, vehicle);
    inventory.vehicles = Array.from(unique.values());
    fs.writeFileSync(path.join(dataPath, 'dlc-inventory.json'), JSON.stringify(inventory, null, 2), 'utf8');
    return mergeInventory(base, inventory, dataPath);
  } finally {
    const dataRoot = path.resolve(dataPath) + path.sep;
    const target = path.resolve(workRoot);
    if (target.startsWith(dataRoot) && fs.existsSync(target)) fs.rmSync(target, { recursive: true, force: true });
  }
}

function scanWithCachedDlc(gamePath, dataPath) {
  return mergeInventory(scan(gamePath, dataPath), readInventory(dataPath, gamePath), dataPath);
}

function nativeEmblemReference(agency) {
  const dictionary = String(agency.emblemDictionary || '').toLowerCase();
  const textureName = String(agency.emblemTextureName || '').toLowerCase();
  // GTA resource names can contain '+' (for example interior dictionaries).
  // Keep the accepted alphabet narrow because both values become filesystem paths.
  const validResourceName = value => /^[a-z0-9_+.-]{1,128}$/.test(value) && value !== '.' && value !== '..';
  if (!validResourceName(dictionary) || !validResourceName(textureName)) return null;
  return { dictionary, textureName };
}

function nativeEmblemManifest(gamePath, dataPath) {
  try {
    const value = JSON.parse(fs.readFileSync(path.join(dataPath, 'emblems', 'manifest.json'), 'utf8'));
    if (value.schema !== 2 || path.resolve(value.gamePath).toLowerCase() !== path.resolve(gamePath).toLowerCase()) return new Map();
    return new Map(value.entries.map(entry => [entry.agencyId, entry]));
  } catch (_) { return new Map(); }
}

function scan(gamePath, dataPath) {
  const agencyFile = path.join(gamePath, 'lspdfr', 'data', 'agency.xml');
  let parsed = { agencies: [], vehicles: [] };
  let scanError = null;
  try {
    parsed = parseAgencyXml(fs.readFileSync(agencyFile, 'utf8'));
  } catch (error) {
    scanError = error.message;
  }
  const customRoot = path.join(path.dirname(agencyFile), 'custom');
  const customFiles = filesNamed(customRoot, /^agency(?:[_-].+)?\.xml$/i).sort();
  const agenciesById = new Map(parsed.agencies.map(agency => [agency.id, agency]));
  const vehiclesById = new Map(parsed.vehicles.map(vehicle => [vehicle.id, vehicle]));
  for (const file of customFiles) {
    let custom;
    try { custom = parseAgencyXml(fs.readFileSync(file, 'utf8')); } catch { continue; }
    for (const agency of custom.agencies) {
      const previous = agenciesById.get(agency.id);
      if (previous) previous.vehicles = [...new Set([...previous.vehicles, ...agency.vehicles])];
      else agenciesById.set(agency.id, agency);
    }
    for (const vehicle of custom.vehicles) {
      const previous = vehiclesById.get(vehicle.id);
      if (!previous) vehiclesById.set(vehicle.id, { ...vehicle, source: path.relative(gamePath, file).replace(/\\/g, '/') });
      else for (const field of ['loadouts', 'categories', 'liveries', 'extras']) {
        previous[field] = [...new Set([...previous[field], ...vehicle[field]])];
      }
    }
  }
  parsed = { agencies: [...agenciesById.values()], vehicles: [...vehiclesById.values()] };

  for (const vehicle of parsed.vehicles) {
    const agency = safeId(vehicle.agencyId);
    const model = safeId(vehicle.model);
    const photoPath = path.join(dataPath, 'captures', agency, model + '.webp');
    if (fs.existsSync(photoPath)) {
      vehicle.photoUrl = '/captures/' + encodeURIComponent(agency) + '/' + encodeURIComponent(model) + '.webp';
      vehicle.photoAvailable = true;
    }
  }

  const nativeEmblems = nativeEmblemManifest(gamePath, dataPath);
  for (const agency of parsed.agencies) {
    const ref = nativeEmblemReference(agency);
    const entry = nativeEmblems.get(agency.id);
    const file = safeId(agency.id) + '.webp';
    agency.emblemUrl = ref && entry && entry.dictionary === ref.dictionary &&
      entry.textureName === ref.textureName && entry.file === file &&
      fs.existsSync(path.join(dataPath, 'emblems', file)) ? '/emblems/' + encodeURIComponent(safeId(agency.id)) + '.webp' : null;
  }

  return {
    updatedAt: new Date().toISOString(),
    source: agencyFile,
    sourceReadable: !scanError,
    scanError,
    vehicleSource: 'Loadouts LSPDFR de base et personnalisés',
    vehicleCoverage: 'DLC RPF inventory has not been refreshed yet.',
    agencies: parsed.agencies,
    vehicles: parsed.vehicles,
    pluginFiles: readPluginInventory(gamePath),
    // RPF archives are intentionally reported, not edited or silently unpacked.
    rpfArchives: countRpfArchives(path.join(gamePath, 'mods'))
  };
}

function countRpfArchives(root) {
  let count = 0;
  let sample = [];
  function walk(dir, depth) {
    if (depth > 8) return;
    let entries;
    try { entries = fs.readdirSync(dir, { withFileTypes: true }); } catch (_) { return; }
    for (const entry of entries) {
      const full = path.join(dir, entry.name);
      if (entry.isDirectory()) walk(full, depth + 1);
      else if (entry.isFile() && entry.name.toLowerCase().endsWith('.rpf')) {
        count++;
        if (sample.length < 24) sample.push(path.relative(root, full));
      }
    }
  }
  walk(root, 0);
  return { count, sample };
}

module.exports = { scan, scanInstalled, scanWithCachedDlc, parseAgencyXml, parseVehicleMetadata, safeId, nativeEmblemReference };
