'use strict';

const icons = {
  home: 'M3 11 12 3l9 8v10h-6v-6H9v6H3z',
  radio: 'M8 7h8v14H8zM10 7V2m1 9h2m-2 4h2M4 8l-1-2m17 2 1-2',
  person: 'M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8ZM4 21v-2a7 7 0 0 1 7-5h2a7 7 0 0 1 7 5v2z',
  computer: 'M4 3h16v13H4zM2 21h20M9 16v5m6-5v5',
  map: 'm2 5 7-3 6 3 7-3v17l-7 3-6-3-7 3zM9 2v17M15 5v17',
  car: 'm4 13 2-6h12l2 6v6H4zM5 13h14M7 16h1m8 0h1M6 19v2m12-2v2',
  medical: 'M3 5h12v12H3zm12 5h4l3 4v3h-7M6 17v2m13-2v2M9 8v6m-3-3h6',
  fire: 'M12 2c1 5 7 6 7 12a7 7 0 0 1-14 0c0-3 2-5 4-7 0 3 2 4 2 4 2-2 2-5 1-9z',
  spikes: 'M2 19h20M3 19l3-9 3 9m0 0 3-9 3 9m0 0 3-9 3 9',
  barrier: 'M3 8h18v7H3zM6 15v6m12-6v6M5 15l6-7m1 7 6-7',
  call: 'M12 22a2 2 0 0 0 2-2h-4a2 2 0 0 0 2 2ZM5 17h14l-2-3V9a5 5 0 0 0-10 0v5zM12 2v2'
};

