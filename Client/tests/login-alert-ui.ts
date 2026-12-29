import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { chromium } from 'playwright-core';
import { reply, workspace } from './mock-api.ts';

// Chạy sau `npm run build`: thiếu hoặc sai mật khẩu cổng thuế thì phải báo ở chỗ người dùng nhìn thấy, không được ghi là xong.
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
const base = `http://127.0.0.1:${app.address().port}/`;
const errors = [];
const PNG = 'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==';
const wrong = 'Tên đăng nhập hoặc mật khẩu của bạn không chính xác!';
const schedule = {
  id: 'l1', companyTaxCode: mst, companyName: 'Công ty Mẫu', scheduleName: 'Lịch hằng ngày', targetGroup: 'ALL', enabled: true, frequency: 'DAILY', timeSlots: ['12:00'], daysOfWeek: [1],
  purchaseRegular: true, purchaseSco: true, soldRegular: true, soldSco: true, taxToKhaiDvc: true, taxToKhaiTdt: true, taxGiayNopTien: true, streams: [], retryCount: 0,
  connectionState: 'NEED_REAUTH', lastRunStatus: 'NEED_REAUTH', lastRunAt: '2026-12-28T05:00:00Z',
  lastError: 'Dịch vụ công: Không đăng nhập được. Vui lòng kiểm tra tài khoản thuế đã lưu. | Thuế điện tử: Không đăng nhập được. Vui lòng kiểm tra tài khoản thuế đã lưu. — Phiên đăng nhập / Token cổng Thuế đã hết hạn.'
};

const open = async ({ api = {}, url = '?view=invoices', rights = undefined, slowAccounts = 0 } = {}) => {
  const context = await browser.newContext({ viewport: { width: 1440, height: 900 } });
  const page = await context.newPage();
  // Lần đầu mở một công ty, trình duyệt tạo kho dữ liệu và khựng vài giây.
  page.setDefaultTimeout(20000);
  page.on('pageerror', e => errors.push(e.message));
  const calls = [];
  const all = [...workspace.companies[mst], 'GNT:SYNC', 'SECRET:MANAGE'];
  const space = { ...workspace, companies: { [mst]: rights ?? all } };
  await page.route('**/api/**', async route => {
    const p = decodeURIComponent(new URL(route.request().url()).pathname);
    if (route.request().method() !== 'GET') calls.push(p);
    if (p.endsWith('/identity/workspaces')) return route.fulfill({ json: { email: 'test@example.com', workspaces: [space] } });
    if (slowAccounts && p.endsWith('/etax/companies')) await new Promise(ok => setTimeout(ok, slowAccounts));
    for (const [end, value] of Object.entries(api)) if (p.endsWith(end)) return route.fulfill({ json: typeof value === 'function' ? value() : value });
    if (p.endsWith('/gdt/captcha')) return route.fulfill({ json: { success: true, key: 'k', svg: '<svg xmlns="http://www.w3.org/2000/svg" width="80" height="30"/>' } });
    if (p.endsWith('/portal/captcha')) return route.fulfill({ json: { success: true, sessionId: 's', captchaBase64: PNG } });
    if (p.endsWith('/recognize')) return route.fulfill({ json: { answer: '' , message: 'Nhập tay' } });
    return route.fulfill({ json: reply(p) });
  });
  await page.addInitScript(() => { for (const k of ['thl.tour.hidden.test@example.com', 'thl.tour.home.hidden.test@example.com']) localStorage.setItem(k, '1'); });
  await page.goto(base + url);
  return { page, calls, done: () => context.close() };
};
const noAccount = { '/etax/companies': [{ taxCode: mst, companyName: 'Công ty Mẫu', hasToken: false }], '/fdi/companies': [{ taxCode: mst, companyName: 'Công ty Mẫu', hasToken: false }], '/credentials': { taxCode: mst, companyName: 'Công ty Mẫu', hasToken: false } };
/** Có trong trang chưa đủ: người dùng phải nhìn thấy, không bị hộp nào che. */
const onTop = async locator => {
  await locator.waitFor();
  assert.ok(await locator.evaluate(el => { const r = el.getBoundingClientRect(); const top = document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2); return !!top && (el.contains(top) || top.contains(el)) && r.bottom <= innerHeight; }), 'The message is covered');
};
const shot = (page, name) => process.env.SHOTS ? page.screenshot({ path: path.join(process.env.SHOTS, name) }) : null;

