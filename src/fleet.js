'use strict';

const fs = require('node:fs');
const path = require('node:path');
const sources = require('../data/garage-sources.json');
const vanillaEmergency = require('../data/vanilla-emergency-vehicles.json');
const vanillaEmergencyModels = new Set(vanillaEmergency.models.map(model => model.toLowerCase()));

const units = {
  lspd_swat: ['lspd', 'SWAT'], lssd_swat: ['lssd', 'SWAT'], bcso_swat: ['bcso', 'SWAT'],
  sahp_swat: ['sahp', 'SWAT'], nysp_swat: ['nysp', 'SWAT'], rhpd_swat: ['rhpd', 'SWAT'], dppd_swat: ['dppd', 'SWAT'],
  lspd_asu: ['lspd', 'Appui aérien'], lssd_asu: ['lssd', 'Appui aérien'], bcso_asu: ['bcso', 'Appui aérien'],
  sahp_asu: ['sahp', 'Appui aérien'], noose_asu: ['noose', 'Appui aérien'],
  lspdm: ['lspd', 'Metro'], hdu: ['lspd', 'Déminage'], pen: ['lspd', 'Stationnement'],
  lsfd_ems: ['lsfd', 'Secours médicaux'], lsfd_fire: ['lsfd', 'Incendie'], lsfd_sta: ['lsfd', 'Caserne'],
  lscofd_ems: ['lscofd', 'Secours médicaux'], lscofd_fire: ['lscofd', 'Incendie'], lscofd_sta: ['lscofd', 'Caserne'],
  bcfd_ems: ['bcfd', 'Secours médicaux'], bcfd_fire: ['bcfd', 'Incendie'], bcfd_sta: ['bcfd', 'Caserne'],
  saf_fire: ['saf', 'Incendie'], saf_leo: ['saf', 'Protection'],
  coastg_swat: ['coastg_guard', 'SWAT'],
  nooseriot: ['noose', 'Maintien de l’ordre'], noose_tru: ['noose', 'Unité tactique'], noose_pia: ['noose', 'PIA'],
  fibs: ['fib', 'SWAT'], fib_swat: ['fib', 'Groupe d’intervention'], fib_police: ['fib', 'Police du FIB'],
  gruppe_sechsad: ['gruppe_sechs', 'Transport blindé'], bobcat_secad: ['bobcat_sec', 'Transport blindé'],
  lls_secad: ['lls_sec', 'Transport blindé'], chuff_ad: ['chuff_sec', 'Transport blindé']
};
const extraAgencies = {
  usaf: { id: 'usaf', name: 'U.S. Air Force Police', shortName: 'USAF', scriptName: '' },
  lslg_ems: { id: 'lslg_ems', name: 'Los Santos Lifeguard', shortName: 'LSLG' },
  gtav_emergency: vanillaEmergency.fallbackAgency,
  lscofd: { id: 'lscofd', name: 'Los Santos County Fire Department', shortName: 'LSCoFD' },
  bcfd: { id: 'bcfd', name: 'Blaine County Fire Department', shortName: 'BCFD' },
  saf: { id: 'saf', name: 'San Andreas Fire', shortName: 'SAF' }
};

function safeId(value) {
  return String(value || '').toLowerCase().replace(/[^a-z0-9_-]+/g, '-').replace(/^-+|-+$/g, '') || 'unknown';
}

function readDecisions(dataPath) {
  try {
    return JSON.parse(fs.readFileSync(path.join(dataPath, 'garage-media-decisions.json'), 'utf8')) || {};
  } catch {
    return {};
  }
}

function reviewVisual(candidate, action) {
  if (action === 'rejected') return { state: 'missing' };
  if (!candidate) return { state: 'missing' };
  return { ...candidate, state: action === 'approved' ? 'approved' : 'candidate' };
}

