// Anaquel's settings for the pdf.js viewer of the web interface: read only, and the document fetched in pieces.
// A classic script loaded before the viewer's modules, so it hears «webviewerloaded» before the viewer reads its options.
(() => {
  'use strict';
  document.addEventListener('webviewerloaded', () => {
    const options = window.PDFViewerApplicationOptions;
    if (!options) return;
    options.set('disablePreferences', true);   // the browser's saved pdf.js preferences must not undo these
    // Only the pieces of the pages being read: neither the whole file streamed first nor the rest fetched in the background (over a VPN, a 100 MB PDF)
    options.set('disableStream', true);
    options.set('disableAutoFetch', true);
    options.set('annotationEditorMode', -1);    // no editing tools: the web only reads
    options.set('enableScripting', false);
    options.set('enableAltText', false);
    // The pieces stay at pdf.js's 64 KB: measured with a 111 MB magazine, 256 KB took the same 120 requests (one per scattered place it must read;
    // the pieces of a big image already go together in one request) but 29.6 MB instead of 7.5
  });
})();
