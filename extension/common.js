// Shared by the popup, the options page and the background worker: talks to the web interface of Anaquel.
// Everything goes with the sending key as «Authorization: Bearer …», so no session or cookie is involved.

export async function settings() {
  const stored = await chrome.storage.local.get({ server: '', token: '' });
  return { server: stored.server.replace(/\/+$/, ''), token: stored.token };
}

function needSettings(s) {
  if (!s.server || !s.token) throw new Error('Falta la dirección o la clave: ábrelas en las opciones de la extensión.');
}

async function send(path, options) {
  const s = await settings();
  needSettings(s);
  let res;
  try {
    res = await fetch(s.server + path, Object.assign({ headers: {} }, options, {
      headers: Object.assign({ Authorization: 'Bearer ' + s.token }, options && options.headers)
    }));
  } catch (e) {
    throw new Error('No se pudo conectar con Anaquel en ' + s.server + ' (¿está abierto, y la VPN conectada?).');
  }
  const data = await res.json().catch(() => ({}));
  if (!res.ok) throw new Error(data.error || ('Error ' + res.status));
  return data;
}

/** A page ("pdf", "md" or "both"), a selection (text) or just a link (no text, no capture) as a note or capture in the Inbox. */
export async function sendNote({ title = '', url = '', text = '', capture = '' }) {
  const data = await send('/api/note', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ title, url, text, capture })
  });
  return data.message || 'Enviado al Inbox.';
}

/** A file (an image, for instance) as the raw body of the request. */
export async function sendFile(blob, name) {
  const data = await send('/api/upload?name=' + encodeURIComponent(name), {
    method: 'POST',
    headers: { 'Content-Type': blob.type || 'application/octet-stream' },
    body: blob
  });
  return 'Guardado en el Inbox: ' + data.name;
}

/** Checks the address (no key needed): returns what the server says about itself. */
export async function ping(server) {
  const res = await fetch(server.replace(/\/+$/, '') + '/api/session');
  if (!res.ok) throw new Error('Error ' + res.status);
  return res.json();
}

export function notify(title, message) {
  chrome.notifications.create({ type: 'basic', iconUrl: 'icons/icon128.png', title, message });
}
