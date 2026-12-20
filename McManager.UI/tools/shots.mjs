// Headless screenshots of every screen/dialog in the manifest.
// Usage: node tools/shots.mjs [--theme light|dark|both] [--only S-60,D-30] [--phone] [--out dir]
import { createServer } from 'vite';
import { chromium } from 'playwright';
import { mkdirSync } from 'node:fs';
import { resolve } from 'node:path';

const args = process.argv.slice(2);
const opt = (k, d) => { const i = args.indexOf(k); return i >= 0 ? args[i + 1] : d; };
const themes = opt('--theme', 'both') === 'both' ? ['light', 'dark'] : [opt('--theme')];
const only = opt('--only', '')?.split(',').filter(Boolean);
const phone = args.includes('--phone');
const out = resolve(opt('--out', 'shots'));

const server = await createServer({ server: { port: 5181, host: '127.0.0.1' }, logLevel: 'error' });
await server.listen();
const base = 'http://127.0.0.1:5181/';
const exe = process.env.CHROME_PATH || undefined;
const browser = await chromium.launch({ executablePath: exe });
const ctx = await browser.newContext({
  viewport: phone ? { width: 390, height: 844 } : (() => { const [w, h] = opt('--size', '1440x900').split('x').map(Number); return { width: w, height: h }; })(),
  deviceScaleFactor: phone ? 2 : 1,
  reducedMotion: 'reduce',
});
const page = await ctx.newPage();
const errors = [];
page.on('pageerror', (e) => errors.push(String(e)));
page.on('console', (m) => { if (m.type() === 'error') errors.push(m.text()); });

await page.goto(base + '#/gallery?shot=1');
await page.waitForFunction(() => window.__MANIFEST__);
let manifest = await page.evaluate(() => window.__MANIFEST__);
if (only?.length) manifest = manifest.filter((m) => only.includes(m.id) || only.some((o) => m.id.startsWith(o + ':')));
if (phone) manifest = manifest.filter((m) => m.phone);

let n = 0;
for (const theme of themes) {
  const dir = resolve(out, phone ? `phone-${theme}` : theme);
  mkdirSync(dir, { recursive: true });
  for (const m of manifest) {
    const sep = m.url.includes('?') ? '&' : '?';
    const url = `${base}#${m.url}${sep}shot=1&theme=${theme}`;
    await page.goto('about:blank');
    await page.goto(url);
    await page.waitForTimeout(m.wait ?? 450);
    const before = errors.length;
    const file = resolve(dir, `${m.id.replace(/[^\w.-]+/g, '_')}.png`);
    await page.screenshot({ path: file, fullPage: !!m.full });
    if (errors.length > before) console.log(`  ! ${m.id}: ${errors.slice(before).join(' | ').slice(0, 300)}`);
    n++;
  }
}
console.log(`${n} screenshots -> ${out}`);
if (errors.length) console.log(`${errors.length} console errors:\n` + [...new Set(errors)].slice(0, 5).join("\n"));
await browser.close();
await server.close();
