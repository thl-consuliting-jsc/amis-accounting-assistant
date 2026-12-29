import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { chromium } from 'playwright-core';

// Chạy sau `npm run build`: các trạng thái của thẻ việc cần làm, và mọi cỡ màn hình. SHOTS=<thư mục> để lưu ảnh.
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
const KEYS = ['INVOICE', 'TAX', 'BANK', 'PAYROLL', 'CONTRACT', 'CLASSIFY', 'AMIS'];
const cell = (status, text, detail = 'Chi tiết') => ({ status, text, detail });
const ok = cell('OK', '✓'), none = cell('NONE', '–');
const bank = (m, name, tail, detail = 'Tải bản Excel từ ngân hàng để web đọc được giao dịch.') =>
  ({ row: 'BANK', action: 'UPLOAD', title: `Gửi sao kê ${name} tháng ${m}${tail ? ` (số tài khoản cuối ${tail})` : ''}`, detail, canSkip: true });
const payroll = m => ({ row: 'PAYROLL', action: 'UPLOAD', title: `Gửi bảng lương tháng ${m}`, detail: 'Gửi file Excel để web tự hạch toán lương, thuế TNCN và BHXH.', canSkip: true });
const answer = n => ({ row: 'CLASSIFY', action: 'ANSWER', title: `Trả lời ${n} khoản tiền chưa rõ`, detail: 'Web chưa biết các khoản này thu, chi cho việc gì.', canSkip: false });

