// End-to-end test of the real setup screens against a running mcmanager-host (headless, no Tauri).
// Usage: node tools/e2e-real.mjs <host port> <token> <screenshot dir>
// A small stand-in for Tauri's invoke() forwards host_api calls to the host; Mojang and Microsoft are stubbed.
import { createServer } from 'vite';
import { chromium } from 'playwright';
const [port, token, out] = process.argv.slice(2);
const server = await createServer({ server: { port: 5183, host: '127.0.0.1' }, logLevel: 'error' });
await server.listen();
const exe = process.env.CHROME_PATH || undefined;
const b = await chromium.launch({ executablePath: exe });
const ctx = await b.newContext({ viewport: { width: 1440, height: 900 }, reducedMotion: 'reduce' });
await ctx.addInitScript(({ token, port }) => {
  const H = `http://127.0.0.1:${port}`;
  window.__TAURI_INTERNALS__ = {
    transformCallback: () => 0,
    invoke: async (cmd, a) => {
      if (cmd === 'host_status') { const ok = await fetch(H + '/api/health').then((r) => r.ok).catch(() => false); return { running: ok, tokenReadable: ok }; }
      if (cmd === 'host_install') return null;
      if (cmd === 'ms_configured') return false;
      if (cmd === 'mc_profile') return { id: '069a79f444e94726a5befca90e38aaf5', name: a.name, skin: null };
      if (cmd.startsWith('plugin:opener')) return null;
      if (cmd === 'host_api') {
        const r = await fetch(H + a.path, { method: a.method, headers: { 'X-McManager-Token': token, 'Content-Type': 'application/json' }, body: a.method === 'POST' ? JSON.stringify(a.body ?? {}) : undefined });
        const t = await r.text(); const v = t ? JSON.parse(t) : null;
        if (!r.ok) throw (v && v.error) || r.status;
        return v;
      }
      throw 'unknown ' + cmd;
    },
  };
}, { token, port });
const p = await ctx.newPage();
const errs = []; p.on('pageerror', (e) => errs.push(String(e)));
const shot = (n) => p.screenshot({ path: `${out}/${n}.png` });
const t0 = Date.now(); const log = (m) => console.log(`${((Date.now() - t0) / 1000).toFixed(1)}s ${m}`);
await p.goto('http://127.0.0.1:5183/#/real');
await p.waitForURL(/#\/hello/, { timeout: 10000 }); await p.waitForTimeout(800); await shot('1-welcome');
await p.getByRole('button', { name: 'Start a server' }).click();
await p.waitForTimeout(500);
await p.getByLabel('Your Minecraft name').fill('Dinnerbone');
await p.waitForTimeout(1200); await shot('2-you');
await p.getByRole('button', { name: 'Continue' }).click();
await p.waitForTimeout(500);
await p.getByLabel('Server name').fill('Real Test');
await shot('3-server');
await p.getByRole('button', { name: 'Build my server' }).click();
log('building');
await p.waitForTimeout(5000); await shot('4-building');
await p.getByRole('button', { name: 'Only my Wi-Fi for now' }).waitFor({ timeout: 300000 });
log('approval card'); await shot('5-approve');
await p.getByRole('button', { name: 'Only my Wi-Fi for now' }).click();
await p.waitForURL(/#\/hello\/live/, { timeout: 60000 }); await p.waitForTimeout(2500); await shot('6-live'); log('live');
await p.getByLabel('Who can join?').fill('jeb_');
await p.getByRole('button', { name: 'Add' }).click();
await p.waitForTimeout(3500); await shot('7-live-added');
await p.getByRole('button', { name: 'Open my server' }).click();
await p.waitForTimeout(3500); await shot('8-server'); log('server page');
console.log('OK, page errors:', errs.length, errs.slice(0, 3).join(' | '));
await b.close(); await server.close();
