import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { chromium } from 'playwright-core';

// Chạy sau `npm run build`: màn Phân loại & hạch toán và Dữ liệu nền phải hiện đúng kỳ, hỏi lại trước khi xuất kỳ còn lỗi.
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
const state = { releaseRun: null, failYear: 0, rules: [], partners: [] };
const entry = (month, year) => ({
  entryId: 'BANK:1', sourceType: 'BANK_IN', sourceId: '1', docDate: `${year}-${String(month).padStart(2, '0')}-10`, docNumber: 'FT' + year, description: 'INCOMING', partnerTaxCode: '',
  partnerName: 'APPLE', partnerCode: 'KH1', projectCode: '', debitAccount: '1121', creditAccount: '131', vatAccount: '', totalAmount: 1000, matchOrigin: 'DEFAULT', status: 'NEEDS_REVIEW',
  reviewReason: 'Tiền USD, bấm Sửa để nhập tỷ giá', declarationQuarter: '', relatedInvoiceRef: '', isSharedVat: false, currency: 'USD', exchangeRate: 1, originalTotal: 1000
});
const period = (month, year) => ({
  companyTaxCode: mst, month, year, periodKey: `T${month}.${year}`, entries: [entry(month, year)], missingInvoices: [], generatedAtUtc: '2026-05-01T00:00:00Z',
  summary: { totalEntries: 1, autoMatchedCount: 0, manuallyEditedCount: 0, needsReviewCount: 1 }, gate2: { passCount: 14, warningCount: 0, blockerCount: 1, checks: [], projectBreakdowns: [] }, approval: { status: 'APPROVED' }
});
const rule = { ruleCode: 'QT00001', groupName: 'Mua hàng', transactionName: 'Mua mực in', detectionHint: 'Học từ Bước 5 (A)', amisVoucherType: '', debitAccount: '6422', creditAccount: '331', partnerType: '', keywords: 'MUC IN', notes: '', isTemplate: false, isActive: true };
const master = () => ({ companyTaxCode: mst, accounts: [], partners: state.partners, projects: [], bankAccounts: [], fixedAssets: [], rules: state.rules, ledgerHints: [], deltaHistory: [],
  pendingAmisCount: state.partners.filter(p => p.syncStatus === 'PENDING_AMIS').length, lastUpdatedAtUtc: state.partners.at(-1)?.updatedAtUtc ?? null });
const pending = (code, at) => ({ kind: 'SUPPLIER', amisCode: code, name: 'NCC ' + code, taxCodeOrIdentity: '', address: '', department: '', syncStatus: 'PENDING_AMIS', updatedAtUtc: at });

