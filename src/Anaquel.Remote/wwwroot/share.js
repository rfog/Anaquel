(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  const params = new URLSearchParams(location.search);
  const page = { url: params.get('url') || '', title: params.get('title') || '', text: params.get('text') || '' };
  let session = {};

  const post = async (path, body) => {
    const res = await fetch(path, { method: 'POST', credentials: 'same-origin', headers: { 'X-Anaquel': '1', 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
    const data = await res.json().catch(() => ({}));
    if (!res.ok) { const e = new Error(data.error || ('Error ' + res.status)); e.status = res.status; throw e; }
    return data;
  };

  // The bookmarklet: opens this page with the address, the title and the selected text of the page being read.
  // The selection is cut short so the address stays small enough for the server to accept.
  function bookmarklet() {
    const base = location.origin + '/compartir';
    return "javascript:(function(){var s=String(window.getSelection?window.getSelection():'').slice(0,5000);" +
      "var u='" + base + "?url='+encodeURIComponent(location.href)+'&title='+encodeURIComponent(document.title)+(s?'&text='+encodeURIComponent(s):'');" +
      "if(!window.open(u,'_blank'))location.href=u;})();void 0";
  }

  function showSetup() {
    $('setup').hidden = false;
    $('code').value = bookmarklet();
    $('dragLink').setAttribute('href', bookmarklet());
    $('dragLink').addEventListener('click', e => e.preventDefault());
    $('copy').addEventListener('click', async () => {
      try { await navigator.clipboard.writeText($('code').value); }
      catch (e) { $('code').focus(); $('code').select(); document.execCommand && document.execCommand('copy'); }
      $('copy').textContent = 'Copiado';
    });
  }

  function showSend() {
    $('send').hidden = false;
    $('pageTitle').textContent = page.title || page.url;
    $('pageUrl').textContent = page.url;
    const hasText = page.text.trim().length > 0;
    $('selectionLabel').hidden = $('selection').hidden = !hasText;
    $('selection').value = page.text;
    $('noteButton').disabled = !hasText;
    if (page.text.length >= 5000) { $('trimmed').hidden = false; $('trimmed').textContent = 'La selección era larga y se ha recortado a 5000 caracteres.'; }
    if (!session.uploads) {
      document.querySelectorAll('[data-do]').forEach(b => b.disabled = true);
      setStatus('En Anaquel está desactivado el envío al Inbox (Configuración › Web).', true);
    }
  }

  function setStatus(text, error) { $('status').textContent = text; $('status').className = error ? 'error' : ''; }

  async function start() {
    session = await fetch('/api/session', { credentials: 'same-origin' }).then(r => r.json());
    if (!session.authenticated) { $('login').hidden = false; $('password').focus(); return; }
    $('login').hidden = true;
    if (page.url) showSend(); else showSetup();
  }

  $('loginForm').addEventListener('submit', async e => {
    e.preventDefault();
    $('loginError').textContent = '';
    try {
      await post('/api/login', { password: $('password').value });
      $('password').value = '';
      await start();
    } catch (err) { $('loginError').textContent = err.message; }
  });

  document.querySelectorAll('[data-do]').forEach(button => button.addEventListener('click', async () => {
    const what = button.dataset.do;
    const buttons = document.querySelectorAll('[data-do]');
    buttons.forEach(b => b.disabled = true);
    setStatus('Enviando…', false);
    try {
      const body = { title: page.title, url: page.url };
      if (what === 'pdf' || what === 'md' || what === 'both') body.capture = what;
      else if (what === 'note') body.text = $('selection').value;
      const data = await post('/api/note', body);
      setStatus(data.message || 'Enviado al Inbox.', false);
    } catch (err) {
      if (err.status === 401) { await start(); return; }
      setStatus(err.message, true);
    } finally {
      buttons.forEach(b => b.disabled = !session.uploads || (b.id === 'noteButton' && !$('selection').value.trim()));
    }
  }));

  start();
})();