function icon(name) {
  return '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="' + icons[name] + '"/></svg>';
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
    ['dispatch', 'Intervention', 'Dispatch et renforts', 'radio'],
    ['control', 'Contrôle', 'Individu et véhicule', 'person'],
    ['map', 'Carte', 'Position et unités', 'map'],
    ['garage', 'Garage', 'Flotte de service', 'car'],
    ['callouts', 'Appels', 'Interventions radio', 'call']
  ];
  for (const [id, label, description, glyph] of sections) {
    const tab = make('button', 'tab' + (id === 'dispatch' ? ' is-active' : ''), icon(glyph) +
      '<span><strong>' + label + '</strong><small>' + description + '</small></span>');
    tab.dataset.tab = id;
    nav.append(tab);
  }
  nav.prepend(make('div', 'mdt-nav-label', 'Bureau de patrouille'));
  const tabs = [...nav.querySelectorAll('.tab')];
  const navigate = (id) => tabs.find(tab => tab.dataset.tab === id)?.click();
  const header = app.querySelector('.topbar');
  header.prepend(make('div', 'tablet-wordmark', `<span class="tablet-brand-seal">${icon('radio')}</span>
    <div><strong><em>LSPDFR</em> Police Tablet</strong><small>GTA V Legacy · Terminal de patrouille</small></div>`));
  header.querySelector('.top-brand').after(make('a', 'tablet-classic', 'Vue classique'));
  header.querySelector('.tablet-classic').href = '/';

  const dispatch = at('panel-dispatch');
  const dispatchHeading = dispatch.querySelector('.dispatch-heading');
  dispatchHeading.querySelector('h1').textContent = 'Intervention';
  const grid = dispatch.querySelector('.dispatch-grid');
  const original = Object.fromEntries([...grid.querySelectorAll('[data-action]')].map(button => [button.dataset.action, button]));
  function action(id, title, caption) {
    const button = original[id].cloneNode(true);
    if (title) button.querySelector('.button-title').textContent = title;
    if (caption) button.querySelector('.button-caption').textContent = caption;
    return button;
  }
  function shortcut(id, title, glyph) {
    const button = make('button', 'tablet-shortcut', '<span class="tablet-action-icon">' + icon(glyph) +
      '</span><strong>' + title + '</strong>');
    button.addEventListener('click', () => navigate(id));
    return button;
  }
  const panic = () => action('dispatch.panic', 'PANIC');
  const repair = () => action('vehicle.repair', 'Fix and clean');
  function service(id, title, caption, glyph, inPursuit = false) {
    const button = action('dispatch.air', title, caption);
    button.dataset.action = 'dispatch.' + id;
    if (inPursuit) button.dataset.pursuitService = 'true';
    button.querySelector('.dispatch-glyph').innerHTML = icon(glyph);
    button.disabled = true;
    return button;
  }
  const dispatchTools = make('div', 'tablet-dispatch-tools', '');
  const dutyChip = dispatchHeading.querySelector('.duty-chip');
  dispatchTools.append(dutyChip);
  dispatchHeading.append(dispatchTools);

  const radioContext = dispatch.querySelector('.context-note');
  radioContext.querySelector('.eyebrow').textContent = 'Contexte radio';
  const contextValue = radioContext.querySelector('strong');
  const workbench = make('div', 'mdt-workbench', `
    <section class="mdt-operations">
      <article class="mdt-map-card">
        <header class="mdt-card-header"><h2>Situation terrain</h2><button type="button" class="outline-button" id="mdt-open-map">Ouvrir la carte</button></header>
        <div id="tablet-minimap" aria-label="Carte opérationnelle"></div>
      </article>
      <section class="mdt-radio-log">
        <header class="mdt-card-header"><h2>Journal radio</h2></header>
        <p id="mdt-radio-empty">Les retours de dispatch apparaissent ici.</p>
        <ol id="mdt-radio-events"></ol>
      </section>
    </section>
    <aside class="mdt-action-tray">
      <header class="mdt-card-header"><h2>Commandes radio</h2></header>
      <div id="mdt-action-body"></div>
      <div class="mdt-emergency"></div>
    </aside>`);
  grid.before(workbench);
  at('mdt-open-map').addEventListener('click', () => navigate('map'));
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
      action('dispatch.code3', 'Renfort urgent', 'Code 3'), service('state', 'Renfort d’État', 'Patrouille d’État', 'car')),
    commandGroup('Appui', action('dispatch.air', 'Hélicoptère', 'Appui aérien'),
      action('dispatch.swat', 'SWAT / NOOSE'), action('dispatch.k9', 'Renfort K9', 'Contrôle routier')),
    commandGroup('Secours et véhicule', service('ambulance', 'Ambulance', 'Secours médicaux', 'medical'),
      service('fire', 'Pompiers', 'Service incendie', 'fire'), repair())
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
    commandGroup('Interception', service('spikes', 'Hérisson', 'Ultimate Backup', 'spikes', true),
      service('roadblock', 'Barrage', 'Ultimate Backup', 'barrier', true))
  );
  document.addEventListener('terminal:result', ({ detail }) => {
    if (!detail.action?.startsWith('dispatch.') && detail.action !== 'callout.start') return;
    const list = at('mdt-radio-events');
    const entry = make('li', detail.ok ? '' : 'mdt-radio-error', '<time></time><span></span>');
    entry.firstElementChild.textContent = new Date().toLocaleTimeString('fr-FR', { hour: '2-digit', minute: '2-digit' });
    entry.lastElementChild.textContent = detail.message || detail.error || 'Retour dispatch';
    list.prepend(entry);
    if (list.childElementCount > 4) list.lastElementChild.remove();
    at('mdt-radio-empty').hidden = true;
  });

  function panel(id, title, eyebrow) {
    const section = make('section', 'panel', '<div class="section-heading tablet-title"><div><p class="eyebrow">' +
      eyebrow + '</p><h1>' + title + '</h1></div></div>');
    section.id = 'panel-' + id;
    main.append(section);
    return section;
  }
  const control = panel('control', 'Contrôle', 'LSPDFR · Stop The Ped');
  const controlModes = make('div', 'tablet-modes', '<button type="button" class="outline-button" aria-pressed="true">Contrôle</button><button type="button" class="outline-button" aria-pressed="false">Dossiers</button>');
  control.querySelector('.section-heading').append(controlModes);
  const controlLayout = make('div', 'tablet-integration tablet-control-layout', `
    <article class="subject-file" aria-labelledby="subject-name">
      <header class="subject-file-header"><span>Fiche individuelle</span><strong id="subject-state">Sans dossier</strong></header>
      <div class="subject-identity">
        <figure class="subject-photo">
          <div class="subject-photo-frame"><img id="subject-photo" class="is-hidden" alt="Portrait de l’individu contrôlé">
          <div id="subject-photo-empty" class="subject-photo-empty">${icon('person')}<span>Aucune photo</span></div></div>
          <button type="button" class="outline-button" id="subject-photo-add" disabled>Ajouter une photo</button>
          <input type="file" id="subject-photo-file" class="is-hidden" accept="image/*">
          <small id="subject-photo-error" role="status"></small>
        </figure>
        <div class="subject-details">
          <h2 id="subject-name">Aucun individu sélectionné</h2>
          <p id="control-hint">Relève l’identité d’un individu contrôlé à proximité.</p>
          <div id="subject-flags" class="subject-flags"></div>
          <dl id="control-record" class="tablet-record"></dl>
        </div>
      </div>
      <section id="subject-vehicle" class="subject-context is-hidden"><h3>Véhicule associé</h3><dl id="subject-vehicle-record" class="tablet-record"></dl></section>
      <section id="subject-checks" class="subject-context is-hidden"><h3>Résultats du contrôle</h3><dl id="subject-check-record" class="tablet-record"></dl></section>
    </article>
    <div class="subject-actions"><h2>Actions de contrôle</h2><div class="tablet-integration-actions"></div></div>`);
  const directActions = [
    ['inspect', 'Relever l’identité', 'person'], ['plate', 'Vérifier la plaque', 'car'],
    ['cuff', 'Menotter', 'person'], ['exit', 'Faire sortir', 'car'],
    ['alcohol', 'Indicateur d’alcool', 'radio'], ['drugs', 'Indicateur de stupéfiants', 'radio'],
    ['release', 'Libérer', 'person']
  ];
  const controls = controlLayout.querySelector('.tablet-integration-actions');
  const controlGroups = [
    commandGroup('Documents'), commandGroup('Prise en charge'), commandGroup('Indicateurs Stop The Ped')
  ];
  controls.append(...controlGroups);
  for (const [command, label, glyph] of directActions) {
    const button = make('button', 'tablet-shortcut tablet-direct', '<span class="tablet-action-icon">' +
      icon(glyph) + '</span><strong>' + label + '</strong>');
    button.dataset.control = command;
    button.disabled = true;
    button.addEventListener('click', () => document.dispatchEvent(new CustomEvent('terminal:command', {
      detail: { action: 'control.' + command, payload: { subjectId: latestStatus?.game?.controlTarget?.subjectId } }
    })));
    const group = command === 'inspect' || command === 'plate' ? 0
      : command === 'alcohol' || command === 'drugs' ? 2 : 1;
    controlGroups[group].lastElementChild.append(button);
  }
  control.append(controlLayout);

  const directory = make('div', 'tablet-integration is-hidden', `
    <aside><h2>Recherche</h2><form id="tablet-search" class="tablet-record-search">
      <select id="tablet-search-type" aria-label="Type de recherche"><option value="name">Individu</option><option value="plate">Plaque</option><option value="model">Véhicule</option></select>
      <input id="tablet-search-text" type="search" aria-label="Recherche dans les dossiers" placeholder="Nom, plaque ou modèle">
      <button class="primary-button">Rechercher</button>
    </form><p>Dossiers relevés depuis ce terminal pendant la session.</p></aside>
    <div class="tablet-results" id="tablet-record-results"></div>`);
  control.append(directory);
  const [controlMode, recordsMode] = controlModes.querySelectorAll('button');
  function showControlMode(showDirectory) {
    controlMode.setAttribute('aria-pressed', String(!showDirectory));
    recordsMode.setAttribute('aria-pressed', String(showDirectory));
    controlLayout.classList.toggle('is-hidden', showDirectory);
    directory.classList.toggle('is-hidden', !showDirectory);
  }
  controlMode.addEventListener('click', () => showControlMode(false));
  recordsMode.addEventListener('click', () => showControlMode(true));

  const records = new Map();
  const portraits = new Map();
  const portraitStorage = 'police-tablet-portraits';
  try {
    for (const [key, photo] of JSON.parse(sessionStorage.getItem(portraitStorage) || '[]')) {
      if (typeof key === 'string' && typeof photo === 'string' && photo.startsWith('data:image/jpeg;base64,')) portraits.set(key, photo);
    }
  } catch { /* The portrait store can be unavailable in private browsing. */ }
  let currentRecord = null;
  const identityFields = ['forename', 'surname', 'birthDate', 'gender', 'timesStopped', 'citations', 'advisory'];
  const vehicleFields = ['plate', 'model', 'owner', 'registration', 'insurance'];
  const checkFields = ['alcoholOverLimit', 'underDrugsInfluence'];
  const fields = {
    forename: 'Prénom', surname: 'Nom', birthDate: 'Naissance', gender: 'Sexe', license: 'Permis',
    timesStopped: 'Contrôles enregistrés', advisory: 'Signalement',
    wanted: 'Recherché', citations: 'Contraventions', plate: 'Plaque', model: 'Véhicule',
    owner: 'Titulaire', registration: 'Immatriculation', insurance: 'Assurance',
    alcoholOverLimit: 'Alcool au-dessus de la limite', underDrugsInfluence: 'Sous stupéfiants', arrested: 'Arrêté'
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
    if (field === 'birthDate' && /^\d{4}-\d{2}-\d{2}$/.test(value)) return value.split('-').reverse().join('/');
    return String(value);
  }
  function recordKey(record) {
    return record?.name && record.birthDate ? JSON.stringify([record.name, record.birthDate]) : null;
  }
  function showPortrait(img, placeholder, photo) {
    img.classList.toggle('is-hidden', !photo);
    placeholder.classList.toggle('is-hidden', !!photo);
    if (photo) img.src = photo;
    else img.removeAttribute('src');
  }
  function showSubject() {
    const record = currentRecord;
    const key = recordKey(record);
    const photo = portraits.get(key);
    at('subject-name').textContent = record?.name || 'Aucun individu sélectionné';
    at('subject-state').textContent = record ? (record.arrested ? 'Arrêté' : 'Identité relevée') : 'Sans dossier';
    at('subject-state').classList.toggle('is-alert', !!record?.arrested);
    at('subject-photo-add').disabled = !key;
    at('subject-photo-add').textContent = photo ? 'Changer la photo' : 'Ajouter une photo';
    showPortrait(at('subject-photo'), at('subject-photo-empty'), photo);
    const flags = at('subject-flags');
    flags.replaceChildren();
    if (typeof record?.wanted === 'boolean') {
      const flag = make('span', 'subject-flag' + (record.wanted ? ' is-alert' : ''), '');
      flag.textContent = record.wanted ? 'Recherché' : 'Non recherché';
      flags.append(flag);
    }
    if (record?.license) {
      const flag = make('span', 'subject-flag', '');
      flag.textContent = 'Permis · ' + formatField('license', record.license);
      flags.append(flag);
    }
    showRecord(at('control-record'), record, identityFields);
    for (const [section, list, selection] of [
      ['subject-vehicle', 'subject-vehicle-record', vehicleFields],
      ['subject-checks', 'subject-check-record', checkFields]
    ]) {
      showRecord(at(list), record, selection);
      at(section).classList.toggle('is-hidden', !at(list).childElementCount);
    }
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
  function showSearchResults(event) {
    event?.preventDefault();
    const field = at('tablet-search-type').value;
    const query = at('tablet-search-text').value.trim().toLocaleLowerCase();
    const results = [...records.values()].reverse().filter(row =>
      !query || String(row[field] || '').toLocaleLowerCase().includes(query));
    const target = at('tablet-record-results');
    target.replaceChildren();
    for (const result of results) {
      const card = make('article', 'tablet-record-card', '<header><h2></h2></header><dl class="tablet-record"></dl>');
      card.querySelector('h2').textContent = result.name || result.plate || 'Individu contrôlé';
      const photo = portraits.get(recordKey(result));
      if (photo) {
        const thumb = make('img', 'subject-directory-photo', '');
        thumb.alt = 'Portrait du dossier';
        thumb.src = photo;
        card.querySelector('header').prepend(thumb);
      }
      showRecord(card.lastElementChild, result);
      target.append(card);
    }
    if (!results.length) target.textContent = records.size ? 'Aucun dossier correspondant.' : 'Relève une identité dans Contrôle pour créer un dossier.';
  }
  at('tablet-search').addEventListener('submit', showSearchResults);
  showSearchResults();
  function updateControlButtons() {
    const game = latestStatus?.game;
    const target = game?.controlTarget;
    for (const button of controls.querySelectorAll('[data-control]')) {
      const command = button.dataset.control;
      const needsStp = command === 'alcohol' || command === 'drugs';
      let reason = '';
      if (!game?.trafficControl) reason = 'Prends ton service dans LSPDFR.';
      else if (command !== 'inspect' && !target) reason = 'Aucun individu contrôlé à portée.';
      else if (needsStp && !game.stopThePedAvailable) reason = 'Stop The Ped est indisponible.';
      else if (command === 'plate' && !target?.plate) reason = 'Aucun véhicule associé.';
      else if (command === 'release' && !target?.arrested) reason = 'L’individu n’est pas arrêté.';
      else if (command === 'cuff' && target?.arrested) reason = 'L’individu est déjà arrêté.';
      else if (command === 'cuff' && target?.inVehicle) reason = 'Fais d’abord sortir l’individu du véhicule.';
      else if (command === 'exit' && !target?.inVehicle) reason = 'L’individu est déjà hors du véhicule.';
      button.disabled = Boolean(reason);
      button.title = reason;
    }
    at('control-hint').textContent = game?.trafficControl
      ? target ? 'Individu contrôlé détecté par le jeu.' : 'Approche-toi d’un individu déjà contrôlé en jeu.'
      : 'Prends ton service pour activer les contrôles directs.';
    if (!target && currentRecord) {
      at('subject-state').textContent = 'Hors portée';
      at('subject-state').classList.remove('is-alert');
    }
  }
  function applyControlRecord(record) {
    if (currentRecord?.subjectId !== record.subjectId ||
        (record.name && currentRecord?.name && recordKey(record) !== recordKey(currentRecord))) currentRecord = {};
    currentRecord = { ...currentRecord, ...record };
    const key = recordKey(currentRecord) || currentRecord.subjectId;
    records.set(key, currentRecord);
    showSubject();
    showSearchResults();
    updateControlButtons();
  }
  document.addEventListener('terminal:result', ({ detail }) => {
    if (!detail.ok || !detail.action?.startsWith('control.') || !detail.record) return;
    const target = latestStatus?.game?.controlTarget;
    if (target && target.subjectId !== detail.record.subjectId) return;
    applyControlRecord(detail.record);
  });
  at('panel-garage').querySelector('h1').textContent = 'Garage';
  const garageOptions = at('panel-garage').querySelector('.garage-options');
  garageOptions.parentElement.append(garageOptions);
  at('panel-callouts').querySelector('h1').textContent = 'Registre des appels';

  const mapStage = at('panel-map').querySelector('.map-stage');
  const mapLayout = mapStage.parentElement;
  let latestStatus;
  let lastTargetSnapshot = '';
  function placeMap() {
    const preview = dispatch.classList.contains('is-active') && latestStatus?.map?.available;
    const destination = preview ? at('tablet-minimap') : mapLayout;
    if (mapStage.parentElement !== destination) destination.prepend(mapStage);
  }
  app.addEventListener('click', (event) => {
    if (event.target.closest('.tab')) placeMap();
  });
  document.addEventListener('terminal:status', ({ detail }) => {
    latestStatus = detail;
    const target = detail.game?.controlTarget;
    const nextTargetSnapshot = target ? JSON.stringify(target) : '';
    if (nextTargetSnapshot !== lastTargetSnapshot) {
      lastTargetSnapshot = nextTargetSnapshot;
      if (target) applyControlRecord(target);
    }
    updateControlButtons();
    const game = detail.game;
    const chasing = !!game?.pursuit?.active;
    contextValue.textContent = chasing ? 'Poursuite en cours' : game?.trafficStopActive ? 'Contrôle routier en cours'
      : game?.callout?.active ? 'Intervention radio en cours' : game?.onDuty ? 'Patrouille disponible' : 'En attente de prise de service';
    dispatch.querySelector('.dispatch-heading h1').textContent = chasing ? 'Poursuite' : game?.onDuty ? 'Intervention' : 'Hors service';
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
  script.addEventListener('error', () => { document.body.textContent = 'Impossible de charger le terminal.'; });
  document.body.append(script);
}

startTablet().catch(error => {
  const loading = document.getElementById('tablet-loading');
  if (loading) loading.textContent = error.message + '. Actualise la page.';
});
