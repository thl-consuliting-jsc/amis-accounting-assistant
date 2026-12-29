import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { chromium } from 'playwright-core';

// Chạy sau `npm run build`. Hồ sơ đã gửi được đọc, lưu bản gốc lên Drive rồi mới duyệt, và vào kho PGlite trên máy.
const root = path.resolve('dist/amt-chat-internal/browser');
const mime = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.woff2': 'font/woff2', '.wasm': 'application/wasm' };
const app = http.createServer((req, res) => {
  const filename = path.resolve(root, '.' + decodeURIComponent(new URL(req.url, 'http://localhost').pathname));
  if (filename !== root && !filename.startsWith(root + path.sep)) { res.writeHead(403).end(); return; }
  const target = fs.existsSync(filename) && fs.statSync(filename).isFile() ? filename : path.join(root, 'index.html');
  res.writeHead(200, { 'content-type': mime[path.extname(target)] ?? 'application/octet-stream' });
  fs.createReadStream(target).pipe(res);
});
await new Promise(resolve => app.listen(0, '127.0.0.1', resolve));
const browser = await chromium.launch({ executablePath: 'C:/Program Files/Google/Chrome/Application/chrome.exe', headless: true });

const mst = '0123456789';
const calls = [];
const state = { waiting: [{ id: 'd1', fileName: '04_HDKT_SCAN_202604.pdf', uploadedAtUtc: '2026-05-01T00:00:00Z' }], driveOk: true };
const draft = { docType: 'HDKT', direction: 'PURCHASE', contractNo: 'HD-018/2026', contractType: 'Thi công', contractDate: '2026-04-12', partnerTaxCode: '0109999999', partnerName: 'Công ty Mẫu', siteAddress: 'Hà Nội', suggestedProjectCode: 'CT1', preTaxAmount: 100, vatRate: 8, vatAmount: 8, totalAmount: 108, paymentTerms: '30 ngày', warrantyMonths: null, warnings: [] };

try {
  const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  const rights = ['DRIVE:READ', 'DRIVE:WRITE', 'EINVOICE:VIEW', 'ETAX:VIEW', 'GNT:VIEW'];
  const workspace = { orgId: '11111111-1111-4111-8111-111111111111', orgName: 'Công ty mẫu', role: 'OWNER', permissions: [], companies: { [mst]: rights } };
  await page.route('**/api/**', async route => {
    const req = route.request();
    const p = new URL(req.url()).pathname;
    if (p.endsWith('/identity/workspaces')) return route.fulfill({ json: { email: 'test@example.com', workspaces: [workspace] } });
    if (p.endsWith('/contracts/waiting')) return route.fulfill({ json: state.waiting });
    if (p.endsWith('/files/d1')) return route.fulfill({ body: Buffer.from('%PDF-1.4'), contentType: 'application/octet-stream' });
    if (p.endsWith('/projects')) return route.fulfill({ json: [{ projectCode: 'CT1', projectName: 'Công trình 1' }] });
    if (p.endsWith('/contracts/extract')) return route.fulfill({ json: { sampleId: 's1', fileSha256: 'abc', draft } });
    if (p.endsWith('/step-documents/STEP4/upload')) {
      calls.push('upload');
      state.override = JSON.parse(req.postDataBuffer().toString('utf8').match(/name="overridesJson"\r\n\r\n(.*?)\r\n/s)[1])[0];
      return state.driveOk ? route.fulfill({ json: { items: [{ success: true, driveFileId: 'drive-1' }] } }) : route.fulfill({ status: 404, json: { message: 'Chưa liên kết kho Google Drive cho MST này.' } });
    }
    if (p.endsWith('/contracts/approve')) { calls.push('approve'); state.approved = req.postDataJSON(); state.waiting = []; return route.fulfill({ json: {} }); }
    if (p.endsWith('/training/stats')) return route.fulfill({ json: null });
    if (p.endsWith('/overview')) return route.fulfill({ json: null });
    if (p.endsWith('/schedule-runs/latest') || p.endsWith('/gdt/jobs/latest')) return route.fulfill({ json: null });
    return route.fulfill({ json: [] });
  });
  await page.addInitScript(() => { if (top !== self) return; localStorage.setItem('thl.tour.hidden.test@example.com', '1'); localStorage.setItem('thl.tour.home.hidden.test@example.com', '1'); });
  await page.goto(`http://127.0.0.1:${app.address().port}/`);
  await page.locator('.ws-sidebar').getByRole('button', { name: 'Hợp đồng, NT, QT' }).click();
  const panel = page.locator('app-cflow-contracts-panel');
  await panel.getByText('1 hồ sơ đã gửi nhưng chưa đọc và duyệt').waitFor();
  if (process.env.SHOTS) { await panel.scrollIntoViewIfNeeded(); await page.screenshot({ path: path.join(process.env.SHOTS, 'hop-dong-cho-doc.png') }); }
  const approve = async () => {
    await panel.getByRole('button', { name: /^Đọc 04_HDKT/ }).click();
    await panel.locator('input[type=checkbox]').first().check();
    await panel.getByRole('button', { name: /Duyệt & Lưu/ }).click();
  };

  // Drive lỗi thì hỏi; không đồng ý thì không duyệt.
  state.driveOk = false;
  page.once('dialog', d => { state.dialog = d.message(); d.dismiss().catch(() => {}); /* Chrome có thể đã tự đóng */ });
  await approve();
  await page.waitForFunction(() => true);
  for (let i = 0; i < 60 && !state.dialog; i++) await page.waitForTimeout(50);
  assert.match(state.dialog, /Chưa liên kết kho Google Drive/);
  await page.waitForTimeout(200);
  assert.deepEqual(calls, ['upload'], 'Declining must not approve');
  console.log('PASS Drive lỗi thì hỏi trước khi duyệt');

  state.driveOk = true;
  await panel.getByRole('button', { name: /Duyệt & Lưu/ }).click();
  await panel.getByText('bản gốc đã lưu trên Drive').waitFor();
  assert.deepEqual(calls, ['upload', 'upload', 'approve'], 'The original must be stored before approval');
  assert.equal(state.approved.driveFileId, 'drive-1');
  assert.deepEqual([state.override.docType, state.override.year, state.override.month, state.override.fromContract], ['HDKT', 2026, 4, true]);
  await panel.getByText('chưa đọc và duyệt').waitFor({ state: 'detached' });
  console.log('PASS đọc hồ sơ đã gửi, lưu bản gốc rồi duyệt');
  assert.deepEqual(errors, []);
} finally {
  await browser.close();
  app.close();
}
