import { settings, ping } from './common.js';

const $ = id => document.getElementById(id);

function show(text, error) {
  $('status').textContent = text;
  $('status').className = error ? 'error' : '';
}

(async () => {
  const s = await settings();
  $('server').value = s.server;
  $('token').value = s.token;
})();

$('save').addEventListener('click', async () => {
  let server = $('server').value.trim().replace(/\/+$/, '');
  const token = $('token').value.trim();
  if (!server || !token) { show('Rellena la dirección y la clave.', true); return; }
  if (!/^https?:\/\//i.test(server)) server = 'http://' + server;

  // The browser asks once for permission to talk to that address (an extension cannot reach arbitrary sites by default)
  let origin;
  try { origin = new URL(server).origin + '/*'; } catch (e) { show('La dirección no es válida.', true); return; }
  const granted = await chrome.permissions.request({ origins: [origin] });
  if (!granted) { show('Sin permiso para conectar con esa dirección, la extensión no puede enviar nada.', true); return; }

  await chrome.storage.local.set({ server, token });
  try {
    const info = await ping(server);
    show(info.uploads ? 'Guardado. Anaquel responde y el envío al Inbox está permitido.' : 'Guardado, pero en Anaquel el envío al Inbox está desactivado (Configuración › Web).', !info.uploads);
  } catch (e) {
    show('Guardado, pero no hay respuesta de Anaquel en esa dirección: ' + e.message, true);
  }
});
