// Headless screenshots of the dashboard in real mode against a running mcmanager-host (no Tauri needed).
// Usage: node tools/real-shots.mjs <host port> <token> <outdir> [server id] [page,page,...]
import { createServer } from 'vite';
import { chromium } from 'playwright';
import { mkdirSync, writeFileSync } from 'node:fs';
const [port, token, out, sidArg, only] = process.argv.slice(2);
mkdirSync(out, { recursive: true });
const server = await createServer({ server: { port: 5184, host: '127.0.0.1', watch: null }, logLevel: 'error' });
await server.listen();
const exe = process.env.CHROME_PATH || undefined;
const b = await chromium.launch({ executablePath: exe });
const ctx = await b.newContext({ viewport: { width: 1440, height: 900 }, reducedMotion: 'reduce' });
const worldPath = process.env.SHOT_WORLD || '';
const joinedList = process.env.SHOT_JOINED || '';
await ctx.addInitScript(({ token, port, worldPath, joinedList }) => {
  const H = `http://127.0.0.1:${port}`;
  if (!localStorage.getItem('mcm-me')) localStorage.setItem('mcm-me', JSON.stringify({ mcName: 'jeb_' }));
  if (joinedList) localStorage.setItem('mcm-joined', JSON.stringify(joinedList.split(',').map((a, i) => ({ address: a, name: ['Sam’s Survival', 'Big Server', 'Old world'][i] ?? a, added: Date.now() }))));
  window.__TAURI_INTERNALS__ = {
    transformCallback: () => 0,
    invoke: async (cmd, a) => {
      if (cmd === 'host_status') return { running: true, tokenReadable: true };
      if (cmd === 'ms_configured') return false;
      if (cmd === 'pick_folder') return worldPath || null;
      if (cmd === 'local_worlds') return worldPath ? [{ path: worldPath, name: 'Survival with Sam', launcher: 'Minecraft Launcher', modified: Date.now() - 86400000 * 3 }, { path: '/nonexistent/Creative test', name: 'Creative test', launcher: 'Modrinth · Fabulously Optimized', modified: Date.now() - 86400000 * 40 }] : [];
      if (cmd.startsWith('plugin:opener')) return null;
      if (cmd === 'host_api') {
        const r = await fetch(H + a.path, { method: a.method, headers: { 'X-McManager-Token': token, 'Content-Type': 'application/json' }, body: a.method === 'POST' || a.method === 'PUT' ? JSON.stringify(a.body ?? {}) : undefined });
        const t = await r.text(); let v = null; try { v = t ? JSON.parse(t) : null; } catch { v = t; }
        if (!r.ok) throw (v && v.error) || r.status;
        return v;
      }
      throw 'unknown ' + cmd;
    },
  };
}, { token, port, worldPath, joinedList });
const page = await ctx.newPage();
const errors = [];
page.on('pageerror', (e) => errors.push(String(e)));
page.on('console', (m) => { if (m.type() === 'error') errors.push(m.text()); });
await page.goto('http://127.0.0.1:5184/#/real');
await page.waitForFunction(() => location.hash.startsWith('#/s/') || location.hash.startsWith('#/hello'), null, { timeout: 30000 });

const landed = await page.evaluate(() => location.hash);
const pages = (only || 'home,servers,players,notifications,machines,settings,s/overview,s/players,s/console,s/performance,s/activity,s/stats,s/mods,s/backups,s/world,s/map,s/settings').split(',');
const id = sidArg || landed.split('/')[2];
// A page may end with !Text!Text...: click those (by visible text) in order before the screenshot.
for (const spec of pages) {
  const [p, ...clicks] = spec.split('!');
  const url = p.startsWith('s/') ? `#/s/${id}/${p.slice(2)}` : `#/${p}`;
  await page.goto('http://127.0.0.1:5184/' + url); await page.waitForTimeout(2500);
  for (const c of clicks) {
    // "@/path/file.zip" picks that file in the page's file input; anything else clicks the text.
    // ">Text" right-clicks the text. "~Label=text" types into the field with that label; "^Key" presses a key (Tab, ArrowUp, Enter).
    if (c.startsWith('~')) { const [l, ...v] = c.slice(1).split('='); await page.getByLabel(l, { exact: true }).first().fill(v.join('=')); await page.waitForTimeout(800); continue; }
    if (c.startsWith('^')) { await page.keyboard.press(c.slice(1)); await page.waitForTimeout(1200); continue; }
    if (c.startsWith('#')) { await page.getByRole('button', { name: c.slice(1), exact: true }).last().click(); await page.waitForTimeout(2000); continue; }
    if (c.startsWith('$')) { console.log('eval:', await page.evaluate(c.slice(1))); continue; }
    if (c.startsWith('>')) { await page.getByText(c.slice(1), { exact: false }).first().click({ button: 'right' }); await page.waitForTimeout(1500); continue; }
    if (c.startsWith('@')) { await page.locator('input[type=file]').first().setInputFiles(c.slice(1)); await page.waitForTimeout(4000); continue; }
    await page.getByText(c, { exact: false }).first().click(); await page.waitForTimeout(2000);
  }
  await page.screenshot({ path: `${out}/${spec.replace(/[\/!? ]/g, '-')}.png`, fullPage: true });
  writeFileSync(`${out}/${spec.replace(/[\/!? ]/g, '-')}.txt`, await page.evaluate(() => document.body.innerText));
}
console.log('landed on', landed, '| errors:', errors.length, errors.slice(0, 5).join(' || '));
await b.close(); await server.close();
