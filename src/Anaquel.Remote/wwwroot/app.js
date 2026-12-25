(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  const HS = '\u0001', HE = '\u0002';
  let session = {}, lastQuery = '', shown = 50, current = -1, marks = [], shownItem = null;

  const api = async (path, options) => {
    const res = await fetch(path, Object.assign({ credentials: 'same-origin', headers: { 'X-Anaquel': '1', 'Content-Type': 'application/json' } }, options));
    if (res.status === 401 && path !== '/api/login') { showLogin(); throw new Error('login'); }
    const data = await res.json().catch(() => ({}));
    if (!res.ok) throw new Error(data.error || ('Error ' + res.status));
    return data;
  };

  const el = (tag, className, text) => { const e = document.createElement(tag); if (className) e.className = className; if (text != null) e.textContent = text; return e; };

  // Text with U+0001/U+0002 markers → DOM nodes (never innerHTML: the text comes from documents)
  const highlight = (parent, text) => {
    let open = false;
    for (const part of text.split(new RegExp('([' + HS + HE + '])'))) {
      if (part === HS) open = true;
      else if (part === HE) open = false;
      else if (part) parent.appendChild(open ? el('mark', '', part) : document.createTextNode(part));
    }
  };

  function showLogin() {
    $('app').hidden = true;
    $('login').hidden = false;
    $('loginNote').textContent = session.hasPassword === false ? 'Todavía no se ha puesto contraseña: hazlo en Configuración › Web de Anaquel.' : '';
    $('password').focus();
  }

  async function showApp() {
    $('login').hidden = true;
    $('app').hidden = false;
    const indexes = await api('/api/indexes');
    const select = $('indexes');
    select.replaceChildren(new Option('Todos los índices', ''));
    for (const name of indexes) select.appendChild(new Option(name, name));
    $('uploadBox').hidden = !session.uploads;
    $('inboxBox').hidden = !session.inbox;
    $('inboxBox').open = !!session.inbox && load('inboxOpen') === '1';
    if ($('inboxBox').open) loadInbox();
    $('voiceBox').hidden = !session.uploads;
    const canRecord = window.isSecureContext && !!(navigator.mediaDevices && navigator.mediaDevices.getUserMedia) && typeof MediaRecorder !== 'undefined';
    $('voiceUnsupported').hidden = canRecord;
    $('voiceControls').hidden = !canRecord;
    $('inkBox').hidden = !session.uploads;
    $('inkBox').open = !!session.uploads && load('inkOpen') === '1';
    if ($('inkBox').open) requestAnimationFrame(sizeInk);
    $('noteBox').hidden = !session.uploads;
    $('noteBox').open = load('noteOpen') === '1';
    $('noteTitle').value = load('noteTitle') || '';
    $('noteText').value = load('noteText') || '';
    if (!$('noteBox').open) $('query').focus();
  }

  async function start() {
    // Installed as an app, Android's «Compartir» goes through the service worker, which comes back here with what it did
    if ('serviceWorker' in navigator && window.isSecureContext) navigator.serviceWorker.register('/sw.js').catch(() => {});
    const shared = new URLSearchParams(location.search).get('compartido');
    if (shared !== null) history.replaceState(null, '', '/');

    session = await fetch('/api/session', { credentials: 'same-origin' }).then(r => r.json());
    if (session.authenticated) await showApp(); else showLogin();
    if (shared === 'login') $('loginNote').textContent = 'La sesión había caducado y lo compartido no se guardó: entra y vuelve a compartirlo.';
    else if (shared) { $('shareMsg').textContent = shared; $('shareMsg').hidden = false; }
  }

  $('loginForm').addEventListener('submit', async e => {
    e.preventDefault();
    $('loginError').textContent = '';
    try {
      await api('/api/login', { method: 'POST', body: JSON.stringify({ password: $('password').value }) });
      $('password').value = '';
      session.authenticated = true;
      await showApp();
    } catch (err) { $('loginError').textContent = err.message; }
  });

  $('logout').addEventListener('click', async () => { await api('/api/logout', { method: 'POST', body: '{}' }).catch(() => {}); session.authenticated = false; showLogin(); });

  async function search(max) {
    const q = $('query').value.trim();
    if (!q) return;
    lastQuery = q;
    $('summary').textContent = 'Buscando…';
    try {
      const data = await api('/api/search?q=' + encodeURIComponent(q) + '&idx=' + encodeURIComponent($('indexes').value) + '&max=' + max);
      const list = $('list');
      list.replaceChildren();
      $('summary').textContent = data.hits.length === 0 ? 'Sin resultados.' : (data.total > data.hits.length ? data.hits.length + ' de ' + data.total : data.hits.length) + (data.total === 1 ? ' resultado' : ' resultados');
      for (const hit of data.hits) {
        const li = el('li');
        li.appendChild(el('div', 'name', hit.name));
        li.appendChild(el('div', 'where', hit.index + (hit.folder ? ' · ' + hit.folder : '')));
        const snippet = el('div', 'snippet');
        highlight(snippet, hit.snippet || '');
        li.appendChild(snippet);
        li.addEventListener('click', () => openPreview(hit));
        list.appendChild(li);
      }
      $('more').hidden = !(data.total > data.hits.length && max < 200);
      shown = max;
    } catch (err) { if (err.message !== 'login') $('summary').textContent = err.message; }
  }

  $('searchForm').addEventListener('submit', e => { e.preventDefault(); search(50); });
  $('more').addEventListener('click', () => search(Math.min(200, shown + 50)));

  async function openPreview(hit) {
    shownItem = hit;
    $('preview').hidden = false;
    $('previewName').textContent = hit.name;
    $('text').textContent = 'Cargando…';
    $('count').textContent = '';
    $('inboxActions').hidden = !hit.inbox;
    const download = $('download');
    download.hidden = !session.downloads || !!hit.inbox; // /api/file serves the published indexes only
    download.href = '/api/file?id=' + encodeURIComponent(hit.id);
    // A PDF can be read as it is (pdf.js, fetched in pieces) in another tab, which opens searching the words of the query; the results stay here
    const read = $('readPdf');
    const words = hit.inbox ? '' : searchWords();
    read.hidden = !(session.downloads && session.pdfViewer && (hit.extension || '').toLowerCase() === '.pdf');
    read.href = '/pdfjs/web/viewer.html?file=' + encodeURIComponent('/api/pdf?id=' + encodeURIComponent(hit.id)) + (words ? '#search=' + encodeURIComponent(words) : '');
    try {
      const data = await api('/api/preview?id=' + encodeURIComponent(hit.id) + '&t=' + encodeURIComponent(hit.inbox ? '' : lastQuery));
      const text = $('text');
      text.replaceChildren();
      let position = 0;
      marks = [];
      for (let i = 0; i < data.matches.length; i += 2) {
        const start = data.matches[i], length = data.matches[i + 1];
        if (start < position) continue;
        text.appendChild(document.createTextNode(data.text.slice(position, start)));
        const mark = el('mark', '', data.text.slice(start, start + length));
        text.appendChild(mark);
        marks.push(mark);
        position = start + length;
      }
      text.appendChild(document.createTextNode(data.text.slice(position) + (data.truncated ? '\n\n… (texto recortado)' : '')));
      current = -1;
      if (hit.inbox) $('count').textContent = ''; else step(1); // an Inbox file is read, not searched
    } catch (err) { if (err.message !== 'login') $('text').textContent = err.message; }
    $('prev').hidden = $('next').hidden = !!hit.inbox;
  }

  // The plain words of the query for pdf.js's search: no operators (OR, -word, field:, quotes, wildcards)
  function searchWords() {
    return lastQuery.split(/\s+/)
      .filter(w => w && !/^(OR|AND|NOT)$/.test(w) && !w.startsWith('-') && !w.includes(':'))
      .map(w => w.replace(/^\+/, '').replace(/["*?~^()]/g, ''))
      .filter(w => w.length > 1)
      .join(' ');
  }

  function step(delta) {
    if (marks.length === 0) { $('count').textContent = 'sin coincidencias'; return; }
    if (marks[current]) marks[current].classList.remove('current');
    current = (current + delta + marks.length) % marks.length;
    marks[current].classList.add('current');
    marks[current].scrollIntoView({ block: 'center' });
    $('count').textContent = (current + 1) + ' de ' + marks.length;
  }

  // Files go to the Inbox as the raw body of the request (the name in the address), one request each
  $('uploadForm').addEventListener('submit', async e => {
    e.preventDefault();
    const files = Array.from($('uploadFiles').files), msg = $('uploadMsg');
    msg.textContent = '';
    let done = 0;
    for (const file of files) {
      msg.textContent = 'Subiendo ' + file.name + ' (' + (done + 1) + ' de ' + files.length + ')…';
      try {
        const res = await fetch('/api/upload?name=' + encodeURIComponent(file.name), {
          method: 'POST', credentials: 'same-origin', body: file,
          headers: { 'X-Anaquel': '1', 'Content-Type': file.type || 'application/octet-stream' }
        });
        const data = await res.json().catch(() => ({}));
        if (res.status === 401) { showLogin(); return; }
        if (!res.ok) throw new Error(data.error || ('Error ' + res.status));
        done++;
      } catch (err) { msg.textContent = 'No se pudo subir «' + file.name + '»: ' + err.message; return; }
    }
    msg.textContent = done + (done === 1 ? ' fichero subido al Inbox.' : ' ficheros subidos al Inbox.');
    $('uploadFiles').value = '';
  });

  // The note being written stays in this browser until it is saved: a dropped connection (VPN, Wi-Fi) must not lose what was dictated
  const load = key => { try { return localStorage.getItem('anaquel.' + key); } catch (e) { return null; } };
  const keep = (key, value) => { try { if (value) localStorage.setItem('anaquel.' + key, value); else localStorage.removeItem('anaquel.' + key); } catch (e) { } };

  $('noteBox').addEventListener('toggle', () => { keep('noteOpen', $('noteBox').open ? '1' : ''); if ($('noteBox').open) $('noteText').focus(); });
  $('noteTitle').addEventListener('input', () => keep('noteTitle', $('noteTitle').value));
  $('noteText').addEventListener('input', () => keep('noteText', $('noteText').value));
  $('noteText').addEventListener('keydown', e => { if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) { e.preventDefault(); $('noteForm').requestSubmit(); } });

  function clearNote() {
    $('noteTitle').value = ''; $('noteText').value = '';
    keep('noteTitle', ''); keep('noteText', '');
  }

  $('noteClear').addEventListener('click', () => {
    if ($('noteText').value.trim() && !confirm('¿Borrar la nota sin guardarla?')) return;
    clearNote();
    $('noteMsg').textContent = '';
    $('noteText').focus();
  });

  $('noteForm').addEventListener('submit', async e => {
    e.preventDefault();
    const title = $('noteTitle').value.trim(), body = $('noteText').value.trim(), msg = $('noteMsg');
    if (!body) return;
    msg.textContent = 'Guardando…';
    try {
      // A title becomes the note's heading, so it also names the file
      const data = await api('/api/note', { method: 'POST', body: JSON.stringify({ text: (title ? '# ' + title + '\n\n' : '') + body }) });
      clearNote();
      msg.textContent = data.message || 'Nota guardada en el Inbox.';
    } catch (err) {
      if (err.message === 'login') return;
      msg.textContent = 'No se pudo guardar (la nota sigue aquí): ' + (err instanceof TypeError ? 'no hay conexión con Anaquel; prueba otra vez cuando vuelva la red o la VPN.' : err.message);
    }
  });

  // ---- handwritten note: a pen (or a finger) on white paper, saved as a PNG in the Inbox (a rule can then make a searchable PDF of it) ----

  const canvas = $('inkCanvas'), ctx = canvas.getContext('2d');
  const ink = { strokes: [], current: null, color: '#1d1d1f', penSeen: false, saved: true };

  // The canvas is drawn at the screen's real pixels; the strokes are kept in CSS pixels, so a resize (turning the tablet) only redraws them
  function sizeInk() {
    const ratio = window.devicePixelRatio || 1, width = canvas.clientWidth, height = canvas.clientHeight;
    if (!width || !height) return; // closed box
    canvas.width = Math.round(width * ratio);
    canvas.height = Math.round(height * ratio);
    ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
    redrawInk();
  }

  function segment(a, b, color) {
    ctx.strokeStyle = color;
    ctx.lineWidth = (a.w + b.w) / 2;
    ctx.lineCap = 'round';
    ctx.beginPath(); ctx.moveTo(a.x, a.y); ctx.lineTo(b.x, b.y); ctx.stroke();
  }

  function dot(p, color) { ctx.fillStyle = color; ctx.beginPath(); ctx.arc(p.x, p.y, p.w / 2, 0, Math.PI * 2); ctx.fill(); }

  function redrawInk() {
    ctx.fillStyle = '#fff';
    ctx.fillRect(0, 0, canvas.clientWidth, canvas.clientHeight);
    for (const stroke of ink.strokes) {
      if (stroke.points.length === 1) dot(stroke.points[0], stroke.color);
      for (let i = 1; i < stroke.points.length; i++) segment(stroke.points[i - 1], stroke.points[i], stroke.color);
    }
  }

  function inkButtons() {
    const empty = ink.strokes.length === 0;
    $('inkUndo').disabled = $('inkClear').disabled = $('inkSave').disabled = empty;
  }

  function addPoint(e) {
    const r = canvas.getBoundingClientRect();
    const pressure = e.pointerType === 'pen' && e.pressure > 0 ? e.pressure : 0.5; // a finger or a mouse writes at middle width
    const point = { x: e.clientX - r.left, y: e.clientY - r.top, w: 1.2 + pressure * 3.2 };
    const points = ink.current.points;
    if (points.length) segment(points[points.length - 1], point, ink.current.color); else dot(point, ink.current.color);
    points.push(point);
  }

  canvas.addEventListener('pointerdown', e => {
    if (e.pointerType === 'pen') ink.penSeen = true;
    else if (e.pointerType === 'touch' && ink.penSeen) return; // the hand resting on the glass while writing with the pen
    if (ink.current) return;
    e.preventDefault();
    try { canvas.setPointerCapture(e.pointerId); } catch (err) { } // without it the stroke still draws inside the canvas
    ink.current = { id: e.pointerId, color: ink.color, points: [] };
    ink.strokes.push(ink.current);
    ink.saved = false;
    addPoint(e);
  });
  canvas.addEventListener('pointermove', e => {
    if (!ink.current || e.pointerId !== ink.current.id) return;
    const samples = e.getCoalescedEvents ? e.getCoalescedEvents() : [];
    for (const each of (samples.length ? samples : [e])) addPoint(each); // every sample of a fast pen, not one per frame (the list can come empty)
  });
  const endStroke = e => { if (ink.current && e.pointerId === ink.current.id) { ink.current = null; inkButtons(); } };
  canvas.addEventListener('pointerup', endStroke);
  canvas.addEventListener('pointercancel', endStroke);

  for (const swatch of document.querySelectorAll('.swatch'))
    swatch.addEventListener('click', () => {
      ink.color = swatch.dataset.color;
      for (const other of document.querySelectorAll('.swatch')) other.classList.toggle('on', other === swatch);
    });

  $('inkUndo').addEventListener('click', () => { ink.strokes.pop(); redrawInk(); inkButtons(); });
  $('inkClear').addEventListener('click', () => {
    if (!ink.saved && !confirm('¿Borrar la nota a mano sin guardarla?')) return;
    ink.strokes = []; ink.saved = true; redrawInk(); inkButtons(); $('inkMsg').textContent = '';
  });
  $('inkBox').addEventListener('toggle', () => { keep('inkOpen', $('inkBox').open ? '1' : ''); if ($('inkBox').open) requestAnimationFrame(sizeInk); });
  window.addEventListener('resize', () => { if ($('inkBox').open) sizeInk(); });
  window.addEventListener('beforeunload', e => { if (!ink.saved && ink.strokes.length) { e.preventDefault(); e.returnValue = ''; } });

  const stamp = () => { const d = new Date(), two = n => String(n).padStart(2, '0'); return d.getFullYear() + '-' + two(d.getMonth() + 1) + '-' + two(d.getDate()) + ' ' + two(d.getHours()) + '.' + two(d.getMinutes()); };

  $('inkSave').addEventListener('click', () => {
    const msg = $('inkMsg');
    msg.textContent = 'Guardando…';
    canvas.toBlob(async blob => {
      const name = 'Nota a mano ' + stamp() + '.png';
      try {
        const res = await fetch('/api/upload?name=' + encodeURIComponent(name), { method: 'POST', credentials: 'same-origin', body: blob, headers: { 'X-Anaquel': '1', 'Content-Type': 'image/png' } });
        const data = await res.json().catch(() => ({}));
        if (res.status === 401) { showLogin(); return; }
        if (!res.ok) throw new Error(data.error || ('Error ' + res.status));
        ink.strokes = []; ink.saved = true; redrawInk(); inkButtons();
        msg.textContent = 'Guardada en el Inbox: ' + (data.name || name);
      } catch (err) { msg.textContent = 'No se pudo guardar (la nota sigue aquí): ' + (err instanceof TypeError ? 'no hay conexión con Anaquel.' : err.message); }
    }, 'image/png');
  });

  // ---- voice note: the microphone, recorded in the browser's own format (m4a on the iPhone, webm elsewhere), sent to the Inbox ----
  // A rule «Transcribir» on those extensions turns it into text by itself. The browser only lets a secure page (HTTPS or this computer) use the microphone.

  const voice = { recorder: null, chunks: [], blob: null, type: '', started: 0, timer: 0 };

  function voiceExtension(type) {
    type = (type || '').toLowerCase();
    return type.includes('mp4') || type.includes('aac') ? '.m4a' : type.includes('ogg') ? '.ogg' : type.includes('webm') ? '.webm' : type.includes('wav') ? '.wav' : '.m4a';
  }

  function voiceReset() {
    if (voice.blob) URL.revokeObjectURL($('voicePlayer').src);
    voice.blob = null; voice.chunks = [];
    $('voicePlayer').hidden = true; $('voicePlayer').removeAttribute('src');
    $('voiceDone').hidden = true;
    $('voiceRecord').disabled = false;
    $('voiceTime').textContent = '0:00';
  }

  $('voiceRecord').addEventListener('click', async () => {
    const msg = $('voiceMsg');
    if (voice.recorder) { voice.recorder.stop(); return; }
    voiceReset();
    msg.textContent = '';
    let stream;
    try { stream = await navigator.mediaDevices.getUserMedia({ audio: true }); }
    catch (err) { msg.textContent = 'No se pudo usar el micrófono: ' + (err.name === 'NotAllowedError' ? 'el navegador no tiene permiso (dáselo en los ajustes del navegador o del sitio).' : err.message); return; }
    const preferred = ['audio/mp4', 'audio/webm;codecs=opus', 'audio/webm', 'audio/ogg;codecs=opus'].find(t => MediaRecorder.isTypeSupported && MediaRecorder.isTypeSupported(t));
    const recorder = preferred ? new MediaRecorder(stream, { mimeType: preferred }) : new MediaRecorder(stream);
    voice.recorder = recorder; voice.chunks = []; voice.type = recorder.mimeType || preferred || '';
    recorder.addEventListener('dataavailable', e => { if (e.data && e.data.size) voice.chunks.push(e.data); });
    recorder.addEventListener('stop', () => {
      stream.getTracks().forEach(t => t.stop()); // the phone's «recording» indicator goes off
      clearInterval(voice.timer);
      voice.recorder = null;
      $('voiceRecord').textContent = '● Grabar'; $('voiceRecord').classList.remove('recording');
      voice.blob = new Blob(voice.chunks, { type: voice.type || 'audio/mp4' });
      if (!voice.blob.size) { msg.textContent = 'No se grabó nada.'; return; }
      $('voicePlayer').src = URL.createObjectURL(voice.blob);
      $('voicePlayer').hidden = false;
      $('voiceDone').hidden = false;
    });
    recorder.start(1000); // a piece every second: a long note is not held in one block
    voice.started = Date.now();
    voice.timer = setInterval(() => { const s = Math.floor((Date.now() - voice.started) / 1000); $('voiceTime').textContent = Math.floor(s / 60) + ':' + String(s % 60).padStart(2, '0'); }, 500);
    $('voiceRecord').textContent = '■ Parar'; $('voiceRecord').classList.add('recording');
  });

  $('voiceDiscard').addEventListener('click', () => { voiceReset(); $('voiceMsg').textContent = 'Descartada.'; });

  $('voiceSave').addEventListener('click', async () => {
    if (!voice.blob) return;
    const msg = $('voiceMsg'), name = 'Nota de voz ' + stamp() + voiceExtension(voice.type);
    msg.textContent = 'Guardando…';
    $('voiceSave').disabled = true;
    try {
      const res = await fetch('/api/upload?name=' + encodeURIComponent(name), { method: 'POST', credentials: 'same-origin', body: voice.blob, headers: { 'X-Anaquel': '1', 'Content-Type': (voice.type || 'audio/mp4').split(';')[0] } });
      const data = await res.json().catch(() => ({}));
      if (res.status === 401) { showLogin(); return; }
      if (!res.ok) throw new Error(data.error || ('Error ' + res.status));
      voiceReset();
      msg.textContent = 'Guardada en el Inbox: ' + (data.name || name);
    } catch (err) { msg.textContent = 'No se pudo guardar (la grabación sigue aquí): ' + (err instanceof TypeError ? 'no hay conexión con Anaquel.' : err.message); }
    finally { $('voiceSave').disabled = false; }
  });

  window.addEventListener('beforeunload', e => { if (voice.blob || voice.recorder) { e.preventDefault(); e.returnValue = ''; } });

  // ---- filing the Inbox: read a file, then move it into a base, rename it or send it to the Recycle Bin ----

  const size = n => n < 1024 ? n + ' B' : n < 1048576 ? Math.round(n / 1024) + ' KB' : (n / 1048576).toFixed(1).replace('.', ',') + ' MB';

  async function loadInbox() {
    const list = $('inboxList');
    try {
      const data = await api('/api/inbox');
      list.replaceChildren();
      $('inboxCount').textContent = '(' + data.items.length + ')';
      if (data.items.length === 0) list.appendChild(el('li', 'empty', 'El Inbox está vacío.'));
      for (const item of data.items) {
        const li = el('li');
        li.appendChild(el('div', 'name', item.name));
        li.appendChild(el('div', 'where', size(item.size) + ' · ' + item.modified));
        li.addEventListener('click', () => openPreview(Object.assign({ inbox: true }, item)));
        list.appendChild(li);
      }
    } catch (err) { if (err.message !== 'login') $('inboxMsg').textContent = err.message; }
  }

  $('inboxBox').addEventListener('toggle', () => { keep('inboxOpen', $('inboxBox').open ? '1' : ''); if ($('inboxBox').open) loadInbox(); });

  // After a change the file is gone from where it was: back to the list, which is read again, with what was done
  function filed(message) {
    $('preview').hidden = true;
    shownItem = null;
    $('inboxMsg').textContent = message;
    loadInbox();
  }

  // Moving: the suggestions first (similar documents, favourites, recent folders); typing searches every folder of the bases by name
  let folderTimer = 0;
  function showFolders(folders, empty) {
    const list = $('folderList');
    list.replaceChildren();
    $('folderMsg').textContent = folders.length === 0 ? empty : '';
    for (const folder of folders) {
      const li = el('li');
      const button = el('button', 'folder');
      button.type = 'button';
      const top = el('span', 'name', folder.name);
      if (folder.kind) top.appendChild(el('span', 'tag tag-' + folder.kind, folder.kind === 'parecido' ? 'sugerida' : folder.kind));
      button.appendChild(top);
      button.appendChild(el('span', 'where', folder.where));
      if (folder.reason) button.appendChild(el('span', 'reason', folder.reason));
      button.addEventListener('click', () => moveTo(folder));
      li.appendChild(button);
      list.appendChild(li);
    }
  }

  async function suggest() {
    $('folderMsg').textContent = 'Buscando dónde suele ir algo así…';
    try { showFolders(await api('/api/inbox/suggest?id=' + encodeURIComponent(shownItem.id)), 'Sin sugerencias: busca la carpeta por su nombre.'); }
    catch (err) { if (err.message !== 'login') $('folderMsg').textContent = err.message; }
  }

  $('moveButton').addEventListener('click', () => {
    if (!shownItem) return;
    $('moveTitle').textContent = 'Mover «' + shownItem.name + '» a…';
    $('folderQuery').value = '';
    $('folderList').replaceChildren();
    $('moveDialog').showModal();
    suggest();
  });

  $('folderQuery').addEventListener('input', () => {
    clearTimeout(folderTimer);
    folderTimer = setTimeout(async () => {
      const text = $('folderQuery').value.trim();
      if (!text) { suggest(); return; }
      try { showFolders(await api('/api/inbox/folders?q=' + encodeURIComponent(text)), 'Ninguna carpeta de las bases se llama así.'); }
      catch (err) { if (err.message !== 'login') $('folderMsg').textContent = err.message; }
    }, 250);
  });
  $('folderQuery').addEventListener('keydown', e => { if (e.key === 'Enter') e.preventDefault(); }); // Enter must not close the dialog

  async function moveTo(folder) {
    $('folderMsg').textContent = 'Moviendo…';
    try {
      const data = await api('/api/inbox/move', { method: 'POST', body: JSON.stringify({ id: shownItem.id, dest: folder.id }) });
      $('moveDialog').close();
      filed(data.message);
    } catch (err) { if (err.message !== 'login') $('folderMsg').textContent = err.message; }
  }

  // Renaming: the name without its extension, which stays as it is
  $('renameButton').addEventListener('click', () => {
    if (!shownItem) return;
    const dot = shownItem.name.lastIndexOf('.');
    $('renameInput').value = dot > 0 ? shownItem.name.slice(0, dot) : shownItem.name;
    $('renameExt').textContent = dot > 0 ? 'Nombre (sin «' + shownItem.name.slice(dot) + '», que se conserva):' : 'Nombre:';
    $('renameMsg').textContent = '';
    $('renameDialog').showModal();
    $('renameInput').focus();
  });
  $('renameCancel').addEventListener('click', () => $('renameDialog').close());

  $('renameForm').addEventListener('submit', async e => {
    e.preventDefault();
    $('renameMsg').textContent = 'Guardando…';
    try {
      const data = await api('/api/inbox/rename', { method: 'POST', body: JSON.stringify({ id: shownItem.id, name: $('renameInput').value }) });
      $('renameDialog').close();
      filed(data.message);
    } catch (err) { if (err.message !== 'login') $('renameMsg').textContent = err.message; }
  });

  $('trashButton').addEventListener('click', async () => {
    if (!shownItem || !confirm('¿Mandar «' + shownItem.name + '» a la Papelera de este equipo?')) return;
    try { filed((await api('/api/inbox/trash', { method: 'POST', body: JSON.stringify({ id: shownItem.id }) })).message); }
    catch (err) { if (err.message !== 'login') alert(err.message); }
  });

  $('next').addEventListener('click', () => step(1));
  $('prev').addEventListener('click', () => step(-1));
  $('back').addEventListener('click', () => { $('preview').hidden = true; });
  document.addEventListener('keydown', e => {
    if (e.key === 'Escape' && !document.querySelector('dialog[open]')) $('preview').hidden = true; // Esc in a dialog closes the dialog only
    else if (e.key === 'F3' && !$('preview').hidden) { e.preventDefault(); step(e.shiftKey ? -1 : 1); }
  });

  start();
})();
