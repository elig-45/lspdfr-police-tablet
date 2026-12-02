'use strict';

(function () {
  const tablet = document.body.classList.contains('tablet-shell');
  const CATEGORY_LABELS = {
    patrol: 'Patrouille', tactical: 'Tactique', air: 'Aérien', motorcycle: 'Moto', suv: 'SUV', highspeed: 'Interception',
    transport: 'Transport', offroad: 'Tout-terrain', unmarked: 'Banalisé', emergency: 'Secours',
    classic: 'Rétro', k9: 'Unité canine', marine: 'Maritime', utility: 'Service technique'
  };
  const AGENCY_PALETTES = {
    inactive: { accent: '#53687c', bright: '#d2dbe3', rgb: '83, 104, 124', bg: '#15191d', panel: '#20252b', raised: '#292f35', soft: '#1b2025', line: '#394148', lineBright: '#4b565f' },
    municipal: { accent: '#42678a', bright: '#bfd0df', rgb: '66, 103, 138', bg: '#171c21', panel: '#22292f', raised: '#2b333a', soft: '#1d2328', line: '#40494f', lineBright: '#59646d' },
    sheriff: { accent: '#947648', bright: '#dfc99e', rgb: '148, 118, 72', bg: '#1d1b17', panel: '#28251f', raised: '#302b22', soft: '#242119', line: '#4b4234', lineBright: '#66583f' },
    county: { accent: '#737d4e', bright: '#cbd0a5', rgb: '115, 125, 78', bg: '#1b1d18', panel: '#25281f', raised: '#2e3225', soft: '#20231c', line: '#414438', lineBright: '#59604a' },
    highway: { accent: '#92493f', bright: '#e1b4a8', rgb: '146, 73, 63', bg: '#1e1918', panel: '#29211f', raised: '#332724', soft: '#211c1a', line: '#4c3a36', lineBright: '#604843' },
    federal: { accent: '#647383', bright: '#c3cdd5', rgb: '100, 115, 131', bg: '#1a1d21', panel: '#24282d', raised: '#2b3036', soft: '#1e2226', line: '#424950', lineBright: '#5a646e' },
    fire: { accent: '#a14d3e', bright: '#ecc0ad', rgb: '161, 77, 62', bg: '#211b19', panel: '#2a221f', raised: '#352925', soft: '#241e1b', line: '#4d3a33', lineBright: '#644a40' }
  };
  const state = {
    status: null,
    catalog: null,
    selectedAgency: 'all',
    selectedVehicle: null,
    category: '',
    pack: '',
    search: '',
    favorites: new Set(JSON.parse(localStorage.getItem('sa-mobile-command-favorites') || '[]')),
    recentIds: JSON.parse(localStorage.getItem('sa-mobile-command-recent') || '[]'),
    collection: 'all',
    followPlayer: true,
    map: null,
    mapLayer: null,
    mapMetadata: null,
    mapResizeObserver: null,
    mapFirstShown: false,
    mapCenteredOnPlayer: false,
    stations: [],
    stationLayer: null,
    waypointMarker: null,
    pendingWaypoint: null,
    route: null,
    routeKey: null,
    markers: new Map(),
    callouts: { revision: null, rows: [], selected: null, loading: false, error: '', sending: false },
    filters: { player: true, vehicle: true, cops: true, backups: true, suspects: true, targets: true },
    spawnPending: false,
    spawnRequestId: null,
    spawnCooldownUntil: 0,
    spawnCooldownTimer: null,
    toastTimer: null
  };

  const el = (id) => document.getElementById(id);

  function enrichControlRecord(record) {
    if (!record || !state.catalog) return record;
    const model = String(record.model || '').toLowerCase().replace(/[^a-z0-9]/g, '');
    if (!model) return record;
    const matches = (state.catalog.vehicles || []).filter(vehicle =>
      String(vehicle.spawnId || '').toLowerCase().replace(/[^a-z0-9]/g, '') === model);
    const approvedPhotos = [...new Set(matches.filter(vehicle => vehicle.photoAvailable === true && vehicle.photoUrl)
      .map(vehicle => vehicle.photoUrl))];
    const enriched = { ...record };
    if (approvedPhotos.length === 1) enriched.vehiclePhotoUrl = approvedPhotos[0];
    else delete enriched.vehiclePhotoUrl;
    return enriched;
  }

  function showToast(message, isError) {
    const toast = el('toast');
    toast.textContent = message;
    toast.classList.toggle('is-error', !!isError);
    toast.classList.add('is-visible');
    clearTimeout(state.toastTimer);
    state.toastTimer = setTimeout(() => toast.classList.remove('is-visible'), 3000);
  }

  async function api(path, options) {
    const config = Object.assign({ method: 'GET', headers: {}, credentials: 'omit' }, options || {});
    if (config.body && !(config.body instanceof Blob)) config.headers['Content-Type'] = 'application/json';
    const response = await fetch(path, config);
    let result = {};
    try { result = await response.json(); } catch (_) {}
    if (!response.ok) {
      const error = new Error(result.error || ('Erreur HTTP ' + response.status));
      error.retryAfterMs = Number(result.retryAfterMs) || 0;
      throw error;
    }
    return result;
  }

  async function loadCatalog() {
    state.catalog = await api('/api/catalog');
    renderCatalog();
    if (state.status?.game) updateStatus(state.status);
  }

  function connectSocket() {
    const protocol = location.protocol === 'https:' ? 'wss:' : 'ws:';
    const socket = new WebSocket(protocol + '//' + location.host + '/ws');
    state.socket = socket;
    socket.addEventListener('open', () => {
      if (!state.catalog) loadCatalog().catch(error => showToast(error.message, true));
    });
    socket.addEventListener('message', event => {
      let packet;
      try { packet = JSON.parse(event.data); } catch (_) { return; }
      if (packet.type === 'snapshot' || packet.type === 'state') updateStatus(packet.data);
      if (packet.type === 'command-result') {
        if (packet.data.record) packet.data.record = enrichControlRecord(packet.data.record);
        if (packet.data.action === 'map.waypoint' && !packet.data.ok && state.pendingWaypoint?.id === packet.data.id) {
          state.pendingWaypoint = null;
          renderNavigation();
        }
        if (document.body.classList.contains('tablet-shell')) {
          document.dispatchEvent(new CustomEvent('terminal:result', { detail: packet.data }));
        }
        if (packet.data.action === 'vehicle.spawn') {
          if (packet.data.ok && packet.data.vehicleId) {
            state.recentIds = [packet.data.vehicleId, ...state.recentIds.filter(id => id !== packet.data.vehicleId)].slice(0, 20);
            localStorage.setItem('sa-mobile-command-recent', JSON.stringify(state.recentIds));
            if (state.catalog) renderVehicleList(state.catalog.vehicles || []);
          }
          if (!state.spawnRequestId || state.spawnRequestId === packet.data.id) {
            state.spawnPending = false;
            state.spawnRequestId = null;
          }
          if (packet.data.ok) extendSpawnCooldown(spawnCooldownMs());
          updateVehicleSpawnAvailability();
        }
        if (!tablet || (packet.data.action !== 'duty.start' && (packet.data.action !== 'map.waypoint' || !packet.data.ok))) {
          showToast(packet.data.ok ? (packet.data.message || 'Commande exécutée.') : (packet.data.error || 'La commande a échoué.'), !packet.data.ok);
        }
      }
      if (packet.type === 'catalog') loadCatalog().catch(() => {});
    });
    socket.addEventListener('close', () => {
      updateStatus({ map: state.status?.map });
      setTimeout(() => {
        if (state.socket === socket) connectSocket();
      }, 1800);
    });
  }

  function updateStatus(status) {
    state.status = status || {};
    const connected = !!state.status.gameConnected;
    const game = state.status.game || {};
    if (state.catalog) {
      if (game.controlTarget) game.controlTarget = enrichControlRecord(game.controlTarget);
      if (game.controlLookup) game.controlLookup = enrichControlRecord(game.controlLookup);
    }
    const onDuty = connected && !!game.onDuty;
    const dispatchAvailable = connected && !!game.lspdfrApiAvailable;
    const pursuit = game.pursuit || {};

    el('connection-lamp').classList.toggle('is-online', connected);
    el('connection-lamp').classList.toggle('is-duty', onDuty);
    el('connection-label').textContent = connected ? (onDuty ? 'En service' : 'Jeu connecté') : 'Hors ligne';
    if (!tablet) {
      el('duty-label').textContent = onDuty ? 'En service'
        : dispatchAvailable ? 'Hors service' : connected ? 'LSPDFR en attente' : 'En attente du jeu';
      document.querySelector('.duty-chip').classList.toggle('is-duty', onDuty);
      el('pursuit-label').textContent = pursuit.active ? 'Active' : 'Aucune';
      el('pursuit-label').style.color = pursuit.active ? '#e28374' : '';
      el('pursuit-indicator').classList.toggle('is-active', !!pursuit.active);
      document.querySelector('.dispatch-footer .live-indicator').classList.toggle('is-online', connected);
      el('dispatch-footnote').textContent = !connected
        ? 'En attente de la connexion au jeu.'
        : dispatchAvailable ? 'Commandes disponibles pour l’unité en service.'
          : 'GTA est connecté. Les renforts et les menus attendent le chargement de l’adaptateur LSPDFR.';
    }
    updateAgencyBranding(game, connected, onDuty);

    document.querySelectorAll('.dispatch-button').forEach(button => {
      const needsLspdfr = button.dataset.action.startsWith('dispatch.');
      const needsPursuitService = button.dataset.pursuitService === 'true';
      const needsTrafficStop = button.dataset.action === 'dispatch.k9';
      if (needsTrafficStop) button.classList.toggle('is-hidden', !dispatchAvailable || !game.trafficStopActive);
      button.disabled = !connected || (needsLspdfr && !dispatchAvailable) ||
        (needsTrafficStop && (!game.trafficStopActive || !game.backupApiAvailable)) ||
        (needsPursuitService && (!game.pursuit?.active || !game.backupApiAvailable));
      button.title = button.disabled
        ? !connected ? 'GTA V est hors ligne' : needsPursuitService && dispatchAvailable
          ? 'Poursuite et Ultimate Backup requis' : 'Adaptateur LSPDFR en attente'
        : '';
    });
    el('garage-manual-spawn').disabled = !connected || !game.manualVehicleSpawn;
    updateVehicleSpawnAvailability();
    const position = game.player;
    el('map-unit-coords').textContent = position && Number.isFinite(position.x) ? ('X ' + Number(position.x).toFixed(1) + ' · Y ' + Number(position.y).toFixed(1)) : 'Position indisponible';
    const entities = Array.isArray(game.entities) ? game.entities : [];
    const unitCount = Number.isFinite(pursuit.unitCount) ? pursuit.unitCount : entities.filter(entity => entity.kind === 'cop').length;
    const suspectCount = Number.isFinite(pursuit.suspectCount) ? pursuit.suspectCount : entities.filter(entity => entity.kind === 'suspect').length;
    const targetCount = Number.isFinite(pursuit.targetVehicleCount) ? pursuit.targetVehicleCount : entities.filter(entity => entity.kind === 'targetVehicle').length;
    const backupCount = Number.isFinite(game.backupUnitCount) ? game.backupUnitCount : entities.filter(entity => entity.kind === 'backup').length;
    el('map-unit-count').textContent = String(unitCount);
    el('map-backup-count').textContent = String(backupCount);
    el('map-suspect-count').textContent = String(suspectCount);
    el('map-target-count').textContent = String(targetCount);
    const callout = game.callout || {};
    el('map-pursuit-status').textContent = pursuit.active
      ? 'Poursuite · ' + unitCount + ' unité(s) · ' + suspectCount + ' cible(s)'
      : backupCount ? 'Renforts UB · ' + backupCount + ' agent(s) actif(s)'
        : callout.active ? 'Intervention · ' + (callout.name || 'en cours')
        : game.pursuitApiAvailable ? 'Aucun incident actif' : 'Données LSPDFR indisponibles';
    el('map-live-pill').classList.toggle('is-offline', !connected);
    el('map-live-label').textContent = connected ? 'En direct' : 'Hors ligne';
    updateConnectionModal();
    updateMapAvailability(state.status.map);
    renderMarkers();
    syncCalloutCatalog();
    if (document.body.classList.contains('tablet-shell')) {
      document.dispatchEvent(new CustomEvent('terminal:status', { detail: state.status }));
    }
  }

  function normalizeAgency(value) {
    return String(value || '').toLowerCase().replace(/[^a-z0-9]/g, '');
  }

  function activeAgencyProfile(game, onDuty) {
    const rawCode = onDuty && game && game.player && game.player.agency;
    if (!rawCode) return null;
    const code = String(rawCode);
    const key = normalizeAgency(code);
    const agencies = state.catalog && Array.isArray(state.catalog.agencies) ? state.catalog.agencies : [];
    const alias = Object.entries(state.catalog?.agencyAliases || {}).find(([name]) => normalizeAgency(name) === key);
    const agency = (alias && agencies.find(item => item.id === alias[1])) || agencies.find(item => [item.id, item.scriptName, item.shortName, item.name]
      .filter(Boolean).some(value => normalizeAgency(value) === key));
    return agency || { id: key, scriptName: code, shortName: code.toUpperCase(), name: code.toUpperCase(), emblemUrl: null };
  }

  function paletteForAgency(agency) {
    if (!agency) return AGENCY_PALETTES.inactive;
    const key = normalizeAgency([agency.id, agency.scriptName, agency.shortName, agency.name].join(' '));
    if (/bcso|blainecounty|park|ranger/.test(key)) return AGENCY_PALETTES.county;
    if (/lssd|sheriff/.test(key)) return AGENCY_PALETTES.sheriff;
    if (/sahp|sasp|statepolice|statehighway|highway/.test(key)) return AGENCY_PALETTES.highway;
    if (/noose|fib|iaa|federal/.test(key)) return AGENCY_PALETTES.federal;
    if (/lsfd|bcfd|fire|rescue|saf/.test(key)) return AGENCY_PALETTES.fire;
    if (/lspd|dppd|rhp|police/.test(key)) return AGENCY_PALETTES.municipal;
    return AGENCY_PALETTES.municipal;
  }

  function tabletAgencyEmblem(agency) {
    if (agency?.visual?.state === 'approved') return agency.visual.image;
    // Older exports assigned the Sheriff texture to every agency using dia_police.
    if (agency?.emblemDictionary === 'dia_police' && !/^lssd(?:_|$)/.test(agency.id)) return null;
    return agency?.emblemUrl;
  }

  function setAgencyMark(target, agency, fallback, tablet) {
    const imageUrl = agency?.visual?.state === 'approved' ? agency.visual.image : tablet ? tabletAgencyEmblem(agency) : agency?.emblemUrl;
    const textFallback = tablet ? '' : agency ? agencyMarkText(agency) : fallback;
    if (target.dataset.displayedMark === (imageUrl || textFallback)) return;
    target.dataset.displayedMark = imageUrl || textFallback;
    target.replaceChildren();
    target.classList.toggle('has-emblem', !!imageUrl);
    if (imageUrl) {
      const image = document.createElement('img');
      image.className = 'agency-live-emblem';
      image.src = imageUrl;
      image.alt = agency.name ? 'Écusson ' + agency.name : 'Écusson local';
      image.onerror = () => {
        image.remove();
        target.classList.remove('has-emblem');
        target.textContent = textFallback;
      };
      target.appendChild(image);
    } else target.textContent = textFallback;
  }

  function agencyMarkText(agency) {
    const value = String(agency && (agency.shortName || agency.scriptName || agency.id || agency.name) || 'SA').trim();
    const words = value.split(/\s+/).filter(Boolean);
    if (words.length > 1) return words.map(word => word[0]).join('').slice(0, 4).toUpperCase();
    return value.replace(/[^a-z0-9]/gi, '').slice(0, 4).toUpperCase();
  }

  function updateAgencyBranding(game, connected, onDuty) {
    const agency = activeAgencyProfile(game, onDuty);
    const tablet = document.body.classList.contains('tablet-shell');
    const department = agency || (tablet && state.catalog?.agencies?.find(item => item.id === 'lspd'));
    const palette = paletteForAgency(agency);
    const root = document.documentElement;
    root.dataset.agency = agency ? normalizeAgency(agency.id || agency.scriptName) : 'inactive';
    root.dataset.agencyTheme = Object.keys(AGENCY_PALETTES).find(key => AGENCY_PALETTES[key] === palette);
    root.style.setProperty('--brass', palette.accent);
    root.style.setProperty('--brass-bright', palette.bright);
    root.style.setProperty('--agency-rgb', palette.rgb);
    root.style.setProperty('--bg', palette.bg);
    root.style.setProperty('--panel', palette.panel);
    root.style.setProperty('--panel-raised', palette.raised);
    root.style.setProperty('--panel-soft', palette.soft);
    root.style.setProperty('--line', palette.line);
    root.style.setProperty('--line-bright', palette.lineBright);

    const shortName = agency ? (agency.shortName || agency.scriptName || agency.id) : '';
    el('agency-kicker').textContent = agency ? shortName + ' · En service' : connected ? 'Prise de service non démarrée' : 'En attente de connexion au jeu';
    el('agency-header-name').textContent = department?.name || (tablet ? 'Los Santos Police Department' : 'Poste de patrouille');
    el('agency-product-name').textContent = agency ? 'Poste de patrouille mobile' : 'LSPDFR · Centre de dispatch mobile';
    if (!tablet) {
      el('dispatch-agency-kicker').textContent = agency ? shortName + ' · Dispatch' : connected ? 'Dispatch · Hors service' : 'Dispatch · En attente du jeu';
      el('unit-label').textContent = agency ? shortName : connected ? 'Hors service' : '—';
    }
    el('garage-agency-kicker').textContent = agency ? shortName + ' · Parc automobile' : 'Parc automobile · Agences installées';
    el('map-agency-kicker').textContent = agency ? shortName + ' · Carte de patrouille' : 'San Andreas · Carte de patrouille';
    el('map-unit-name').textContent = agency ? agency.name : connected ? 'Hors service' : 'Hors ligne';
    setAgencyMark(el('top-agency-logo'), department, 'SA', tablet);
    setAgencyMark(el('map-avatar'), agency, 'SA', tablet);
    const title = tablet ? 'LSPDFR Police Tablet' : 'Poste de patrouille LSPDFR';
    document.title = agency ? shortName + ' — ' + title : title;
  }

  function updateConnectionModal() {
    const status = state.status || {};
    const game = status.game || {};
    const connected = !!status.gameConnected;
    el('service-status').textContent = status.service === 'online' ? 'En ligne' : 'Hors ligne';
    el('plugin-status').textContent = connected ? 'Chargé' : 'Absent';
    el('game-status').textContent = connected ? (game.onDuty ? 'En patrouille' : 'Connecté') : 'Non connecté';
    el('lspdfr-api-status').textContent = connected ? (game.lspdfrApiAvailable ? 'Détectée' : 'Absente') : 'Jeu hors ligne';
    el('agency-api-status').textContent = !connected ? 'Jeu hors ligne'
      : !game.agencyApiAvailable ? 'Getter absent'
        : game.onDuty ? String(game.player && game.player.agency || 'En service') : 'Hors service';
    el('pursuit-api-status').textContent = connected
      ? game.pursuitApiAvailable ? (game.pursuit && game.pursuit.active ? 'Poursuite active' : 'Disponible') : 'Absente'
      : 'Jeu hors ligne';
    el('backup-api-status').textContent = connected
      ? game.backupApiAvailable ? 'Disponible · ' + Number(game.backupUnitCount || 0) + ' unité(s)' : 'Non détectée'
      : 'Jeu hors ligne';
    el('map-status').textContent = status.map && status.map.available ? 'Tuiles locales prêtes' : 'Source locale manquante';
  }

  async function sendCommand(action, payload, reportError = message => showToast(message, true)) {
    if (!state.status || !state.status.gameConnected) {
      reportError('GTA V / le pont RAGE ne sont pas connectés.');
      return;
    }
    try {
      const result = await api('/api/commands', {
        method: 'POST',
        body: JSON.stringify({ action, payload: payload || {} })
      });
      if (!tablet || !['map.waypoint', 'duty.start'].includes(action)) showToast('Commande envoyée au jeu.');
      return result;
    } catch (error) {
      reportError(error.message, error);
    }
  }

  function selectionAvailable() {
    const game = state.status?.game;
    return !!game?.calloutCatalogRevision && !game.callout?.active && !game.pursuit?.active && !state.callouts.sending;
  }

  function renderCalloutControls() {
    const game = state.status?.game;
    const live = el('callout-live');
    live.textContent = game?.pursuit?.active ? 'Poursuite en cours'
      : game?.callout?.active ? game.callout.name || 'Intervention en cours'
        : game?.calloutCatalogRevision ? 'Radio disponible' : 'En attente de LSPDFR';
    const row = state.callouts.selected;
    el('callout-selection').textContent = row?.name || 'Choisis une intervention';
    el('callout-selection-pack').textContent = row?.pack || '';
    el('callout-start').disabled = !row || !selectionAvailable();
  }

  function renderCallouts() {
    const catalog = state.callouts;
    const filter = el('callout-search').value.trim().toLocaleLowerCase();
    const pack = el('callout-pack').value;
    const matches = catalog.rows.filter(row => (!pack || row.pack === pack) &&
      (!filter || (row.name + ' ' + row.pack).toLocaleLowerCase().includes(filter)));
    const list = el('callout-list');
    list.replaceChildren(...matches.map(row => {
      const item = document.createElement('li');
      const button = document.createElement('button');
      const title = document.createElement('strong');
      const source = document.createElement('small');
      button.type = 'button';
      button.className = 'callout-row';
      button.setAttribute('aria-pressed', String(row === catalog.selected));
      title.textContent = row.name;
      source.textContent = row.pack;
      button.append(title, source);
      button.addEventListener('click', () => {
        list.querySelector('[aria-pressed="true"]')?.setAttribute('aria-pressed', 'false');
        catalog.selected = row;
        button.setAttribute('aria-pressed', 'true');
        renderCalloutControls();
      });
      item.append(button);
      return item;
    }));
    const empty = el('callout-empty');
    empty.hidden = matches.length > 0;
    empty.textContent = catalog.error || (catalog.loading ? 'Lecture des interventions enregistrées…'
      : !state.status?.game?.onDuty ? 'Prends ton service pour charger les interventions.'
        : !catalog.revision ? 'Catalogue indisponible. Vérifie la version de l’adaptateur LSPDFR.'
          : catalog.rows.length ? 'Aucune intervention ne correspond à la recherche.'
            : 'Aucune intervention enregistrée pour cette patrouille.');
    el('callout-count').textContent = catalog.revision ? matches.length + ' / ' + catalog.rows.length
      : 'En attente du catalogue';
    renderCalloutControls();
  }

  function syncCalloutCatalog() {
    if (!el('panel-callouts').classList.contains('is-active')) return;
    const catalog = state.callouts;
    const revision = state.status?.game?.calloutCatalogRevision ?? null;
    renderCalloutControls();
    if (catalog.revision === revision) return;
    const previousSelection = catalog.selected?.name;
    catalog.revision = revision;
    catalog.rows = [];
    catalog.selected = null;
    catalog.loading = !!revision;
    catalog.error = '';
    const packs = el('callout-pack');
    const previousPack = packs.value;
    packs.replaceChildren(new Option('Tous les packs', ''));
    renderCallouts();
    if (!revision) return;
    api('/api/callouts').then(result => {
      if (catalog.revision !== revision) return;
      if (result.revision !== revision) {
        catalog.revision = null;
        return;
      }
      catalog.rows = result.callouts;
      catalog.selected = catalog.rows.find(row => row.name === previousSelection) || null;
      const names = [...new Set(catalog.rows.map(row => row.pack))].sort();
      packs.append(...names.map(name => new Option(name, name)));
      if (names.includes(previousPack)) packs.value = previousPack;
    }).catch(error => {
      if (catalog.revision === revision) catalog.error = error.message;
    }).finally(() => {
      if (catalog.revision === revision) {
        catalog.loading = false;
        renderCallouts();
      }
    });
  }

  async function refreshCatalog() {
    const button = el('refresh-catalog');
    button.disabled = true;
    const previous = button.textContent;
    button.textContent = 'Lecture des DLC…';
    try {
      state.catalog = await api('/api/catalog/refresh', { method: 'POST', body: '{}' });
      renderCatalog();
      showToast('Catalogue local actualisé · ' + state.catalog.vehicles.length + ' modèles indexés.');
    } finally {
      button.disabled = false;
      button.textContent = previous;
    }
  }

  function renderCatalog() {
    const catalog = state.catalog;
    if (!catalog) return;
    const agencies = catalog.agencies || [];
    const vehicles = catalog.vehicles || [];
    el('catalog-count').textContent = String(vehicles.length);
    el('agency-count').textContent = String(agencies.length);
    renderAgencyList(agencies);
    renderCategoryFilter(vehicles);
    renderPackFilter(vehicles);
    renderVehicleList(vehicles);
    renderGarageReview();
    if (state.status) {
      const game = state.status.game || {};
      updateAgencyBranding(game, !!state.status.gameConnected, !!state.status.gameConnected && !!game.onDuty);
    }
  }

  function renderAgencyList(agencies) {
    const list = el('agency-list');
    list.replaceChildren();
    const allButton = document.createElement('button');
    allButton.type = 'button';
    allButton.className = 'agency-item' + (state.selectedAgency === 'all' ? ' is-active' : '');
    allButton.setAttribute('aria-label', 'Toutes les agences, ' + (state.catalog.vehicles || []).length + ' véhicules');
    allButton.title = 'Toutes les agences · ' + (state.catalog.vehicles || []).length + ' véhicules';
    allButton.innerHTML = '<span class="agency-emblem-placeholder agency-all-mark" aria-hidden="true">TOUT</span><span class="agency-copy"><strong>Toutes</strong><small>' + (state.catalog.vehicles || []).length + '</small></span>';
    allButton.addEventListener('click', () => {
      state.selectedAgency = 'all';
      state.selectedVehicle = null;
      renderCatalog();
    });
    list.appendChild(allButton);

    for (const agency of agencies) {
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'agency-item' + (state.selectedAgency === agency.id ? ' is-active' : '');
      const count = (agency.vehicles || []).length;
      const emblemUrl = agency.visual?.state === 'approved' ? agency.visual.image : null;
      const emblem = emblemUrl
        ? '<img class="agency-emblem" src="' + escapeHtml(emblemUrl) + '" alt="" loading="lazy">'
        : '<span class="agency-emblem-placeholder" aria-hidden="true"></span>';
      const shortName = agency.shortName || agency.scriptName || agency.id;
      button.setAttribute('aria-label', agency.name + ', ' + count + (count === 1 ? ' véhicule' : ' véhicules'));
      button.title = agency.name + ' · ' + count + (count === 1 ? ' véhicule' : ' véhicules');
      button.innerHTML = emblem + '<span class="agency-copy"><strong>' + escapeHtml(shortName) + '</strong><small>' + count + ' véh.</small></span>';
      button.addEventListener('click', () => {
        state.selectedAgency = agency.id;
        state.selectedVehicle = null;
        renderCatalog();
      });
      list.appendChild(button);
    }
    const unassigned = (state.catalog.vehicles || []).filter(vehicle => !vehicle.agencyId).length;
    if (unassigned) {
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'agency-item garage-unassigned' + (state.selectedAgency === 'unassigned' ? ' is-active' : '');
      button.setAttribute('aria-label', 'Sans agence attribuée, ' + unassigned + ' véhicules');
      button.title = 'Sans agence attribuée · ' + unassigned + ' véhicules';
      button.innerHTML = '<span class="agency-emblem-placeholder agency-all-mark" aria-hidden="true">—</span><span class="agency-copy"><strong>Sans agence</strong><small>' + unassigned + '</small></span>';
      button.addEventListener('click', () => {
        state.selectedAgency = 'unassigned';
        state.selectedVehicle = null;
        renderCatalog();
      });
      list.append(button);
    }
  }

  function renderCategoryFilter(vehicles) {
    const select = el('category-filter');
    const chosen = select.value;
    const categories = new Set();
    const units = new Set();
    for (const item of vehicles) {
      for (const category of item.categories || []) categories.add(category);
      for (const unit of item.units || []) units.add(unit);
    }
    select.replaceChildren(new Option('Toutes catégories', ''));
    Array.from(categories).sort().forEach(category => {
      select.add(new Option(CATEGORY_LABELS[category] || category, category));
    });
    for (const unit of [...units].sort()) select.add(new Option('Unité · ' + unit, 'unit:' + unit));
    select.value = [...select.options].some(option => option.value === chosen) ? chosen : '';
    state.category = select.value;
  }

  function renderPackFilter(vehicles) {
    const select = el('garage-pack-filter');
    const packs = new Map(vehicles.filter(vehicle => vehicle.package).map(vehicle => [vehicle.package, vehicle.packName]));
    select.replaceChildren(new Option('Tous les packs', ''));
    for (const [id, label] of [...packs].sort((a, b) => a[1].localeCompare(b[1]))) select.add(new Option(label, id));
    if (!packs.has(state.pack)) state.pack = '';
    select.value = state.pack;
  }

  function matchingIds(vehicle) { return [vehicle.id, ...(vehicle.previousIds || [])]; }
  function isFavorite(vehicle) { return matchingIds(vehicle).some(id => state.favorites.has(id)); }
  function recentPosition(vehicle) { return state.recentIds.findIndex(id => matchingIds(vehicle).includes(id)); }
  function searchKey(value) {
    return String(value || '').normalize('NFD').replace(/\p{M}/gu, '').trim().toLowerCase();
  }

  function filteredVehicles(vehicles) {
    const query = searchKey(state.search);
    const exact = query && vehicles.filter(vehicle => searchKey(vehicle.spawnId) === query);
    if (exact?.length) return exact;
    const terms = query.split(/\s+/).filter(Boolean);
    return vehicles.filter(vehicle => {
      if (state.selectedAgency !== 'all' && (vehicle.agencyId || 'unassigned') !== state.selectedAgency) return false;
      if (state.category.startsWith('unit:')) {
        if (!(vehicle.units || []).includes(state.category.slice(5))) return false;
      } else if (state.category && !(vehicle.categories || []).includes(state.category)) return false;
      if (state.pack && vehicle.package !== state.pack) return false;
      if (state.collection === 'favorites' && !isFavorite(vehicle)) return false;
      if (state.collection === 'recent' && recentPosition(vehicle) < 0) return false;
      const record = searchKey([vehicle.name, vehicle.model, vehicle.spawnId, vehicle.agencyName, vehicle.agencyShortName,
        vehicle.packName, ...(vehicle.loadouts || []), ...(vehicle.units || [])].join(' '));
      return terms.every(term => record.includes(term));
    }).sort((a, b) => {
      if (state.collection === 'recent') return recentPosition(a) - recentPosition(b);
      return Number(isFavorite(b)) - Number(isFavorite(a)) || (a.name || a.model).localeCompare(b.name || b.model);
    });
  }

  function escapeHtml(value) {
    return String(value || '').replace(/[&<>"']/g, char => ({
      '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'
    })[char]);
  }

  function renderVehicleList(vehicles) {
    const target = el('vehicle-grid');
    target.replaceChildren();
    const filtered = filteredVehicles(vehicles);
    const manual = eligibleManualSpawn(vehicles);
    el('garage-manual').classList.toggle('is-hidden', !manual);
    if (manual) el('garage-manual-label').textContent = 'Essai dans GTA V · ' + manual;
    el('garage-manual-spawn').disabled = !state.status?.gameConnected || !state.status?.game?.manualVehicleSpawn;
    el('vehicle-count').textContent = String(filtered.length);
    el('catalog-empty').classList.toggle('is-hidden', filtered.length > 0);
    target.classList.toggle('is-hidden', filtered.length === 0);

    for (const vehicle of filtered) {
      const card = document.createElement('article');
      card.className = 'vehicle-card' + (state.selectedVehicle && state.selectedVehicle.id === vehicle.id ? ' is-selected' : '');
      card.dataset.vehicleId = vehicle.id;
      card.dataset.spawnable = String(vehicle.spawnable !== false);
      const photoUrl = vehicle.photoAvailable ? vehicle.photoUrl : '';
      const photoStatus = vehicle.visual?.state === 'candidate' ? 'Photo à valider' : 'Capture à réaliser';
      const photoCredit = vehicle.visual?.credit || '';
      const photoSource = vehicle.visual?.source || '';
      const photoOrigin = [photoCredit, photoSource].filter(Boolean).join(' · ');
      const spawnName = vehicle.name || vehicle.model;
      const photo = photoUrl
        ? '<img class="is-photo" src="' + escapeHtml(photoUrl) + '" alt="Photo en jeu de ' + escapeHtml(spawnName) + '"' + (photoOrigin ? ' title="' + escapeHtml(photoOrigin) + '"' : '') + ' loading="lazy">'
        : '<div class="photo-missing"><small>' + photoStatus + '</small></div>';
      card.innerHTML =
        '<button type="button" class="vehicle-spawn" aria-label="Faire apparaître ' + escapeHtml(spawnName) + ' · ' + escapeHtml(vehicle.spawnId) + '">' +
        '<div class="vehicle-photo">' + photo + '</div><div class="vehicle-info"><h3>' + escapeHtml(spawnName) + '</h3></div></button>' +
        '<button class="vehicle-fav' + (isFavorite(vehicle) ? ' is-favorite' : '') + '" aria-label="' +
        (isFavorite(vehicle) ? 'Retirer des favoris' : 'Ajouter aux favoris') + '" title="' +
        (isFavorite(vehicle) ? 'Retirer des favoris' : 'Ajouter aux favoris') + '">' + (isFavorite(vehicle) ? '★' : '☆') + '</button>';

      card.querySelector('.vehicle-spawn').addEventListener('click', () => activateVehicle(vehicle));
      card.querySelector('.vehicle-fav').addEventListener('click', event => {
        event.stopPropagation();
        if (isFavorite(vehicle)) matchingIds(vehicle).forEach(id => state.favorites.delete(id));
        else state.favorites.add(vehicle.id);
        localStorage.setItem('sa-mobile-command-favorites', JSON.stringify(Array.from(state.favorites)));
        renderVehicleList(vehicles);
      });
      const image = card.querySelector('.vehicle-photo img');
      if (image) image.addEventListener('error', () => {
        card.querySelector('.vehicle-photo').innerHTML = '<div class="photo-missing"><small>Photo indisponible</small></div>';
      }, { once: true });
      target.appendChild(card);
    }
    if (state.selectedVehicle && !filtered.some(item => item.id === state.selectedVehicle.id)) {
      state.selectedVehicle = null;
      updateSelectedVehicleControls();
    }
    updateVehicleSpawnAvailability();
  }

  function eligibleManualSpawn(vehicles) {
    const query = state.search.trim();
    return /^[a-zA-Z0-9_]{1,48}$/.test(query) &&
      !vehicles.some(vehicle => vehicle.spawnId.toLowerCase() === query.toLowerCase()) ? query : null;
  }

  function renderGarageReview() {
    if (!el('garage-review').open || !state.catalog) return;
    const kind = el('garage-review-kind').value;
    const filter = el('garage-review-state').value;
    const query = searchKey(el('garage-review-query').value);
    const entries = kind === 'agency' ? state.catalog.agencies : state.catalog.vehicles;
    const matches = entries.filter(entry => {
      const visual = entry.visual?.state || 'missing';
      const text = searchKey([entry.name, entry.spawnId, entry.shortName, entry.agencyName, entry.packName].join(' '));
      return text.includes(query) && (filter === 'all' || filter === visual || filter === 'pending' && visual !== 'approved');
    }).sort((a, b) => Number(b.visual?.state === 'candidate') - Number(a.visual?.state === 'candidate') || a.name.localeCompare(b.name));
    const list = el('garage-review-list');
    list.replaceChildren();
    el('garage-review-count').textContent = matches.length ? matches.length + ' visuel(s)' : 'Aucun visuel correspondant.';
    for (const entry of matches) {
      const visual = entry.visual || {};
      const row = document.createElement('li');
      row.innerHTML =
        (visual.image ? '<img class="garage-review-image" src="' + escapeHtml(visual.image) + '" alt="" loading="lazy">' : '') +
        '<div class="garage-review-entry"><strong>' + escapeHtml(entry.name) + '</strong><small>' +
        escapeHtml([entry.spawnId, entry.agencyName, entry.packName].filter(Boolean).join(' · ')) +
        '</small><p>' + (visual.state === 'candidate' ? 'À valider' : visual.state === 'approved' ? 'Validé' : 'Manquant') +
        (visual.credit ? ' · ' + escapeHtml(visual.credit) : '') + '</p></div><div class="garage-review-actions"></div>';
      const actions = row.querySelector('.garage-review-actions');
      const source = visual.source || entry.packSource;
      if (source) {
        const link = document.createElement('a');
        link.href = source;
        link.target = '_blank';
        link.rel = 'noopener noreferrer';
        link.textContent = 'Voir la source';
        actions.append(link);
      }
      if (visual.state === 'candidate') {
        for (const [decision, label] of [['approved', 'Valider'], ['rejected', 'Écarter']]) {
          const button = document.createElement('button');
          button.type = 'button';
          button.className = 'outline-button';
          button.textContent = label;
          button.addEventListener('click', async () => {
            button.disabled = true;
            try {
              await api('/api/catalog/media-review', { method: 'POST', body: JSON.stringify({ kind, id: entry.id, decision }) });
              await loadCatalog();
            } catch (error) {
              button.disabled = false;
              showToast(error.message, true);
            }
          });
          actions.append(button);
        }
      }
      // Agency emblems are maintained in the project, not imported by players.
      if (kind === 'vehicle') {
        const upload = document.createElement('label');
        upload.className = 'outline-button garage-review-import';
        upload.innerHTML = 'Importer<input aria-label="Importer un visuel" type="file" accept="image/png,image/jpeg,image/webp">';
        const fileInput = upload.firstElementChild;
        fileInput.addEventListener('change', async event => {
          const file = event.target.files[0];
          if (!file || fileInput.disabled) return;
          if (!['image/png', 'image/jpeg', 'image/webp'].includes(file.type)) {
            showToast('Choisis une image PNG, JPEG ou WebP.', true);
            fileInput.value = '';
            return;
          }
          if (file.size > 6 * 1024 * 1024 || !file.size) {
            showToast('Image vide ou trop volumineuse (6 Mio maximum).', true);
            fileInput.value = '';
            return;
          }
          const params = new URLSearchParams({ agency: entry.agencyId || 'unassigned', model: entry.spawnId?.toLowerCase() || '' });
          fileInput.disabled = true;
          try {
            await api('/api/catalog/photo?' + params, { method: 'POST', headers: { 'Content-Type': file.type }, body: file });
            await loadCatalog();
            showToast('Photo importée.');
          } catch (error) {
            showToast(error.message, true);
          } finally {
            fileInput.disabled = false;
            fileInput.value = '';
          }
        });
        actions.append(upload);
      }
      list.append(row);
    }
  }

  function selectVehicle(vehicle) {
    state.selectedVehicle = vehicle;
    updateSelectedVehicleControls();
    document.querySelectorAll('#vehicle-grid .vehicle-card').forEach(card => {
      card.classList.toggle('is-selected', card.dataset.vehicleId === vehicle.id);
    });
  }

  function activateVehicle(vehicle) {
    if (vehicle.spawnable === false) {
      showToast('Ce véhicule n’est pas chargé dans cette installation.', true);
      return;
    }
    if (!state.selectedVehicle || state.selectedVehicle.id !== vehicle.id) selectVehicle(vehicle);
    const selected = state.selectedVehicle || vehicle;
    const livery = el('livery-select').value;
    requestVehicleSpawn({
      model: selected.spawnId,
      vehicleId: selected.id,
      mode: el('spawn-mode').value,
      livery: livery === '' ? undefined : Number(livery),
      extras: Array.from(document.querySelectorAll('[data-extra]:checked')).map(input => Number(input.value))
    });
  }

  function spawnCooldownMs() {
    const configured = Number(state.status?.game?.vehicleSpawnCooldownMs);
    return Number.isFinite(configured) && configured >= 0 && configured <= 60000 ? configured : 3000;
  }

  function extendSpawnCooldown(durationMs) {
    const duration = Math.max(0, Math.min(60000, Number(durationMs) || 0));
    if (duration > 0) state.spawnCooldownUntil = Math.max(state.spawnCooldownUntil, Date.now() + duration);
    if (state.spawnCooldownTimer) clearTimeout(state.spawnCooldownTimer);
    state.spawnCooldownTimer = null;
    updateVehicleSpawnAvailability();
  }

  function updateVehicleSpawnAvailability() {
    if (!el('vehicle-grid')) return;
    const connected = !!state.status?.gameConnected;
    const remaining = Math.max(0, state.spawnCooldownUntil - Date.now());
    const blocked = state.spawnPending || remaining > 0;
    document.querySelectorAll('#vehicle-grid .vehicle-card').forEach(card => {
      const unavailable = card.dataset.spawnable === 'false';
      const disabled = !connected || blocked || unavailable;
      card.classList.toggle('is-spawn-blocked', disabled);
      const spawnButton = card.querySelector('.vehicle-spawn');
      if (spawnButton) {
        spawnButton.setAttribute('aria-disabled', String(disabled));
        spawnButton.title = unavailable ? 'Véhicule non chargé dans cette installation'
        : !connected ? 'GTA V hors ligne'
          : state.spawnPending ? 'Spawn en cours…'
            : remaining > 0 ? 'Prochain spawn dans ' + Math.ceil(remaining / 1000) + ' s' : '';
      }
    });
    const game = state.status?.game || {};
    const manual = el('garage-manual-spawn');
    if (manual) manual.disabled = !connected || !game.manualVehicleSpawn || blocked;
    if (remaining > 0 && !state.spawnCooldownTimer) {
      state.spawnCooldownTimer = setTimeout(() => {
        state.spawnCooldownTimer = null;
        state.spawnCooldownUntil = 0;
        updateVehicleSpawnAvailability();
      }, remaining + 20);
    }
  }

  async function requestVehicleSpawn(payload) {
    const remaining = Math.max(0, state.spawnCooldownUntil - Date.now());
    if (state.spawnPending) {
      showToast('Un spawn est déjà en cours.', true);
      return;
    }
    if (remaining > 0) {
      showToast('Attends encore ' + Math.ceil(remaining / 1000) + ' s avant le prochain spawn.', true);
      return;
    }
    state.spawnPending = true;
    state.spawnRequestId = null;
    updateVehicleSpawnAvailability();
    const result = await sendCommand('vehicle.spawn', payload, (message, error) => {
      if (error?.retryAfterMs) extendSpawnCooldown(error.retryAfterMs);
      showToast(message, true);
    });
    if (result?.queued) {
      if (state.spawnPending) state.spawnRequestId = result.id;
      extendSpawnCooldown(spawnCooldownMs());
    } else {
      state.spawnPending = false;
      state.spawnRequestId = null;
      updateVehicleSpawnAvailability();
    }
  }

  function updateSelectedVehicleControls() {
    const vehicle = state.selectedVehicle;
    const select = el('livery-select');
    select.replaceChildren();
    if (!vehicle) {
      select.add(new Option('Choisir un véhicule', ''));
      select.disabled = true;
      el('extras-status').textContent = 'Aucune donnée extra vérifiée';
      return;
    }
    if (vehicle.liveries && vehicle.liveries.length) {
      select.add(new Option('Livrée LSPDFR', ''));
      vehicle.liveries.slice().sort((a, b) => a - b).forEach(id => select.add(new Option('Livery ' + id, String(id))));
      select.disabled = false;
    } else {
      select.add(new Option('Non renseignée', ''));
      select.disabled = true;
    }
    const extrasTarget = el('extras-status');
    extrasTarget.replaceChildren();
    if (vehicle.extras && vehicle.extras.length) {
      for (const extra of vehicle.extras.slice().sort((a, b) => a - b)) {
        const label = document.createElement('label');
        label.className = 'extra-toggle';
        const input = document.createElement('input');
        input.type = 'checkbox';
        input.value = String(extra);
        input.dataset.extra = 'true';
        input.checked = true;
        label.append(input, document.createTextNode('Extra ' + extra));
        extrasTarget.appendChild(label);
      }
    } else extrasTarget.textContent = 'Aucune donnée extra vérifiée';
  }

  function updateMapAvailability(metadata) {
    state.mapMetadata = metadata || null;
    const available = !!(metadata && metadata.available && window.L);
    el('map-missing').classList.toggle('is-hidden', available);
    if (available) {
      initializeMap(metadata);
      el('map-status').textContent = 'Tuiles locales prêtes';
    } else {
      el('map-status').textContent = 'Source locale manquante';
      if (state.map) {
        state.mapResizeObserver?.disconnect();
        state.map.remove();
        state.map = null;
        state.mapLayer = null;
        state.stationLayer = null;
        state.waypointMarker = null;
        state.route = null;
        state.routeKey = null;
        state.mapCenteredOnPlayer = false;
        state.markers.clear();
      }
    }
  }

  function initializeMap(metadata) {
    const mapEl = el('map-canvas');
    if (!mapEl) return;
    const bounds = metadata.bounds || {};
    const mapRatio = (bounds.maxY - bounds.minY) / (bounds.maxX - bounds.minX);
    const maxZoom = Number.isInteger(metadata.maxZoom) ? metadata.maxZoom : 5;
    const basePixels = Number(metadata.width || 256) / Math.pow(2, maxZoom);
    const minZoom = Number.isInteger(metadata.minZoom) ? metadata.minZoom : 0;
    const mapMinZoom = tablet ? Math.min(maxZoom, Math.max(minZoom, 1.25)) : minZoom;
    const mapSignature = JSON.stringify({
      source: metadata.source,
      minZoom,
      maxZoom,
      width: metadata.width,
      bounds,
      viewBounds: metadata.viewBounds || null,
      tileMatrixScale: metadata.tileMatrixScale || 1,
      tileScheme: metadata.tileScheme || 'native',
      tileExtension: metadata.tileExtension || 'webp'
    });
    const dataChanged = !!state.map && state.map._terminalMapSignature !== mapSignature;
    const tileExtension = /^(?:webp|png|jpe?g)$/i.test(String(metadata.tileExtension || ''))
      ? String(metadata.tileExtension).toLowerCase() : 'webp';
    const leafletBounds = [[-mapRatio * basePixels, 0], [0, basePixels]];
    if (!state.map) {
      state.map = L.map(mapEl, {
        crs: L.CRS.Simple, minZoom: mapMinZoom, maxZoom,
        zoomSnap: 0.25, zoomControl: false, attributionControl: true, tap: true, preferCanvas: true
      });
      const initialPlayer = tablet && state.status?.gameConnected ? gameToLatLng(state.status.game?.player) : null;
      const initialPoint = tablet && (initialPlayer || gameToLatLng({ x: 450, y: -993 }));
      state.map.setView(initialPoint || [-mapRatio * basePixels / 2, basePixels / 2],
        Math.min(initialPlayer ? 3.25 : tablet ? 2.5 : 1.25, maxZoom));
      state.map.on('click', event => setWaypointFromMap(event.latlng));
      if (tablet) state.map.on('dragstart', () => setFollowPlayer(false));
      state.map.on('mousemove', event => {
        const bounds = state.mapMetadata && state.mapMetadata.bounds;
        if (!bounds) return;
        const point = latLngToGame(event.latlng);
        el('coordinate-readout').textContent = 'X ' + point.x.toFixed(1) + ' · Y ' + point.y.toFixed(1);
      });
      if (typeof ResizeObserver !== 'undefined') {
        state.mapResizeObserver = new ResizeObserver(entries => {
          const entry = entries[entries.length - 1];
          if (!entry || entry.contentRect.width <= 0 || entry.contentRect.height <= 0 || !state.map) return;
          requestAnimationFrame(() => {
            if (!state.map) return;
            state.map.invalidateSize({ pan: false, debounceMoveend: true });
            if (!state.map._terminalInitialFit) fitMapToWorld();
            state.map._terminalSize = mapEl.clientWidth + 'x' + mapEl.clientHeight;
            renderMarkers();
          });
        });
        state.mapResizeObserver.observe(mapEl);
      }
    } else if (dataChanged) {
      state.map.setMinZoom(mapMinZoom);
      state.map.setMaxZoom(maxZoom);
      state.map._terminalInitialFit = false;
      state.mapCenteredOnPlayer = false;
      if (state.stationLayer) {
        state.stationLayer.remove();
        state.stationLayer = null;
      }
      state.routeKey = null;
    }
    state.map._terminalMapSignature = mapSignature;
    const styles = metadata.styles || ['game'];
    const style = styles.includes('game') ? 'game' : styles[0];
    const roadmap = tablet && style === 'roadmap' && metadata.tileScheme === 'gtadb';
    mapEl.classList.toggle('is-roadmap', roadmap);
    const tileUrl = '/tiles/' + encodeURIComponent(style) + '/{z}/{x}/{y}.' + tileExtension;
    if (!state.mapLayer || state.mapLayer._style !== style || state.mapLayer._mapSignature !== mapSignature) {
      if (state.mapLayer) state.map.removeLayer(state.mapLayer);
      state.mapLayer = L.tileLayer(tileUrl, {
        minZoom, maxZoom,
        errorTileUrl: roadmap ? 'data:image/svg+xml,%3Csvg xmlns=%22http://www.w3.org/2000/svg%22 width=%221%22 height=%221%22%3E%3Cpath fill=%22%231862ad%22 d=%22M0 0h1v1H0z%22/%3E%3C/svg%3E' : '',
        noWrap: true, bounds: leafletBounds, attribution: escapeHtml(metadata.attribution || 'Local map source')
      });
      state.mapLayer._style = style;
      state.mapLayer._mapSignature = mapSignature;
      state.mapLayer.addTo(state.map);
      if (!roadmap) state.mapLayer.on('tileerror', () => showToast('Une tuile locale est introuvable.', true));
    }
    const mapSize = mapEl.clientWidth + 'x' + mapEl.clientHeight;
    if (mapEl.clientWidth > 0 && mapEl.clientHeight > 0 && state.map._terminalSize !== mapSize) {
      state.map.invalidateSize({ pan: false });
      state.map._terminalSize = mapSize;
    }
    renderMarkers();
    if (tablet && !state.stationLayer) renderStations();
    if (dataChanged && mapEl.clientWidth > 0) refreshVisibleMap(true);
  }

  function gameToLatLng(position) {
    const bounds = state.mapMetadata && state.mapMetadata.bounds;
    if (!bounds || !position) return null;
    const x = Number(position.x);
    const y = Number(position.y);
    if (!Number.isFinite(x) || !Number.isFinite(y)) return null;
    if (bounds.maxX <= bounds.minX || bounds.maxY <= bounds.minY) return null;
    const basePixels = Number(state.mapMetadata.width || 256) / Math.pow(2, state.mapMetadata.maxZoom || 0);
    const worldWidth = bounds.maxX - bounds.minX;
    return [(y - bounds.maxY) / worldWidth * basePixels, (x - bounds.minX) / worldWidth * basePixels];
  }

  function fitMapToWorld() {
    const bounds = state.mapMetadata && state.mapMetadata.bounds;
    if (!state.map || !bounds) return;
    state.map.invalidateSize({ pan: false, debounceMoveend: true });
    if (tablet) {
      const player = state.status?.gameConnected ? gameToLatLng(state.status.game?.player) : null;
      const downtown = state.stations.find(station => station.id === 'downtowninterior');
      const point = player || gameToLatLng(downtown || { x: 450, y: -993 });
      if (point) state.map.setView(point, Math.min(state.map.getMaxZoom(), player ? 3.25 : 2.5), { animate: false });
      state.mapCenteredOnPlayer = Boolean(player);
      state.map._terminalInitialFit = true;
      return;
    }
    const width = Number(state.mapMetadata.width || 256);
    const maxZoom = Number(state.mapMetadata.maxZoom || 0);
    const basePixels = width / Math.pow(2, maxZoom);
    const worldWidth = bounds.maxX - bounds.minX;
    const view = state.mapMetadata.viewBounds || bounds;
    const mapWidthAtBase = (view.maxX - view.minX) / worldWidth * basePixels;
    const mapHeightAtBase = (view.maxY - view.minY) / worldWidth * basePixels;
    const mapSize = state.map.getSize();
    const availableWidth = Math.max(1, mapSize.x - 32);
    const availableHeight = Math.max(1, mapSize.y - 32);
    const fitScale = Math.min(availableWidth / mapWidthAtBase, availableHeight / mapHeightAtBase);
    const minZoom = Number.isInteger(state.mapMetadata.minZoom) ? state.mapMetadata.minZoom : 0;
    const snap = Number(state.map.options.zoomSnap || 0);
    let fitZoom = Math.min(maxZoom, Math.log2(fitScale));
    if (snap > 0) fitZoom = Math.floor(fitZoom / snap) * snap;
    fitZoom = Math.max(minZoom, fitZoom);
    const centerX = (view.minX + view.maxX) / 2;
    const centerY = (view.minY + view.maxY) / 2;
    const center = [
      (centerY - bounds.maxY) / worldWidth * basePixels,
      (centerX - bounds.minX) / worldWidth * basePixels
    ];
    state.map.setView(center, fitZoom, { animate: false });
    state.map._terminalInitialFit = true;
  }

  function latLngToGame(latlng) {
    const bounds = state.mapMetadata.bounds;
    const basePixels = Number(state.mapMetadata.width || 256) / Math.pow(2, state.mapMetadata.maxZoom || 0);
    const worldWidth = bounds.maxX - bounds.minX;
    return {
      x: bounds.minX + latlng.lng / basePixels * worldWidth,
      y: bounds.maxY + latlng.lat / basePixels * worldWidth
    };
  }

  function refreshVisibleMap(forceInitialFit) {
    if (!state.map) return;
    requestAnimationFrame(() => requestAnimationFrame(() => {
      if (!state.map) return;
      const mapEl = el('map-canvas');
      if (!mapEl || mapEl.clientWidth <= 0 || mapEl.clientHeight <= 0) return;
      state.map.invalidateSize({ pan: false, debounceMoveend: true });
      if (forceInitialFit || !state.map._terminalInitialFit) fitMapToWorld();
      state.map._terminalSize = mapEl.clientWidth + 'x' + mapEl.clientHeight;
      renderMarkers();
    }));
  }

  function markerIcon(kind, heading) {
    if (kind === 'player') return L.divIcon({ className: 'terminal-marker', html: '<div class="player-map-icon"><span style="--heading:' + -Number(heading || 0) + 'deg">▲</span></div>', iconSize: [24, 24], iconAnchor: [12, 12] });
    if (kind === 'vehicle') return L.divIcon({ className: 'terminal-marker', html: '<div class="vehicle-map-icon">▰</div>', iconSize: [24, 24], iconAnchor: [12, 12] });
    if (kind === 'cop') return L.divIcon({ className: 'terminal-marker', html: '<div class="unit-map-icon">PD</div>', iconSize: [24, 24], iconAnchor: [12, 12] });
    if (kind === 'backup') return L.divIcon({ className: 'terminal-marker', html: '<div class="backup-map-icon">UB</div>', iconSize: [24, 24], iconAnchor: [12, 12] });
    if (kind === 'targetVehicle') return L.divIcon({ className: 'terminal-marker', html: '<div class="target-vehicle-map-icon">V</div>', iconSize: [24, 24], iconAnchor: [12, 12] });
    return L.divIcon({ className: 'terminal-marker', html: '<div class="suspect-map-icon">S</div>', iconSize: [24, 24], iconAnchor: [12, 12] });
  }

  function renderMarkers() {
    if (!state.map) return;
    if (tablet) renderNavigation();
    if (!state.status || !state.status.gameConnected || !state.mapMetadata || !state.mapMetadata.available) {
      for (const marker of state.markers.values()) state.map.removeLayer(marker);
      state.markers.clear();
      state.mapCenteredOnPlayer = false;
      return;
    }
    const game = state.status.game || {};
    const player = game.player;
    const desired = new Map();

    function addMarker(id, kind, position, label, heading) {
      const filter = kind === 'cop' ? 'cops' : kind === 'backup' ? 'backups' : kind === 'suspect' ? 'suspects' : kind === 'targetVehicle' ? 'targets' : kind;
      if (!state.filters[filter]) return;
      const latlng = gameToLatLng(position);
      if (!latlng) return;
      desired.set(id, { kind, latlng, label, heading });
    }

    addMarker('player', 'player', player, 'Joueur · ' + (player && player.agency || 'LSPDFR'), player && player.heading);
    if (!tablet && game.vehicle?.active) addMarker('vehicle', 'vehicle', game.vehicle, 'Véhicule joueur');
    const entities = !tablet && Array.isArray(game.entities) ? game.entities : [];
    for (const entity of entities) {
      if (entity.kind === 'cop' || entity.kind === 'backup' || entity.kind === 'suspect' || entity.kind === 'targetVehicle') {
        addMarker(entity.kind + ':' + entity.id, entity.kind, entity, entity.label || 'Entité LSPDFR', entity.heading);
      }
    }

    for (const [id, marker] of state.markers) {
      if (!desired.has(id)) { state.map.removeLayer(marker); state.markers.delete(id); }
    }
    for (const [id, data] of desired) {
      if (state.markers.has(id)) {
        const marker = state.markers.get(id);
        if (!marker.getLatLng().equals(data.latlng)) marker.setLatLng(data.latlng);
        if (data.kind === 'player') {
          marker.getElement()?.querySelector('span')?.style.setProperty('--heading', -Number(data.heading || 0) + 'deg');
        }
        if (marker.getTooltip().getContent() !== data.label) marker.setTooltipContent(data.label);
      } else {
        const marker = L.marker(data.latlng, {
          icon: markerIcon(data.kind, data.heading), keyboard: false, zIndexOffset: data.kind === 'player' ? 350 : 0
        }).addTo(state.map);
        marker.bindTooltip(data.label, { direction: 'top', offset: [0, -7] });
        state.markers.set(id, marker);
      }
    }
    if (state.followPlayer && player) {
      const point = gameToLatLng(player);
      if (point) {
        const zoom = tablet ? (state.mapCenteredOnPlayer ? state.map.getZoom() : 3.25)
          : Math.max(state.map.getZoom(), Math.min(2, state.mapMetadata.maxZoom || 5));
        state.map.setView(point, Math.min(zoom, state.map.getMaxZoom()), { animate: false });
        state.mapCenteredOnPlayer = true;
      }
    }
  }

  function renderStations() {
    if (!state.map) return;
    if (state.stationLayer) state.stationLayer.remove();
    state.stationLayer = L.layerGroup().addTo(state.map);
    for (const station of state.stations) {
      const point = gameToLatLng(station);
      if (!point) continue;
      const glyph = station.kind === 'fire' ? 'fire-truck' : 'shield-star-outline';
      const icon = L.divIcon({
        className: 'terminal-marker',
        html: '<div class="map-station-icon"><svg viewBox="0 0 24 24" aria-hidden="true"><use href="/tablet/icons.svg#' + glyph + '"/></svg></div>',
        iconSize: [30, 30], iconAnchor: [15, 15]
      });
      const marker = L.marker(point, { icon, title: station.name }).addTo(state.stationLayer);
      const popup = document.createElement('div');
      const name = document.createElement('strong');
      name.textContent = station.name;
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'outline-button';
      button.textContent = 'Définir le waypoint';
      button.addEventListener('click', () => {
        marker.closePopup();
        setWaypointFromMap(L.latLng(point));
      });
      popup.className = 'map-station-popup';
      popup.append(name, button);
      marker.bindPopup(popup);
    }
  }

  function renderNavigation() {
    const connected = state.status?.gameConnected;
    const actual = connected ? state.status.game?.waypoint : null;
    if (!connected || (actual && state.pendingWaypoint &&
        Math.hypot(actual.x - state.pendingWaypoint.point.x, actual.y - state.pendingWaypoint.point.y) < 3)) {
      state.pendingWaypoint = null;
    }
    const pending = state.pendingWaypoint;
    const point = gameToLatLng(pending?.point || actual);
    if (point) {
      if (!state.waypointMarker) {
        const icon = L.divIcon({
          className: 'terminal-marker', html: '<span class="map-waypoint-icon"></span>',
          iconSize: [30, 36], iconAnchor: [15, 31]
        });
        state.waypointMarker = L.marker(point, { icon, title: 'Waypoint', zIndexOffset: 500 }).addTo(state.map);
      } else if (!state.waypointMarker.getLatLng().equals(point)) state.waypointMarker.setLatLng(point);
      state.waypointMarker.getElement()?.classList.toggle('is-pending', Boolean(pending));
    } else if (state.waypointMarker) {
      state.waypointMarker.remove();
      state.waypointMarker = null;
    }
    const route = !pending && actual && Array.isArray(actual.route) ? actual.route : [];
    const key = JSON.stringify(route);
    if (key === state.routeKey) return;
    state.routeKey = key;
    const points = route.map(pair => Array.isArray(pair) ? gameToLatLng({ x: pair[0], y: pair[1] }) : null).filter(Boolean);
    if (points.length < 2) {
      if (state.route) { state.route.remove(); state.route = null; }
    } else if (state.route) state.route.setLatLngs(points);
    else {
      state.route = L.polyline(points, {
        renderer: L.svg(), color: '#8a36dc', weight: 6, opacity: 0.96, interactive: false, className: 'map-gps-route'
      }).addTo(state.map);
    }
  }

  function setFollowPlayer(following) {
    state.followPlayer = following;
    const button = el('follow-toggle');
    button.classList.toggle('is-selected', following);
    button.setAttribute('aria-pressed', String(following));
    if (!tablet) button.textContent = following ? '◎ Suivi joueur' : '◎ Suivi désactivé';
  }

  async function setWaypointFromMap(latlng) {
    if (!state.mapMetadata || !state.mapMetadata.bounds) return;
    const point = latLngToGame(latlng);
    if (!tablet || !state.status?.gameConnected) return sendCommand('map.waypoint', point);
    const pending = { point };
    state.pendingWaypoint = pending;
    renderNavigation();
    const queued = await sendCommand('map.waypoint', point);
    if (state.pendingWaypoint !== pending) return;
    if (queued) {
      pending.id = queued.id;
      setTimeout(clearPending, 3500);
    } else clearPending();

    function clearPending() {
      if (state.pendingWaypoint !== pending) return;
      state.pendingWaypoint = null;
      if (state.map) renderNavigation();
    }
  }

  function setupEvents() {
    if (tablet) {
      document.addEventListener('terminal:command', async ({ detail }) => {
        const result = await sendCommand(detail.action, detail.payload, detail.onError);
        if (result) detail.onQueued?.(result);
      });
      document.addEventListener('terminal:notice', ({ detail }) => showToast(detail));
    }
    document.querySelectorAll('.tab').forEach(button => button.addEventListener('click', () => {
      document.querySelectorAll('.tab').forEach(tab => tab.classList.toggle('is-active', tab === button));
      document.querySelectorAll('.panel').forEach(panel => panel.classList.toggle('is-active', panel.id === 'panel-' + button.dataset.tab));
      if (button.dataset.tab === 'map') {
        const firstShow = !state.mapFirstShown;
        state.mapFirstShown = true;
        refreshVisibleMap(firstShow);
      }
      if (button.dataset.tab === 'callouts') {
        renderCallouts();
        syncCalloutCatalog();
      }
    }));

    window.addEventListener('resize', refreshVisibleMap, { passive: true });

    document.querySelectorAll('.dispatch-button').forEach(button => button.addEventListener('click', () => {
      sendCommand(button.dataset.action);
    }));
    el('callout-search').addEventListener('input', renderCallouts);
    el('callout-pack').addEventListener('change', renderCallouts);
    el('callout-start').addEventListener('click', async () => {
      const catalog = state.callouts;
      if (!catalog.selected || !selectionAvailable()) return;
      catalog.sending = true;
      renderCalloutControls();
      const queued = await sendCommand('callout.start', { name: catalog.selected.name });
      setTimeout(() => {
        catalog.sending = false;
        renderCalloutControls();
      }, queued ? 2000 : 0);
    });

    el('vehicle-search').addEventListener('input', event => {
      state.search = event.target.value;
      if (state.catalog) renderVehicleList(state.catalog.vehicles || []);
    });
    el('category-filter').addEventListener('change', event => {
      state.category = event.target.value;
      if (state.catalog) renderVehicleList(state.catalog.vehicles || []);
    });
    el('garage-pack-filter').addEventListener('change', event => {
      state.pack = event.target.value;
      if (state.catalog) renderVehicleList(state.catalog.vehicles || []);
    });
    el('garage-manual-spawn').addEventListener('click', () => {
      const model = eligibleManualSpawn(state.catalog?.vehicles || []);
      if (model) requestVehicleSpawn({ model, manual: true, mode: el('spawn-mode').value });
    });
    el('garage-review-open').addEventListener('click', () => {
      el('garage-review').showModal();
      renderGarageReview();
    });
    for (const id of ['garage-review-kind', 'garage-review-state', 'garage-review-query']) {
      el(id).addEventListener(id.endsWith('query') ? 'input' : 'change', renderGarageReview);
    }
    el('collection-filter').addEventListener('change', event => {
      state.collection = event.target.value;
      if (state.catalog) renderVehicleList(state.catalog.vehicles || []);
    });
    el('refresh-catalog').addEventListener('click', () => refreshCatalog().catch(error => showToast(error.message, true)));

    el('follow-toggle').addEventListener('click', () => {
      setFollowPlayer(!state.followPlayer);
      if (state.followPlayer) renderMarkers();
    });
    el('recenter-map').addEventListener('click', () => {
      setFollowPlayer(true);
      if (tablet || !state.status?.gameConnected || !state.status.game?.player) fitMapToWorld();
      renderMarkers();
    });
    el('zoom-in').addEventListener('click', () => { if (state.map) state.map.zoomIn(); });
    el('zoom-out').addEventListener('click', () => { if (state.map) state.map.zoomOut(); });
    document.querySelectorAll('[data-map-filter]').forEach(input => input.addEventListener('change', () => {
      state.filters[input.dataset.mapFilter] = input.checked;
      renderMarkers();
    }));

    el('settings-button').addEventListener('click', () => el('connection-modal').classList.remove('is-hidden'));
    el('connection-close').addEventListener('click', () => el('connection-modal').classList.add('is-hidden'));
    el('connection-modal').addEventListener('click', event => { if (event.target.id === 'connection-modal') el('connection-modal').classList.add('is-hidden'); });
  }

  function start() {
    setupEvents();
    connectSocket();
    if (tablet) api('/api/map/stations').then(stations => {
      state.stations = Array.isArray(stations) ? stations : [];
      renderStations();
    }).catch(() => {});
    if (new URLSearchParams(location.search).get('garage') === 'visuels') {
      document.querySelector('.tab[data-tab="garage"]').click();
      el('garage-review-open').click();
    }
  }

  start();
})();
