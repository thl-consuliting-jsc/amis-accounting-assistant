import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { chromium } from 'playwright-core';

// Chạy sau `npm run build`: bấm ô trên bảng cả năm phải sang đúng tab, đúng tháng và chỉ tự chạy một lần.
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
const log = { runs: [], jobs: [], step5: [] };
let hasToken = true;
const cell = (status, text, detail = text) => ({ status, text, detail });
const months = Array.from({ length: 12 }, (_, i) => {
  const m = i + 1, ended = m <= 11;
  const cells = Object.fromEntries(['INVOICE', 'TAX', 'BANK', 'PAYROLL', 'CONTRACT', 'CLASSIFY', 'AMIS'].map(k => [k, ended && k !== 'AMIS' ? cell('OK', '✓', 'Đã đủ ' + k) : cell('NONE', '–', 'Chưa đến ' + k)]));
  const tasks = [];
  if (m === 2) {
    cells.INVOICE = cell('WAIT', 'Đang lấy', 'Chưa lấy xong hóa đơn');
    cells.TAX = cell('WAIT', 'Đang lấy', 'Chưa tra xong tờ khai');
    cells.BANK = cell('TODO', 'Thiếu', 'Còn thiếu sao kê');
    cells.PAYROLL = cell('TODO', 'Thiếu', 'Chưa có bảng lương');
    cells.CLASSIFY = cell('TODO', 'Cần chạy', 'Chưa phân loại');
    tasks.push({ row: 'CLASSIFY', action: 'CLASSIFY', title: 'Cho web phân loại tháng 2', detail: '', canSkip: false });
  }
  if (m === 3) {
    cells.CLASSIFY = cell('TODO', 'Hỏi 2', '2 khoản tiền chưa rõ');
    tasks.push({ row: 'CLASSIFY', action: 'ANSWER', title: 'Trả lời 2 khoản tiền chưa rõ', detail: '', canSkip: false });
  }
  if (m === 5) cells.AMIS = cell('OK', '✓', 'Tải được file');
  return { month: m, ended, cells, tasks, approvalStatus: m === 5 ? 'APPROVED' : 'DRAFT' };
});
const entry = (id, status) => ({ entryId: id, sourceType: 'BANK_OUT', sourceId: id, docDate: '2026-03-08', docNumber: 'UNC-' + id, description: 'chuyen tien', partnerTaxCode: '', partnerName: 'Mẫu', partnerCode: 'N1', projectCode: '', projectName: '', debitAccount: '331', creditAccount: '1121', vatAccount: '', preTaxAmount: 1, vatAmount: 0, totalAmount: 1, amisVoucherType: '', matchedRuleCode: '', matchOrigin: 'DEFAULT', status, reviewReason: '', relatedInvoiceRef: '', declarationQuarter: '', customerAnswer: '' });
const snap = (month, year) => ({ companyTaxCode: mst, month, year, periodKey: 'T', summary: { totalEntries: 2 }, entries: [entry('A', 'AUTO'), entry('B', 'NEEDS_REVIEW')], missingInvoices: [], generatedAtUtc: '2026-05-01T00:00:00Z', gate2: null, approval: { status: month === 5 ? 'APPROVED' : 'DRAFT' } });

