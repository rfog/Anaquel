import { sendNote, sendFile, notify } from './common.js';

const MENUS = [
  { id: 'page-pdf', title: 'Enviar la página a Anaquel (PDF)', contexts: ['page'] },
  { id: 'page-both', title: 'Enviar la página a Anaquel (PDF y Markdown)', contexts: ['page'] },
  { id: 'selection', title: 'Enviar la selección a Anaquel', contexts: ['selection'] },
  { id: 'link', title: 'Enviar el enlace a Anaquel', contexts: ['link'] },
  { id: 'image', title: 'Enviar la imagen a Anaquel', contexts: ['image'] }
];

chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() => { for (const m of MENUS) chrome.contextMenus.create(m); });
});

chrome.contextMenus.onClicked.addListener(async (info, tab) => {
  try {
    let message;
    switch (info.menuItemId) {
      case 'page-pdf': message = await sendNote({ title: tab.title, url: tab.url, capture: 'pdf' }); break;
      case 'page-both': message = await sendNote({ title: tab.title, url: tab.url, capture: 'both' }); break;
      case 'selection': message = await sendNote({ title: tab.title, url: tab.url, text: info.selectionText || '' }); break;
      case 'link': message = await sendNote({ title: info.selectionText || info.linkUrl, url: info.linkUrl }); break;
      case 'image': message = await sendImage(info.srcUrl, tab); break;
      default: return;
    }
    notify('Enviado a Anaquel', message);
  } catch (e) {
    notify('No se pudo enviar a Anaquel', e.message);
  }
});

// The image itself when the page lets us read it; otherwise a note with its address
async function sendImage(src, tab) {
  try {
    const res = await fetch(src);
    if (!res.ok) throw new Error('HTTP ' + res.status);
    const blob = await res.blob();
    const last = decodeURIComponent(new URL(src).pathname.split('/').pop() || '') || 'imagen';
    const extension = { 'image/jpeg': '.jpg', 'image/png': '.png', 'image/gif': '.gif', 'image/webp': '.webp' }[blob.type] || '';
    const name = /\.[A-Za-z0-9]{2,5}$/.test(last) ? last : last + extension;
    return await sendFile(blob, name);
  } catch (e) {
    return await sendNote({ title: tab.title, url: src });
  }
}
