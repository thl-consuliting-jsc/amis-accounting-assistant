import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { chromium } from 'playwright-core';
import { many, reply, workspace } from './mock-api.ts';

// Chạy sau `npm run build`: mọi màn hình phải dùng được ở mọi cỡ, từ điện thoại nhỏ đến màn hình lớn.
// Chỉ xem lỗi của vài màn: ONLY=BANK,STEP5. Xem hết lỗi thay vì dừng: AUDIT=1.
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

const sidebar = (page, name) => page.locator('.ws-sidebar .sb-item').filter({ hasText: name }).click();
const panel = (tag, name) => page => page.locator(tag).getByRole('button', { name }).first().click();
// Mỗi màn: tên, cách mở, rồi các tab con.
const screens = [
  ['TONG_QUAN', p => p.locator('app-month-home h1').waitFor(), [['khoan-tien', p => p.getByRole('button', { name: 'Trả lời', exact: true }).first().click()]]],
  ['HOA_DON', p => sidebar(p, 'Hóa đơn điện tử'), [
    ['mua-vao', panel('app-etax-workspace', /Mua vào/)], ['ncc', panel('app-etax-workspace', /nhà cung cấp/)]]],
  ['TO_KHAI', p => sidebar(p, 'Tờ khai, giấy nộp tiền'), []],
  ['BANK', p => sidebar(p, 'Sao kê ngân hàng'), [['giao-dich', panel('app-bank-statements-panel', /Sổ chi tiết/)], ['tai-len', panel('app-bank-statements-panel', /Tải sao kê lên/)]]],
  ['LUONG', p => sidebar(p, 'Bảng lương, BHXH'), []],
  ['HOP_DONG', p => sidebar(p, 'Hợp đồng, NT, QT'), [['doc', panel('app-cflow-contracts-panel', /^Đọc 04/)], ['duyet', panel('app-cflow-contracts-panel', /^\s*Hợp đồng \(/)], ['lai-lo', panel('app-cflow-contracts-panel', /Doanh thu/)]]],
  ['STEP5', p => sidebar(p, 'Phân loại & hạch toán'), [
    ['sua', p => p.locator('app-step5-panel tbody').first().getByRole('button', { name: 'Sửa' }).first().click()],
    ['doi-chieu', panel('app-step5-panel', /Kiểm tra đối chiếu/)], ['duyet', panel('app-step5-panel', /Phê duyệt KTT/)], ['xuat', panel('app-step5-panel', /Xuất AMIS/)]]],
  ['DU_LIEU_NEN', p => sidebar(p, 'Dữ liệu nền'), [
    ['doi-tuong', panel('app-master-data-panel', /^Đối tượng/)], ['cong-trinh', panel('app-master-data-panel', /^Công trình/)],
    ['quy-tac', async p => { await panel('app-master-data-panel', /^Quy tắc/)(p); await panel('app-master-data-panel', /^Sửa quy tắc/)(p); }]]],
  ['LICH', p => sidebar(p, 'Lịch đồng bộ'), [['lich-su', panel('app-etax-workspace', /Lịch sử đồng bộ/)]]],
  ['TONG_QUAN_DL', p => p.locator('.ws-sidebar .sb-item[title="Tổng quan"]').click(), [['12-thang', panel('app-etax-workspace', /Chi tiết 12 tháng/)]]],
  ['HOP_THOAI', async p => { await p.getByRole('button', { name: 'Tài khoản', exact: true }).click(); await p.getByRole('button', { name: 'Phản hồi' }).click(); }, [
    ['tro-ly', async p => { await p.keyboard.press('Escape'); await p.reload(); await p.locator('.ai-fab').click(); }],
    ['huong-dan', async p => { await p.reload(); await p.getByRole('button', { name: 'Hướng dẫn', exact: true }).click(); }]]],
  ['DRIVE', p => sidebar(p, 'Kho Google Drive'), []],
  ['QUAN_TRI', p => sidebar(p, 'Quản trị tài khoản'), [
    ['thanh-vien', panel('app-iam-admin', /Thành viên/)], ['cong-ty', panel('app-iam-admin', /Công ty|MST/)], ['nhom', panel('app-iam-admin', /Nhóm/)], ['kho', panel('app-iam-admin', /Kho/)], ['nhat-ky', panel('app-iam-admin', /Nhật ký/)]]],
];
const sizes = [[320, 568], [360, 740], [390, 844], [844, 390], [600, 960], [768, 1024], [1024, 768], [1280, 720], [1366, 768], [1920, 1080], [2560, 1440]];

// Chạy trong trang: tìm chỗ người dùng không thể với tới.
const inspect = () => {
  const out = [], W = innerWidth, H = innerHeight;
  const name = e => (e.getAttribute('aria-label') || e.innerText || e.getAttribute('placeholder') || e.title || e.className || e.tagName).toString().trim().replace(/\s+/g, ' ').slice(0, 40);
  const shown = e => e.checkVisibility({ visibilityProperty: true, opacityProperty: true }) && e.getBoundingClientRect().width > 0;
  if (document.documentElement.scrollWidth > W + 1) out.push('trang tràn ngang ' + document.documentElement.scrollWidth);
  for (const e of document.querySelectorAll('.ws-main, app-etax-workspace, .suite'))
    if (shown(e) && e.scrollWidth > e.clientWidth + 1) out.push(`vùng chính tràn ngang ${e.scrollWidth}/${e.clientWidth} (${e.className || e.tagName})`);
  const head = document.querySelector('.ws-body') && document.querySelector('header');
  if (head && W >= 345 && head.getBoundingClientRect().height > 72) out.push('đầu trang rớt xuống hàng hai');
  const main = document.querySelector('.ws-main');
  if (main) {
    const seen = Math.min(H, main.getBoundingClientRect().bottom) - Math.max(0, main.getBoundingClientRect().top);
    if (seen < H * 0.55) out.push(`vùng làm việc chỉ còn ${Math.round(seen)}/${H}px`);
  }
  for (const e of document.querySelectorAll('button, a[href], input:not([type=hidden]):not([type=file]), select, textarea, [role=button], h1, h2, h3')) {
    if (!shown(e)) continue;
    let r = e.getBoundingClientRect(), scroll = false;
    for (let a = e.parentElement; a; a = a.parentElement) {
      const s = getComputedStyle(a), b = a.getBoundingClientRect();
      if (/auto|scroll/.test(s.overflowX) && a.scrollWidth > a.clientWidth) { scroll = true; break; }
      if (/hidden|clip/.test(s.overflowX) && (r.left < b.left - 2 || r.right > b.right + 2)) { out.push('bị cắt: ' + name(e)); scroll = true; break; }
      if (s.position === 'fixed') break;
    }
    if (!scroll && (r.left < -2 || r.right > W + 2)) out.push('ngoài màn hình: ' + name(e));
    if (e.matches('button') && r.width < 24 && e.innerText.trim().length > 2) out.push('nút bị bóp: ' + name(e));
    if (e.matches('input:not([type=checkbox]):not([type=radio]), select') && r.width < 44) out.push('ô nhập bị bóp: ' + name(e));
  }
  // Chữ trong nút và tiêu đề không được tràn ra ngoài khung của nó.
  for (const e of document.querySelectorAll('button, h1, h2, h3, .badge, .pill, strong'))
    if (shown(e) && e.scrollWidth > e.clientWidth + 3 && e.clientWidth > 0 && getComputedStyle(e).overflowX === 'visible' && getComputedStyle(e).display !== 'inline') out.push('chữ tràn khung: ' + name(e));
  return [...new Set(out)];
};

// UX=1: đo thêm chữ dưới 12px và chữ có độ tương phản dưới 4,5:1 (chữ lớn 3:1) ở cỡ 1366.
const legible = () => {
  const rgb = c => { const m = c.match(/[\d.]+/g)?.map(Number) ?? [0, 0, 0, 0]; return [m[0], m[1], m[2], m[3] ?? 1]; };
  const over = (a, b) => [0, 1, 2].map(i => a[i] * a[3] + b[i] * (1 - a[3])).concat(1);
  const lum = c => { const v = c.slice(0, 3).map(x => x / 255).map(x => x <= .03928 ? x / 12.92 : ((x + .055) / 1.055) ** 2.4); return .2126 * v[0] + .7152 * v[1] + .0722 * v[2]; };
  const out = [];
  for (const e of document.querySelectorAll('body *')) {
    const text = [...e.childNodes].filter(n => n.nodeType === 3).map(n => n.data.trim()).join('');
    if (!text || !/[\p{L}\d]/u.test(text) || e.closest('svg, :disabled, [aria-disabled=true]') || !e.checkVisibility({ visibilityProperty: true, opacityProperty: true })) continue;
    const s = getComputedStyle(e), size = parseFloat(s.fontSize), layers = [];
    let image = false;
    for (let a = e; a; a = a.parentElement) { const b = getComputedStyle(a); if (b.backgroundImage !== 'none') { image = true; break; } const c = rgb(b.backgroundColor); if (c[3]) layers.push(c); if (c[3] === 1) break; }
    const where = `${e.tagName.toLowerCase()}.${(e.getAttribute('class') || '').split(' ')[0]} "${text.slice(0, 24)}"`;
    if (size < 12) out.push(`chữ ${size}px: ${where}`);
    if (image) continue; // nền ảnh, nền chuyển màu: phải xem bằng mắt
    const back = layers.reverse().reduce((b, c) => over(c, b), [255, 255, 255, 1]), a = lum(over(rgb(s.color), back)), b = lum(back);
    const ratio = (Math.max(a, b) + .05) / (Math.min(a, b) + .05), large = size >= 24 || (size >= 18.66 && +s.fontWeight >= 700);
    if (ratio < (large ? 3 : 4.5)) out.push(`tương phản ${ratio.toFixed(2)}: ${s.color} ${where}`);
  }
  return [...new Set(out)];
};

const problems = [];
const only = process.env.ONLY?.split(',');
const open = async signedIn => {
  const page = await browser.newPage({ viewport: { width: 1366, height: 768 } });
  page.setDefaultTimeout(6000);
  page.on('pageerror', e => problems.push('lỗi trang: ' + e.message));
  await page.route('**/api/**', route => {
    const p = decodeURIComponent(new URL(route.request().url()).pathname);
    if (p.endsWith('/identity/workspaces')) return route.fulfill(signedIn ? { json: { email: 'test.nhan.vien@example.com', workspaces: [workspace] } } : { status: 401, json: {} });
    return route.fulfill({ json: reply(p) });
  });
  await page.addInitScript(() => { if (top !== self) return; for (const k of ['thl.tour.hidden.test.nhan.vien@example.com', 'thl.tour.home.hidden.test.nhan.vien@example.com']) localStorage.setItem(k, '1'); });
  await page.goto(`http://127.0.0.1:${app.address().port}/${signedIn ? '' : 'login'}`);
  return page;
};
const measure = async (page, label) => {
  for (const [width, height] of sizes) {
    await page.setViewportSize({ width, height });
    await page.waitForTimeout(width === 320 || label.endsWith('huong-dan') ? 450 : 60);
    for (const p of await page.evaluate(inspect)) problems.push(`${label} @${width}x${height}: ${p}`);
    if (process.env.UX && width === 1366) for (const p of await page.evaluate(legible)) problems.push(`${label} @${width}x${height}: ${p}`);
    if (process.env.SHOTS && [360, 768, 844, 1024, 1366, 2560].includes(width)) await page.screenshot({ path: path.join(process.env.SHOTS, `r-${label}-${width}.png`) });
  }
  await page.setViewportSize({ width: 1366, height: 768 });
};
// Màn hẹp: mọi mục phải mở được từ nút ☰ và nút ⋯.
const menus = async () => {
  const page = await open(true);
  await page.setViewportSize({ width: 360, height: 740 });
  const nav = page.locator('.ws-sidebar');
  assert.equal(await nav.isVisible(), false, 'The menu must not cover the page until it is opened');
  await page.getByRole('button', { name: /thanh điều hướng/ }).first().click();
  await nav.getByRole('button', { name: 'Dữ liệu nền' }).click();
  await page.locator('app-master-data-panel').waitFor();
  await nav.waitFor({ state: 'hidden' });
  await page.locator('.sidebar-toggle-btn').click();
  await page.waitForTimeout(250);
  if (process.env.SHOTS) await page.screenshot({ path: path.join(process.env.SHOTS, 'r-MENU-360.png') });
  await page.keyboard.press('Escape');
  await nav.waitFor({ state: 'hidden' });
  await page.getByRole('button', { name: 'Tài khoản', exact: true }).click();
  await page.getByRole('button', { name: 'Đăng xuất' }).waitFor();
  if (process.env.SHOTS) await page.screenshot({ path: path.join(process.env.SHOTS, 'r-MENU2-360.png') });
  await page.getByRole('button', { name: 'Phản hồi' }).click();
  await page.locator('.fb-modal').waitFor();
  await page.getByRole('button', { name: 'Đăng xuất' }).waitFor({ state: 'hidden' });
  await page.close();
  console.log('PASS ngăn kéo điều hướng và menu phụ trên điện thoại');
};
try {
  const run = async ([label, enter, tabs]) => {
    const page = await open(true);
    try {
      await page.locator('.ws-sidebar').waitFor();
      await enter(page);
      await page.waitForTimeout(700);
      await measure(page, label);
      for (const [tab, click] of tabs) {
        await click(page).then(() => page.waitForTimeout(200)).then(() => measure(page, label + '-' + tab)).catch(e => problems.push(`${label}-${tab}: không mở được: ${e.message.split('\n')[0]}`));
      }
    } catch (e) { problems.push(`${label}: ${e.message.split('\n')[0]}`); }
    await page.close();
  };
  const queue = screens.filter(s => !only || only.includes(s[0]));
  await Promise.all(many(4, async () => { for (let s; (s = queue.shift());) await run(s); }));
  if (!only || only.includes('MENU')) await menus();
  if (!only) { const page = await open(false); await page.waitForTimeout(500); await measure(page, 'DANG_NHAP'); await page.close(); }
  for (const p of problems) console.log('LỖI', p);
  if (!process.env.AUDIT) assert.equal(problems.length, 0, 'Mọi màn hình phải dùng được ở mọi cỡ');
  console.log(`${problems.length ? 'XONG' : 'PASS'} ${sizes.length} cỡ màn hình, ${problems.length} lỗi`);
} finally {
  await browser.close();
  await new Promise(resolve => app.close(resolve));
}