try {
  const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
  page.setDefaultTimeout(10000);
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  const rights = ['DRIVE:READ', 'DRIVE:WRITE', 'EINVOICE:VIEW', 'EINVOICE:SYNC', 'ETAX:VIEW', 'ETAX:SYNC', 'GNT:VIEW', 'GNT:SYNC'];
  const workspace = { orgId: '11111111-1111-4111-8111-111111111111', orgName: 'Công ty mẫu', role: 'ACCOUNTANT', permissions: [], companies: { [mst]: rights } };
  await page.route('**/api/**', async route => {
    const req = route.request(), url = new URL(req.url()), p = url.pathname;
    const period = () => [Number(url.searchParams.get('month')), Number(url.searchParams.get('year'))];
    const json = value => route.fulfill({ json: value });
    if (p.endsWith('/identity/workspaces')) return json({ email: 'test@example.com', workspaces: [workspace] });
    if (p.endsWith(`/accounting-flow/${mst}/overview`)) return json({ taxCode: mst, companyName: 'Mẫu', year: Number(url.searchParams.get('year')), focusMonth: 11, months });
    if (p.endsWith('/step5/run')) { log.runs.push(period()[0]); return json(snap(...period())); }
    if (p.endsWith('/step5')) { log.step5.push(period()[0]); return json(snap(...period())); }
    if (p.endsWith('/gdt/jobs/latest')) return json(null);
    if (p.endsWith('/gdt/jobs')) { log.jobs.push(req.postDataJSON()); return json({ id: 'j1', companyTaxCode: mst, status: 'COMPLETED', progressMessage: 'Xong' }); }
    if (/\/companies$/.test(p)) return json([{ taxCode: mst, companyName: 'Mẫu', hasToken }]);
    if (p.endsWith('/statements/inspect')) return json([
      { originalFileName: 'la.xlsx', bankCode: 'VCB', accountNumber: '1', year: 2026, month: 12, transactionCount: 1, warnings: ['Không tìm thấy tháng/năm trong tệp; tạm chọn tháng hiện tại (vui lòng kiểm tra lại).'] },
      { originalFileName: 'ro.xlsx', bankCode: 'VCB', accountNumber: '1', year: 2026, month: 4, transactionCount: 1, warnings: [] }]);
    if (p.endsWith('/statements/overview') || /latest|catch|stats|summary/i.test(p)) return json(null);
    return json([]);
  });
  await page.addInitScript(() => { localStorage.setItem('thl.tour.hidden.test@example.com', '1'); localStorage.setItem('thl.tour.home.hidden.test@example.com', '1'); });
  const home = async () => { await page.goto(`http://127.0.0.1:${app.address().port}/`); await page.locator('app-month-home .grid table').waitFor(); };
  const click = name => page.locator('app-month-home').getByRole('button', { name, exact: true }).click();
  const back = async () => { await page.locator('.ws-sidebar').getByRole('button', { name: 'Màn hình tổng quan' }).click(); await page.locator('app-month-home .grid table').waitFor(); };
  const until = async (ok, what) => { for (let i = 0; i < 100 && !ok(); i++) await new Promise(r => setTimeout(r, 50)); assert.ok(ok(), what); };
  const step5 = page.locator('app-step5-panel');

  await home();
  await click('Tháng 2: Chưa phân loại');
  await step5.waitFor();
  await until(() => log.runs.length === 1, 'Classification must start by itself');
  assert.deepEqual(log.runs, [2]);
  assert.deepEqual([...new Set(log.step5)], [2], 'Only the clicked month is loaded');
  await step5.getByText('Đã phân loại 2 chứng từ kỳ T02.2026').waitFor();
  await back();
  assert.equal(await page.getByRole('button', { name: 'Xem tháng 2', exact: true }).getAttribute('aria-pressed'), 'true', 'Coming back keeps the month');
  await page.locator('.ws-sidebar').getByRole('button', { name: 'Phân loại & hạch toán' }).click();
  await step5.waitFor();
  await page.waitForTimeout(500);
  assert.equal(log.runs.length, 1, 'Opening the tab again must not run again');
  console.log('PASS phân loại đúng tháng, chạy một lần');

  await home();
  await click('Tháng 2: Chưa lấy xong hóa đơn');
  await until(() => log.jobs.length === 1, 'Invoice sync must start by itself');
  assert.deepEqual([log.jobs[0].from, log.jobs[0].to], ['2026-02-01', '2026-02-28']);
  hasToken = false;
  await home();
  await click('Tháng 2: Chưa lấy xong hóa đơn');
  await page.getByText('CAPTCHA').first().waitFor();
  assert.equal(log.jobs.length, 1, 'Without a saved login the person signs in first');
  console.log('PASS lấy hóa đơn đúng tháng, chưa có đăng nhập thì mở hộp đăng nhập');

  await home();
  await click('Tháng 2: Chưa tra xong tờ khai');
  await page.waitForFunction(() => [...document.querySelectorAll('input[type=date]')].filter(x => x.value === '2026-02-01').length >= 2);
  await page.locator('.ws-sidebar .sb-item.active').getByText('Tờ khai, giấy nộp tiền').waitFor();
  console.log('PASS tờ khai mở sẵn hộp đồng bộ đúng tháng');

  await home();
  await click('Tháng 2: Còn thiếu sao kê');
  const bank = page.locator('app-bank-statements-panel');
  await bank.getByText('Gửi sao kê tháng 2/2026').waitFor();
  await bank.locator('input[type=file]').setInputFiles(['la.xlsx', 'ro.xlsx'].map(name => ({ name, mimeType: 'application/octet-stream', buffer: Buffer.from('x') })));
  await bank.getByText('ro.xlsx').first().waitFor();
  const picked = await bank.locator('tbody tr').evaluateAll(rows => rows.map(r => [...r.querySelectorAll('select')].at(-1).selectedOptions[0].textContent.trim()));
  assert.deepEqual(picked.map(x => Number(x.replace(/\D/g, ''))), [2, 4], 'Only a file without a month takes the clicked month');
  await home();
  await click('Tháng 2: Chưa có bảng lương');
  await page.getByText('Gửi bảng lương tháng 2/2026').waitFor();
  await home();
  await click('Tháng 4: Đã đủ BANK');
  await bank.waitFor();
  assert.equal(await bank.getByPlaceholder('Tìm tên tệp hoặc số tài khoản...').inputValue(), '_202604.');
  console.log('PASS gửi và xem tài liệu đúng tháng');

  await home();
  await click('Tháng 5: Tải được file');
  await step5.locator('app-page-tabs button.active').getByText('Xuất AMIS').waitFor();
  await home();
  await click('Tháng 3: 2 khoản tiền chưa rõ');
  await page.locator('app-money-questions').waitFor();
  await home();
  await click('Tháng 12: Chưa đến BANK');
  await page.getByRole('heading', { name: 'Tháng 12 chưa kết thúc' }).waitFor();

  rights.splice(rights.indexOf('DRIVE:WRITE'), 1);
  await home();
  await page.getByText('chạy được phân loại nhưng chưa được gửi tài liệu').waitFor();
  await click('Tháng 3: 2 khoản tiền chưa rõ');
  await step5.getByText('UNC-B').waitFor();
  await step5.getByText('UNC-A').waitFor({ state: 'detached' });
  await home();
  await page.getByRole('button', { name: 'Xem tháng 2', exact: true }).click();
  await click('Phân loại');
  await until(() => log.runs.length === 2, 'An accountant can classify without upload rights');
  console.log('PASS kế toán viên không có quyền gửi tệp');
  assert.deepEqual(errors, []);
} finally {
  await browser.close();
  await new Promise(resolve => app.close(resolve));
}
