import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { chromium } from 'playwright-core';

// Chạy sau `npm run build`: trợ lý chỉ đúng màn hình, nhận là chưa biết khi chưa biết, và hướng dẫn khớp màn hình đang mở.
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
const guide = JSON.parse(fs.readFileSync('../Server/Services/Assistant/help-topics.json', 'utf8'));
const title = id => guide.find(t => t.id === id).question;
const reply = id => { const t = guide.find(x => x.id === id); return { answer: t.answer, mode: 'kb', section: t.section, suggestions: t.next.map(title) }; };
const state = { asks: [], fail: false };
const shot = async (page, name) => { if (process.env.SHOTS) await page.screenshot({ path: path.join(process.env.SHOTS, name + '.png') }); };

try {
  const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  const rights = ['DRIVE:READ', 'DRIVE:WRITE', 'EINVOICE:VIEW', 'ETAX:VIEW', 'GNT:VIEW'];
  const workspace = { orgId: '11111111-1111-4111-8111-111111111111', orgName: 'Công ty mẫu', role: 'ACCOUNTANT', permissions: [], companies: { [mst]: rights } };
  const cell = (status, text) => ({ status, text, detail: '' });
  const month = m => ({ month: m, ended: true, approvalStatus: 'DRAFT', cells: { INVOICE: cell('OK', '✓'), TAX: cell('OK', '✓'), BANK: cell('TODO', '!'), PAYROLL: cell('OK', '✓'), CONTRACT: cell('OK', '✓'), CLASSIFY: cell('WAIT', '…'), AMIS: cell('NONE', '–') }, tasks: [{ row: 'BANK', title: 'Gửi sao kê tháng ' + m, detail: 'Chưa có sao kê.', action: 'UPLOAD', canSkip: true }] });
  await page.route('**/api/**', async route => {
    const req = route.request();
    const p = new URL(req.url()).pathname;
    if (p.endsWith('/identity/workspaces')) return route.fulfill({ json: { email: 'test@example.com', workspaces: [workspace] } });
    if (p.endsWith('/overview') && p.includes('/accounting-flow/')) return route.fulfill({ json: { taxCode: mst, companyName: 'Công ty mẫu', year: 2026, focusMonth: 4, months: Array.from({ length: 12 }, (_, i) => month(i + 1)) } });
    if (p.endsWith('/assistant/topics')) return route.fulfill({ json: guide.map(t => ({ group: t.group, question: t.question, answer: t.answer, section: t.section, suggestions: t.next.map(title) })) });
    if (p.endsWith('/assistant/ask')) {
      const body = req.postDataJSON();
      state.asks.push(body);
      if (state.fail) return route.fulfill({ status: 500, json: {} });
      if (/hợp đồng/.test(body.question)) return route.fulfill({ json: reply('hop-dong') });
      if (/hóa đơn$/.test(body.question)) return route.fulfill({ json: { answer: 'Mình chưa chắc ý bạn.', mode: 'choose', section: '', suggestions: [title('dong-bo-hoa-don'), title('xuat-hoa-don')] } });
      const exact = guide.find(t => t.question === body.question);
      if (exact) return route.fulfill({ json: reply(exact.id) });
      return route.fulfill({ json: { answer: 'Câu này chưa có trong hướng dẫn.', mode: 'none', section: 'FEEDBACK', suggestions: [title('bat-dau')] } });
    }
    if (p.endsWith('/statements/overview') || p.endsWith('/training/stats') || p.endsWith('/step5') || p.endsWith('/latest')) return route.fulfill({ json: null });
    return route.fulfill({ json: [] });
  });

  // Hướng dẫn từng bước của Màn hình tổng quan
  await page.goto(`http://127.0.0.1:${app.address().port}/`);
  const tour = page.getByRole('dialog', { name: 'Hướng dẫn sử dụng phần mềm' });
  await tour.getByText('Chọn đúng công ty').waitFor();
  await page.locator('app-month-home .tasks').waitFor();
  for (const [text, target] of [['Web nói bạn còn thiếu gì', '.tasks'], ['Thả tất cả file vào một chỗ', '.drop'], ['Trả lời nhiều khoản một lần', '.tasks'], ['Xem tình trạng 12 tháng', '.grid'], ['Tải file nhập MISA', '.out']]) {
    await tour.getByRole('button', { name: 'Tiến' }).click();
    await tour.getByText(text).waitFor();
    await page.waitForTimeout(500);
    const light = await page.locator('.tour-spotlight').boundingBox();
    const box = await page.locator('app-month-home ' + target).first().boundingBox();
    assert.ok(Math.abs(light.y - box.y) < 14 && Math.abs(light.height - box.height) < 20, text + ' must point at ' + target);
    if (target === '.drop') await shot(page, 'tro-ly-1-huong-dan');
  }
  await tour.getByLabel('Lần sau đăng nhập không hiện').check();
  await tour.getByRole('button', { name: 'Đóng hướng dẫn' }).click();
  await page.reload();
  await page.locator('app-month-home .tasks').waitFor();
  assert.equal(await tour.count(), 0, 'The tour stays dismissed');
  console.log('PASS hướng dẫn chỉ đúng từng phần của màn hình tổng quan');

  // Hỏi, mở đúng màn hình
  await page.getByRole('button', { name: 'Trợ lý AI' }).click();
  const chat = page.getByRole('dialog', { name: /Trợ lý AI/ });
  const ask = async text => { await chat.getByLabel('Câu hỏi của bạn').fill(text); await chat.getByRole('button', { name: 'Hỏi', exact: true }).click(); };
  await ask('đọc hợp đồng pdf');
  await chat.getByText('Đã đối chiếu bản gốc').waitFor();
  assert.equal(state.asks[0].screen, 'HOME');
  await page.waitForTimeout(100);
  await shot(page, 'tro-ly-2-tra-loi');
  await chat.getByRole('button', { name: 'Mở Hợp đồng, NT, QT' }).click();
  await page.locator('app-cflow-contracts-panel').waitFor();
  assert.equal(await chat.getByRole('button', { name: 'Mở Hợp đồng, NT, QT' }).count(), 0, 'No button to the screen already open');
  await ask('màn này để làm gì');
  await chat.getByText('Câu này chưa có trong hướng dẫn.').waitFor();
  assert.equal(state.asks[1].screen, 'STEP4');
  console.log('PASS trả lời và mở đúng màn hình');

  // Hỏi lại khi mơ hồ, báo chưa đúng, gửi kỹ thuật
  await ask('hóa đơn');
  await chat.locator('.ai-choices').getByRole('button', { name: title('xuat-hoa-don') }).click();
  await chat.getByText('Xuất Excel & HĐ').waitFor();
  await chat.getByRole('button', { name: 'Chưa đúng ý tôi' }).last().click();
  await chat.getByText('Bạn chọn câu gần ý nhất nhé').waitFor();
  await shot(page, 'tro-ly-3-chua-dung-y');
  await chat.getByRole('button', { name: 'Gửi câu này cho kỹ thuật' }).last().click();
  const box = page.locator('app-feedback-modal textarea');
  await box.waitFor();
  assert.match(await box.inputValue(), /Xuất Excel, PDF hoặc XML/);
  await page.keyboard.press('Escape');
  console.log('PASS hỏi lại, báo chưa đúng và gửi kỹ thuật');

  // Câu hỏi thường gặp, mất kết nối, điện thoại
  await page.evaluate(() => localStorage.setItem('thl.tour.hidden.test@example.com', '1'));
  await page.reload();
  await page.getByRole('button', { name: 'Trợ lý AI' }).click();
  await chat.getByRole('button', { name: 'Câu hỏi thường gặp' }).click();
  await chat.locator('details').first().waitFor();
  assert.equal(await chat.locator('details').count(), new Set(guide.map(t => t.group)).size);
  await shot(page, 'tro-ly-4-cau-hoi-thuong-gap');
  await chat.getByLabel('Tìm trong câu hỏi thường gặp').fill('chay nen');
  await chat.getByRole('button', { name: title('chuyen-tab') }).click();
  await chat.getByText('Chạy nền và chuyển').waitFor();
  state.fail = true;
  await ask('câu hỏi lúc mất mạng');
  await chat.getByText('Chưa kết nối được Trợ lý AI').waitFor();
  assert.equal(await chat.getByLabel('Câu hỏi của bạn').inputValue(), 'câu hỏi lúc mất mạng', 'The question is not lost');
  state.fail = false;
  await page.setViewportSize({ width: 390, height: 780 });
  const panel = await page.locator('.ai-panel').boundingBox();
  assert.ok(panel.x >= 0 && panel.x + panel.width <= 390 && panel.y >= 0, 'The panel fits a phone');
  await shot(page, 'tro-ly-5-dien-thoai');
  assert.deepEqual(errors, []);
  console.log('PASS câu hỏi thường gặp, mất kết nối, điện thoại');
} finally {
  await browser.close();
  app.close();
}
