import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { chromium } from 'playwright-core';

// Chạy sau `npm run build`. Đặt SHOTS=<thư mục> để lưu ảnh màn hình.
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
const state = { bank: false, payroll: false, skipped: false, classified: false, approved: false, answers: {}, confirmed: [], uploads: [], runs: 0, saves: [], failSave: false, auto: {} };
const Q = (n, isIncome, day, amount, partnerName, description, suggestion = '', suggestionFrom = suggestion ? 'CONTENT' : '') =>
  ({ entryId: 'BANK:a:' + n, isIncome, date: '2026-04-' + day, amount, partnerName, description, suggestion, suggestionFrom });
const questions = [
  Q(1, true, '05', 20000000, 'Công ty Cổ phần Quỹ Mẫu', 'CHUYEN VAY THEO HDVV SO 12 2026', 'Tiền vay'),
  Q(2, false, '05', 9000000, 'Quỹ Mẫu JSC', 'TT PHI DV THANG 03'),
  Q(3, true, '07', 30000000, 'Công ty Cổ phần Quỹ Mẫu', 'CHUYEN VAY THEO HDNT SO 12 2026 KY THANG 04', 'Tiền vay'),
  Q(4, false, '07', 30000000, '', 'RUT TIEN NOP QUY', 'Rút tiền nộp quỹ'),
  Q(5, true, '08', 20000000, 'Công ty Cổ phần Quỹ Mẫu', 'CHUYEN VAY THEO HDNT SO 12 2026', 'Tiền vay'),
  Q(6, false, '08', 12500000, 'Công ty Vật tư Mẫu', 'thanh toan dot 2'),
  Q(7, false, '09', 6000000, 'Trần Văn B', 'chuyen tien', 'Tạm ứng', 'HISTORY'),
  ...Array.from({ length: 16 }, (_, i) => Q(8 + i, false, String(10 + i), 1000000 + i * 150000, 'Cửa hàng ' + ['Hoa', 'Lan', 'Mai'][i % 3], 'TT TIEN HANG DOT ' + (i + 1)))
];
const cell = (status, text) => ({ status, text, detail: text });
function overview(year) {
  const months = [];
  for (let m = 1; m <= 12; m++) {
    const keys = ['INVOICE', 'TAX', 'BANK', 'PAYROLL', 'CONTRACT', 'CLASSIFY', 'AMIS'];
    const cells = Object.fromEntries(keys.map(k => [k, m < 4 ? cell('OK', '✓') : cell('NONE', '–')]));
    const tasks = [];
    if (m === 4) {
      cells.INVOICE = cells.TAX = cell('OK', '✓');
      cells.CONTRACT = cell('OK', '3');
      cells.BANK = state.bank ? cell('OK', '✓') : cell('TODO', '2/3');
      if (!state.bank) tasks.push({ row: 'BANK', action: 'UPLOAD', title: 'Gửi sao kê Vietcombank tháng 4 (số tài khoản cuối 3333)', detail: 'Đã có 2/3 tài khoản.', canSkip: true });
      cells.PAYROLL = state.payroll ? cell('OK', '✓') : state.skipped ? cell('OK', 'Không có') : cell('TODO', 'Thiếu');
      if (!state.payroll && !state.skipped) tasks.push({ row: 'PAYROLL', action: 'UPLOAD', title: 'Gửi bảng lương tháng 4', detail: 'File Excel hoặc PDF đều được.', canSkip: true });
      const open = questions.filter(q => !state.answers[q.entryId]).length;
      cells.CLASSIFY = open ? cell('TODO', `Hỏi ${open}`) : cell('WAIT', 'Kế toán');
      if (open) tasks.push({ row: 'CLASSIFY', action: 'ANSWER', title: `Trả lời ${open} khoản tiền chưa rõ`, detail: 'Web chưa biết các khoản này thu, chi cho việc gì.', canSkip: false });
      if (!tasks.length) cells.AMIS = cell('WAIT', 'Chờ duyệt');
    }
    months.push({ month: m, ended: m <= 4, cells, tasks, approvalStatus: m < 4 || (m === 4 && state.approved) ? 'APPROVED' : 'DRAFT' });
  }
  return { taxCode: mst, companyName: 'Công ty TNHH Minh Họa', year, focusMonth: 4, months };
}

