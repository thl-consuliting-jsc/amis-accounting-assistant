import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { chromium } from 'playwright-core';

// Chạy sau `npm run build`: kế toán trình, kế toán trưởng trả lại hoặc duyệt, duyệt xong web tự đẩy bộ file lên Drive.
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
const calls = [];
const state = { status: 'DRAFT', by: null, reviewer: null, note: null, driveOk: true };
const entry = (id, text, debit, credit, amount) => ({
  entryId: id, sourceType: 'PAYROLL', sourceId: 'bl.xlsx', docDate: '2026-05-31', docNumber: 'BL-T05.2026', description: text, partnerTaxCode: '', partnerName: '', partnerCode: '', projectCode: '',
  debitAccount: debit, creditAccount: credit, vatAccount: '', totalAmount: amount, matchOrigin: 'BUILTIN', status: 'AUTO_MATCHED', reviewReason: '', declarationQuarter: '', relatedInvoiceRef: '', isSharedVat: false, currency: 'VND', exchangeRate: 1
});
const period = (month, year) => ({
  companyTaxCode: mst, month, year, periodKey: `T${month}.${year}`, missingInvoices: [], generatedAtUtc: '2026-06-01T00:00:00Z',
  entries: [entry('PAYROLL:LUONG', 'Lương phải trả nhân viên', '64221', '334', 30000000), entry('PAYROLL:TNCN', 'Thuế TNCN phải khấu trừ', '334', '3335', 1500000)],
  notes: ['Giấy nộp tiền thuế G2 chưa thấy trên sao kê.'],
  summary: { totalEntries: 2, autoMatchedCount: 2, manuallyEditedCount: 0, needsReviewCount: 0 }, gate2: { passCount: 16, warningCount: 0, blockerCount: 0, canSubmit: true, checks: [], projectBreakdowns: [] },
  approval: { status: state.status, submittedBy: state.by, submittedAtUtc: state.by && '2026-06-01T00:00:00Z', reviewedBy: state.reviewer, reviewedAtUtc: state.reviewer && '2026-06-01T01:00:00Z', reviewNote: state.note }
});

/** Mỗi người đăng nhập một trình duyệt riêng, cùng nhìn vào một kỳ. */
async function login(role, email) {
  const page = await (await browser.newContext({ viewport: { width: 1440, height: 900 } })).newPage();
  page.setDefaultTimeout(8000);
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  page.on('dialog', d => d.accept());
  const workspace = { orgId: '11111111-1111-4111-8111-111111111111', orgName: 'Công ty mẫu', role, permissions: [], companies: { [mst]: ['DRIVE:READ', 'DRIVE:WRITE', 'EINVOICE:VIEW', 'ETAX:VIEW'] } };
  await page.route('**/api/**', async route => {
    const req = route.request(), url = new URL(req.url()), p = url.pathname;
    const m = Number(url.searchParams.get('month') ?? 1), y = Number(url.searchParams.get('year') ?? 2026);
    if (p.endsWith('/identity/workspaces')) return route.fulfill({ json: { email, workspaces: [workspace] } });
    const action = p.match(/\/step5\/(submit|approve|reject|publish-drive)$/)?.[1];
    if (action) {
      calls.push(`${email}:${action}`);
      if (action === 'submit') Object.assign(state, { status: 'SUBMITTED', by: email, reviewer: null, note: null });
      if (action === 'approve') Object.assign(state, { status: 'APPROVED', reviewer: email, note: req.postDataJSON().note });
      if (action === 'reject') Object.assign(state, { status: 'REJECTED', reviewer: email, note: req.postDataJSON().note });
      if (action === 'publish-drive') return route.fulfill({ json: { driveArchived: state.driveOk, message: state.driveOk ? 'Đã lưu 9 tệp vào Google Drive.' : 'Không thể đẩy lên Google Drive.', fileNames: [] } });
      return route.fulfill({ json: period(m, y) });
    }
    if (p.endsWith('/step5')) return route.fulfill({ json: period(m, y) });
    if (/latest|catch|overview|stats|master/i.test(p)) return route.fulfill({ json: null });
    return route.fulfill({ json: [] });
  });
  await page.addInitScript(mail => { localStorage.setItem('thl.tour.hidden.' + mail, '1'); localStorage.setItem('thl.tour.home.hidden.' + mail, '1'); localStorage.setItem('thl.home.mode', '0'); }, email);
  await page.goto(`http://127.0.0.1:${app.address().port}/`);
  await page.locator('.ws-sidebar').getByRole('button', { name: 'Phân loại & hạch toán' }).click();
  const panel = page.locator('app-step5-panel');
  const approval = async () => {
    await panel.getByRole('button', { name: 'Làm mới' }).click();
    await panel.getByRole('button', { name: 'Phê duyệt KTT' }).click();
  };
  return { page, panel, approval, errors, shot: name => process.env.SHOTS ? page.screenshot({ path: path.join(process.env.SHOTS, name + '.png'), fullPage: true }) : undefined };
}

