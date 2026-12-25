// Anaquel's service worker. It does one thing: receive what Android shares to the installed app («Compartir» › Anaquel, the manifest's share_target)
// and pass it on to the Inbox through the page's own requests (/api/upload, /api/note, with the session). Nothing is cached: the page needs Anaquel
// running, and a stale copy would only hide that. The minimal server does not read multipart forms, so the form is read here.
'use strict';

self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', event => event.waitUntil(self.clients.claim()));

self.addEventListener('fetch', event => {
  const url = new URL(event.request.url);
  if (event.request.method !== 'POST' || url.pathname !== '/compartir-recibir') return; // everything else goes to the network as usual
  event.respondWith(receive(event.request));
});

const back = message => Response.redirect('/?compartido=' + encodeURIComponent(message), 303);

async function receive(request) {
  let form;
  try { form = await request.formData(); }
  catch (err) { return back('No se pudo leer lo compartido.'); }

  const headers = { 'X-Anaquel': '1' };
  const files = form.getAll('files').filter(f => f && typeof f !== 'string' && f.size > 0);
  const saved = [], failed = [];
  try {
    for (const file of files) {
      const res = await fetch('/api/upload?name=' + encodeURIComponent(file.name || 'Compartido'), {
        method: 'POST', credentials: 'same-origin', body: file, headers: Object.assign({ 'Content-Type': file.type || 'application/octet-stream' }, headers),
      });
      if (res.status === 401) return back('login');
      const data = await res.json().catch(() => ({}));
      if (res.ok) saved.push(data.name || file.name); else failed.push((file.name || 'fichero') + ': ' + (data.error || 'error ' + res.status));
    }

    // A page or a text shared from another app. Android puts the address in «text» more often than in «url»
    let title = String(form.get('title') || '').trim(), text = String(form.get('text') || '').trim(), link = String(form.get('url') || '').trim();
    if (!link && /^https?:\/\/\S+$/i.test(text)) { link = text; text = ''; }
    if (!files.length && (text || link)) {
      const res = await fetch('/api/note', {
        method: 'POST', credentials: 'same-origin', body: JSON.stringify({ title, url: link, text }), headers: Object.assign({ 'Content-Type': 'application/json' }, headers),
      });
      if (res.status === 401) return back('login');
      const data = await res.json().catch(() => ({}));
      if (res.ok) saved.push(data.message || 'nota'); else failed.push(data.error || 'error ' + res.status);
    }
  } catch (err) { return back('No hay conexión con Anaquel: vuelve a compartir cuando estés en casa o con la VPN.'); }

  if (!saved.length && !failed.length) return back('No había nada que guardar.');
  return back((saved.length ? 'Al Inbox: ' + saved.join(' · ') : '') + (failed.length ? (saved.length ? ' — ' : '') + 'No se pudo: ' + failed.join(' · ') : ''));
}
