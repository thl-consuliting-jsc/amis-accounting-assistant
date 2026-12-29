import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { chromium } from 'playwright-core';
import { reply, workspace } from './mock-api.ts';

// Chạy sau `npm run build`: mọi trang phải dùng cùng một thanh tab, cùng chỗ, cùng kiểu. SHOTS=<thư mục> để lưu ảnh.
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

const errors = [];
try {
  const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
  page.setDefaultTimeout(8000);
  page.on('pageerror', e => errors.push(e.message));
  await page.route('**/api/**', route => {
    const p = decodeURIComponent(new URL(route.request().url()).pathname);
    return route.fulfill({ json: p.endsWith('/identity/workspaces') ? { email: 'test@example.com', workspaces: [workspace] } : reply(p) });
  });
  await page.addInitScript(() => { for (const h of ['', 'home.']) localStorage.setItem(`thl.tour.${h}hidden.test@example.com`, '1'); });
  await page.goto(`http://127.0.0.1:${app.address().port}/`);
  const look = e => {
    const pick = (n, keys) => { const s = getComputedStyle(n); return keys.map(k => s[k]).join(' | '); };
    const box = e.querySelector('.tabs'), on = box.querySelector('button.active'), off = box.querySelector('button:not(.active)'), r = box.getBoundingClientRect();
    const right = [...e.querySelectorAll('.actions > button, .actions > label:not(.inline-field)')].filter(b => b.checkVisibility()).map(b => Math.round(b.getBoundingClientRect().height));
    return { x: Math.round(r.x), y: Math.round(r.y), height: Math.round(r.height), text: pick(on, ['fontFamily', 'fontSize', 'backgroundColor', 'color', 'borderRadius', 'height']), off: off && pick(off, ['fontSize', 'backgroundColor', 'color', 'height']), right: [...new Set(right)].join() };
  };
  const seen = {};
  const screens = ['Hóa đơn điện tử', 'Tờ khai, giấy nộp tiền', 'Sao kê ngân hàng', 'Bảng lương, BHXH', 'Hợp đồng, NT, QT', 'Phân loại & hạch toán', 'Dữ liệu nền', 'Lịch đồng bộ', 'Tổng quan 2', 'Quản trị tài khoản'];
  for (const [i, name] of screens.entries()) {
    const item = page.locator('.ws-sidebar').getByRole('button', { name: name.replace(' 2', ''), exact: true });
    await (name.endsWith(' 2') ? item.last() : item).click();
    const tabs = page.locator('app-page-tabs:visible').first();
    await tabs.locator('button.active').waitFor();
    await page.waitForTimeout(500); // đợi số liệu của màn vừa mở vẽ xong rồi mới đo
    seen[name] = await tabs.evaluate(look);
    if (process.env.SHOTS) await page.screenshot({ path: path.join(process.env.SHOTS, i + '.png') });
  }
  const first = seen[screens[0]];
  for (const [name, now] of Object.entries(seen)) {
    assert.ok(!now.right || now.right === '34', name + ': header buttons are 34px high, got ' + now.right);
    assert.deepEqual({ ...now, right: '' }, { ...first, right: '' }, name + ' has the same tab bar as ' + screens[0]);
  }
  assert.equal(errors.length, 0, errors.join());
  console.log('PASS thanh tab cùng chỗ, cùng kiểu ở ' + screens.length + ' trang');
} finally { await browser.close(); app.close(); }
