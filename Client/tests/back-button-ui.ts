import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { chromium } from 'playwright-core';
import { reply, workspace } from './mock-api.ts';

// Chạy sau `npm run build`: Back, Tiến, F5 phải giữ đúng màn, tab, tháng, công ty; đang gõ dở hoặc đang chạy thì hỏi.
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
const [first, second] = ['0123456789', '0987654321'];
const twoCompanies = { ...workspace, companies: { [first]: workspace.companies[first], [second]: workspace.companies[first] } };
const base = `http://127.0.0.1:${app.address().port}/`;
const errors = [];

const open = async (url = '', space = twoCompanies) => {
  const context = await browser.newContext({ viewport: { width: 1440, height: 900 } });
  const page = await context.newPage();
  page.setDefaultTimeout(8000);
  page.on('pageerror', e => errors.push(e.message));
  let release;
  await page.route('**/api/**', async route => {
    const p = decodeURIComponent(new URL(route.request().url()).pathname);
    if (p.endsWith('/identity/workspaces')) return route.fulfill({ json: { email: 'test@example.com', workspaces: [space] } });
    if (p.endsWith('/step5/run')) { await new Promise(r => { release = r; }); return route.fulfill({ json: {} }).catch(() => {}); }
    return route.fulfill({ json: reply(p.replaceAll(second, first)) });
  });
  await page.addInitScript(() => { if (location.protocol !== 'http:') return; for (const k of ['thl.tour.hidden.test@example.com', 'thl.tour.home.hidden.test@example.com']) localStorage.setItem(k, '1'); });
  await page.goto('about:blank');
  await page.goto(base + url);
  const query = () => Object.fromEntries(new URL(page.url()).searchParams);
  return {
    page, query, release: () => release?.(),
    nav: name => page.locator('.ws-sidebar').getByRole('button', { name, exact: true }).click(),
    at: async want => {
      await page.waitForFunction(w => { const q = new URLSearchParams(location.search); return Object.entries(w).every(([k, v]) => (q.get(k) ?? '') === v); }, want)
        .catch(() => assert.deepEqual(query(), want));
    },
    back: () => page.evaluate(() => history.back()), forward: () => page.evaluate(() => history.forward())
  };
};
const step5 = p => p.locator('app-step5-panel'), home = p => p.locator('app-month-home');
const activeTab = (panel, name) => panel.locator('button.active', { hasText: name }).first().waitFor();

const walk = async () => {
  const t = await open(), { page } = t;
  await home(page).locator('h1').waitFor();
  await t.at({ view: 'home', month: '4' });
  await t.nav('Hóa đơn điện tử');
  await t.at({ view: 'invoices' });
  await page.getByRole('button', { name: 'Mua vào', exact: true }).first().click();
  await t.at({ view: 'invoices', tab: 'PURCHASE' });
  await t.nav('Phân loại & hạch toán');
  await step5(page).waitFor();
  await step5(page).getByLabel('Năm', { exact: true }).selectOption({ index: 1 });
  const year = await step5(page).getByLabel('Năm', { exact: true }).inputValue();
  await step5(page).getByRole('button', { name: /Phê duyệt KTT/ }).click();
  await t.at({ view: 'journal-entries', tab: 'GATE3' });
  assert.ok(!page.url().includes(first) && !page.url().includes(second), 'The tax code must not be on the address');
  const steps = await page.evaluate(() => history.length);

  await t.back();
  await activeTab(step5(page), 'Phân loại & Hạch toán');
  await t.back();
  await t.at({ view: 'journal-entries', tab: '' });
  assert.notEqual(await step5(page).getByLabel('Năm', { exact: true }).inputValue(), year, 'Back must undo the year change');
  await t.back();
  await t.at({ view: 'invoices', tab: 'PURCHASE' });
  await activeTab(page.locator('app-etax-workspace'), 'Mua vào');
  await t.back();
  await activeTab(page.locator('app-etax-workspace'), 'Bán ra');
  await t.back();
  await home(page).locator('h1').waitFor();
  assert.equal(await page.locator('.ws-sidebar .sb-item.active').innerText(), 'Tổng quan');
  for (let i = 0; i < 5; i++) { await t.forward(); await page.waitForTimeout(250); }
  await activeTab(step5(page), 'Phê duyệt KTT');
  assert.equal(await step5(page).getByLabel('Năm', { exact: true }).inputValue(), year);
  assert.equal(await page.evaluate(() => history.length), steps, 'Going back and forward must not add steps');

  await page.reload();
  await activeTab(step5(page), 'Phê duyệt KTT');
  assert.equal(await step5(page).getByLabel('Năm', { exact: true }).inputValue(), year, 'F5 keeps the period');
  await t.back();
  await activeTab(step5(page), 'Phân loại & Hạch toán');
  console.log('PASS Back, Tiến, F5 giữ màn, tab, kỳ');
  await page.context().close();
};