const month = m => {
  const x = { month: m, ended: m < 12, tasks: [], approvalStatus: 'DRAFT', cells: Object.fromEntries(KEYS.map(k => [k, m < 12 && k !== 'AMIS' ? ok : none])) };
  if (m < 12) x.cells.AMIS = cell('WAIT', 'Chờ trình', 'Chờ kế toán kiểm tra và trình kế toán trưởng');
  if (m === 2) { x.tasks = [payroll(2), answer(5), bank(2, 'MB Bank', '8888')]; x.cells.PAYROLL = x.cells.BANK = cell('TODO', 'Thiếu'); x.cells.CLASSIFY = cell('TODO', 'Hỏi 5'); x.cells.AMIS = none; }
  if (m === 3) { x.approvalStatus = 'APPROVED'; x.cells.AMIS = ok; }
  if (m === 4) x.cells.TAX = cell('WAIT', 'Đang lấy');
  if (m === 6) { // Kỳ đã trình khi còn thiếu bảng lương
    x.approvalStatus = 'SUBMITTED'; x.cells.PAYROLL = cell('WAIT', 'Thiếu', 'Kỳ đã chốt khi chưa có bảng lương');
    x.cells.AMIS = cell('WAIT', 'Chờ duyệt', 'Đã trình, chờ kế toán trưởng duyệt');
  }
  if (m === 7) { // Nhiều ngân hàng, nhiều việc
    x.tasks = [bank(7, 'Vietcombank', '3333', 'Đã có 1/5 tài khoản.'), bank(7, 'BIDV', '1200', 'Đã có 1/5 tài khoản.'), bank(7, 'Techcombank', '', 'Đã có 1/5 tài khoản.'), bank(7, 'MB Bank', '8888', 'Đã có 1/5 tài khoản.'), payroll(7), answer(16)];
    x.cells.BANK = cell('TODO', '1/5'); x.cells.CLASSIFY = cell('TODO', 'Hỏi 16'); x.cells.AMIS = none;
  }
  if (m === 8) { x.tasks = [bank(8, 'ngân hàng', '')]; x.cells.BANK = cell('TODO', 'Thiếu'); x.cells.AMIS = none; }
  if (m === 11) { x.tasks = [bank(11, 'MB Bank', '8888')]; x.cells.BANK = cell('TODO', 'Thiếu'); x.cells.AMIS = none; }
  return x;
};
const rights = ['DRIVE:READ', 'DRIVE:WRITE', 'EINVOICE:VIEW', 'EINVOICE:SYNC', 'ETAX:VIEW', 'ETAX:SYNC', 'GNT:VIEW', 'GNT:SYNC', 'SECRET:MANAGE'];
const schedule = {
  id: 's1', companyTaxCode: mst, name: 'Lịch', targetGroup: 'TAX', enabled: true, taxToKhaiDvc: true, connectionState: 'NEED_REAUTH', lastRunStatus: 'FAILED',
  lastRunAt: '2026-12-29T01:53:00Z', lastError: 'Dịch vụ công: Sai mật khẩu | Thuế điện tử: Sai mật khẩu — Vào Đồng bộ để đăng nhập lại'
};
const errors = [];
const open = async (size, { broken = false, thang = 11, can = rights } = {}) => {
  const page = await browser.newPage({ viewport: size });
  page.on('pageerror', e => errors.push(e.message));
  await page.route('**/api/**', route => {
    const p = new URL(route.request().url()).pathname;
    const year = Number(new URL(route.request().url()).searchParams.get('year'));
    if (p.endsWith('/identity/workspaces')) return route.fulfill({ json: { email: 'thu.phuong@example.com', workspaces: [
      { orgId: '11111111-1111-4111-8111-111111111111', orgName: 'THL Consulting', role: 'OWNER', permissions: ['IAM:MANAGE'], companies: { [mst]: can } }] } });
    if (p.endsWith('/overview')) return route.fulfill({ json: { taxCode: mst, companyName: 'Công ty TNHH Test TP', year, focusMonth: thang, months: Array.from({ length: 12 }, (_, i) => month(i + 1)) } });
    if (p.endsWith('/schedules')) return route.fulfill({ json: broken ? [schedule] : [] });
    return route.fulfill({ json: [] });
  });
  await page.addInitScript(() => { for (const h of ['', 'home.']) localStorage.setItem(`thl.tour.${h}hidden.thu.phuong@example.com`, '1'); });
  await page.goto(`http://127.0.0.1:${app.address().port}/`);
  await page.locator('app-month-home .tasks').waitFor();
  return page;
};
const shot = async (page, name) => process.env.SHOTS && (async () => {
  await page.mouse.move(5, 5);
  await page.locator('app-month-home .head').evaluate(e => e.scrollIntoView({ block: 'end' }));
  await page.screenshot({ path: path.join(process.env.SHOTS, name + '.png') });
})();
const go = (page, m) => page.getByRole('button', { name: 'Xem tháng ' + m, exact: true }).click();
/** Không cuộn ngang cả trang, chữ và nút không tràn khỏi thẻ. */
const fits = async (page, name) => assert.deepEqual(await page.evaluate(() => {
  const bad = document.documentElement.scrollWidth > innerWidth ? ['cả trang'] : [];
  for (const box of document.querySelectorAll('app-month-home .tasks, app-month-home .drop, app-month-home .out, app-login-alert .bar, header')) {
    const b = box.getBoundingClientRect();
    for (const e of box.querySelectorAll('h2, h3, p, button, li, app-home-art')) {
      const r = e.getBoundingClientRect();
      if (r.width && (r.left < b.left - 1 || r.right > b.right + 1 || r.top < b.top - 1 || r.bottom > b.bottom + 1)) bad.push(e.textContent.trim().slice(0, 40) || e.tagName);
    }
  }
  for (const row of document.querySelectorAll('app-month-home tbody tr')) {
    const chips = [...row.querySelectorAll('.chip')].map(e => e.getBoundingClientRect());
    if (chips.some((c, i) => i && c.left < chips[i - 1].right)) bad.push('ô đè nhau: ' + row.textContent.trim().slice(0, 30));
  }
  const table = document.querySelector('app-month-home .grid table')!.parentElement!;
  if (innerWidth >= 1366 && table.scrollWidth > table.clientWidth + 1) bad.push('bảng năm phải cuộn ngang');
  return bad;
}), [], name);

