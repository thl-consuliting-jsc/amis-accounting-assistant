import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { chromium } from 'playwright-core';
import { many, reply, workspace } from './mock-api.ts';

// Chạy sau `npm run build`: bảng dữ liệu dùng chung phải sắp xếp, phân trang như nhau ở mọi tab. SHOTS=<thư mục> để lưu ảnh.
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

const mst = Object.keys(workspace.companies)[0];
const invoice = i => ({ id: 'i' + i, invoiceType: 'SOLD', companyTaxCode: mst, khmshdon: 1, khhdon: 'C26TTP', shdon: i, tdlap: '2026-11-30T00:00:00Z', nbmst: mst, nbten: 'Công ty mẫu',
  nmmst: '010986' + (3000 + i), nmten: 'CÔNG TY TNHH THI CÔNG QUẢNG CÁO VÀ NỘI THẤT MINH HỌA SỐ ' + i, tthai: i % 5 ? 1 : 6, ttxly: 5, tgtcthue: i * 1e6, tgtthue: i * 8e4, tgtttbso: i * 108e4, dvtte: 'VND' });
const files = [['b', 3, 300], ['a', 11, 100], ['c', 0, 200]].map(([n, m, bytes]) => ({ id: n, fileName: n + '.xlsx', bankCode: 'VCB', bankName: 'Vietcombank', accountNumber: '11', year: m ? 2026 : null, month: m || null, bytes, created: '2026-05-10T03:00:00Z', uploadedBy: 'x@example.com' }));
const errors = [];
try {
  const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
  page.setDefaultTimeout(8000);
  page.on('pageerror', e => errors.push(e.message));
  await page.route('**/api/**', route => {
    const url = new URL(route.request().url()), p = decodeURIComponent(url.pathname), q = url.searchParams;
    if (p.endsWith('/identity/workspaces')) return route.fulfill({ json: { email: 'test@example.com', workspaces: [workspace] } });
    if (p.endsWith('/invoices')) {
      const all = many(45, invoice);
      if (q.get('sortBy') === 'tgtttbso') all.sort((a, b) => (q.get('sortDir') === 'desc' ? -1 : 1) * (a.tgtttbso - b.tgtttbso));
      const from = Number(q.get('offset')), size = Number(q.get('limit'));
      return route.fulfill({ json: { items: all.slice(from, from + size), total: 45, totalPreTax: 1, totalTax: 1, totalAmount: 1 } });
    }
    if (p.endsWith('/lines')) return route.fulfill({ json: [{ invoiceId: 'i1', invoiceType: q.get('type'), khmshdon: 1, khhdon: 'C26THL', shdon: 495, tdlap: '2026-11-21T00:00:00Z',
      nbmst: '0100000001', nbten: 'Bên bán', nmmst: '0100000002', nmten: 'Bên mua', stt: 1, mhhdvu: '', ten: 'Khắc dấu', dvtinh: 'Cái', sluong: 1, dgia: 1, thtien: 1, ltsuat: '8%', tthue: 1 }] });
    if (/\/bank\/[^/]+(\/statements)?$/.test(p) && !p.endsWith('/catalog')) return route.fulfill({ json: files });
    return route.fulfill({ json: reply(p) });
  });
  await page.addInitScript(() => { for (const h of ['', 'home.']) localStorage.setItem(`thl.tour.${h}hidden.test@example.com`, '1'); });
  await page.goto(`http://127.0.0.1:${app.address().port}/`);
  const nav = name => page.locator('.ws-sidebar').getByRole('button', { name, exact: true }).click();
  const shot = async name => process.env.SHOTS && page.screenshot({ path: path.join(process.env.SHOTS, name + '.png') });
  let grid = page.locator('app-data-grid').first();
  const head = name => grid.getByRole('columnheader', { name });
  const column = n => grid.locator('tbody tr').evaluateAll((l, n) => l.map(tr => tr.querySelectorAll('td:not(.pick)')[n]?.innerText ?? ''), n); // cột 0 là STT, không tính ô tích
  /** Web tải lại sau mỗi lần bấm, nên chờ tới khi dòng đầu và số dòng đúng như mong đợi. */
  const expect = async (first, rows, why) => {
    let seen;
    for (let i = 0; i < 80; i++) {
      seen = [(await column(1))[0]?.trim(), await grid.locator('tbody tr').count()];
      if (seen[0] === first && seen[1] === rows) return;
      await page.waitForTimeout(100);
    }
    assert.deepEqual(seen, [first, rows], why);
  };

  const shows = async (n, want, why) => {
    for (let i = 0; i < 80 && String(await column(n)) !== String(want); i++) await page.waitForTimeout(100);
    assert.deepEqual(await column(n), want, why);
  };

  // Máy chủ chia trang: hóa đơn
  await nav('Hóa đơn điện tử');
  await grid.getByText('Hiển thị 1 – ').waitFor({ timeout: 40000 }); // lần đầu nạp kho dữ liệu trong trình duyệt
  await shot('hoa-don');
  const inside = await grid.locator('.frame').evaluate(f => f.scrollWidth - f.clientWidth);
  assert.ok(inside <= 1, `At 1440 every invoice column is visible, over by ${inside}px`);
  const total = head('Tổng thanh toán').getByRole('button');
  await grid.getByLabel('Số dòng mỗi trang').selectOption({ label: '20 / trang' });
  await total.click();
  await expect('1', 20, 'Ascending over all 45 invoices');
  await total.click();
  await expect('45', 20, 'Descending over all 45 invoices, not one page');
  assert.equal(await head('Tổng thanh toán').getAttribute('aria-sort'), 'descending');
  await grid.getByRole('button', { name: 'Trang sau' }).click();
  await expect('25', 20, 'The next page keeps the order');
  await grid.getByText('Hiển thị 21 – 40 / 45 hóa đơn').waitFor();
  assert.deepEqual(await column(0), many(20, i => String(20 + i)), 'STT continues on the next page, whatever the order');
  await grid.getByLabel('Số dòng mỗi trang').selectOption({ label: '50 / trang' });
  await expect('45', 45, 'A new page size goes back to page one');
  await total.click();
  await page.waitForTimeout(400);
  assert.equal(await head('Tổng thanh toán').getAttribute('aria-sort'), 'none', 'The third click clears the order');
  assert.equal(await head('Tên bên').getByRole('button').count(), 0);
  await page.getByRole('button', { name: 'Cờ kê khai' }).click();
  await head('Không KK').waitFor();
  assert.ok(await grid.getByLabel('Không kê khai').first().isVisible());
  await grid.getByRole('button', { name: 'Xem hóa đơn' }).first().click();
  await page.getByRole('dialog').first().waitFor();
  await page.reload();
  await nav('Hóa đơn điện tử');
  await page.getByRole('button', { name: 'Chi tiết hóa đơn', exact: true }).or(page.getByRole('tab', { name: 'Chi tiết hóa đơn' })).first().click();
  await grid.getByText('Khắc dấu').waitFor({ timeout: 40000 });
  await shows(5, ['0100000002'], 'A sale shows the tax code of the buyer');
  await page.getByRole('button', { name: 'Mua vào', exact: true }).or(page.getByRole('tab', { name: 'Mua vào' })).first().click();
  await shows(5, ['0100000001'], 'A purchase shows the tax code of the seller');
  console.log('PASS hóa đơn: sắp xếp, trang, số dòng, cột ẩn, nút');

  // Trình duyệt chia trang: sao kê
  await nav('Sao kê ngân hàng');
  await grid.getByText('a.xlsx').waitFor();
  await head('Kỳ').getByRole('button').click();
  await shows(1, ['T03/2026', 'T11/2026', '—']);
  await head('Kỳ').getByRole('button').click();
  await shows(1, ['T11/2026', 'T03/2026', '—'], 'Empty cells stay last both ways');
  await head('Dung lượng').getByRole('button').click();
  await shows(4, ['a.xlsx', 'c.xlsx', 'b.xlsx'], 'Sizes sort as numbers');
  await shot('sao-ke');
  await page.getByLabel('Tìm kiếm').first().fill('khong co');
  await grid.getByText('Chưa có tệp sao kê nào').waitFor();
  console.log('PASS sao kê: sắp theo kỳ và số, ô trống cuối, bảng rỗng');

  for (const [name, text, file] of [['Bảng lương, BHXH', 'BangLuong', 'bang-luong'], ['Dữ liệu nền', 'NCC00001', 'du-lieu-nen']]) {
    await nav(name);
    await grid.getByText(text).first().waitFor();
    await grid.locator('th:not(.pick)').nth(1).getByRole('button').click();
    await grid.locator('th[aria-sort=ascending]').waitFor();
    assert.equal((await grid.locator('th:not(.pick)').first().innerText()).trim(), 'STT', name);
    await shot(file);
  }
  await page.getByRole('button', { name: /^Quy tắc hạch toán/ }).click();
  await grid.getByRole('button', { name: 'Sửa quy tắc QT00001' }).waitFor();
  const buttons = await grid.locator('tbody tr').first().locator('td.pin button').evaluateAll(l => l.map(b => [b.textContent.trim(), !!b.querySelector('i')?.getBoundingClientRect().width, b.title]));
  assert.deepEqual(buttons, [['', true, 'Sửa quy tắc QT00001'], ['', true, 'Tắt quy tắc QT00001'], ['', true, 'Xóa quy tắc QT00001']], 'Row actions are icons that carry a name');
  await shot('quy-tac');
  await nav('Hợp đồng, NT, QT');
  await page.getByRole('button', { name: /^Hợp đồng \d/ }).first().click();
  grid = page.locator('app-cflow-contracts-panel app-data-grid');
  await grid.getByText('CT-HN-1').first().waitFor();
  await head('Mã vụ việc').getByRole('button').click();
  await head('Mã vụ việc').getByRole('button').click();
  await expect('CT-HN-8', 8, 'Contracts in descending order');
  await shot('hop-dong');
  console.log('PASS bảng lương, dữ liệu nền, hợp đồng dùng chung một bảng');

  await nav('Phân loại & hạch toán');
  grid = page.locator('app-step5-panel app-data-grid').first();
  await grid.getByText('Hiển thị 1 – ').waitFor();
  const over = await grid.locator('.frame').evaluate(f => f.scrollWidth - f.clientWidth);
  assert.ok(over <= 1, `At 1440 every voucher column is visible, over by ${over}px`);
  await head('Công trình').getByRole('button').click();
  await head('Công trình').getByRole('button').click();
  await shows(5, many(12, i => 'CT-HN-' + (13 - i)), 'Vouchers sort by project');
  await grid.getByRole('button', { name: /^Sửa định khoản/ }).first().waitFor();
  assert.equal((await grid.locator('td.pin').first().innerText()).trim(), '', 'Voucher actions are icons');
  await shot('phan-loai');
  await page.getByRole('button', { name: /Kiểm tra đối chiếu/ }).click();
  await grid.getByText('Tiêu chí kiểm tra số 1').first().waitFor();
  await shot('doi-chieu');
  await grid.getByRole('button', { name: /^Xem 1 dòng/ }).first().click();
  await expect('10/05/2026', 1, 'The filter button opens the affected voucher only');
  console.log('PASS phân loại, đối chiếu: sắp xếp, nút icon, lọc dòng liên quan');
  assert.equal(errors.length, 0, errors.join());
} finally { await browser.close(); app.close(); }