function vehicleVisual(vehicle, dataPath, decisions) {
  const model = safeId(vehicle.spawnId);
  const agency = vehicle.agencyId || 'unassigned';
  const captureIds = [agency, ...vehicle.previousIds.map(id => id.split('|')[0])];
  for (const id of new Set(captureIds)) {
    if (fs.existsSync(path.join(dataPath, 'captures', safeId(id), model + '.webp'))) {
      return { state: 'approved', image: '/captures/' + safeId(id) + '/' + model + '.webp', credit: 'Image importée' };
    }
  }
  const pack = String(vehicle.package || '').toLowerCase();
  const candidate = sources.photoCandidates[pack + '|' + model];
  const localFile = candidate && safeId(candidate.file) + '.webp';
  const visual = localFile && fs.existsSync(path.join(dataPath, 'garage-photos', localFile))
    ? { image: '/garage-photos/' + localFile, source: candidate.source || vehicle.packSource, credit: candidate.credit } : null;
  const decision = decisions['vehicle:' + vehicle.id];
  if (candidate?.verified === true && decision !== 'rejected' && decision?.state !== 'rejected') {
    return visual ? { ...visual, state: 'approved' } : { state: 'missing' };
  }
  return reviewVisual(visual, decision);
}

// Official emblems are versioned assets; legacy imports remain readable for migration.
function resolveAgencyEmblem(id, dataPath) {
  if (typeof id !== 'string' || !/^[a-z0-9_-]{1,64}$/.test(id)) return null;
  const file = id + '.webp';
  const bundled = path.join(__dirname, '..', 'data', 'garage-emblems', file);
  if (fs.existsSync(bundled) && fs.statSync(bundled).isFile()) return { file: bundled, bundled: true };
  const legacy = path.join(dataPath, 'garage-emblems', file);
  if (fs.existsSync(legacy) && fs.statSync(legacy).isFile()) return { file: legacy, bundled: false };
  return null;
}

function agencyVisual(agency, dataPath, decisions) {
  const nativeTexture = String(agency.emblemDictionary || '').toLowerCase() + '#' +
    String(agency.emblemTextureName || '').toLowerCase();
  // dia_security is a full prop/texture atlas (keys and handcuffs), not a crest.
  // Keep the exact LSPDFR reference in the cache, but render the versioned SASPA crest.
  const standaloneBadge = nativeTexture !== 'dia_security#dia_security';
  if (standaloneBadge && agency.emblemUrl === '/emblems/' + agency.id + '.webp' &&
      fs.existsSync(path.join(dataPath, 'emblems', agency.id + '.webp'))) {
    return { state: 'approved', image: agency.emblemUrl, credit: 'Texture LSPDFR locale' };
  }
  const emblem = resolveAgencyEmblem(agency.id, dataPath);
  if (emblem) {
    return { state: 'approved', image: '/garage-emblems/' + agency.id + '.webp', credit: emblem.bundled ? 'Écusson fourni' : 'Image importée' };
  }
  return { state: 'missing' };
}

