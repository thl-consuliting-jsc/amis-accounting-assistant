import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { chromium } from 'playwright-core';
import { reply, workspace } from './mock-api.ts';

// Chạy sau `npm run build`: mục Có gì mới phải hiện đúng và đủ các bản trong CHANGELOG.md.
const root = path.resolve('dist/amt-chat-internal/browser');
const mime = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.woff2': 'font/woff2' };
const app = http.createServer((req, res) => {
  const filename = path.resolve(root, '.' + decodeURIComponent(new URL(req.url, 'http://localhost').pathname));
  if (filename !== root && !filename.startsWith(root + path.sep)) { res.writeHead(403).end(); return; }
  const target = fs.existsSync(filename) && fs.statSync(filename).isFile() ? filename : path.join(root, 'index.html');
  res.writeHead(200, { 'content-type': mime[path.extname(target)] ?? 'application/octet-stream' });
  fs.createReadStream(target).pipe(res);
});
await new Promise(resolve => app.listen(0, '127.0.0.1', resolve));
const browser = await chromium.launch({ executablePath: 'C:/Program Files/Google/Chrome/Application/chrome.exe', headless: true });
const base = `http://127.0.0.1:${app.address().port}/`;
const errors = [];
const heads = [...fs.readFileSync('../CHANGELOG.md', 'utf8').matchAll(/^## (.*)$/gm)].map(m => m[1]);
for (const h of heads) assert.match(h, /^v\d+\.\d+\.\d+ \(\d{2}\/\d{2}\/\d{4}\)$/, 'Version heading: ' + h);
assert.equal(new Set(heads.map(h => h.split(' ')[0])).size, heads.length, 'Every version is unique');

try {
  for (const [name, viewport] of Object.entries({ desktop: { width: 1440, height: 900 }, phone: { width: 360, height: 740 } })) {
    const page = await (await browser.newContext({ viewport })).newPage();
    page.setDefaultTimeout(8000);
    page.on('pageerror', e => errors.push(e.message));
    await page.route('**/api/**', route => {
      const p = decodeURIComponent(new URL(route.request().url()).pathname);
      return route.fulfill({ json: p.endsWith('/identity/workspaces') ? { email: 'test@example.com', workspaces: [workspace] } : reply(p) });
    });
    await page.addInitScript(() => { for (const k of ['thl.tour.hidden.test@example.com', 'thl.tour.home.hidden.test@example.com']) localStorage.setItem(k, '1'); });
    await page.goto(base);
    await page.getByRole('button', { name: 'Tài khoản', exact: true }).click();
    const item = page.getByRole('button', { name: /Có gì mới/ });
    assert.match(await item.innerText(), new RegExp(heads[0].split(' ')[0].replaceAll('.', '\\.')), 'The menu shows the newest version');
    if (process.env.SHOTS) await page.screenshot({ path: `${process.env.SHOTS}/menu-${name}.png` });
    await item.click();
    const dialog = page.getByRole('dialog', { name: 'Có gì mới' });
    await dialog.waitFor();
    assert.equal(await dialog.locator('section').count(), heads.length);
    assert.ok(await dialog.locator('ul').evaluateAll(l => l.every(u => u.children.length > 0)), 'Every version lists changes');
    const fits = await dialog.evaluate(d => { const b = d.getBoundingClientRect(); return b.left >= 0 && b.right <= innerWidth && b.bottom <= innerHeight; });
    assert.ok(fits, 'The dialog fits the screen on ' + name);
    if (process.env.SHOTS) await page.screenshot({ path: `${process.env.SHOTS}/moi-${name}.png` });
    await page.keyboard.press('Escape');
    await dialog.waitFor({ state: 'detached' });
    console.log('PASS Có gì mới: ' + name);
  }
  assert.deepEqual(errors, []);
} finally { await browser.close(); app.close(); }
