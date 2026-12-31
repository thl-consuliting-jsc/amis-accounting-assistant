import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import http from 'node:http';
import os from 'node:os';
import path from 'node:path';
import { chromium } from 'playwright-core';
import { many, reply, workspace } from './mock-api.ts';

// Chạy sau `npm run build`: tích nhiều dòng rồi tải một lần, gói .zip phải mở được bằng công cụ của Windows. SHOTS=<thư mục> để lưu ảnh.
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

const tar = 'C:/Windows/System32/tar.exe';
const mst = Object.keys(workspace.companies)[0];
const invoice = i => ({ id: 'i' + i, invoiceType: 'SOLD', companyTaxCode: mst, khmshdon: 1, khhdon: 'C26TTP', shdon: i, tdlap: '2026-11-30T00:00:00Z', nbmst: mst, nbten: 'Công ty mẫu',
  nmmst: '010986' + (3000 + i), nmten: 'CÔNG TY TNHH THI CÔNG QUẢNG CÁO VÀ NỘI THẤT MINH HỌA SỐ ' + i, tthai: 1, ttxly: 5, tgtcthue: i * 1e6, tgtthue: i * 8e4, tgtttbso: i * 108e4, dvtte: 'VND' });
const file = (id, fileName) => ({ id, fileName, bankCode: 'VCB', bankName: 'Vietcombank', accountNumber: '11', year: 2026, month: 5, bytes: 9, created: '2026-05-10T03:00:00Z', uploadedBy: 'x@example.com' });
const files = [file('a', 'Sao kê tháng 5.xlsx'), file('b', 'Sao kê tháng 5.xlsx'), file('c', 'khac.xlsx')];
// Dữ liệu mẫu chung chỉ có quyền xem; ở đây cần thêm quyền tải.
const exporter = { ...workspace, companies: { [mst]: [...new Set([...workspace.companies[mst], 'EINVOICE:EXPORT', 'ETAX:EXPORT', 'GNT:EXPORT'])] } };
let me = workspace;
const errors = [], asked = [], temp = fs.mkdtempSync(path.join(os.tmpdir(), 'thl-bulk-'));
let slow = 0, running = 0, peak = 0;
let images = 0;
const submissions = [];
try {
  const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
  page.setDefaultTimeout(8000);
  page.on('pageerror', e => errors.push(e.message));
  await page.route('**/api/**', async route => {
    const url = new URL(route.request().url()), p = decodeURIComponent(url.pathname), q = url.searchParams;
    if (p.endsWith('/identity/workspaces')) return route.fulfill({ json: { email: 'test@example.com', workspaces: [me] } });
    if (p.endsWith('/invoices')) {
      const from = Number(q.get('offset')), size = Number(q.get('limit'));
      return route.fulfill({ json: { items: many(45, invoice).slice(from, from + size), total: 45, totalPreTax: 1, totalTax: 1, totalAmount: 1 } });
    }
    const original = /\/invoices\/i(\d+)\/original-pdf$/.exec(p);
    if (original) return original[1] === '1' ? route.fulfill({ contentType: 'application/pdf', body: '%PDF-1.4' })
      : route.fulfill({ status: 422, json: { message: 'Nhà cung cấp VNPT Invoice yêu cầu xác thực.' } });
    if (/\/original-pdf\/lookup$/.test(p)) return route.fulfill({ json: p.includes('/i3/')
      ? { provider: 'VNPT Invoice', url: 'https://example.test/', sellerTaxCode: mst, supportsImageChallenge: true }
      : { provider: 'EasyInvoice (SoftDreams)', url: 'https://0000000001hd.easyinvoice.vn/', key: 'DEMO-LOOKUP-001', sellerTaxCode: '0000000001' } });
    if (p.endsWith('/i3/original-pdf/captcha')) return route.fulfill({ json: {
      sessionId: 's' + (++images), image: 'data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw=='
    } });
    if (p.endsWith('/i3/original-pdf/download')) {
      submissions.push(route.request().postDataJSON());
      if (submissions.length === 1) return route.fulfill({ status: 422, json: { message: 'Mã xác nhận sai.' } });
      return route.fulfill({ contentType: 'application/pdf', body: '%PDF-1.7\nmock\n%%EOF' });
    }
    const one = /\/invoices\/i(\d+)\/(pdf|xml)$/.exec(p);
    if (one) {
      asked.push(one[1]);
      peak = Math.max(peak, ++running);
      await new Promise(r => setTimeout(r, slow || 30));
      running--;
      if (one[1] === '3' && one[2] === 'xml') return route.fulfill({ status: 404, json: {} }).catch(() => {});
      return route.fulfill({ contentType: one[2] === 'pdf' ? 'application/pdf' : 'application/xml', body: one[2] + ' của hóa đơn ' + one[1] }).catch(() => {});
    }
    const statement = /\/statements\/(\w)\/download$/.exec(p);
    if (statement) return route.fulfill({ contentType: 'application/octet-stream', body: 'tệp ' + statement[1] });
    if (/\/bank\/[^/]+(\/statements)?$/.test(p) && !p.endsWith('/catalog')) return route.fulfill({ json: files });
    if (p.endsWith('/tax/declarations')) return route.fulfill({ json: many(2, i => ({ id: 't' + i, maGiaoDich: 'GD' + i, toKhai: 'Tờ khai GTGT', kyTinhThue: '11/2026', loaiToKhai: 'Chính thức', lanNop: '1', ngayNop: '2026-12-10T00:00:00Z', trangThai: 'Chấp nhận', source: 'DICH_VU_CONG' })) });
    if (p.endsWith('/tax/payment-vouchers')) return route.fulfill({ json: many(2, i => ({ id: 'g' + i, maGiaoDich: 'M' + i, soGnt: 'SO/' + i, soTien: '1000', loaiTien: 'VND', trangThai: 'Thành công', ngayLapGNT: '2026-12-10T00:00:00Z', ngayNopThue: '10/12/2026', nganHang: 'VCB' })) });
    const tax = /\/tax\/(?:declarations|payment-vouchers)\/(\w+)\/file$/.exec(p);
    if (tax) return route.fulfill({ contentType: tax[1] === 't2' ? 'application/xml' : 'application/pdf', body: tax[1] });
    if (/\/drive\/.*\/files\/f\d+$/.test(p)) return route.fulfill({ contentType: 'application/octet-stream', body: 'luong' });
    return route.fulfill({ json: reply(p) });
  });
  await page.addInitScript(() => { for (const h of ['', 'home.']) localStorage.setItem(`thl.tour.${h}hidden.test@example.com`, '1'); });
  await page.goto(`http://127.0.0.1:${app.address().port}/`);
  const nav = name => page.locator('.ws-sidebar').getByRole('button', { name, exact: true }).click();
  const shot = async name => process.env.SHOTS && page.screenshot({ path: path.join(process.env.SHOTS, name + '.png') });
  const grid = page.locator('app-data-grid').first(), bar = page.getByRole('group', { name: 'Thao tác hàng loạt' });
  const row = n => grid.getByLabel('Chọn dòng ' + n, { exact: true });
  const all = grid.getByLabel('Chọn tất cả dòng của trang này');
  /** Nút hàng loạt nằm cùng hàng với ô hoặc nút tìm kiếm, bằng chiều cao. */
  const oneRow = async name => {
    const box = l => l.boundingBox();
    const a = await box(bar.getByRole('button').first()), b = await box(page.locator('.ws-main').getByRole('button', { name, exact: true }).or(page.locator('.ws-main').getByRole('textbox', { name, exact: true })).first());
    assert.ok(Math.abs(a.y + a.height / 2 - b.y - b.height / 2) <= 2, `Same row as ${name}: ${JSON.stringify([a, b])}`);
  };
  /** Bấm nút, nhận tệp tải về, mở bằng tar của Windows và đọc từng tệp bên trong. */
  const unpack = async name => {
    const [d] = await Promise.all([page.waitForEvent('download'), bar.getByRole('button', { name }).click()]);
    const target = path.join(temp, d.suggestedFilename());
    await d.saveAs(target);
    if (!target.endsWith('.zip')) return { name: d.suggestedFilename(), files: { [d.suggestedFilename()]: fs.readFileSync(target, 'utf8') } };
    const out = fs.mkdtempSync(path.join(temp, 'x'));
    execFileSync(tar, ['-xf', target, '-C', out]);
    return { name: d.suggestedFilename(), files: Object.fromEntries(fs.readdirSync(out).sort().map(f => [f, fs.readFileSync(path.join(out, f), 'utf8')])) };
  };

  await nav('Hóa đơn điện tử');
  await grid.getByText('Hiển thị 1 – ').waitFor({ timeout: 40000 });
  assert.equal(await bar.count() + await all.count(), 0, 'Without the export right there is nothing to tick');
  me = exporter;
  await page.reload();
  await nav('Hóa đơn điện tử');
  await grid.getByText('Hiển thị 1 – ').waitFor({ timeout: 40000 });
  await grid.getByLabel('Số dòng mỗi trang').selectOption({ label: '20 / trang' });
  await grid.getByText('Hiển thị 1 – 20 / 45').waitFor();
  const pdf = bar.getByRole('button', { name: 'Tải PDF' });
  assert.ok(await pdf.isDisabled(), 'Nothing ticked, nothing to download');
  await shot('chua-chon');
  const original = n => grid.locator('tbody tr').nth(n - 1).locator('.orig-pdf-btn').first();
  const [tab] = await Promise.all([page.waitForEvent('popup'), original(1).click()]);
  await tab.waitForURL(/^blob:/);
  await tab.close();
  await original(2).click();
  await page.getByText('Nhà cung cấp VNPT Invoice yêu cầu xác thực.').first().waitFor();
  const lookup = page.getByRole('dialog', { name: /Hóa đơn gốc số/ });
  await lookup.getByText('DEMO-LOOKUP-001').waitFor();
  await page.route('https://0000000001hd.easyinvoice.vn/Search/Index', r => r.fulfill({ contentType: 'text/html; charset=utf-8', body: '<input placeholder="Mã xác nhận">' }));
  await lookup.getByText('Tra cứu ngay tại đây').click();
  await lookup.frameLocator('iframe').getByPlaceholder('Mã xác nhận').fill('1234');
  await lookup.getByText('Đóng trang EasyInvoice').click();
  await shot('tra-cuu');
  await page.context().route('https://0000000001hd.easyinvoice.vn/**', r => r.fulfill({ body: 'trang của hãng' }));
  await page.context().grantPermissions(['clipboard-read', 'clipboard-write']);
  const [site] = await Promise.all([page.context().waitForEvent('page'), lookup.getByRole('link', { name: 'Chép mã và mở trang' }).click()]);
  await site.waitForURL('https://0000000001hd.easyinvoice.vn/');
  await site.close();
  await page.bringToFront();
  assert.equal(await page.evaluate(() => navigator.clipboard.readText()), 'DEMO-LOOKUP-001', 'The key is ready to paste');
  await page.keyboard.press('Escape');
  await lookup.waitFor({ state: 'detached' });
  assert.equal(page.context().pages().length, 1, 'The empty tab closes when there is no PDF');
  console.log('PASS hóa đơn gốc mở ở tab mới, không tải được thì hiện đúng lý do');
  await original(3).click();
  const code = lookup.getByLabel('Mã xác nhận', { exact: true });
  const confirm = lookup.getByRole('button', { name: 'Tải hóa đơn' });
  await lookup.getByLabel('Mã tra cứu bên bán gửi').fill('MANUAL-KEY');
  await code.fill('1234');
  await lookup.getByRole('button', { name: 'Đổi mã' }).click();
  await lookup.getByRole('img', { name: 'Ảnh mã xác nhận' }).waitFor();
  assert.equal(await code.inputValue(), '');
  assert.ok(await confirm.isDisabled());
  await code.fill('4321');
  await confirm.click();
  await lookup.getByText('Mã xác nhận sai.').waitFor();
  await code.fill('AB12');
  await page.setViewportSize({ width: 320, height: 660 });
  assert.ok(await lookup.evaluate(el => el.scrollWidth <= el.clientWidth + 1), 'The form fits a phone');
  await page.setViewportSize({ width: 1440, height: 900 });
  const [verified] = await Promise.all([page.waitForEvent('download'), confirm.click()]);
  await lookup.waitFor({ state: 'detached' });
  assert.equal(verified.suggestedFilename(), 'HoaDonGoc_C26TTP_3.pdf');
  assert.deepEqual(submissions, [
    { sessionId: 's2', answer: '4321', lookupKey: 'MANUAL-KEY' },
    { sessionId: 's3', answer: 'AB12', lookupKey: 'MANUAL-KEY' }
  ]);
  console.log('PASS đổi ảnh, sửa mã sau lỗi, giữ mã tra cứu và tải PDF gốc');
  await row(1).check({ timeout: 40000 }); // ô tích khóa tới khi kho dữ liệu trong trình duyệt mở xong
  await row(3).check();
  await bar.getByText('Đã chọn 2 hóa đơn').waitFor();
  assert.ok(await all.evaluate(b => b.indeterminate), 'Some rows ticked');
  await grid.getByRole('button', { name: 'Trang sau' }).click();
  assert.ok(await row(22).isDisabled(), 'No ticking while the old page is still on screen');
  await grid.locator('tbody tr').first().getByRole('button', { name: '21', exact: true }).waitFor();
  await row(21).check();
  await bar.getByText('Đã chọn 3 hóa đơn').waitFor();
  await oneRow('Tìm kiếm');
  const over = await grid.locator('.frame').evaluate(f => f.scrollWidth - f.clientWidth);
  assert.ok(over <= 1, `At 1440 every invoice column is visible next to the tick boxes, over by ${over}px`);
  await shot('da-chon');
  const pdfs = await unpack('Tải PDF');
  assert.equal(pdfs.name, `HoaDon_PDF_${mst}.zip`);
  assert.deepEqual(pdfs.files, Object.fromEntries([1, 21, 3].map(i => [`${mst}_1_C26TTP_${i}.pdf`, 'pdf của hóa đơn ' + i])));
  assert.equal(peak, 1, 'The server builds one PDF at a time');
  await page.getByText('Đã tải 3 tệp về máy.').waitFor();
  console.log('PASS tích ở hai trang, tải PDF một gói, lần lượt từng tờ');

  const xml = await unpack('Tải XML');
  assert.deepEqual(Object.keys(xml.files).sort(), [`${mst}_1_C26TTP_1.xml`, `${mst}_1_C26TTP_21.xml`, 'KHONG_TAI_DUOC.txt']);
  assert.match(xml.files['KHONG_TAI_DUOC.txt'], /_1_C26TTP_3\.xml: chưa có tệp trên máy chủ/);
  await page.getByText('Đã tải 2/3 tệp, 1 tệp không tải được.').waitFor();
  await shot('thieu-tep');
  await grid.getByRole('button', { name: 'Trang trước' }).click();
  await grid.locator('tbody tr').first().getByRole('button', { name: '1', exact: true }).waitFor();
  assert.ok(await row(3).isChecked(), 'Ticks survive paging');
  await all.check();
  await bar.getByText('Đã chọn 21 hóa đơn').waitFor();
  slow = 1500; asked.length = 0;
  await pdf.click();
  await page.getByText(/Đang tải 1\/21 tệp/).waitFor();
  await page.locator('.upl-dock').getByRole('button', { name: 'Dừng' }).click();
  await page.waitForTimeout(2000);
  assert.ok(asked.length <= 3, 'Stop asks for no more files, asked ' + asked.length);
  slow = 0;
  await page.getByRole('button', { name: 'Mua vào', exact: true }).or(page.getByRole('tab', { name: 'Mua vào' })).first().click();
  await bar.getByRole('button', { name: 'Bỏ chọn' }).waitFor({ state: 'detached' });
  console.log('PASS thiếu tệp có danh sách, dừng giữa chừng, đổi tab thì bỏ chọn');

  await nav('Sao kê ngân hàng');
  await grid.getByText('khac.xlsx').waitFor();
  await all.check();
  await oneRow('Tìm kiếm');
  const bank = await unpack('Tải xuống');
  assert.deepEqual(bank.files, { 'Sao kê tháng 5 (2).xlsx': 'tệp b', 'Sao kê tháng 5.xlsx': 'tệp a', 'khac.xlsx': 'tệp c' });
  await shot('sao-ke');
  await bar.getByRole('button', { name: 'Bỏ chọn' }).click();
  await bar.getByRole('button', { name: 'Bỏ chọn' }).waitFor({ state: 'detached' });
  await row(3).check();
  assert.deepEqual(await unpack('Tải xuống'), { name: 'khac.xlsx', files: { 'khac.xlsx': 'tệp c' } }, 'One file needs no package');
  console.log('PASS sao kê: tên có dấu, tên trùng, một tệp thì không đóng gói');
  await nav('Tờ khai, giấy nộp tiền');
  await grid.getByText('GD1').waitFor({ timeout: 20000 });
  await all.check();
  assert.deepEqual((await unpack('Tải tệp')).files, { 'ToKhai_GD1.pdf': 't1', 'ToKhai_GD2.xml': 't2' }, 'The file type comes from the server');
  await page.locator('.ws-main').getByRole('button', { name: /Giấy nộp tiền/ }).or(page.getByRole('tab', { name: /Giấy nộp tiền/ })).first().click();
  await grid.getByText('SO/1').waitFor();
  await all.check();
  assert.deepEqual((await unpack('Tải tệp')).files, { 'GNT_SO-1.pdf': 'g1', 'GNT_SO-2.pdf': 'g2' });
  await nav('Bảng lương, BHXH');
  await grid.getByText('BangLuong').first().waitFor();
  await all.check();
  assert.equal(Object.keys((await unpack('Tải xuống')).files).length, 12);
  await page.setViewportSize({ width: 390, height: 844 });
  await bar.scrollIntoViewIfNeeded();
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'No sideways scroll on a phone');
  await shot('dien-thoai');
  console.log('PASS tờ khai, giấy nộp tiền, bảng lương, điện thoại');
  assert.equal(errors.length, 0, errors.join());
} finally { await browser.close(); app.close(); fs.rmSync(temp, { recursive: true, force: true }); }