function buildFleet(catalog, dataPath) {
  const decisions = readDecisions(dataPath);
  const aliases = {};
  const agencies = new Map();
  const hasStateParks = catalog.agencies.some(agency => agency.id === 'sasp');
  const divisionFor = id => id === 'sapr' && hasStateParks ? ['sasp', 'Rangers'] : units[id];
  for (const agency of catalog.agencies) {
    if (agency.id.startsWith('dlc-')) continue;
    const division = divisionFor(agency.id);
    if (division) aliases[agency.id] = division[0];
    else agencies.set(agency.id, { ...agency, vehicles: [] });
  }

  const vehicles = new Map();
  for (const item of catalog.vehicles) {
    const model = String(item.spawnId || item.model).toLowerCase();
    const pack = sources.packs[String(item.package || '').toLowerCase()];
    const specific = pack?.vehicles?.[model];
    const division = configuredDivision(item);
    const configured = item.source !== 'DLC vehicles*.meta';
    const documentedAgency = specific ? specific[0] : pack?.agency;
    let agencyId = division?.[0] || (configured ? item.agencyId : documentedAgency);
    if (agencyId === 'sapr' && hasStateParks) agencyId = 'sasp';
    if (!agencyId && !pack && ['lspdbuffalostxum', 'lspdbuffsumk'].includes(model) &&
        String(item.package || '').toLowerCase() === 'lspdumkbuffalo') agencyId = 'lspd';
    if (!agencyId && vanillaEmergencyModels.has(model)) {
      agencyId = vanillaEmergency.fallbackAgencyByModel[model] || vanillaEmergency.fallbackAgency.id;
    }
    if (agencyId && !agencies.has(agencyId) && extraAgencies[agencyId]) {
      agencies.set(agencyId, { ...extraAgencies[agencyId], vehicles: [] });
    }
    const agency = agencies.get(agencyId);
    if (!agency) continue;
    const id = (agency?.id || 'unassigned') + '|' + model;
    const categories = specific?.[2] && !configured ? [specific[2]] : [...(item.categories || [])];
    if (specific?.[2] && !categories.includes(specific[2])) categories.push(specific[2]);
    const vehicle = vehicles.get(id);
    if (vehicle) {
      for (const [field, values] of Object.entries({
        loadouts: item.loadouts || [], categories, liveries: item.liveries || [], extras: item.extras || [],
        units: division ? [division[1]] : [], previousIds: [item.id]
      })) vehicle[field] = [...new Set([...vehicle[field], ...values])];
      continue;
    }
    vehicles.set(id, {
      ...item, id, agencyId: agency?.id || null, agencyName: agency?.name || 'Sans agence attribuée',
      agencyShortName: agency?.shortName || '', name: specific?.[1] || item.model,
      packName: pack?.name || item.package || null, packSource: pack?.source || null,
      units: division ? [division[1]] : [], previousIds: [item.id],
      loadouts: [...(item.loadouts || [])], categories,
      liveries: [...(item.liveries || [])], extras: [...(item.extras || [])]
    });
    if (agency) agency.vehicles.push(id);
  }

  const representedModels = new Set([...vehicles.values()].map(vehicle => String(vehicle.spawnId || vehicle.model).toLowerCase()));
  for (const model of vanillaEmergencyModels) {
    if (representedModels.has(model)) continue;
    const agencyId = vanillaEmergency.fallbackAgencyByModel[model] || vanillaEmergency.fallbackAgency.id;
    if (!agencies.has(agencyId)) agencies.set(agencyId, { ...extraAgencies[agencyId], vehicles: [] });
    const agency = agencies.get(agencyId);
    const id = agency.id + '|' + model;
    const vehicle = {
      id, agencyId: agency.id, agencyName: agency.name, agencyShortName: agency.shortName,
      model, spawnId: model, name: model, package: null, packName: 'Véhicules GTA V', packSource: null,
      source: vanillaEmergency.source, availability: 'Modèle officiel classé VC_EMERGENCY', isDlc: false,
      spawnable: true, loadouts: [], categories: vanillaEmergency.fallbackCategoriesByModel[model] || ['patrol'],
      liveries: [], extras: [], units: [], previousIds: []
    };
    vehicles.set(id, vehicle);
    agency.vehicles.push(id);
    representedModels.add(model);
  }

  for (const vehicle of vehicles.values()) {
    vehicle.visual = vehicleVisual(vehicle, dataPath, decisions);
    vehicle.photoAvailable = vehicle.visual.state === 'approved';
    vehicle.photoUrl = vehicle.photoAvailable ? vehicle.visual.image : null;
  }
  for (const agency of agencies.values()) agency.visual = agencyVisual(agency, dataPath, decisions);

  return { ...catalog, agencies: [...agencies.values()], agencyAliases: aliases, vehicles: [...vehicles.values()] };

  function configuredDivision(vehicle) {
    return vehicle.source === 'DLC vehicles*.meta' ? null : divisionFor(vehicle.agencyId);
  }
}

function saveDecision(dataPath, key, decision) {
  const decisions = readDecisions(dataPath);
  decisions[key] = decision;
  const file = path.join(dataPath, 'garage-media-decisions.json');
  fs.writeFileSync(file + '.tmp', JSON.stringify(decisions, null, 2), 'utf8');
  fs.renameSync(file + '.tmp', file);
}

module.exports = { buildFleet, saveDecision, resolveAgencyEmblem };
