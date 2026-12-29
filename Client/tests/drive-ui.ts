import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { chromium } from 'playwright-core';

const root = path.resolve('dist/amt-chat-internal/browser');
const mime = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.woff2': 'font/woff2' };
const app = http.createServer((req, res) => {
  const pathname = decodeURIComponent(new URL(req.url, 'http://localhost').pathname);
  const filename = path.resolve(root, '.' + pathname);
  if (filename !== root && !filename.startsWith(root + path.sep)) { res.writeHead(403).end(); return; }
  const target = fs.existsSync(filename) && fs.statSync(filename).isFile() ? filename : path.join(root, 'index.html');
  res.writeHead(200, { 'content-type': mime[path.extname(target)] ?? 'application/octet-stream' });
  fs.createReadStream(target).pipe(res);
});
await new Promise(resolve => app.listen(0, '127.0.0.1', resolve));
const port = app.address().port;
const browser = await chromium.launch({ executablePath: 'C:/Program Files/Google/Chrome/Application/chrome.exe', headless: true });
try {
  const page = await browser.newPage();
  const org = '11111111-1111-4111-8111-111111111111';
  const workspace = { orgId: org, orgName: 'Kho thử', role: 'OWNER', permissions: ['DRIVE:MANAGE', 'IAM:MANAGE'], companies: { '0123456789': ['DRIVE:READ', 'DRIVE:WRITE', 'DRIVE:MANAGE', 'EINVOICE:VIEW', 'ETAX:VIEW', 'GNT:VIEW'] } };
  const uploads = [];
  const refreshes = { invoice: 0, tax: 0 };
  await page.route('**/api/**', async route => {
    const url = route.request().url();
    if (url.endsWith('/identity/workspaces')) return route.fulfill({ json: { email: 'test@example.com', workspaces: [workspace] } });
    if (url.endsWith('/identity/drive/0123456789/status')) return route.fulfill({ json: { taxCode: '0123456789', isLinked: true, documentCount: 0, totalDocumentBytes: 0, usageBytes: 0, freeBytes: 50000000000 } });
    if (url.endsWith('/identity/drive/0123456789/files') && route.request().method() === 'GET') return route.fulfill({ json: [] });
    if (url.endsWith('/identity/drive/0123456789/files') && route.request().method() === 'POST') {
      uploads.push(route.request().postDataBuffer());
      return route.fulfill({ json: { duplicate: false, category: '01_DuLieuRaw' } });
    }
    if (url.endsWith('/companies/0123456789/history')) { refreshes.invoice++; return route.fulfill({ json: [] }); }
    if (url.endsWith('/companies/0123456789/tax/history')) { refreshes.tax++; return route.fulfill({ json: [] }); }
    return route.fulfill({ json: [] });
  });
  await page.addInitScript(() => { localStorage.setItem('thl.tour.hidden.test@example.com', '1'); localStorage.setItem('thl.tour.home.hidden.test@example.com', '1'); });
  await page.goto(`http://127.0.0.1:${port}/`);
  await page.getByRole('button', { name: 'Kho Google Drive' }).click();
  await page.locator('app-drive-panel select option', { hasText: /^\s*07 ·/ }).first().waitFor({ state: 'attached' });
  const labels = await page.locator('app-drive-panel select option').allTextContents();
  assert.deepEqual(labels.filter(x => /^\d\d ·/.test(x)).map(x => x.trim().slice(0, 2)), ['01', '02', '03', '04', '05', '06', '07']);
  await page.locator('app-drive-panel input[type=file]').setInputFiles({ name: 'invoice.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.4\n') });
  await page.getByRole('button', { name: 'Gửi chứng từ' }).waitFor();
  assert.equal(uploads.length, 0, 'Selecting a file must not upload it');
  await page.getByRole('button', { name: 'Gửi chứng từ' }).click();
  await page.getByText('Đã tải lên "invoice.pdf"').waitFor();
  assert.equal(uploads.length, 1, 'One send click must result in one upload');
  console.log('PASS T01 and T05, one send produced one upload');
  await page.getByRole('button', { name: 'Lịch đồng bộ' }).click();
  await page.getByRole('button', { name: 'Lịch sử đồng bộ' }).click();
  const history = page.locator('app-etax-workspace');
  assert.equal(await history.getByRole('button', { name: 'Làm mới' }).count(), 1, 'History must expose one refresh button');
  await history.getByRole('button', { name: 'Làm mới' }).click();
  await history.getByText('Chưa có lịch sử đồng bộ hóa đơn.').waitFor();
  await history.getByText('Chưa có lịch sử đồng bộ tờ khai / GNT.').waitFor();
  for (let attempt = 0; attempt < 30 && !(refreshes.invoice && refreshes.tax); attempt++) await page.waitForTimeout(100);
  console.log('History requests', refreshes);
  assert.ok(refreshes.invoice > 0 && refreshes.tax > 0, 'Both history streams must refresh');
  console.log('PASS T12, history has one refresh button');
} finally {
  await browser.close();
  await new Promise(resolve => app.close(resolve));
}