try {
  const staff = await login('ACCOUNTANT', 'ketoan@example.com');
  await staff.panel.getByText('Giấy nộp tiền thuế G2 chưa thấy trên sao kê.').waitFor();
  await staff.panel.locator('select').filter({ has: staff.page.locator('option', { hasText: 'Lương, BHXH' }) }).selectOption('PAYROLL');
  assert.equal(await staff.panel.locator('tbody').first().locator('tr').count(), 2);
  await staff.shot('ke-toan-bang-luong');
  await staff.approval();
  assert.equal(await staff.panel.getByRole('button', { name: /^\s*Phê duyệt kỳ/ }).count(), 0, 'kế toán không được thấy nút duyệt');
  assert.equal(await staff.panel.getByRole('button', { name: 'Trả lại nhân viên' }).count(), 0);
  await staff.panel.getByRole('button', { name: 'Trình Kế toán trưởng duyệt' }).click();
  await staff.panel.getByText('Người trình: ketoan@example.com').waitFor();
  console.log('PASS kế toán trình được và không thấy nút duyệt');

  const chief = await login('CHIEF_ACCOUNTANT', 'ktt@example.com');
  await chief.approval();
  await chief.panel.getByText('Người trình: ketoan@example.com').waitFor();
  await chief.panel.locator('textarea').fill('Xem lại lương');
  await chief.panel.getByRole('button', { name: 'Trả lại nhân viên' }).click();
  await chief.panel.getByText('"Xem lại lương"').waitFor();
  assert.ok(!calls.some(c => c.endsWith('publish-drive')), 'trả lại thì không đẩy Drive');
  await staff.approval();
  await staff.panel.getByText('"Xem lại lương"').waitFor();
  await staff.panel.getByRole('button', { name: 'Trình Kế toán trưởng duyệt' }).click();
  await staff.panel.getByText('Đã trình kỳ').waitFor();
  console.log('PASS kế toán trưởng trả lại kèm lý do, kế toán trình lại');

  await chief.approval();
  await chief.shot('ke-toan-truong-duyet');
  await chief.panel.getByRole('button', { name: /Phê duyệt kỳ/ }).click();
  await chief.page.getByText('Đã lưu 9 tệp vào Google Drive.').first().waitFor();
  assert.deepEqual(calls.slice(-2), ['ktt@example.com:approve', 'ktt@example.com:publish-drive']);
  assert.equal(await chief.panel.getByRole('button', { name: /Phê duyệt kỳ/ }).count(), 0, 'duyệt rồi thì ẩn nút duyệt');
  await chief.shot('duyet-xong-day-drive');
  await staff.approval();
  await staff.panel.getByText('KTT soát xét: ktt@example.com').waitFor();
  assert.equal(await staff.panel.getByRole('button', { name: 'Trình Kế toán trưởng duyệt' }).count(), 0);
  console.log('PASS duyệt xong web tự đẩy bộ file lên Drive');
  assert.deepEqual([...staff.errors, ...chief.errors], []);
} finally { await browser.close(); app.close(); }
