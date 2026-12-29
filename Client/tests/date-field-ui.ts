import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { chromium } from 'playwright-core';
import { reply, workspace } from './mock-api.ts';

// Chạy sau `npm run build`: ô ngày phải gõ được, chọn lịch được, ngày sai không được dùng. SHOTS=<thư mục> để lưu ảnh.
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

const errors = [], asked = [];
try {
  const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
  page.setDefaultTimeout(8000);
  page.on('pageerror', e => errors.push(e.message));
  await page.route('**/api/**', route => {
    const url = new URL(route.request().url()), p = decodeURIComponent(url.pathname);
    if (p.endsWith('/invoices')) asked.push(url.searchParams.get('from'));
    return route.fulfill({ json: p.endsWith('/identity/workspaces') ? { email: 'test@example.com', workspaces: [workspace] } : reply(p) });
  });
  await page.addInitScript(() => { for (const h of ['', 'home.']) localStorage.setItem(`thl.tour.${h}hidden.test@example.com`, '1'); });
  await page.goto(`http://127.0.0.1:${app.address().port}/`);
  await page.locator('.ws-sidebar').getByRole('button', { name: 'Hóa đơn điện tử', exact: true }).click();
  const from = page.locator('.filter-grid').getByLabel('Từ ngày', { exact: true });
  await from.waitFor();
  for (let i = 0; i < 800 && !asked.length; i++) await page.waitForTimeout(50); // lần đầu nạp kho dữ liệu trong trình duyệt
  const shot = async name => process.env.SHOTS && page.screenshot({ path: path.join(process.env.SHOTS, name + '.png') });
  const now = () => from.inputValue();
  const start = await now();
  assert.match(start, /^\d{2}\/\d{2}\/\d{4}$/);
  const type = async (keys, leave = 'Tab') => { await page.locator('body').click({ position: { x: 700, y: 5 } }); await from.click(); await page.keyboard.type(keys); if (leave) await page.keyboard.press(leave); };

  for (const [keys, want] of [['05102026', '05/10/2026'], ['06/10/2026', '06/10/2026'], ['7/9/2026', '07/09/2026'], ['080926', '08/09/2026'], ['9/8', '09/08/' + new Date().getFullYear()], ['10-7-2026', '10/07/2026']]) {
    await type(keys);
    assert.equal(await now(), want, 'Typing ' + keys);
  }
  for (let i = 0; i < 40 && asked.at(-1) !== '2026-07-10'; i++) await page.waitForTimeout(50);
  assert.equal(asked.at(-1), '2026-07-10', 'The list is loaded for the typed date: ' + asked.join());
  console.log('PASS gõ liền, gõ tắt, có dấu gạch; bảng tải đúng ngày vừa gõ');

  const calls = asked.length;
  await type('31/02/2026', '');
  await page.locator('.filter-grid app-date-field .box.bad input[aria-invalid=true]').first().waitFor();
  await shot('ngay-sai');
  await page.keyboard.press('Tab');
  assert.equal(await now(), '10/07/2026', 'An impossible date gives way to the date in use');
  await from.fill('');
  await page.keyboard.press('Tab');
  assert.equal(await now(), '10/07/2026', 'A required date cannot be left empty');
  await from.fill('12/');
  await page.keyboard.press('Enter');
  await page.locator('.filter-grid app-date-field .box.bad input[aria-invalid=true]').first().waitFor();
  await page.keyboard.press('Tab');
  assert.equal(asked.length, calls, 'Wrong dates never reach the server');
  console.log('PASS ngày sai báo đỏ, không gửi lên máy chủ');

  await page.evaluate(() => { HTMLInputElement.prototype.showPicker = function () { window.opened = this.value; }; });
  await page.locator('.filter-grid app-date-field').first().locator('button').click();
  assert.equal(await page.evaluate(() => window.opened), '2026-07-10', 'The calendar opens on the date in use');
  await page.locator('.filter-grid app-date-field').first().locator('input[type=date]').evaluate(e => { e.value = '2026-06-15'; e.dispatchEvent(new Event('change', { bubbles: true })); });
  assert.equal(await now(), '15/06/2026');
  for (let i = 0; i < 40 && asked.at(-1) !== '2026-06-15'; i++) await page.waitForTimeout(50);
  assert.equal(asked.at(-1), '2026-06-15');
  await from.click();
  await shot('dang-go');
  await page.locator('.ws-sidebar').getByRole('button', { name: 'Tờ khai, giấy nộp tiền', exact: true }).click();
  await page.locator('.filter-grid').getByLabel('Từ ngày', { exact: true }).waitFor();
  await page.waitForTimeout(400);
  await shot('to-khai');
  assert.equal(errors.length, 0, errors.join());
  console.log('PASS chọn trên lịch vẫn dùng được');
} finally { await browser.close(); app.close(); }