const history = Array.from({ length: 9 }, (_, i) => ({ id: 'h' + i, createdAt: '2026-12-28T08:09:00Z', dateFrom: '2026-12-20', dateTo: '2026-12-28', syncedDocument: 0, status: 'NEED_REAUTH', description: '[Lịch tự động] ' + (i % 2 ? 'Dịch vụ công' : 'Thuế điện tử') + ': Không đăng nhập được. Vui lòng kiểm tra tài khoản thuế đã lưu.' }));
const noSideScroll = async dialog => assert.deepEqual(await dialog.evaluate(el => [el, ...el.querySelectorAll('.modal-body, .table-scroll')].filter(x => x.scrollWidth > x.clientWidth + 1).map(x => x.className)), [], 'The dialog must not scroll sideways');

const invoiceDialog = async () => {
  const t = await open({ api: { ...noAccount, '/gdt/login': { success: false, message: 'Sai mật khẩu' } } }), { page } = t;
  await page.getByRole('button', { name: 'Đồng bộ GDT' }).click();
  const start = page.getByRole('button', { name: 'Bắt đầu đồng bộ' });
  await start.click();
  const alert = page.locator('.sync-modal, .modal').getByRole('alert');
  await onTop(alert);
  assert.match(await alert.innerText(), /chưa nhập mật khẩu, mã CAPTCHA/);
  await shot(page, 'bao-thieu-mat-khau.png');
  assert.ok(!t.calls.some(c => c.endsWith('/gdt/jobs')), 'Nothing may start without an account');
  await page.getByPlaceholder('Nhập mật khẩu GDT').fill('sai');
  await page.getByPlaceholder('Nhập mã hình bên').fill('ABC');
  await start.click();
  await page.getByRole('alert').filter({ hasText: 'Sai mật khẩu' }).waitFor();
  await page.waitForTimeout(7000);
  await onTop(page.getByRole('alert').filter({ hasText: 'Sai mật khẩu' }));
  assert.ok(!t.calls.some(c => c.endsWith('/gdt/jobs')));
  console.log('PASS hộp hóa đơn báo thiếu, sai mật khẩu');
  await t.done();
};

const taxDialog = async () => {
  const t = await open({ url: '?view=tax-returns', api: { ...noAccount, '/tax/history': history, '/portal/login': { success: false, message: wrong } } }), { page } = t;
  await page.getByRole('button', { name: /Đồng bộ thuế điện tử/ }).first().click();
  const dialog = page.getByRole('dialog', { name: 'Đồng bộ dữ liệu thuế điện tử' });
  const start = dialog.getByRole('button', { name: 'Đồng bộ thuế điện tử' });
  await dialog.locator('.sync-history tbody tr').nth(7).waitFor();
  for (const width of [1440, 1006, 768, 390]) {
    await page.setViewportSize({ width, height: 900 });
    await noSideScroll(dialog);
    await shot(page, `hop-thue-${width}.png`);
  }
  await page.setViewportSize({ width: 1440, height: 900 });
  await start.click();
  await onTop(dialog.getByRole('alert'));
  assert.match(await dialog.getByRole('alert').innerText(), /mật khẩu cổng thuế, mã Captcha cổng Dịch vụ công, mã Captcha cổng Thuế điện tử/);
  await dialog.getByLabel('Mật khẩu cổng thuế').fill('sai');
  await dialog.getByLabel('Nhập mã Captcha DVC').fill('a1');
  await dialog.getByLabel('Nhập mã Captcha TĐT').fill('b2');
  await start.click();
  await dialog.getByRole('alert').filter({ hasText: 'Cổng Thuế điện tử: ' + wrong }).waitFor();
  await onTop(dialog.getByRole('alert'));
  await shot(page, 'bao-sai-mat-khau-thue.png');
  await page.setViewportSize({ width: 1280, height: 560 });
  await onTop(dialog.getByRole('alert'));
  await onTop(start);
  assert.equal(await dialog.getByLabel('Nhập mã Captcha DVC').inputValue(), '', 'A used captcha must be replaced');
  assert.ok(!t.calls.some(c => c.endsWith('/tax/jobs')), 'Nothing may start after a rejected login');
  console.log('PASS hộp thuế báo thiếu, sai mật khẩu');
  await t.done();
};