try {
  const page = await browser.newPage({ viewport: { width: 1440, height: 1000 }, deviceScaleFactor: 1.5 });
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  const rights = ['DRIVE:READ', 'DRIVE:WRITE', 'EINVOICE:VIEW', 'ETAX:VIEW', 'GNT:VIEW'];
  const workspace = { orgId: '11111111-1111-4111-8111-111111111111', orgName: 'Công ty mẫu', role: 'ACCOUNTANT', permissions: [], companies: { [mst]: rights } };
  await page.route('**/api/**', async route => {
    const req = route.request();
    const url = new URL(req.url());
    const at = suffix => url.pathname.endsWith(suffix);
    if (at('/identity/workspaces')) return route.fulfill({ json: { email: 'test@example.com', workspaces: [workspace] } });
    if (at(`/accounting-flow/${mst}/overview`)) return route.fulfill({ json: overview(Number(url.searchParams.get('year'))) });
    if (at('/overview/inspect')) {
      assert.equal(url.searchParams.get('month'), '4');
      const names = [...req.postDataBuffer().toString('utf8').matchAll(/filename="([^"]+)"/g)].map(x => x[1]);
      return route.fulfill({ json: names.map(fileName => {
        const base = { fileName, docType: '', bankCode: '', accountNumber: '', partner: '', year: 2026, month: 4, monthFound: true, note: '' };
        if (/\.pdf$/.test(fileName) && /saoke/.test(fileName)) return { ...base, kind: 'BANK', bankCode: 'VCB', accountNumber: '111122223333', readable: false, note: 'Web chưa đọc được giao dịch từ loại file này nên chưa lưu được. Hãy tải bản Excel (.xlsx) từ ngân hàng.' };
        if (/^saoke-la/.test(fileName)) return { ...base, kind: 'BANK', bankCode: 'KHAC', accountNumber: null, readable: true };
        if (/saoke/.test(fileName)) return { ...base, kind: 'BANK', bankCode: 'VCB', accountNumber: '111122223333' };
        if (/luong/i.test(fileName)) return { ...base, kind: 'STEP3', docType: 'BangLuong' };
        if (/HD-/.test(fileName)) return { ...base, kind: 'STEP4', docType: 'HDKT', partner: 'HD_018', monthFound: false };
        return { ...base, kind: 'UNKNOWN', monthFound: false, note: 'Web chưa nhận ra loại tài liệu này.' };
      }) });
    }
    if (at('/bank/catalog')) return route.fulfill({ json: [{ code: 'MB', shortName: 'MB Bank' }, { code: 'VCB', shortName: 'Vietcombank' }, { code: 'KHAC', shortName: 'Chưa nhận diện' }] });
    if (at('/upload')) {
      const body = req.postDataBuffer().toString('utf8');
      const items = JSON.parse(body.match(/name="overridesJson"\r\n\r\n(.*?)\r\n/s)[1]);
      state.uploads.push({ path: url.pathname, items });
      if (url.pathname.includes('/bank/')) state.bank = true;
      if (url.pathname.includes('/STEP3/')) state.payroll = true;
      return route.fulfill({ json: { total: items.length, succeeded: items.length, failed: 0, items: items.map(() => ({ success: true, updatedExisting: false })) } });
    }
    if (at('/confirm')) { state.confirmed.push(decodeURIComponent(url.pathname)); return route.fulfill({ json: {} }); }
    if (at('/step5')) {
      const entry = (id, answer) => ({ entryId: id, sourceType: 'BANK_OUT', sourceId: id, docDate: '2026-04-08', docNumber: 'UNC-' + id.slice(-1), description: 'chuyen tien', partnerTaxCode: '', partnerName: 'Công ty Mẫu', partnerCode: 'NCC1', partnerPendingAmis: false, projectCode: '', projectName: '', debitAccount: '331', creditAccount: '1121', vatAccount: '', preTaxAmount: 100, vatAmount: 0, totalAmount: 100, amisVoucherType: '', matchedRuleCode: '', matchOrigin: 'DEFAULT', status: 'NEEDS_REVIEW', reviewReason: 'Chưa khớp quy tắc hạch toán' + (answer ? ' · Khách trả lời: ' + answer : ''), relatedInvoiceRef: '', declarationQuarter: '', customerAnswer: answer, answeredBy: answer ? 'khach@example.com' : '', answeredAtUtc: answer ? '2026-05-02T03:00:00Z' : null });
      return route.fulfill({ json: { companyTaxCode: mst, month: 4, year: 2026, periodKey: 'T04.2026', summary: { totalEntries: 2 }, entries: [entry('BANK:a:1', 'Lương'), entry('BANK:a:2', '')], missingInvoices: [], generatedAtUtc: '2026-05-01T00:00:00Z', gate2: null, approval: { status: 'DRAFT' } } });
    }
    if (at('/step5/run')) { state.runs++; return route.fulfill({ json: {} }); }
    if (at('/overview/questions')) return route.fulfill({ json: questions.map(q => ({ ...q, answer: state.answers[q.entryId] ?? '', answeredBy: '', answeredAtUtc: null, autoAnswered: !!state.auto[q.entryId] })) });
    if (at('/overview/answers')) {
      if (state.failSave) return route.fulfill({ status: 500, json: { message: 'Máy chủ đang bận.' } });
      const rows = req.postDataJSON();
      state.saves.push(rows.length);
      const saved = rows.map(b => {
        const q = questions.find(x => x.entryId === b.entryId);
        assert.equal(b.amount, q.amount, 'The server checks the amount so an answer cannot land on another transaction');
        if (b.answer) state.answers[b.entryId] = b.answer; else delete state.answers[b.entryId];
        delete state.auto[b.entryId];
        return { ...q, answer: b.answer, answeredBy: b.answer ? 'test@example.com' : '', answeredAtUtc: b.answer ? '2026-05-02T03:00:00Z' : null };
      });
      // Máy chủ trả kèm khoản cùng đối tác vừa được tự điền.
      if (rows.length === 1 && rows[0].entryId === 'BANK:a:2' && rows[0].answer === 'Tạm ứng') for (const id of ['BANK:a:6', 'BANK:a:8']) {
        state.answers[id] = 'Tạm ứng'; state.auto[id] = true;
        saved.push({ ...questions.find(q => q.entryId === id), answer: 'Tạm ứng', answeredBy: '', answeredAtUtc: null, autoAnswered: true });
      }
      return route.fulfill({ json: saved });
    }
    if (at('/overview/skips')) { state.skipped = req.postDataJSON().skipped; return route.fulfill({ status: 204 }); }
    if (at('/step5/export-amis-zip')) return route.fulfill({ body: Buffer.from('PK'), contentType: 'application/zip' });
    return route.fulfill({ json: [] });
  });
  const shot = async name => process.env.SHOTS && page.screenshot({ path: path.join(process.env.SHOTS, name), fullPage: false });

  await page.addInitScript(() => { localStorage.setItem('thl.tour.hidden.test@example.com', '1'); localStorage.setItem('thl.tour.home.hidden.test@example.com', '1'); });
  await page.goto(`http://127.0.0.1:${app.address().port}/`);
  await page.getByRole('heading', { name: 'Tổng quan tháng 4/2026' }).waitFor();
  await page.getByRole('heading', { name: 'Còn 3 việc cần làm' }).waitFor();
  await page.locator('.ws-sidebar .sb-item.active').getByText('Tổng quan', { exact: true }).waitFor();
  assert.equal(await page.locator('.ws-sidebar .sb-item.active').count(), 1);
  assert.equal(await page.getByRole('button', { name: 'Chế độ kế toán' }).count(), 0);
  assert.ok(await page.getByRole('button', { name: 'Tải tháng 4' }).isDisabled(), 'Unapproved month must not be downloadable');
  await shot('that-1-tong-quan.png');

  await page.getByRole('button', { name: 'Tháng này không có' }).nth(1).click();
  await page.getByRole('heading', { name: 'Còn 2 việc' }).waitFor();
  await page.getByRole('button', { name: 'Hoàn tác' }).click();
  await page.getByRole('heading', { name: 'Còn 3 việc' }).waitFor();
  console.log('PASS báo không có và hoàn tác');

  const file = name => ({ name, mimeType: 'application/octet-stream', buffer: Buffer.from('x') });
  await page.locator('app-month-home input[type=file]').setInputFiles(['VCB_saoke_042026.xlsx', 'Bang luong T4.xlsx', 'Bang luong T4 (1).xlsx', 'HD-018 thi cong.pdf', 'scan0032.pdf', 'saoke VCB T4.pdf', 'saoke-la.xlsx'].map(file));
  await page.getByRole('heading', { name: 'còn 2 file cần bạn điền thêm' }).waitFor();
  await page.getByText('Hãy tải bản Excel').waitFor();
  assert.equal(state.uploads.length, 0, 'Reading files must not store them');
  await shot('that-2-sau-khi-tha-file.png');
  const save = page.getByRole('button', { name: /^Lưu \d+ file$/ });
  await page.getByLabel('Loại tài liệu của scan0032.pdf').selectOption({ label: 'Biên bản nghiệm thu' });
  await page.getByText('Trùng loại và tháng').waitFor();
  assert.ok(await save.isDisabled(), 'Files that would overwrite each other must block saving');
  await page.getByRole('button', { name: 'Bỏ Bang luong T4 (1).xlsx' }).click();
  assert.ok(await save.isDisabled(), 'A statement needs its bank and account before saving');
  await page.getByLabel('Ngân hàng của saoke-la.xlsx').selectOption({ label: 'MB Bank' });
  await page.getByLabel('Số tài khoản của saoke-la.xlsx').fill('5862568888');
  await page.getByRole('button', { name: 'Lưu 5 file' }).click();
  await page.getByRole('heading', { name: 'Còn 1 file web chưa đọc được' }).waitFor();
  await shot('that-2b-con-file-chua-doc.png');
  assert.deepEqual(state.uploads.map(u => u.items.length), [2, 1, 2]);
  assert.deepEqual(state.uploads[0].items.map(x => [x.bankCode, x.accountNumber]), [['VCB', '111122223333'], ['MB', '5862568888']]);
  await page.getByRole('button', { name: 'Đọc và duyệt 2 hồ sơ hợp đồng' }).waitFor();
  await page.getByRole('button', { name: 'Bỏ saoke VCB T4.pdf' }).click();
  await page.getByRole('heading', { name: 'Đã lưu 5 file' }).waitFor();
  assert.notEqual(state.uploads[2].items[0].partner, state.uploads[2].items[1].partner);
  await page.getByText('Web đã phân loại xong tháng 4').waitFor();
  assert.equal(state.runs, 1, 'A new statement must be classified once');
  console.log('PASS thả file, chặn trùng, lưu và tự phân loại');

  await page.getByRole('button', { name: 'Trả lời khoản tiền chưa rõ' }).click();
  await page.getByRole('heading', { name: 'Còn 23 khoản tiền web muốn hỏi bạn' }).waitFor();
  const rows = page.locator('app-money-questions tbody tr');
  const left = n => page.getByRole('heading', { name: 'Còn ' + n + ' khoản' }).waitFor();
  assert.equal(await rows.count(), 20);
  assert.ok((await rows.nth(1).boundingBox()).height < 75, 'Rows must stay compact');
  await shot('bang-1-moi-mo.png');

  await rows.nth(0).locator('select').selectOption('Khách trả tiền hàng');
  await left(22);
  await rows.nth(0).getByText('Nội dung giống “Tiền vay”').waitFor();
  await page.getByRole('button', { name: 'Nên xem lại 1' }).waitFor();
  await rows.nth(0).getByRole('button', { name: 'Đổi lại' }).click();
  await rows.nth(0).getByText('✓ Đã lưu 10:00 02/05').waitFor();
  assert.equal(state.answers['BANK:a:1'], 'Tiền vay');

  const auto = page.locator('app-money-questions tbody tr').filter({ hasText: 'Web tự điền theo lần trước' });
  await rows.nth(1).locator('select').selectOption('Tạm ứng');
  await left(19);
  assert.equal(await auto.count(), 2);
  await shot('bang-5-tu-dien.png');
  await page.getByRole('button', { name: 'Web tự điền 2' }).click();
  await auto.first().getByRole('button', { name: 'Đúng rồi' }).click();
  await page.getByRole('button', { name: 'Web tự điền 1' }).waitFor();
  assert.equal(state.saves.at(-1), 1, 'Confirming saves the same answer as a real one');
  assert.ok(!state.auto['BANK:a:6'] && state.answers['BANK:a:6'] === 'Tạm ứng');
  await auto.first().locator('select').selectOption('');
  await left(20);
  await page.getByRole('button', { name: /^Tất cả/ }).click();
  for (const text of ['TT PHI DV THANG 03', 'thanh toan dot 2']) await rows.filter({ hasText: text }).locator('select').selectOption('');
  await left(22);
  console.log('PASS web tự điền, xác nhận và bỏ');

  state.failSave = true;
  await rows.nth(1).locator('select').selectOption('Lương');
  await page.getByText('Máy chủ đang bận.').waitFor();
  assert.equal(await rows.nth(1).locator('select').inputValue(), '', 'A failed save must not look saved');
  state.failSave = false;

  await page.getByRole('button', { name: 'Nhận cả 4 gợi ý' }).click();
  await left(18);
  assert.equal(state.saves.at(-1), 4, 'Suggestions are saved in one request');
  await page.getByRole('button', { name: 'Hoàn tác' }).click();
  await left(22);
  await page.getByRole('button', { name: 'Nhận cả 4 gợi ý' }).click();
  await left(18);

  await page.getByRole('searchbox').fill('cua hang hoa');
  await page.getByText('6 khoản đang lọc').waitFor();
  await page.getByRole('button', { name: 'Chọn 6 khoản cùng đối tác' }).first().click();
  await page.getByText('Đã chọn 6 khoản, tất cả là:').waitFor();
  await shot('bang-2-chon-nhieu.png');
  await page.getByLabel('Trả lời các khoản đã chọn').selectOption('Mua hàng, đã có hóa đơn');
  await left(12);
  await page.getByRole('searchbox').fill('');
  await page.getByRole('checkbox', { name: /^Chọn cả/ }).check();
  await page.getByText('Đang chọn lẫn tiền vào và tiền ra').waitFor();
  await page.getByRole('button', { name: /^Chưa trả lời/ }).click();
  // Đổi bộ lọc phải bỏ các dòng đang chọn.
  await page.getByText(/^Đã chọn/).waitFor({ state: 'hidden', timeout: 5000 });
  await shot('bang-3-da-tra-loi.png');

  await rows.nth(0).locator('select').selectOption({ label: 'Khác, tự ghi…' });
  await page.getByPlaceholder('Ví dụ: tiền thuê văn phòng').fill('tiền thuê xe');
  await page.getByRole('button', { name: 'Lưu', exact: true }).click();
  await left(11);
  assert.equal(state.answers['BANK:a:2'], 'tiền thuê xe');

  await page.setViewportSize({ width: 390, height: 844 });
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'Phone table must not scroll sideways');
  await shot('bang-4-dien-thoai.png');
  await page.setViewportSize({ width: 1440, height: 1000 });

  await page.getByRole('checkbox', { name: /^Chọn cả/ }).check();
  await page.getByLabel('Trả lời các khoản đã chọn').selectOption('Nhờ kế toán xem giúp');
  await page.getByRole('heading', { name: 'Bạn đã trả lời hết' }).waitFor();
  assert.equal(Object.keys(state.answers).length, 23);
  await page.getByRole('button', { name: 'Xong, về tổng quan' }).click();
  await page.getByRole('heading', { name: 'Đang chờ kế toán duyệt' }).waitFor();
  console.log('PASS trả lời khoản tiền');

  state.approved = true;
  await page.reload();
  await page.getByRole('heading', { name: 'Đã hoàn thành hồ sơ tháng 4' }).waitFor();
  const [download] = await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name: 'Tải tháng 4' }).click()]);
  assert.equal(download.suggestedFilename(), `Bo_File_AMIS_${mst}_T04.2026.zip`);
  await page.getByRole('button', { name: 'Xem tháng 5' }).click();
  await page.getByRole('heading', { name: 'Tháng 5 chưa kết thúc' }).waitFor();
  console.log('PASS tải file tháng đã duyệt');

  await page.setViewportSize({ width: 390, height: 844 });
  await page.getByRole('button', { name: 'Xem tháng 4' }).click();
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'Phone layout must not scroll sideways');
  await shot('that-4-dien-thoai.png');
  await page.setViewportSize({ width: 1440, height: 1000 });

  await page.locator('app-month-home').getByRole('button', { name: 'Sao kê ngân hàng' }).click();
  await page.locator('app-bank-statements-panel').waitFor();
  assert.equal(await page.locator('.ws-sidebar .sb-item.active').innerText(), 'Sao kê ngân hàng');
  await page.getByRole('button', { name: 'Màn hình tổng quan' }).click();
  await page.locator('app-month-home h1').waitFor();
  await page.locator('app-month-home').getByRole('button', { name: 'Sao kê ngân hàng' }).click();
  await page.locator('app-bank-statements-panel').waitFor();
  await page.reload();
  await page.locator('app-bank-statements-panel').waitFor();
  await page.goto(new URL('/', page.url()).href);
  await page.locator('app-month-home h1').waitFor();
  console.log('PASS thanh bên đổi qua lại, F5 giữ nguyên màn, mở web là vào tổng quan');

  await page.getByRole('button', { name: 'Phân loại, hạch toán' }).click();
  const panel = page.locator('app-step5-panel');
  await panel.getByText('UNC-2').waitFor();
  await panel.locator('select').filter({ hasText: 'Khách đã trả lời' }).selectOption('ANSWERED');
  await panel.getByText('UNC-2').waitFor({ state: 'detached' });
  await panel.getByText('khach@example.com, 02/05 10:00').waitFor();
  await shot('that-5-ke-toan-xac-nhan.png');
  await panel.getByRole('button', { name: 'Xác nhận đúng định khoản UNC-1' }).click();
  await panel.getByText('Đã xác nhận UNC-1: 331 / 1121.').waitFor();
  assert.deepEqual(state.confirmed.map(x => x.split('/').at(-2)), ['BANK:a:1']);
  await page.getByRole('button', { name: 'Màn hình tổng quan' }).click();
  await page.locator('app-month-home h1').waitFor();
  console.log('PASS kế toán lọc câu trả lời và xác nhận');

  rights.splice(rights.indexOf('DRIVE:WRITE'), 1);
  state.answers = {};
  state.approved = false;
  await page.reload();
  await page.getByText('Tài khoản của bạn chỉ được xem').waitFor();
  assert.equal(await page.getByRole('button', { name: /Chọn|Trả lời|không có/ }).count(), 0, 'Viewers must not see write actions');
  console.log('PASS người chỉ xem');
  assert.deepEqual(errors, []);
} finally {
  await browser.close();
  await new Promise(resolve => app.close(resolve));
}
