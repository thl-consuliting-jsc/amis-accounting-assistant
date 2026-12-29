import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { chromium } from 'playwright-core';

// Chạy sau `npm run build`: chuyển màn hình lúc còn việc đang chạy phải hỏi, không được ngắt việc.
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

const mst = '0123456789';
const run = (runId, status) => ({ runId, companyTaxCode: mst, mode: 'SCHEDULED', status, phase: 'INCREMENTAL', totalChunks: 144, completedChunks: 4, skippedChunks: 0, totalFetched: 0, fastReadyCompleted: false, progressMessage: 'Hóa đơn (4/40)', startedAtUtc: '2026-05-01T00:00:00Z' });
const state = { run: null, cancels: 0, hold: {}, aborted: [] };
/** Giữ yêu cầu lại cho tới khi bài thử cho trả lời, như máy chủ đang xử lý lâu. */
const hold = async (key, route, json) => {
  await new Promise(resolve => { state.hold[key] = resolve; });
  await route.fulfill({ json }).catch(() => state.aborted.push(key));
};
const held = async key => { for (let i = 0; i < 100 && !state.hold[key]; i++) await new Promise(r => setTimeout(r, 50)); assert.ok(state.hold[key], key + ' must have started'); };

try {
  const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  page.on('requestfailed', r => state.aborted.push(new URL(r.url()).pathname));
  const rights = ['DRIVE:READ', 'DRIVE:WRITE', 'EINVOICE:VIEW', 'EINVOICE:SYNC', 'ETAX:VIEW', 'ETAX:SYNC', 'GNT:VIEW', 'GNT:SYNC'];
  const workspace = { orgId: '11111111-1111-4111-8111-111111111111', orgName: 'Công ty mẫu', role: 'OWNER', permissions: [], companies: { [mst]: rights } };
  await page.route('**/api/**', async route => {
    const req = route.request();
    const p = new URL(req.url()).pathname;
    if (p.endsWith('/identity/workspaces')) return route.fulfill({ json: { email: 'test@example.com', workspaces: [workspace] } });
    if (/catch-?up/i.test(p)) return route.fulfill({ json: { triggered: !!state.run, run: state.run, holderEmail: 'test@example.com' } });
    if (p.endsWith('/schedule-runs/latest')) return route.fulfill({ json: state.run });
    if (p.endsWith('/schedule-runs/cancel')) { state.cancels++; state.run = { ...state.run, status: 'CANCELLED' }; return route.fulfill({ json: { cancelled: true } }); }
    if (p.endsWith('/gdt/jobs/latest')) return route.fulfill({ json: null });
    if (p.endsWith('/contracts/extract')) return hold('extract', route, { sampleId: 's1', fileSha256: 'abc', draft: { docType: 'HDKT', contractNo: 'HD-018/2026', partnerName: 'Công ty Mẫu', warnings: [] } });
    if (p.endsWith('/bank/' + mst + '/statements/inspect')) return hold('inspect', route, [{ originalFileName: 'saoke.xlsx', bankCode: 'VCB', accountNumber: '1111', year: 2026, month: 4, transactionCount: 1, warnings: [] }]);
    if (p.endsWith('/step5/run')) return hold('classify', route, {});
    if (p.endsWith('/overview')) return route.fulfill({ json: { taxCode: mst, companyName: 'Công ty mẫu', year: 2026, focusMonth: 4, months: [] } });
    if (p.endsWith('/bank/' + mst + '/statements/overview') || p.endsWith('/training/stats') || p.endsWith('/step5')) return route.fulfill({ json: null });
    return route.fulfill({ json: [] });
  });
  await page.addInitScript(() => { localStorage.setItem('thl.tour.hidden.test@example.com', '1'); localStorage.setItem('thl.tour.home.hidden.test@example.com', '1'); });
  const nav = name => page.locator('.ws-sidebar').getByRole('button', { name }).click();
  const dialog = page.getByRole('dialog', { name: /Còn việc đang chạy dở|Việc đang chạy sẽ bị ngắt/ });
  const background = () => dialog.getByRole('button', { name: 'Chạy nền và chuyển' }).click();
  const panel = { bank: page.locator('app-bank-statements-panel'), contract: page.locator('app-cflow-contracts-panel'), step5: page.locator('app-step5-panel') };

  // Đồng bộ thuế trên máy chủ
  state.run = run('r1', 'RUNNING');
  await page.goto(`http://127.0.0.1:${app.address().port}/`);
  await nav('Hóa đơn điện tử');
  await page.locator('.sync-progress-toast').getByText('Đồng bộ tự động').waitFor();
  await nav('Sao kê ngân hàng');
  await dialog.getByText('Đồng bộ tự động').waitFor();
  if (process.env.SHOTS) await page.screenshot({ path: path.join(process.env.SHOTS, 'chuyen-tab-1-hoi.png') });
  await dialog.getByRole('button', { name: 'Ở lại trang này' }).click();
  assert.equal(await panel.bank.count(), 0, 'Staying must not navigate');
  await nav('Sao kê ngân hàng');
  await background();
  await panel.bank.waitFor();
  await nav('Hợp đồng, NT, QT');
  await panel.contract.waitFor();
  assert.equal(await dialog.count(), 0, 'Each piece of work is asked about once');
  await page.getByRole('button', { name: 'Màn hình tổng quan' }).click();
  await page.locator('app-month-home').waitFor();
  const dock = page.locator('.upl-dock');
  await dock.getByText('Hóa đơn (4/40)').waitFor();
  if (process.env.SHOTS) await page.screenshot({ path: path.join(process.env.SHOTS, 'chuyen-tab-2-chay-nen.png') });
  assert.equal(state.cancels, 0, 'Running in background must not stop the sync');
  await nav('Hóa đơn điện tử');
  await page.locator('.sync-progress-toast').waitFor();
  assert.equal(await dock.count(), 0, 'The tax screen shows the progress itself');
  console.log('PASS đồng bộ thuế: hỏi, ở lại, chạy nền, còn thanh tiến trình');

  state.run = run('r2', 'RUNNING');
  await page.reload();
  await nav('Hóa đơn điện tử');
  await page.locator('.sync-progress-toast').waitFor();
  await nav('Phân loại & hạch toán');
  await dialog.getByRole('button', { name: 'Hủy việc và chuyển' }).click();
  await panel.step5.waitFor();
  assert.equal(state.cancels, 1, 'Cancelling must stop the sync on the server');
  state.run = null;
  await page.reload();
  console.log('PASS đồng bộ thuế: hủy');

  // Đọc PDF hợp đồng: chạy nền xong quay lại vẫn còn kết quả
  await nav('Hợp đồng, NT, QT');
  await panel.contract.locator('input[type=file]').first().setInputFiles({ name: 'hd.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF') });
  await held('extract');
  await nav('Sao kê ngân hàng');
  await dialog.getByText('Đọc hồ sơ hợp đồng (1 PDF)').waitFor();
  await background();
  await panel.bank.waitFor();
  state.hold.extract();
  await dock.getByText('Đã đọc 1 PDF').waitFor();
  await nav('Hợp đồng, NT, QT');
  await panel.contract.getByText('hd.pdf').first().waitFor();
  assert.ok((await panel.contract.locator('input').evaluateAll(xs => xs.map(x => x.value))).includes('HD-018/2026'), 'The result must survive the tab change');
  console.log('PASS đọc PDF hợp đồng chạy nền');

  // Nhận diện sao kê
  await nav('Sao kê ngân hàng');
  await panel.bank.getByRole('button', { name: /Tải sao kê|Tải lên|Import/i }).first().click();
  await panel.bank.locator('input[type=file]').first().setInputFiles({ name: 'saoke.xlsx', mimeType: 'application/octet-stream', buffer: Buffer.from('x') });
  await held('inspect');
  await page.waitForTimeout(800);
  await nav('Phân loại & hạch toán');
  await dialog.getByText('Đọc tệp vừa chọn').waitFor();
  await background();
  await panel.step5.waitFor();
  state.hold.inspect();
  await page.waitForTimeout(300);
  await nav('Sao kê ngân hàng');
  await panel.bank.getByText('saoke.xlsx').first().waitFor();
  console.log('PASS đọc sao kê chạy nền');

  // Phân loại: hủy thì ngắt yêu cầu; đăng xuất thì không có lựa chọn chạy nền
  await nav('Phân loại & hạch toán');
  await panel.step5.getByRole('button', { name: /Chạy phân loại/ }).first().click();
  await held('classify');
  await page.getByRole('button', { name: 'Tài khoản', exact: true }).click();
  await page.getByRole('button', { name: 'Đăng xuất' }).click();
  await dialog.getByText('Việc đang chạy sẽ bị ngắt').waitFor();
  assert.equal(await dialog.getByRole('button', { name: /Chạy nền/ }).count(), 0);
  await dialog.getByRole('button', { name: 'Ở lại trang này' }).click();
  await nav('Dữ liệu nền');
  await dialog.getByRole('button', { name: 'Hủy việc và chuyển' }).click();
  await page.locator('app-master-data-panel').waitFor();
  for (let i = 0; i < 40 && !state.aborted.some(x => x.endsWith('/step5/run')); i++) await page.waitForTimeout(50);
  assert.ok(state.aborted.some(x => x.endsWith('/step5/run')), 'Cancelling must abort the request');
  state.hold.classify();
  await nav('Sao kê ngân hàng');
  await panel.bank.waitFor();
  assert.equal(await dialog.count(), 0, 'Nothing left to ask about');
  console.log('PASS phân loại: đăng xuất cảnh báo, hủy thật');
  assert.deepEqual(errors, []);
} finally {
  await browser.close();
  await new Promise(resolve => app.close(resolve));
}