try {
  const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
  page.setDefaultTimeout(8000);
  const errors = [], dialogs = [];
  let answer = true;
  page.on('pageerror', e => errors.push(e.message));
  page.on('dialog', d => { dialogs.push(d.message()); return answer ? d.accept() : d.dismiss(); });
  const rights = ['DRIVE:READ', 'DRIVE:WRITE', 'EINVOICE:VIEW', 'EINVOICE:SYNC', 'ETAX:VIEW', 'ETAX:SYNC'];
  const workspace = { orgId: '11111111-1111-4111-8111-111111111111', orgName: 'Công ty mẫu', role: 'OWNER', permissions: [], companies: { [mst]: rights } };
  await page.route('**/api/**', async route => {
    const req = route.request(), url = new URL(req.url()), p = url.pathname, method = req.method();
    const month = Number(url.searchParams.get('month') ?? 1), year = Number(url.searchParams.get('year') ?? 2026);
    if (p.endsWith('/identity/workspaces')) return route.fulfill({ json: { email: 'test@example.com', workspaces: [workspace] } });
    if (p.includes('/step5') || p.includes('/master/')) calls.push({ method, p, query: Object.fromEntries(url.searchParams), body: req.postDataJSON?.() });
    if (p.endsWith('/step5/run')) { await new Promise(r => { state.releaseRun = r; }); return route.fulfill({ json: period(month, year) }).catch(() => {}); }
    if (p.endsWith('/step5/export-amis-zip')) return url.searchParams.get('allowBlocked') === 'true'
      ? route.fulfill({ body: Buffer.from('PK'), contentType: 'application/zip' }) : route.fulfill({ status: 409, json: { message: 'Còn lỗi chặn ở T05 (1 dòng).' } });
    if (p.endsWith('/step5/export-vat')) return route.fulfill({ status: 400, json: { message: 'Kỳ này chưa có hóa đơn.' } });
    if (p.endsWith('/step5')) return year === state.failYear ? route.fulfill({ status: 500, json: { message: 'Máy chủ bận.' } }) : route.fulfill({ json: period(month, year) });
    if (p.includes('/step5/entries/')) return route.fulfill({ json: {} });
    if (p.includes('/rules/')) {
      if (method === 'DELETE') { state.rules = []; return route.fulfill({ status: 204 }); }
      state.rules = [req.postDataJSON()]; return route.fulfill({ json: state.rules[0] });
    }
    if (p.endsWith('/deltas/export')) return route.fulfill({ body: Buffer.from('PK'), contentType: 'application/octet-stream' });
    if (p.endsWith('/deltas/confirm-amis')) return route.fulfill({ json: { promotedPartners: 1, promotedProjects: 0, driveArchived: false } });
    if (p.endsWith('/master/' + mst)) return route.fulfill({ json: master() });
    if (/latest|catch|overview|stats/i.test(p)) return route.fulfill({ json: null });
    return route.fulfill({ json: [] });
  });
  await page.addInitScript(() => { localStorage.setItem('thl.tour.hidden.test@example.com', '1'); localStorage.setItem('thl.tour.home.hidden.test@example.com', '1'); localStorage.setItem('thl.home.mode', '0'); });
  const nav = name => page.locator('.ws-sidebar').getByRole('button', { name }).click();
  const shot = name => process.env.SHOTS ? page.screenshot({ path: path.join(process.env.SHOTS, name + '.png'), fullPage: true }) : undefined;
  await page.goto(`http://127.0.0.1:${app.address().port}/`);
  await nav('Phân loại & hạch toán');
  const step5 = page.locator('app-step5-panel');
  const table = step5.locator('tbody').first();
  const year = step5.locator('select').filter({ has: page.locator('option', { hasText: 'Năm 2025' }) });
  await year.selectOption({ label: 'Năm 2026' });

  // Ngoại tệ và lưu quy tắc
  await table.getByText('1.000 USD, chưa có tỷ giá').waitFor();
  await table.getByRole('button', { name: 'Sửa' }).click();
  assert.equal(await step5.getByLabel('Lưu thành quy tắc').isChecked(), false, 'Saving a rule must be a deliberate choice');
  await step5.getByText('quay về Bản nháp').waitFor();
  await step5.getByLabel(/Tỷ giá USD/).fill('25400');
  await shot('ke-toan-1-ty-gia');
  await step5.getByRole('button', { name: 'Lưu định khoản' }).click();
  await step5.getByText('Đã cập nhật định khoản').waitFor();
  const saved = calls.find(c => c.method === 'PUT');
  assert.equal(saved.body.exchangeRate, 25400);
  assert.equal(saved.body.saveAsRule, false);
  console.log('PASS sửa định khoản ngoại tệ');

  // Xuất: hỏi lại khi còn lỗi chặn, hiện đúng lý do lỗi
  await step5.getByRole('button', { name: /Xuất AMIS/ }).click();
  answer = false;
  await step5.getByRole('button', { name: /Tải trọn bộ ZIP/ }).click();
  await page.waitForFunction(() => !document.querySelector('app-step5-panel .s5-export-card button[disabled]'));
  assert.match(dialogs.at(-1), /Còn lỗi chặn ở T05/);
  assert.equal(calls.filter(c => c.p.endsWith('/export-amis-zip')).length, 1, 'Declining must not download');
  answer = true;
  const download = page.waitForEvent('download');
  await step5.getByRole('button', { name: /Tải trọn bộ ZIP/ }).click();
  await download;
  await step5.getByRole('button', { name: /Tải bảng kê thuế/ }).click();
  await step5.getByText('Kỳ này chưa có hóa đơn.').waitFor();
  console.log('PASS xuất file: hỏi lại và báo đúng lý do');

  // Đổi năm lúc đang chạy, và lúc tải lỗi
  await step5.getByRole('button', { name: /Phân loại & Hạch toán/ }).click();
  await step5.getByRole('button', { name: /Chạy phân loại/ }).first().click();
  for (let i = 0; i < 60 && !state.releaseRun; i++) await page.waitForTimeout(50);
  await year.selectOption({ label: 'Năm 2025' });
  await table.getByText('FT2025').waitFor();
  state.releaseRun();
  await step5.getByText(/Đã phân loại 1 chứng từ/).waitFor();
  assert.equal(await table.getByText('FT2026').count(), 0, 'A finished run must not replace another year');
  state.failYear = 2024;
  await year.selectOption({ label: 'Năm 2024' });
  await table.getByText('Không tải được kỳ').waitFor();
  assert.equal(await table.getByText('FT2025').count(), 0, 'Old figures must not stay under a new period');
  console.log('PASS đổi kỳ không lẫn số liệu');

  // Quy tắc: sửa, tắt, xóa
  state.rules = [rule];
  state.partners = [pending('A', '2026-05-01T00:00:00Z')];
  await nav('Dữ liệu nền');
  const panel = page.locator('app-master-data-panel');
  await panel.getByRole('button', { name: /Quy tắc hạch toán/ }).click();
  await panel.getByRole('button', { name: 'Sửa quy tắc QT00001' }).click();
  await panel.getByPlaceholder(/TK Nợ/).fill('6423');
  await shot('ke-toan-2-sua-quy-tac');
  await panel.getByRole('button', { name: 'Lưu thay đổi' }).click();
  await panel.getByText('6423').waitFor();
  assert.equal(calls.at(-2).body.detectionHint, rule.detectionHint, 'Editing must keep the other fields');
  await panel.getByRole('button', { name: 'Tắt quy tắc QT00001' }).click();
  await panel.getByText('Đang tắt').waitFor();
  await shot('ke-toan-3-quy-tac-tat');
  await panel.getByRole('button', { name: 'Xóa quy tắc QT00001' }).click();
  await panel.getByText('Chưa có quy tắc').waitFor();
  console.log('PASS quy tắc: sửa, tắt, xóa');

  // Chốt AMIS chỉ tính tới lúc tải file
  const file = page.waitForEvent('download');
  await panel.getByRole('button', { name: 'Tải file bổ sung AMIS' }).click();
  await file;
  state.partners.push(pending('B', '2026-05-02T00:00:00Z'));
  await panel.getByRole('button', { name: 'Làm mới' }).click();
  await panel.getByText('Có 2 mục phát sinh mới').waitFor();
  await panel.getByRole('button', { name: 'Xác nhận đã nhập AMIS' }).click();
  await panel.getByText('Đã chốt AMIS').waitFor();
  assert.match(dialogs.at(-1), /Xác nhận 1 mục[\s\S]*1 mục thêm sau/);
  assert.equal(calls.find(c => c.p.endsWith('/confirm-amis')).body.before, '2026-05-01T00:00:00Z');
  console.log('PASS chốt AMIS theo file đã tải');
  assert.deepEqual(errors, []);
} finally {
  await browser.close();
  await new Promise(resolve => app.close(resolve));
}