try {
  const SIZES = [[1920, 1000], [1440, 900], [1366, 768], [1024, 768], [768, 1024], [390, 844]];
  await Promise.all(SIZES.map(async ([width, height]) => {
    const page = await open({ width, height }, { broken: true });
    for (const m of [2, 7, 11, 12, 3, 4, 6]) {
      await go(page, m);
      await page.getByRole('heading', { name: `Tổng quan tháng ${m}/` }).waitFor();
      await fits(page, `${width} tháng ${m}`);
      if ([2, 11, 12].includes(m) || (width === 1440)) await shot(page, `${width}-t${m}`);
    }
    if (width >= 1366) {
      const [a, b] = await Promise.all(['.tasks', '.drop'].map(s => page.locator('app-month-home ' + s).boundingBox()));
      assert.ok(Math.abs(a.height - b.height) < 1 && Math.abs(a.width / (a.width + b.width) - .56) < .02, 'Two equal cards, 56/44');
    }
    await page.close();
  }));
  console.log('PASS mọi cỡ màn hình không tràn');

  const page = await open({ width: 1440, height: 900 });
  const tasks = page.locator('app-month-home .tasks');
  const has = async (...texts) => { for (const t of texts) await tasks.getByText(t).first().waitFor({ timeout: 5000 }); };
  await has('Còn 1 việc cần làm', 'Gửi sao kê MB Bank', '•••• 8888');
  await tasks.getByRole('button', { name: 'Chọn file sao kê' }).waitFor();
  await go(page, 8); await tasks.getByRole('heading', { name: 'Gửi sao kê ngân hàng', exact: true }).waitFor();
  assert.ok(!(await tasks.innerText()).includes('••••'), 'No account is shown when the web does not know one');
  await go(page, 7); await has('Còn 6 việc cần làm', 'Gửi sao kê Vietcombank', '•••• 3333', 'Gửi sao kê BIDV', 'Đã có 1/5 tài khoản', 'Làm rõ 16 khoản thu, chi');
  assert.equal(await tasks.locator('.task').count(), 6);
  await go(page, 3); await has('Đã hoàn thành hồ sơ tháng 3'); await tasks.getByRole('button', { name: 'Tải file nhập MISA' }).waitFor();
  await go(page, 4); await has('Hệ thống đang xử lý', 'chưa đủ');
  assert.ok(!/%/.test(await tasks.innerText()), 'No invented percentage');
  await go(page, 5); await has('Đang chờ kế toán duyệt', 'đã nhận đủ hồ sơ');
  await go(page, 6); await has('Đang chờ kế toán duyệt', 'chờ kế toán trưởng duyệt');
  assert.ok(!(await tasks.innerText()).includes('nhận đủ'), 'A closed month with missing papers must not claim to be complete');
  await go(page, 12); await has('Tháng 12 chưa kết thúc');
  await tasks.getByRole('button', { name: 'Xem việc còn thiếu tháng 11' }).click();
  await has('Gửi sao kê MB Bank');
  console.log('PASS sáu trạng thái của thẻ việc');

  const year = new Date().getFullYear();
  const picker = page.locator('app-month-picker');
  await picker.getByRole('button', { name: /^Đổi tháng/ }).click();
  await shot(page, 'chon-thang');
  await picker.getByRole('button', { name: 'Năm trước' }).click();
  await picker.getByRole('button', { name: 'Tháng 2', exact: true }).click();
  await page.getByRole('heading', { name: `Tổng quan tháng 2/${year - 1}` }).waitFor();
  await page.waitForTimeout(400);
  await page.getByRole('heading', { name: `Tổng quan tháng 2/${year - 1}` }).waitFor();
  assert.equal(await page.locator('.grid select').evaluate(e => e.selectedOptions[0].text), String(year - 1));
  assert.equal(await page.getByRole('button', { name: 'Xem tháng 2', exact: true }).getAttribute('aria-pressed'), 'true');
  await picker.getByRole('button', { name: /^Đổi tháng/ }).click();
  await page.keyboard.press('Escape');
  await picker.getByRole('dialog').waitFor({ state: 'hidden' });
  console.log('PASS chọn tháng và năm');

  await page.evaluate(() => {
    const d = new DataTransfer(); d.items.add(new File(['x'], 'a.xlsx'));
    document.querySelector('app-month-home .drop').dispatchEvent(new DragEvent('dragover', { bubbles: true, cancelable: true, dataTransfer: d }));
  });
  await page.getByText('Thả ra để gửi').waitFor();
  await shot(page, 'keo-file');
  await page.getByRole('button', { name: 'Tài khoản', exact: true }).click();
  for (const name of ['Phản hồi', 'Đăng xuất']) await page.getByRole('button', { name }).waitFor();
  await page.locator('.hd-extra').getByText('Chủ công ty').waitFor();
  await shot(page, 'tai-khoan');
  assert.equal(await page.locator('app-login-alert').count(), 0);

  const viewer = await open({ width: 1440, height: 900 }, { can: ['EINVOICE:VIEW', 'ETAX:VIEW', 'GNT:VIEW'], thang: 2, broken: true });
  assert.equal(await viewer.locator('app-month-home .drop, app-month-home .tasks button').count(), 0, 'View-only users get no upload or answer buttons');
  await shot(viewer, 'chi-xem');
  console.log('PASS kéo thả, menu tài khoản, người chỉ xem');
  assert.deepEqual(errors, []);
} finally { await browser.close(); app.close(); }
