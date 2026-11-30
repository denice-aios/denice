// DENICE page speech (linux-speech-route). Runs on every http://127.0.0.1 page at any port. On DENICE's application page
// (its /health answers "ready") it reads the speech endpoint's token same-origin and stores the page's origin with it, so
// the service worker connects to the application server, and again after a recovery restart moves it to a new port.
(async () => {
  try {
    const health = await fetch('/health', { cache: 'no-store' });
    if (!health.ok || (await health.text()) !== 'ready') return;
    const reply = await fetch('/platform/speech/token', { cache: 'no-store' });
    if (!reply.ok) return;
    const token = await reply.text();
    if (token) await chrome.storage.local.set({ denice: { origin: location.origin, token } });
  } catch (e) { }
})();
