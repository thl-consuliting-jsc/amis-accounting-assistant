import assert from 'node:assert/strict';
import crypto from 'node:crypto';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import zlib from 'node:zlib';
import { chromium } from 'playwright-core';
import { many, reply, workspace } from './mock-api.ts';

// Chạy sau `npm run build`. Giống web thật: mở bằng tên miền, máy chủ không trả tệp đuôi .data (như IIS).
// Kho dữ liệu trong trình duyệt phải mở được, và web không dò phần mềm trên máy người dùng.
const root = path.resolve('dist/amt-chat-internal/browser');
const mime = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.woff2': 'font/woff2', '.wasm': 'application/wasm', '.bin': 'application/octet-stream', '.png': 'image/png', '.json': 'application/json' };
const app = http.createServer((req, res) => {
  const filename = path.resolve(root, '.' + decodeURIComponent(new URL(req.url, 'http://localhost').pathname));
  if (filename !== root && !filename.startsWith(root + path.sep)) { res.writeHead(403).end(); return; }
  const found = fs.existsSync(filename) && fs.statSync(filename).isFile();
  if (path.extname(filename) && (!found || !mime[path.extname(filename)])) { res.writeHead(404).end(); return; }
  const target = found ? filename : path.join(root, 'index.html');
  res.writeHead(200, { 'content-type': mime[path.extname(target)] });
  fs.createReadStream(target).pipe(res);
});
await new Promise(resolve => app.listen(0, '127.0.0.1', resolve));
const base = `http://thl.test:${app.address().port}`;
const browser = await chromium.launch({ executablePath: 'C:/Program Files/Google/Chrome/Application/chrome.exe', headless: true,
  args: ['--host-resolver-rules=MAP thl.test 127.0.0.1', '--unsafely-treat-insecure-origin-as-secure=' + base] });

const mst = Object.keys(workspace.companies)[0];
const invoice = i => ({ id: 'i' + i, invoiceType: 'SOLD', companyTaxCode: mst, khmshdon: 1, khhdon: 'C26TTP', shdon: 7000 + i, tdlap: new Date().toISOString(), nbmst: mst, nbten: 'Công ty mẫu', nmmst: '0100000001', nmten: 'Khách trong kho tạm ' + i,
  tthai: 1, ttxly: 5, tgtcthue: 1e6, tgtthue: 8e4, tgtttbso: 108e4, dvtte: 'VND', originalPdfStatus: i === 1 ? 'DOWNLOADED' : null });
const stream = { streamKey: 'invoices', rowCount: 3, revision: 'r1' };
const packed = zlib.gzipSync(JSON.stringify({ companyTaxCode: mst, latestSequence: 1, streams: { invoices: { revision: 'r1', operation: 'REPLACE_STREAM', rows: many(3, invoice) } } }));
const bad = [], agent = [], errors = [];
let listCalls = 0;

try {
  const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
  page.setDefaultTimeout(30000);
  page.on('pageerror', e => errors.push(e.message));
  page.on('request', r => { if (/:(9193|9093)\/api\/accounting\/status/.test(r.url())) agent.push(r.url()); });
  page.on('response', r => { if (r.status() >= 400) bad.push(r.status() + ' ' + new URL(r.url()).pathname); });
  await page.route('**/api/**', route => {
    const p = decodeURIComponent(new URL(route.request().url()).pathname);
    if (p.endsWith('/identity/workspaces')) return route.fulfill({ json: { email: 'test@example.com', workspaces: [workspace] } });
    if (p.endsWith('/client-sync/state')) return route.fulfill({ json: { taxCode: mst, schemaVersion: 4, latestSequence: 1, serverTimeUtc: new Date().toISOString(), streams: { invoices: stream } } });
    if (p.endsWith('/client-sync/bootstrap')) return route.fulfill({ json: { envelopeVersion: 1, minSchemaVersion: 4, companyTaxCode: mst, latestSequence: 1,
      payloadSha256: crypto.createHash('sha256').update(packed).digest('hex'), compressedPayloadBase64: packed.toString('base64'), streams: { invoices: stream } } });
    if (p.endsWith('/pglite-snapshot/meta')) return route.fulfill({ json: { driveLinked: false, available: false, rowCount: 0 } });
    if (p.endsWith('/invoices')) listCalls++;
    return route.fulfill({ json: reply(p) });
  });
  await page.addInitScript(() => { for (const k of ['thl.tour.hidden.test@example.com', 'thl.tour.home.hidden.test@example.com']) localStorage.setItem(k, '1'); });
  await page.goto(base + '/');
  await page.getByRole('button', { name: 'Hóa đơn điện tử', exact: true }).first().click();
  await page.getByText('Khách trong kho tạm 1').first().waitFor();
  assert.equal(listCalls, 0, 'Rows come from the browser store, not the server list');
  await page.getByRole('row').filter({ hasText: 'Khách trong kho tạm 1' }).locator('.orig-pdf-btn.ok').waitFor();
  await page.waitForTimeout(11000); // trước đây cứ 10 giây dò một lần
  assert.deepEqual(agent, [], 'The web never looks for software on this computer');
  assert.deepEqual(bad, [], 'No failed request');
  assert.deepEqual(errors, []);
  console.log('PASS kho dữ liệu mở được, không dò phần mềm trên máy, không có lỗi đỏ');
} finally { if (bad.length || agent.length) console.log({ bad, agent }); await browser.close(); app.close(); }
