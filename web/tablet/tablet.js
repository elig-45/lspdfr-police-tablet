'use strict';

const dispatchIcons = {
  'dispatch.code2': 'car-emergency',
  'dispatch.code3': 'alarm-light',
  'dispatch.k9': 'paw',
  'dispatch.swat': 'shield-star-outline',
  'dispatch.air': 'helicopter',
  'dispatch.panic': 'alert',
  'vehicle.repair': 'wrench'
};

function icon(name) {
  return '<svg class="tablet-icon" viewBox="0 0 24 24" aria-hidden="true" focusable="false"><use href="/tablet/icons.svg#' + name + '"/></svg>';
}

function make(tag, className, markup) {
  const node = document.createElement(tag);
  node.className = className;
  node.innerHTML = markup;
  return node;
}

async function startTablet() {
  const response = await fetch('/', { cache: 'no-store' });
  if (!response.ok) throw new Error('Terminal indisponible');
  const documentSource = new DOMParser().parseFromString(await response.text(), 'text/html');
  const app = documentSource.getElementById('application');
  if (!app) throw new Error('Interface source introuvable');
  app.querySelectorAll('script').forEach(script => script.remove());
  document.body.replaceChildren(app);

  const at = (id) => document.getElementById(id);
  const main = app.querySelector('main');
  const nav = app.querySelector('.tabs');
  app.append(nav);
  nav.classList.add('tablet-navigation');
  nav.replaceChildren();
  const sections = [
    ['dispatch', 'Intervention', 'radio-handheld'],
    ['control', 'Contrôle', 'card-account-details-outline'],
    ['map', 'Carte', 'map-outline'],
    ['garage', 'Garage', 'car-estate'],
    ['callouts', 'Appels', 'clipboard-text-outline']
  ];
  for (const [id, label, glyph] of sections) {
    const tab = make('button', 'tab' + (id === 'dispatch' ? ' is-active' : ''), icon(glyph) +
      '<span>' + label + '</span>');
    tab.dataset.tab = id;
    nav.append(tab);
  }
  const tabs = [...nav.querySelectorAll('.tab')];
  const navigate = (id) => tabs.find(tab => tab.dataset.tab === id)?.click();
  const header = app.querySelector('.topbar');
  const department = at('agency-header-name');
  department.textContent = 'Los Santos Police Department';
  department.after(make('span', 'tablet-product', 'LSPDFR Police Tablet'));
  at('top-agency-logo').replaceChildren();
  at('settings-button').innerHTML = icon('information-outline');
  header.querySelector('.top-brand').after(make('a', 'tablet-classic', 'Vue classique'));
  header.querySelector('.tablet-classic').href = '/';
  const topStatus = header.querySelector('.top-status');
  const fullscreen = make('button', 'icon-button tablet-fullscreen', '');
  fullscreen.type = 'button';
  const screenAwake = make('button', 'icon-button tablet-screen-awake', '');
  screenAwake.type = 'button';
  topStatus.append(fullscreen, screenAwake);
  const fullscreenActive = () => Boolean(document.fullscreenElement || document.webkitFullscreenElement);
  function updateFullscreen() {
    const active = fullscreenActive();
    const label = active ? 'Quitter le plein écran' : 'Plein écran';
    fullscreen.innerHTML = icon(active ? 'fullscreen-exit' : 'fullscreen');
    fullscreen.setAttribute('aria-label', label);
    fullscreen.setAttribute('aria-pressed', String(active));
    fullscreen.title = label;
  }
  updateFullscreen();
  for (const event of ['fullscreenchange', 'webkitfullscreenchange']) document.addEventListener(event, updateFullscreen);
  fullscreen.addEventListener('click', async () => {
    const root = document.documentElement;
    const active = fullscreenActive();
    const target = active ? document : root;
    const toggle = active ? (document.exitFullscreen || document.webkitExitFullscreen)
      : (root.requestFullscreen || root.webkitRequestFullscreen);
    try {
      if (!toggle) throw new Error();
      await toggle.call(target);
    } catch {
      document.dispatchEvent(new CustomEvent('terminal:notice', { detail: 'Le plein écran est indisponible dans ce navigateur.' }));
    }
  });
  const noSleep = typeof window.NoSleep === 'function' ? new window.NoSleep() : null;
  let screenAwakeEnabled = false;
  function updateScreenAwake() {
    const label = screenAwakeEnabled ? 'Autoriser la mise en veille' : 'Garder l’écran allumé';
    screenAwake.innerHTML = icon(screenAwakeEnabled ? 'lock-open-variant-outline' : 'lock-outline');
    screenAwake.setAttribute('aria-label', label);
    screenAwake.setAttribute('aria-pressed', String(screenAwakeEnabled));
    screenAwake.title = screenAwakeEnabled ? 'Écran maintenu allumé — désactiver' : label;
    screenAwake.classList.toggle('is-selected', screenAwakeEnabled);
  }
  updateScreenAwake();
  screenAwake.addEventListener('click', async () => {
    if (screenAwakeEnabled) {
      noSleep?.disable();
      screenAwakeEnabled = false;
      updateScreenAwake();
      return;
    }
    if (!noSleep) {
      document.dispatchEvent(new CustomEvent('terminal:notice', { detail: 'Le maintien de l’écran est indisponible dans ce navigateur.' }));
      return;
    }
    try {
      await noSleep.enable();
      screenAwakeEnabled = true;
    } catch (error) {
      noSleep.disable();
      const reason = error?.name === 'NotAllowedError'
        ? 'Le navigateur ou le mode économie d’énergie a refusé la demande.'
        : 'Vérifie que le navigateur autorise le maintien de l’écran.';
      document.dispatchEvent(new CustomEvent('terminal:notice', { detail: 'Impossible de garder l’écran allumé. ' + reason }));
    }
    updateScreenAwake();
  });

  const dispatch = at('panel-dispatch');
  dispatch.setAttribute('aria-label', 'Intervention');
  const dispatchHeading = dispatch.querySelector('.dispatch-heading');
  dispatchHeading.replaceChildren();
  dispatchHeading.classList.add('is-hidden');
  const pursuitTitle = make('h1', 'is-hidden', 'Poursuite en cours');
  dispatch.querySelector('.dispatch-context').remove();
  dispatch.querySelector('.dispatch-footer').remove();
  const grid = dispatch.querySelector('.dispatch-grid');
  const original = Object.fromEntries([...grid.querySelectorAll('[data-action]')].map(button => [button.dataset.action, button]));
  function action(id, title, caption, glyph = dispatchIcons[id]) {
    const button = original[id].cloneNode(true);
    if (title) button.querySelector('.button-title').textContent = title;
    if (caption) button.querySelector('.button-caption').textContent = caption;
    button.querySelector('.dispatch-glyph').innerHTML = icon(glyph);
    return button;
  }
  const panic = () => action('dispatch.panic', 'Appel de détresse', 'Renfort immédiat');
  const repair = () => action('vehicle.repair', 'Réparer et laver', 'Véhicule de service');
  function service(id, title, caption, glyph, inPursuit = false) {
    const button = action('dispatch.air', title, caption, glyph);
    button.dataset.action = 'dispatch.' + id;
    if (inPursuit) button.dataset.pursuitService = 'true';
    button.disabled = true;
    return button;
  }
  dispatchHeading.append(pursuitTitle);
  const dutyDialog = make('dialog', 'tablet-duty-dialog', `
    <span class="tablet-duty-symbol">${icon('shield-star-outline')}</span>
    <h1 id="tablet-duty-title">Reprendre le service</h1>
    <p id="tablet-duty-message" role="status"></p>
    <button id="tablet-duty-start" type="button" class="primary-button">Reprendre le service · Force Duty</button>`);
  dutyDialog.setAttribute('aria-labelledby', 'tablet-duty-title');
  dutyDialog.setAttribute('aria-describedby', 'tablet-duty-message');
  dutyDialog.addEventListener('cancel', event => event.preventDefault());
  app.append(dutyDialog);
  const dutyStart = at('tablet-duty-start');
  const dutyMessage = at('tablet-duty-message');
  let dutyRequest = null;
  let dutyError = '';
  function renderDutyAction() {
    const chasing = !!latestStatus?.game?.pursuit?.active;
    pursuitTitle.classList.toggle('is-hidden', !chasing);
    dispatchHeading.classList.toggle('is-hidden', !chasing);

    const offDuty = latestStatus?.gameConnected && (latestStatus.dutyState === 'off-duty' ||
      (!latestStatus.dutyState && latestStatus.game?.onDuty === false));
    if (!offDuty) {
      if (dutyDialog.open) dutyDialog.close();
      if (dutyRequest) clearTimeout(dutyRequest.timeout);
      dutyRequest = null;
      dutyError = '';
      return;
    }

    const available = !!latestStatus.forceDutyAvailable;
    dutyStart.disabled = !available || !!dutyRequest;
    const label = dutyRequest ? 'Demande en cours…' : 'Reprendre le service · Force Duty';
    if (dutyStart.textContent !== label) dutyStart.textContent = label;
    const message = dutyRequest ? 'En attente de la confirmation de LSPDFR.'
      : dutyError || (available ? 'Garde GTA V au premier plan sur le PC.'
        : 'Reprends le contrôle dans GTA V et ferme la console RPH pour activer Force Duty.');
    if (dutyMessage.textContent !== message) dutyMessage.textContent = message;
    if (!dutyDialog.open) dutyDialog.showModal();
  }
  function failDutyRequest(request, message) {
    if (dutyRequest !== request) return;
    clearTimeout(request.timeout);
    dutyRequest = null;
    dutyError = message;
    renderDutyAction();
  }
  dutyStart.addEventListener('click', () => {
    if (!latestStatus?.forceDutyAvailable || dutyStart.disabled) return;
    const request = {};
    dutyRequest = request;
    dutyError = '';
    request.timeout = setTimeout(() => failDutyRequest(request, 'LSPDFR n’a pas confirmé la reprise du service.'), 8000);
    renderDutyAction();
    document.dispatchEvent(new CustomEvent('terminal:command', {
      detail: {
        action: 'duty.start',
        onError: message => failDutyRequest(request, message),
        onQueued: result => { request.id = result.id; }
      }
    }));
  });
  document.addEventListener('terminal:result', ({ detail }) => {
    if (detail.action === 'duty.start' && dutyRequest?.id === detail.id && !detail.ok) {
      failDutyRequest(dutyRequest, detail.error || 'Force Duty a échoué.');
    }
  });

  const workbench = make('div', 'mdt-workbench', `
    <aside class="mdt-action-tray">
      <header class="mdt-card-header"><h2>Commandes radio</h2></header>
      <div id="mdt-action-body"></div>
      <div class="mdt-emergency"></div>
    </aside>
    <section class="mdt-operations">
      <div id="tablet-minimap" class="mdt-map-card" aria-label="Aperçu de la carte"></div>
      <section id="mdt-radio-log" class="mdt-radio-log is-hidden">
        <header class="mdt-card-header"><h2>Journal radio</h2></header>
        <ol id="mdt-radio-events"></ol>
      </section>
    </section>`);
  grid.before(workbench);
  workbench.querySelector('.mdt-emergency').append(panic());
  const actionBody = at('mdt-action-body');
  actionBody.append(grid);
  grid.className = 'mdt-radio-groups';
  function commandGroup(title, ...commands) {
    const group = make('section', 'mdt-command-group', '<h3>' + title + '</h3><div></div>');
    group.lastElementChild.append(...commands);
    return group;
  }
  grid.replaceChildren(
    commandGroup('Unités de patrouille', action('dispatch.code2', 'Renfort local', 'Code 2'),
      action('dispatch.code3', 'Renfort urgent', 'Code 3'), service('state', 'Renfort d’État', 'Patrouille d’État', 'car-emergency')),
    commandGroup('Appui', action('dispatch.air', 'Hélicoptère', 'Appui aérien'),
      action('dispatch.swat', 'SWAT / NOOSE'), action('dispatch.k9', 'Renfort K9', 'Contrôle routier')),
    commandGroup('Secours et véhicule', service('ambulance', 'Ambulance', 'Secours médicaux', 'ambulance'),
      service('fire', 'Pompiers', 'Service incendie', 'fire-truck'), repair())
  );
  const pursuit = make('section', 'mdt-radio-groups is-hidden', `
    <dl class="tablet-telemetry">
      <div><dt>Cible</dt><dd id="tablet-target">—</dd></div>
      <div><dt>Direction</dt><dd id="tablet-heading">—</dd></div>
      <div><dt>Distance</dt><dd id="tablet-distance">—</dd></div>
      <div><dt>Unités engagées</dt><dd id="tablet-units">—</dd></div>
    </dl>`);
  actionBody.append(pursuit);
  pursuit.append(
    commandGroup('Unités engagées', action('dispatch.code3', 'Renfort poursuite'), action('dispatch.air', 'Hélicoptère')),
    commandGroup('Interception', service('spikes', 'Hérisson', 'Ultimate Backup', 'road-variant', true),
      service('roadblock', 'Barrage', 'Ultimate Backup', 'wall', true))
  );
  document.addEventListener('terminal:result', ({ detail }) => {
    if (!detail.action?.startsWith('dispatch.') && detail.action !== 'callout.start') return;
    const list = at('mdt-radio-events');
    const entry = make('li', detail.ok ? '' : 'mdt-radio-error', '<time></time><span></span>');
    entry.firstElementChild.textContent = new Date().toLocaleTimeString('fr-FR', { hour: '2-digit', minute: '2-digit' });
    entry.lastElementChild.textContent = detail.message || detail.error || 'Retour dispatch';
    list.prepend(entry);
    if (list.childElementCount > 4) list.lastElementChild.remove();
    at('mdt-radio-log').classList.remove('is-hidden');
  });

  function panel(id, title, eyebrow) {
    const section = make('section', 'panel', '<div class="section-heading tablet-title"><div><p class="eyebrow">' +
      eyebrow + '</p><h1>' + title + '</h1></div></div>');
    section.id = 'panel-' + id;
    main.append(section);
    return section;
  }
  const control = panel('control', 'Dossiers et recherches', 'Registre de patrouille');
  const controlTitle = control.querySelector('h1');
  const controlModes = make('div', 'tablet-modes is-hidden', '<button type="button" class="outline-button" aria-pressed="false">Contrôle en cours</button><button type="button" class="outline-button" aria-pressed="true">Dossiers</button>');
  control.querySelector('.section-heading').append(controlModes);
  const controlLayout = make('div', 'tablet-integration tablet-control-layout is-hidden', `
    <article class="subject-file" aria-labelledby="subject-name">
      <header class="subject-file-header"><span id="subject-file-kind">Fiche individuelle</span><strong id="subject-state">Sans dossier</strong></header>
      <div class="subject-identity">
        <figure class="subject-photo">
          <div class="subject-photo-frame"><img id="subject-photo" class="is-hidden" alt="Portrait de l’individu contrôlé">
          <div id="subject-photo-empty" class="subject-photo-empty">${icon('account-outline')}<span>Aucune photo</span></div></div>
          <button type="button" class="outline-button" id="subject-photo-add" disabled>Ajouter une photo</button>
          <input type="file" id="subject-photo-file" class="is-hidden" accept="image/*">
          <small id="subject-photo-error" role="status"></small>
        </figure>
        <div class="subject-details">
          <h2 id="subject-name">Aucun individu sélectionné</h2>
          <p id="control-hint">Recherche une personne ou une plaque, ou sélectionne un contrôle actif en jeu.</p>
          <div id="subject-flags" class="subject-flags"></div>
          <dl id="control-record" class="tablet-record"></dl>
        </div>
      </div>
      <section id="subject-vehicle" class="subject-context is-hidden"><h3>Véhicule associé</h3><dl id="subject-vehicle-record" class="tablet-record"></dl></section>
      <section id="subject-checks" class="subject-context is-hidden"><h3>Résultats du contrôle</h3><dl id="subject-check-record" class="tablet-record"></dl></section>
    </article>
    <div class="subject-actions" id="subject-actions"><h2>Actions de contrôle</h2><div class="tablet-integration-actions"></div></div>`);
  const actionGroups = [
    ['Identité et véhicule', [
      ['inspect', 'Relever l’identité', 'id-card'], ['plate', 'Vérifier la plaque', 'car-outline']
    ]],
    ['Prise en charge', [
      ['exit', 'Faire sortir', 'car-door'], ['cuff', 'Menotter', 'lock-outline'], ['release', 'Libérer', 'lock-open-variant-outline'],
      ['dismiss', 'Renvoyer l’individu', 'logout']
    ]],
    ['Dépistage · Stop The Ped', [
      ['alcohol', 'Test d’alcoolémie', 'test-tube'], ['drugs', 'Test de stupéfiants', 'test-tube']
    ]]
  ];
  const controls = controlLayout.querySelector('.tablet-integration-actions');
  const controlGroups = actionGroups.map(([title, actions]) => commandGroup(title, ...actions.map(([command, label, glyph]) => {
    const button = make('button', 'tablet-shortcut tablet-direct', icon(glyph) + '<strong>' + label + '</strong>');
    button.dataset.control = command;
    button.addEventListener('click', () => {
      const target = controlActionTarget();
      const subjectId = controlActionSubjectId();
      if (!target || !subjectId) {
        document.dispatchEvent(new CustomEvent('terminal:notice', { detail: 'Aucun sujet de contrôle exploitable à proximité.' }));
        return;
      }
      document.dispatchEvent(new CustomEvent('terminal:command', {
        detail: { action: 'control.' + command, payload: { subjectId } }
      }));
    });
    return button;
  })));
  controls.append(...controlGroups);
  control.append(controlLayout);

  const directory = make('div', 'record-directory', `
    <section class="record-query" aria-labelledby="record-query-title">
      <h2 id="record-query-title">Consulter le registre</h2>
      <div class="record-search-modes" role="group" aria-label="Type de dossier">
        <button type="button" class="outline-button" data-record-type="person" aria-pressed="true">${icon('account-outline')} Personnes</button>
        <button type="button" class="outline-button" data-record-type="vehicle" aria-pressed="false">${icon('car-outline')} Plaques</button>
      </div>
      <form id="tablet-search" class="tablet-record-search">
        <label id="tablet-search-label" for="tablet-search-text">Nom ou prénom</label>
        <input id="tablet-search-text" type="search" placeholder="Saisir un nom ou un prénom" autocomplete="off">
        <button class="primary-button" type="submit">Rechercher</button>
      </form>
      <p>Identités et plaques relevées en patrouille, enregistrées dans ce navigateur.</p>
    </section>
    <section class="tablet-results" aria-labelledby="record-results-title">
      <header class="mdt-card-header"><h2 id="record-results-title">Fiches récentes</h2><span id="record-results-count" role="status"></span></header>
      <div id="tablet-record-results" class="record-results-list"></div>
    </section>`);
  control.append(directory);
  const [controlMode, recordsMode] = controlModes.querySelectorAll('button');
  let browseDuringControl = false;
  function activeControlTarget() {
    const game = latestStatus?.game;
    return latestStatus?.gameConnected && game?.trafficControl ? game.controlTarget : null;
  }
  function normalizeControlSubjectId(value) {
    const raw = String(value ?? '').trim();
    // Older LSPDFR modules publish entity handles as eight-character hex.
    // The legacy command relay accepts decimal handles only.
    if (/^[0-9a-f]{8}$/i.test(raw) && (/[a-f]/i.test(raw) || raw.startsWith('0'))) {
      const handle = Number.parseInt(raw, 16);
      return Number.isSafeInteger(handle) && handle >= 0 ? String(handle) : '';
    }
    return /^[0-9]{1,10}$/.test(raw) ? raw : '';
  }
  function controlActionTarget() {
    const target = activeControlTarget();
    if (target) return target;
    const record = currentRecord;
    return record?.subjectType === 'person' && normalizeControlSubjectId(record.subjectId) ? record : null;
  }
  function controlActionSubjectId() {
    const target = activeControlTarget();
    const targetId = normalizeControlSubjectId(target?.subjectId);
    if (targetId) return targetId;

    // The record may outlive a status update. The game bridge validates the
    // handle against the current stopped pedestrian before performing an action.
    const record = currentRecord;
    return record?.subjectType === 'person' ? normalizeControlSubjectId(record.subjectId) : '';
  }
  function updateControlView() {
    const hasTarget = Boolean(controlActionTarget());
    const hasLookup = ['lspdfr-lookup', 'lspdfr-test', 'lspdfr-interaction'].includes(currentRecord?.source);
    const hasRecord = hasTarget || hasLookup;
    const showLiveControl = hasRecord && !browseDuringControl;
    const title = showLiveControl ? 'Contrôle en cours' : 'Dossiers et recherches';
    if (controlTitle.textContent !== title) controlTitle.textContent = title;
    controlModes.classList.toggle('is-hidden', !hasRecord);
    controlMode.setAttribute('aria-pressed', String(showLiveControl));
    recordsMode.setAttribute('aria-pressed', String(!showLiveControl));
    controlLayout.classList.toggle('is-hidden', !showLiveControl);
    directory.classList.toggle('is-hidden', showLiveControl);
  }
  controlMode.addEventListener('click', () => { browseDuringControl = false; updateControlView(); });
  recordsMode.addEventListener('click', () => { browseDuringControl = true; updateControlView(); });

  const archiveKey = 'police-tablet-records-v1';
  const archive = new Map();
  const portraits = new Map();
  const portraitStorage = 'police-tablet-portraits';
  try {
    for (const [key, photo] of JSON.parse(sessionStorage.getItem(portraitStorage) || '[]')) {
      if (typeof key === 'string' && typeof photo === 'string' && photo.startsWith('data:image/jpeg;base64,')) portraits.set(key, photo);
    }
  } catch { /* The portrait store can be unavailable in private browsing. */ }
  let currentRecord = null;
  let lastLookupId = null;
  const identityFields = ['forename', 'surname', 'birthDate', 'gender', 'timesStopped', 'citations', 'advisory'];
  const vehicleFields = ['plate', 'model', 'vehicleColor', 'owner', 'registration', 'insurance'];
  const checkFields = ['alcoholTestStatus', 'alcoholTestResult', 'drugTestStatus', 'drugTestResult'];
  let searchType = 'person';
  const fields = {
    forename: 'Prénom', surname: 'Nom', birthDate: 'Naissance', gender: 'Sexe', license: 'Permis',
    timesStopped: 'Contrôles enregistrés', advisory: 'Signalement',
    wanted: 'Recherché', citations: 'Contraventions', plate: 'Plaque', model: 'Véhicule',
    owner: 'Titulaire', registration: 'Immatriculation', insurance: 'Assurance', vehicleColor: 'Couleur',
    alcoholTestStatus: 'Test d’alcoolémie', alcoholTestResult: 'Résultat alcoolémie',
    drugTestStatus: 'Test de stupéfiants', drugTestResult: 'Résultat stupéfiants', arrested: 'Arrêté',
    contact: 'Personne contrôlée'
  };
  function showRecord(target, record, selection = Object.keys(fields)) {
    target.replaceChildren();
    for (const field of selection) {
      const value = record?.[field];
      if (value === undefined || value === null || value === '') continue;
      const row = make('div', '', '<dt></dt><dd></dd>');
      row.firstElementChild.textContent = fields[field];
      row.lastElementChild.textContent = formatField(field, value);
      target.append(row);
    }
  }
  function formatField(field, value) {
    if (typeof value === 'boolean') return value ? 'Oui' : 'Non';
    if (field === 'gender') return { Male: 'Masculin', Female: 'Féminin' }[value] || value;
    if (field === 'license') return { Valid: 'Valide', Expired: 'Expiré', Suspended: 'Suspendu', Revoked: 'Révoqué', None: 'Aucun' }[value] || value;
    if (field === 'registration' || field === 'insurance') {
      return { valid: 'Valide', expired: 'Expirée', invalid: 'Invalide', none: 'Aucune' }[String(value).toLowerCase()] || value;
    }
    if (field === 'birthDate' && /^\d{4}-\d{2}-\d{2}$/.test(value)) return value.split('-').reverse().join('/');
    return String(value);
  }
  function recordKey(record) {
    return record?.name && record.birthDate ? JSON.stringify([record.name, record.birthDate]) : null;
  }
  const normalizePlate = value => String(value || '').toUpperCase().replace(/[^A-Z0-9]/g, '');
  const normalizeName = value => String(value || '').normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();
  function loadArchive(value) {
    try {
      const entries = JSON.parse(value || '[]');
      archive.clear();
      for (const [key, entry] of entries) {
        if (typeof key === 'string' && ['person', 'vehicle'].includes(entry?.type) && entry.data) archive.set(key, entry);
      }
    } catch { /* The register remains available in memory if storage is unavailable. */ }
  }
  try { loadArchive(localStorage.getItem(archiveKey)); } catch {}
  window.addEventListener('storage', event => {
    if (event.key !== archiveKey) return;
    loadArchive(event.newValue);
    showSearchResults();
  });
  function archiveControl(record) {
    const person = recordKey(record);
    const plate = normalizePlate(record.plate);
    const entries = [
      [person, 'person', ['name', ...identityFields, 'wanted', 'license', 'arrested', 'plate', 'model', 'portraitUrl', ...checkFields]],
      [plate, 'vehicle', [...vehicleFields, 'vehiclePhotoUrl', 'contact']]
    ];
    let updated = false;
    for (const [id, type, selection] of entries) {
      if (!id) continue;
      const key = type + ':' + id;
      const previous = archive.get(key)?.data;
      const data = { ...previous };
      for (const field of selection) {
        const value = field === 'contact' ? (record.subjectType === 'vehicle' ? record.owner : record.name) : record[field];
        if (value !== undefined && value !== null && value !== '') data[field] = value;
      }
      if (JSON.stringify(data) === JSON.stringify(previous)) continue;
      archive.set(key, { type, data, recordedAt: Date.now() });
      updated = true;
    }
    if (!updated) return;
    try { localStorage.setItem(archiveKey, JSON.stringify([...archive])); } catch {}
    showSearchResults();
  }
  function showPortrait(img, placeholder, photo) {
    img.classList.toggle('is-hidden', !photo);
    placeholder.classList.toggle('is-hidden', !!photo);
    if (photo) img.src = photo;
    else img.removeAttribute('src');
  }
  function showSubject() {
    const record = currentRecord;
    const isVehicle = record?.subjectType === 'vehicle';
    const key = recordKey(record);
      const photo = isVehicle ? record.vehiclePhotoUrl : record.portraitUrl || portraits.get(key);
    at('subject-file-kind').textContent = isVehicle ? 'Fiche véhicule' : 'Fiche individuelle';
    at('subject-name').textContent = isVehicle ? (record.vehicleName || record.name || record.model || 'Véhicule') : record?.name || 'Aucun individu sélectionné';
    at('subject-state').textContent = isVehicle ? 'Plaque identifiée' : record ? (record.arrested ? 'Arrêté' : 'Identité relevée') : 'Sans dossier';
    at('subject-state').classList.toggle('is-alert', !!record?.arrested);
    at('subject-photo').alt = isVehicle ? 'Photo du véhicule issue du catalogue validé' : 'Portrait de l’individu contrôlé';
    at('subject-photo-empty').innerHTML = icon(isVehicle ? 'car-outline' : 'account-outline') + '<span>' + (isVehicle ? 'Photo non disponible' : 'Aucune photo') + '</span>';
    at('subject-photo-add').classList.toggle('is-hidden', isVehicle);
    at('subject-photo-add').disabled = isVehicle || !key;
    at('subject-photo-add').textContent = photo && !isVehicle ? 'Changer la photo' : 'Ajouter une photo';
    showPortrait(at('subject-photo'), at('subject-photo-empty'), photo);
    at('control-hint').textContent = isVehicle ? 'Résultat de l’identification transmis par LSPDFR.'
      : activeControlTarget()?.inVehicle ? 'Individu à bord de son véhicule.'
        : activeControlTarget() ? 'Individu contrôlé à proximité.' : 'Fiche issue d’une consultation LSPDFR.';
    const flags = at('subject-flags');
    flags.replaceChildren();
    if (!isVehicle && typeof record?.wanted === 'boolean') {
      const flag = make('span', 'subject-flag' + (record.wanted ? ' is-alert' : ''), '');
      flag.textContent = record.wanted ? 'Recherché' : 'Non recherché';
      flags.append(flag);
    }
    if (!isVehicle && record?.license) {
      const flag = make('span', 'subject-flag', '');
      flag.textContent = 'Permis · ' + formatField('license', record.license);
      flags.append(flag);
    }
    showRecord(at('control-record'), record, isVehicle ? vehicleFields : identityFields);
    for (const [section, list, selection] of [
      ['subject-vehicle', 'subject-vehicle-record', vehicleFields],
      ['subject-checks', 'subject-check-record', checkFields]
    ]) {
      showRecord(at(list), record, selection);
      at(section).classList.toggle('is-hidden', isVehicle || !at(list).childElementCount);
    }
    at('subject-actions').classList.toggle('is-hidden', isVehicle || !activeControlTarget());
  }
  const crop = make('dialog', 'subject-crop', `
    <form method="dialog">
      <h2>Cadrer le portrait</h2><p id="portrait-crop-person"></p>
      <div class="subject-crop-layout">
        <canvas id="portrait-canvas" width="256" height="320" aria-label="Aperçu du portrait recadré"></canvas>
        <div class="subject-crop-sliders">
          <label>Zoom <input id="portrait-zoom" type="range" min="1" max="12" value="1" step=".1"></label>
          <label>Horizontal <input id="portrait-x" type="range" min="0" max="1" value=".5" step=".001"></label>
          <label>Vertical <input id="portrait-y" type="range" min="0" max="1" value=".5" step=".001"></label>
        </div>
      </div>
      <div class="subject-crop-actions"><button class="outline-button" value="cancel">Annuler</button>
      <button type="button" class="primary-button" id="portrait-save">Associer à la fiche</button></div>
    </form>`);
  app.append(crop);
  let photoToCrop = null;
  const photoFile = at('subject-photo-file');
  const canvas = at('portrait-canvas');
  const context = canvas.getContext('2d', { alpha: false });
  at('subject-photo-add').addEventListener('click', () => {
    at('subject-photo-error').textContent = '';
    photoFile.click();
  });
  function drawPortrait() {
    const image = photoToCrop?.image;
    if (!image || !context) return;
    const zoom = Number(at('portrait-zoom').value);
    const scale = Math.max(canvas.width / image.naturalWidth, canvas.height / image.naturalHeight) * zoom;
    const width = image.naturalWidth * scale;
    const height = image.naturalHeight * scale;
    context.drawImage(image, (canvas.width - width) * Number(at('portrait-x').value),
      (canvas.height - height) * Number(at('portrait-y').value), width, height);
  }
  photoFile.addEventListener('change', async () => {
    const file = photoFile.files?.[0];
    photoFile.value = '';
    const key = recordKey(currentRecord);
    if (!key || !file) return;
    const name = currentRecord.name;
    try {
      if (!file.type.startsWith('image/') || file.size > 20 * 1024 * 1024 || !context) throw new Error('Choisis une image de moins de 20 Mo.');
      const url = URL.createObjectURL(file);
      const image = new Image();
      try {
        image.src = url;
        await image.decode();
      } finally {
        URL.revokeObjectURL(url);
      }
      if (key !== recordKey(currentRecord)) return;
      photoToCrop = { key, image };
      at('portrait-crop-person').textContent = name;
      at('portrait-zoom').value = '1';
      at('portrait-x').value = at('portrait-y').value = '.5';
      drawPortrait();
      crop.showModal();
    } catch (error) {
      at('subject-photo-error').textContent = error.message || 'Image illisible';
    }
  });
  crop.querySelectorAll('input').forEach(input => input.addEventListener('input', drawPortrait));
  crop.addEventListener('close', () => { photoToCrop = null; });
  at('portrait-save').addEventListener('click', () => {
    if (!photoToCrop) return;
    portraits.delete(photoToCrop.key);
    portraits.set(photoToCrop.key, canvas.toDataURL('image/jpeg', .84));
    while (portraits.size > 24) portraits.delete(portraits.keys().next().value);
    try { sessionStorage.setItem(portraitStorage, JSON.stringify([...portraits])); } catch {}
    crop.close();
    showSubject();
    showSearchResults();
  });
  const searchInput = at('tablet-search-text');
  const recordTypes = [...directory.querySelectorAll('[data-record-type]')];
  const recordDate = new Intl.DateTimeFormat('fr-FR', { dateStyle: 'medium', timeStyle: 'short' });
  function showSearchResults() {
    const text = searchInput.value.trim();
    const query = searchType === 'person' ? normalizeName(text).split(/\s+/).filter(Boolean) : normalizePlate(text);
    const matches = [...archive].filter(([, entry]) => {
      if (entry.type !== searchType) return false;
      if (searchType === 'vehicle') return !text || (query && normalizePlate(entry.data.plate).includes(query));
      const name = normalizeName(entry.data.name);
      return query.every(word => name.includes(word));
    }).sort(([, a], [, b]) => b.recordedAt - a.recordedAt);
    const target = at('tablet-record-results');
    const openCards = new Set([...target.querySelectorAll('details[open]')].map(card => card.dataset.recordKey));
    at('record-results-title').textContent = text ? 'Résultats de recherche' : 'Fiches récentes';
    at('record-results-count').textContent = matches.length + (matches.length === 1 ? ' fiche' : ' fiches');
    target.replaceChildren();
    for (const [key, { data: result, recordedAt }] of matches) {
      const card = make('details', 'tablet-record-card', '<summary><span><strong></strong><small></small></span></summary><dl class="tablet-record"></dl>');
      card.dataset.recordKey = key;
      card.open = matches.length === 1 || openCards.has(key);
      card.querySelector('strong').textContent = result.name || result.plate;
      const description = searchType === 'vehicle' ? result.model : result.birthDate && 'Né(e) le ' + formatField('birthDate', result.birthDate);
      card.querySelector('small').textContent = [description, Number.isFinite(recordedAt) && recordDate.format(recordedAt)].filter(Boolean).join(' · ');
      const photo = searchType === 'vehicle' ? result.vehiclePhotoUrl : result.portraitUrl || portraits.get(recordKey(result));
      if (photo) {
        const thumb = make('img', 'subject-directory-photo', '');
        thumb.alt = '';
        thumb.src = photo;
        card.querySelector('summary').prepend(thumb);
      }
      showRecord(card.lastElementChild, result);
      target.append(card);
    }
    if (!matches.length) {
      const empty = make('div', 'record-empty', '<h3></h3><p></p>');
      empty.firstElementChild.textContent = text ? 'Aucune fiche correspondante' : 'Aucune fiche enregistrée';
      empty.lastElementChild.textContent = text ? 'Vérifie la saisie ou essaie avec une partie du nom ou de la plaque.'
        : 'Les identités et les plaques relevées pendant tes contrôles apparaîtront ici.';
      target.append(empty);
    }
  }
  for (const button of recordTypes) button.addEventListener('click', () => {
    if (searchType === button.dataset.recordType) return;
    searchType = button.dataset.recordType;
    for (const option of recordTypes) option.setAttribute('aria-pressed', String(option === button));
    const vehicle = searchType === 'vehicle';
    at('tablet-search-label').textContent = vehicle ? 'Numéro de plaque' : 'Nom ou prénom';
    searchInput.placeholder = vehicle ? 'Saisir une plaque' : 'Saisir un nom ou un prénom';
    searchInput.value = '';
    searchInput.autocapitalize = vehicle ? 'characters' : 'words';
    showSearchResults();
    searchInput.focus();
  });
  at('tablet-search').addEventListener('submit', event => {
    event.preventDefault();
    showSearchResults();
  });
  searchInput.addEventListener('input', () => {
    if (!searchInput.value) showSearchResults();
  });
  showSearchResults();
  function updateControlButtons() {
    const game = latestStatus?.game;
    const target = controlActionTarget();
    for (const button of controls.querySelectorAll('[data-control]')) {
      const command = button.dataset.control;
      const needsStp = command === 'alcohol' || command === 'drugs';
      let reason = '';
      if (!target || !controlActionSubjectId()) reason = 'Aucun individu contrôlé à portée.';
      else if (needsStp && !game.stopThePedAvailable) reason = 'Stop The Ped est indisponible.';
      else if (command === 'plate' && !target?.plate) reason = 'Aucun véhicule associé.';
      else if (command === 'release' && !target?.arrested) reason = 'L’individu n’est pas arrêté.';
      else if (command === 'release' && currentRecord?.releasePending) reason = 'Libération en attente de l’action en jeu.';
      else if (command === 'dismiss' && currentRecord?.dismissPending) reason = 'Départ déjà demandé.';
      else if (command === 'alcohol' && currentRecord?.alcoholTestPending) reason = 'Test en attente de l’action en jeu.';
      else if (command === 'drugs' && currentRecord?.drugTestPending) reason = 'Test en attente de l’action en jeu.';
      else if (command === 'cuff' && target?.arrested) reason = 'L’individu est déjà arrêté.';
      else if (command === 'cuff' && target?.inVehicle) reason = 'Fais d’abord sortir l’individu du véhicule.';
      else if (command === 'exit' && !target?.inVehicle) reason = 'L’individu est déjà hors du véhicule.';
      button.disabled = Boolean(reason);
      button.classList.toggle('is-hidden', Boolean(reason));
    }
    for (const group of controlGroups) {
      group.classList.toggle('is-hidden', !group.querySelector('[data-control]:not([disabled])'));
    }
    at('subject-actions').classList.toggle('is-hidden', !target || currentRecord?.subjectType === 'vehicle');
    at('control-hint').textContent = currentRecord?.interactionStatus || (target?.inVehicle ? 'Individu à bord de son véhicule.'
      : target ? 'Individu contrôlé à proximité.'
        : currentRecord?.subjectType === 'vehicle' ? 'Résultat de l’identification transmis par LSPDFR.'
          : currentRecord?.source === 'lspdfr-lookup' ? 'Fiche issue d’une consultation LSPDFR.' : 'Aucun contrôle actif.');
  }
  function applyControlRecord(record) {
    if (!record.subjectId) return;
    if (currentRecord?.subjectId !== record.subjectId ||
        (record.name && currentRecord?.name && recordKey(record) !== recordKey(currentRecord))) currentRecord = {};
    if (normalizePlate(currentRecord.plate) !== normalizePlate(record.plate)) {
      for (const field of vehicleFields) delete currentRecord[field];
    }
    currentRecord = { ...currentRecord, ...record };
    if (record.arrested) delete currentRecord.interactionStatus;
    if (record.alcoholTestStatus) delete currentRecord.alcoholTestPending;
    if (record.drugTestStatus) delete currentRecord.drugTestPending;
    archiveControl(currentRecord);
    showSubject();
  }
  document.addEventListener('terminal:result', ({ detail }) => {
    if (!detail.ok || !detail.action?.startsWith('control.') || !detail.record) return;
    if (detail.action === 'control.lookup') {
      applyControlRecord(detail.record);
      lastLookupId = detail.record.lookupId || lastLookupId;
      browseDuringControl = false;
      updateControlView();
      updateControlButtons();
      navigate('control');
      return;
    }
    const target = activeControlTarget();
    if (target && target.subjectId !== detail.record.subjectId) return;
    if (target) applyControlRecord(detail.record);
    else archiveControl(detail.record);
  });
  at('panel-garage').querySelector('h1').textContent = 'Garage';
  const garageOptions = at('panel-garage').querySelector('.garage-options');
  garageOptions.parentElement.append(garageOptions);
  at('panel-callouts').querySelector('h1').textContent = 'Registre des appels';

  const mapPanel = at('panel-map');
  mapPanel.setAttribute('aria-label', 'Carte');
  const mapStage = mapPanel.querySelector('.map-stage');
  const mapLayout = mapStage.parentElement;
  const mapActions = mapPanel.querySelector('.map-actions');
  mapStage.append(mapActions);
  const follow = at('follow-toggle');
  follow.textContent = '◎';
  follow.setAttribute('aria-label', 'Suivre le joueur');
  follow.setAttribute('aria-pressed', 'true');
  follow.title = 'Suivre le joueur';
  const recenter = at('recenter-map');
  recenter.textContent = '⊙';
  recenter.setAttribute('aria-label', 'Recentrer sur le joueur');
  recenter.title = 'Recentrer sur le joueur';
  let latestStatus;
  let lastTargetSnapshot = '';
  let lastTargetSubjectId = null;
  function placeMap() {
    const preview = dispatch.classList.contains('is-active') && latestStatus?.map?.available;
    const destination = preview ? at('tablet-minimap') : mapLayout;
    if (mapStage.parentElement !== destination) destination.prepend(mapStage);
  }
  let visibleTab = 'dispatch';
  app.addEventListener('click', event => {
    const tab = event.target.closest('.tab');
    if (!tab) return;
    if (tab.dataset.tab !== visibleTab) {
      visibleTab = tab.dataset.tab;
      app.classList.toggle('is-map-view', visibleTab === 'map');
      (visibleTab === 'map' ? mapActions : topStatus).append(fullscreen, screenAwake);
      main.scrollTop = 0;
    }
    placeMap();
  });
  document.addEventListener('terminal:status', ({ detail }) => {
    latestStatus = detail;
    renderDutyAction();
    const target = activeControlTarget();
    const nextTargetSnapshot = target ? JSON.stringify(target) : '';
    if (nextTargetSnapshot !== lastTargetSnapshot) {
      lastTargetSnapshot = nextTargetSnapshot;
      if (target) applyControlRecord(target);
      else {
        if (!['lspdfr-lookup', 'lspdfr-test', 'lspdfr-interaction'].includes(currentRecord?.source)) {
          currentRecord = null;
          browseDuringControl = false;
          if (crop.open) crop.close();
          showSubject();
        }
      }
      updateControlView();
    }
    if (target && target.subjectId !== lastTargetSubjectId) navigate('control');
    lastTargetSubjectId = target?.subjectId || null;
    const lookup = detail.game?.controlLookup;
    if (lookup?.lookupId) {
      if (lookup.lookupId !== lastLookupId) {
        lastLookupId = lookup.lookupId;
        applyControlRecord(lookup);
        browseDuringControl = false;
        updateControlView();
        navigate('control');
      } else if (lookup.portraitUrl && currentRecord?.lookupId === lookup.lookupId && currentRecord.portraitUrl !== lookup.portraitUrl) {
        applyControlRecord(lookup);
        updateControlView();
      }
    }
    updateControlButtons();
    const game = detail.game;
    const chasing = !!game?.pursuit?.active;
    dispatch.classList.toggle('is-chasing', chasing);
    grid.classList.toggle('is-hidden', chasing);
    pursuit.classList.toggle('is-hidden', !chasing);
    if (chasing) {
      const target = game.entities?.find(entity => entity.kind === 'targetVehicle') ||
        game.entities?.find(entity => entity.kind === 'suspect');
      const distance = target && game.player ? Math.hypot(target.x - game.player.x, target.y - game.player.y) : NaN;
      at('tablet-target').textContent = target?.modelName || (target?.kind === 'targetVehicle' ? 'Véhicule poursuivi' : target ? 'Suspect' : 'Signal indisponible');
      const directions = ['Nord', 'Nord-ouest', 'Ouest', 'Sud-ouest', 'Sud', 'Sud-est', 'Est', 'Nord-est'];
      at('tablet-heading').textContent = Number.isFinite(target?.heading) ? directions[(Math.round(target.heading / 45) + 8) % 8] : '—';
      at('tablet-distance').textContent = Number.isFinite(distance) ? Math.round(distance).toLocaleString('fr-FR') + ' m' : '—';
      at('tablet-units').textContent = game.pursuit.unitCount ?? '—';
    }
    placeMap();
  });
  const script = document.createElement('script');
  script.src = '/app.js';
  script.addEventListener('load', () => {
    if (new URLSearchParams(location.search).has('carte')) navigate('map');
  });
  script.addEventListener('error', () => { document.body.textContent = 'Impossible de charger le terminal.'; });
  document.body.append(script);
}

startTablet().catch(error => {
  const loading = document.getElementById('tablet-loading');
  if (loading) loading.textContent = error.message + '. Actualise la page.';
});