const banner = async () => {
  const api = { '/schedules': [schedule] };
  const t = await open({ url: '', api }), { page } = t;
  const alert = page.locator('app-login-alert');
  await onTop(alert);
  await alert.getByText('Mất kết nối cổng thuế').waitFor();
  assert.ok(!(await alert.innerText()).includes('Lần thử gần nhất'), 'Details stay closed until asked for');
  await alert.getByText('Xem chi tiết').click();
  assert.match(await alert.innerText(), /Dịch vụ công, Thuế điện tử: không đăng nhập được[^]*Lần thử gần nhất/);
  await shot(page, 'bao-o-tong-quan.png');
  assert.equal(await alert.getByRole('button').count(), 1, 'Only the failing portal');
  await alert.getByRole('button', { name: 'Đăng nhập lại' }).click();
  await page.locator('app-etax-workspace app-login-alert').getByRole('button', { name: 'Đăng nhập cổng thuế' }).click();
  await page.getByRole('dialog', { name: 'Đồng bộ dữ liệu thuế điện tử' }).waitFor();
  await t.done();

  const spots = await open({ api });
  const seen = [];
  for (const name of ['Hóa đơn điện tử', 'Tờ khai, giấy nộp tiền', 'Lịch đồng bộ']) {
    await spots.page.locator('.ws-sidebar').getByRole('button', { name, exact: true }).click();
    const at = async css => { const l = spots.page.locator('app-etax-workspace ' + css).first(); await l.waitFor(); return l.boundingBox(); };
    await spots.page.waitForTimeout(400); // đợi màn vừa mở vẽ xong rồi mới đo
    const box = await at('app-login-alert'), tabs = await at('app-page-tabs');
    assert.ok(box.y + box.height <= tabs.y + 1, name + ': the alert sits above the tabs');
    seen.push([box.x, box.y]);
    await shot(spots.page, 'vi-tri-' + seen.length + '.png');
  }
  assert.ok(seen.every(p => p[0] === seen[0][0] && p[1] === seen[0][1]), 'Same place on every screen: ' + JSON.stringify(seen));
  await spots.done();

  const viewer = await open({ api, rights: ['EINVOICE:VIEW', 'ETAX:VIEW', 'GNT:VIEW'] });
  await onTop(viewer.page.locator('app-login-alert'));
  assert.equal(await viewer.page.locator('app-login-alert button').count(), 0);
  await viewer.done();

  const fine = await open({ url: '', api: { '/schedules': [{ ...schedule, connectionState: 'READY', lastRunStatus: 'COMPLETED', lastError: null }] } });
  await fine.page.locator('app-month-home h1').waitFor();
  await fine.page.waitForTimeout(500);
  assert.equal(await fine.page.locator('app-login-alert').count(), 0, 'No alert when all is well');
  await fine.done();
  console.log('PASS cảnh báo ở tổng quan, hóa đơn, tờ khai');
};

const stored = async () => {
  const saved = { taxCode: mst, companyName: 'Công ty Mẫu', hasToken: false, gdtPassword: 'da-luu', tdtPassword: 'thue-da-luu' };
  const t = await open({ api: { '/companies': [saved] } }), { page } = t;
  await page.waitForTimeout(600);
  await page.getByRole('button', { name: 'Đồng bộ GDT' }).click();
  assert.equal(await page.getByPlaceholder('Nhập mật khẩu GDT').inputValue(), 'da-luu', 'A saved password must be filled in');
  console.log('PASS mật khẩu đã lưu được điền sẵn');
  await t.done();
};