const everyScreen = async () => {
  const t = await open(), { page } = t;
  await home(page).locator('h1').waitFor();
  const list = [
    ['Tờ khai, giấy nộp tiền', 'tax-returns', 'app-etax-workspace'], ['Sao kê ngân hàng', 'bank-statements', 'app-bank-statements-panel'],
    ['Bảng lương, BHXH', 'payroll', 'app-step-documents-panel'], ['Hợp đồng, NT, QT', 'contracts', 'app-cflow-contracts-panel'],
    ['Dữ liệu nền', 'master-data', 'app-master-data-panel'], ['Lịch đồng bộ', 'sync-schedules', 'app-etax-workspace'], ['Tổng quan', 'summary', 'app-etax-workspace'],
    ['Kho Google Drive', 'drive', 'app-drive-panel'], ['Quản trị tài khoản', 'admin', 'app-iam-admin']
  ];
  for (const [name, man, tag] of list) { await t.nav(name); await t.at({ view: man }); await page.locator(tag).first().waitFor(); await page.waitForTimeout(150); }
  for (const [name, man, tag] of [...list].reverse()) {
    await t.at({ view: man });
    await page.locator(tag).first().waitFor();
    assert.equal(await page.locator('.ws-sidebar .sb-item.active').innerText(), name);
    await page.reload();
    await page.locator(tag).first().waitFor();
    assert.equal(await page.locator('.ws-sidebar .sb-item.active').innerText(), name, 'F5 on ' + man);
    await t.at({ view: man });
    await t.back();
  }
  await home(page).locator('h1').waitFor();
  console.log('PASS mọi màn trên thanh bên');
  await page.context().close();
};

const tabs = async () => {
  const t = await open(), { page } = t;
  await home(page).locator('h1').waitFor();
  const cases = [
    ['Sao kê ngân hàng', 'app-bank-statements-panel', /Sổ chi tiết/, { tab: 'LEDGER' }],
    ['Hợp đồng, NT, QT', 'app-cflow-contracts-panel', /^\s*Hợp đồng/, { section: 'CONTRACTS' }],
    ['Bảng lương, BHXH', 'app-step-documents-panel', /Tải|Gửi/, { tab: 'UPLOAD' }],
    ['Dữ liệu nền', 'app-master-data-panel', /^\s*Công trình/, { tab: 'A3' }],
    ['Quản trị tài khoản', 'app-iam-admin', /Nhóm nhân sự/, { tab: 'teams' }]
  ];
  for (const [name, tag, tab, want] of cases) {
    await t.nav(name);
    const button = page.locator(tag).getByRole('button', { name: tab }).first();
    await button.click();
    await t.at(want);
    await page.reload();
    await page.locator(tag).waitFor();
    await page.locator(tag).locator('button.active', { hasText: tab }).first().waitFor();
    await t.back();
    await t.at({ [Object.keys(want)[0]]: '' });
    await page.locator(tag).locator('button.active', { hasText: tab }).first().waitFor({ state: 'detached' });
  }
  console.log('PASS tab trong từng màn, kể cả sau F5');
  await page.context().close();
};

const companies = async () => {
  const t = await open(), { page } = t;
  await home(page).locator('h1').waitFor();
  await t.nav('Phân loại & hạch toán');
  await step5(page).waitFor();
  const pick = async code => { await page.locator('.mst-picker button').first().click(); await page.locator('.mst-picker').getByText(code).last().click(); };
  await pick(second);
  await step5(page).getByRole('region', { name: 'MST ' + second }).waitFor();
  await page.reload();
  await step5(page).getByRole('region', { name: 'MST ' + second }).waitFor();
  await t.back();
  await step5(page).getByRole('region', { name: 'MST ' + first }).waitFor();
  await t.forward();
  await step5(page).getByRole('region', { name: 'MST ' + second }).waitFor();
  console.log('PASS Back, Tiến, F5 đúng công ty');
  await page.context().close();
};

const drafts = async () => {
  const t = await open(), { page } = t;
  const ask = page.getByRole('dialog', { name: 'Bạn đang nhập dở' });
  await home(page).locator('h1').waitFor();
  await t.nav('Phân loại & hạch toán');
  await step5(page).getByRole('button', { name: /^Sửa định khoản/ }).first().click();
  const debit = step5(page).getByLabel('TK Nợ');
  await debit.fill('6423');
  await t.back();
  await ask.waitFor();
  if (process.env.SHOTS) await page.screenshot({ path: path.join(process.env.SHOTS, 'back-dang-go.png') });
  await ask.getByRole('button', { name: 'Ở lại trang này' }).click();
  await t.at({ view: 'journal-entries' });
  assert.equal(await debit.inputValue(), '6423', 'Staying keeps what was typed');
  await t.nav('Dữ liệu nền');
  await ask.getByRole('button', { name: 'Ở lại trang này' }).click();
  assert.equal(await debit.inputValue(), '6423');
  await t.back();
  await ask.waitFor();
  await t.forward();
  await ask.waitFor({ state: 'detached' });
  await t.back();
  await ask.getByRole('button', { name: 'Bỏ phần đang nhập' }).click();
  await home(page).locator('h1').waitFor();
  await t.at({ view: 'home' });

  await t.nav('Phân loại & hạch toán');
  await step5(page).getByPlaceholder(/^Tìm số CT/).fill('abc');
  await t.back();
  await home(page).locator('h1').waitFor();
  assert.equal(await ask.count(), 0, 'Search boxes are not drafts');

  await t.nav('Dữ liệu nền');
  const master = page.locator('app-master-data-panel');
  await master.getByRole('button', { name: /Thêm đối tượng/ }).click();
  await master.getByLabel(/Tên đối tượng/).fill('Công ty thử');
  await master.getByRole('button', { name: /^Lưu/ }).click();
  await page.waitForTimeout(500);
  await t.back();
  await home(page).locator('h1').waitFor();
  assert.equal(await ask.count(), 0, 'Saved input must not be asked about');
  console.log('PASS đang gõ dở thì hỏi, tìm kiếm và đã lưu thì không');
  await page.context().close();
};

