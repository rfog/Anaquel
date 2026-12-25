import { sendNote } from './common.js';

const status = document.getElementById('status');
const buttons = Array.from(document.querySelectorAll('button[data-action]'));

function show(text, error) {
  status.textContent = text;
  status.className = error ? 'error' : '';
}

async function currentTab() {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  return tab;
}

async function selectedText(tab) {
  try {
    const [result] = await chrome.scripting.executeScript({ target: { tabId: tab.id }, func: () => String(window.getSelection() || '') });
    return (result && result.result || '').trim();
  } catch (e) { return ''; } // pages the browser does not let extensions read (settings, the store…)
}

(async () => {
  const tab = await currentTab();
  document.getElementById('page').textContent = tab.title || tab.url;
  const selection = await selectedText(tab);
  document.getElementById('selectionButton').disabled = selection.length === 0;
  document.getElementById('options').addEventListener('click', e => { e.preventDefault(); chrome.runtime.openOptionsPage(); });

  for (const button of buttons) {
    button.addEventListener('click', async () => {
      buttons.forEach(b => b.disabled = true);
      show('Enviando…', false);
      try {
        const action = button.dataset.action;
        const payload = { title: tab.title, url: tab.url };
        if (action === 'pdf' || action === 'md' || action === 'both') payload.capture = action;
        else if (action === 'selection') payload.text = selection;
        show(await sendNote(payload), false);
      } catch (e) {
        show(e.message, true);
      } finally {
        buttons.forEach(b => b.disabled = b.id === 'selectionButton' && selection.length === 0);
      }
    });
  }
})();