const slow = async () => {
  const job = { id: 'j1', companyTaxCode: mst, createdAt: '2026-12-28T05:00:00Z', fetched: 0, inserted: 0, updated: 0, status: 'RUNNING' };
  const t = await open({ slowAccounts: 9000, api: { '/gdt/jobs/latest': null, '/gdt/jobs/j1': job, '/gdt/jobs': job } }), { page } = t;
  await page.getByRole('button', { name: 'Đồng bộ GDT' }).click();
  const sent = page.waitForRequest(r => r.method() === 'POST' && r.url().endsWith('/gdt/jobs'), { timeout: 20000 });
  await page.getByRole('button', { name: 'Bắt đầu đồng bộ' }).click();
  await sent;
  assert.equal(await page.locator('.dialog-notice.err').count(), 0, 'Accounts still loading must not be called missing');
  console.log('PASS tài khoản tải chậm không bị báo là thiếu');
  await t.done();
};

const finished = async () => {
  const error = 'Phiên đăng nhập cổng hóa đơn đã hết hạn và chưa lưu mật khẩu GDT. Vui lòng đăng nhập lại. | Dịch vụ công: Không đăng nhập được. | Thuế điện tử: Không đăng nhập được.';
  const job = { id: 'j1', companyTaxCode: mst, createdAt: '2026-12-28T05:00:00Z', fetched: 0, inserted: 0, updated: 0 };
  const t = await open({ api: { '/gdt/jobs/latest': null, '/gdt/jobs': { ...job, status: 'RUNNING' }, '/gdt/jobs/j1': { ...job, status: 'FAILED', error } } }), { page } = t;
  await page.waitForTimeout(500);
  await page.getByRole('button', { name: 'Đồng bộ GDT' }).click();
  await page.getByRole('button', { name: 'Bắt đầu đồng bộ' }).click();
  const toast = page.locator('.mini-toast.err').filter({ hasText: 'Chưa đồng bộ được MST' });
  await toast.waitFor();
  assert.equal(await toast.getByText('Dịch vụ công, Thuế điện tử: không đăng nhập được.').count(), 1, 'Both portals failing alike share one line');
  assert.equal((await toast.innerText()).includes('|'), false);
  const [card, words] = [await toast.boundingBox(), await toast.locator('.mini-toast-text').boundingBox()];
  assert.ok(words.width > card.width * .65, 'The message must not be squeezed into a narrow column');
  await page.waitForTimeout(250);
  await shot(page, 'toast-loi.png');
  assert.equal(await page.getByText(/^Hoàn tất/).count(), 0, 'A failed login must not be called finished');
  assert.equal((await page.locator('app-login-alert').innerText()).includes('|'), false, 'Reasons are listed one per line');
  await onTop(page.locator('app-login-alert'));
  await page.locator('app-login-alert').getByRole('button', { name: 'Đăng nhập cổng hóa đơn' }).click();
  await page.getByPlaceholder('Nhập mật khẩu GDT').waitFor();
  console.log('PASS phiên hết hạn giữa chừng thì báo chưa đồng bộ được');
  await t.done();
};

try {
  const all = { invoiceDialog, taxDialog, banner, stored, slow, finished };
  const names = process.env.ONLY?.split(',') ?? Object.keys(all);
  const results = [];
  for (let i = 0; i < names.length; i += 2) results.push(...await Promise.allSettled(names.slice(i, i + 2).map(n => all[n]())));
  results.forEach((r, i) => { if (r.status === 'rejected') console.log(`LỖI ${names[i]}: ${r.reason.stack.split('\n').filter(l => !l.includes('node_modules')).slice(0, 12).join('\n')}`); });
  assert.deepEqual(errors, []);
  assert.ok(results.every(r => r.status === 'fulfilled'), 'Có phần chưa đạt');
} finally {
  await browser.close();
  await new Promise(resolve => app.close(resolve));
}