const running = async () => {
  const t = await open(), { page } = t;
  const ask = page.getByRole('dialog', { name: 'Còn việc đang chạy dở' });
  await home(page).locator('h1').waitFor();
  await t.nav('Phân loại & hạch toán');
  await step5(page).getByRole('button', { name: /Chạy phân loại/ }).first().click();
  await page.waitForTimeout(900);
  await t.back();
  await ask.getByRole('button', { name: 'Ở lại trang này' }).click();
  await t.at({ view: 'journal-entries' });
  assert.equal(await step5(page).count(), 1);
  const typing = page.getByRole('dialog', { name: 'Bạn đang nhập dở' });
  await step5(page).getByRole('button', { name: /^Sửa định khoản/ }).first().click();
  await step5(page).getByLabel('TK Nợ').fill('6423');
  await t.back();
  await typing.getByRole('button', { name: 'Bỏ phần đang nhập' }).click();
  await ask.getByRole('button', { name: 'Ở lại trang này' }).click();
  await t.at({ view: 'journal-entries' });
  await t.back();
  await typing.getByRole('button', { name: 'Bỏ phần đang nhập' }).click();
  await ask.getByRole('button', { name: 'Chạy nền và chuyển' }).click();
  await home(page).locator('h1').waitFor();
  await page.locator('.upl-dock').waitFor();
  t.release();
  console.log('PASS đang chạy thì hỏi, chạy nền được');
  await page.context().close();
};

const links = async () => {
  let t = await open('admin/iam?tab=teams');
  await activeTab(t.page.locator('app-iam-admin'), 'Nhóm nhân sự');
  await t.at({ view: 'admin', tab: 'teams' });
  await t.page.context().close();
  t = await open('admin/iam?drive=linked');
  await activeTab(t.page.locator('app-iam-admin'), 'Kho Google Drive');
  await t.page.context().close();
  t = await open('etax');
  await home(t.page).locator('h1').waitFor();
  await t.page.context().close();
  t = await open('?view=admin', { ...twoCompanies, role: 'ACCOUNTANT', permissions: [] });
  await home(t.page).locator('h1').waitFor();
  assert.equal(await t.page.locator('app-iam-admin').count(), 0, 'No permission, no screen');
  await t.page.context().close();
  t = await open('?man=phan-loai&tab=GATE3&thang=4&nam=2026');
  await activeTab(step5(t.page), 'Phê duyệt KTT');
  await t.at({ view: 'journal-entries', man: '', month: '4', year: '2026', thang: '' });
  await t.page.context().close();
  t = await open('?view=linh-tinh&month=99&tab=x');
  await home(t.page).locator('h1').waitFor();
  await t.page.context().close();
  console.log('PASS đường dẫn cũ, đường dẫn sai, không có quyền');
};

const homeMonth = async () => {
  const t = await open(), { page } = t;
  await home(page).locator('h1').waitFor();
  await home(page).getByRole('button', { name: 'Xem tháng 2' }).click();
  await t.at({ view: 'home', month: '2' });
  const cell = home(page).locator('tbody tr').filter({ hasText: 'Sao kê' }).locator('.cell').nth(2);
  await cell.click();
  await page.locator('app-bank-statements-panel').waitFor();
  await t.back();
  await t.at({ view: 'home', month: '3' });
  await page.reload();
  await home(page).getByRole('heading', { name: /tháng 3\// }).first().waitFor();
  console.log('PASS tháng ở Màn hình tổng quan');
  await page.context().close();
};

try {
  const all = { walk, everyScreen, tabs, companies, drafts, running, links, homeMonth };
  const names = process.env.ONLY?.split(',') ?? Object.keys(all);
  const results = await Promise.allSettled(names.slice(0, 4).map(n => all[n]()));
  results.push(...await Promise.allSettled(names.slice(4).map(n => all[n]())));
  results.forEach((r, i) => { if (r.status === 'rejected') console.log(`LỖI ${names[i]}: ${r.reason.stack.split('\n').filter(l => !l.includes('node_modules')).slice(0, 12).join('\n')}`); });
  assert.deepEqual(errors, []);
  assert.ok(results.every(r => r.status === 'fulfilled'), 'Có phần chưa đạt');
} finally {
  await browser.close();
  await new Promise(resolve => app.close(resolve));
}
