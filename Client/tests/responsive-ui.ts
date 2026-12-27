import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { chromium } from 'playwright-core';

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

const mst = '0123456789', org = '11111111-1111-4111-8111-111111111111', at = '2026-05-10T03:00:00Z';
const long = 'Công ty Cổ phần Đầu tư Xây dựng và Thương mại Dịch vụ Miền Trung';
const many = (n, make) => Array.from({ length: n }, (_, i) => make(i + 1));
const entry = i => ({
  entryId: 'E' + i, sourceType: i % 2 ? 'BANK_OUT' : 'INVOICE_PURCHASE', sourceId: String(i), docDate: '2026-05-10', docNumber: '1C26TYY-0000' + i, description: 'Thanh toán vật tư công trình đợt ' + i, partnerTaxCode: '0100000001',
  partnerName: long, partnerCode: 'NCC0000' + i, projectCode: 'CT-HN-' + i, debitAccount: '6421', creditAccount: '331', vatAccount: '1331', preTaxAmount: 1e9, vatAmount: 8e7, totalAmount: 1080000000, matchOrigin: 'DEFAULT',
  status: 'NEEDS_REVIEW', reviewReason: 'Chưa rõ công trình, bấm Sửa để chọn', declarationQuarter: '2', relatedInvoiceRef: '', isSharedVat: true
});
const checks = many(15, i => ({ index: i, code: 'XD' + i, title: 'Tiêu chí kiểm tra số ' + i, description: 'Đối chiếu chứng từ với sổ và sao kê ngân hàng', status: i % 3 ? 'PASS' : 'BLOCKER', message: 'Có chứng từ cần xem lại trước khi trình duyệt', affectedCount: i, affectedEntryIds: ['E1'] }));
const step5 = { companyTaxCode: mst, month: 5, year: 2026, periodKey: 'T05.2026', entries: many(12, entry), missingInvoices: [], generatedAtUtc: at,
  summary: { totalEntries: 12, autoMatchedCount: 5, manuallyEditedCount: 2, needsReviewCount: 5 }, gate2: { passCount: 10, warningCount: 2, blockerCount: 3, checks, projectBreakdowns: [] }, approval: { status: 'DRAFT', reviewNote: 'Cần trình duyệt lại.' } };
const pend = { syncStatus: 'PENDING_AMIS', updatedAtUtc: at };
const master = { companyTaxCode: mst, pendingAmisCount: 6, lastUpdatedAtUtc: at, ledgerHints: [],
  accounts: many(9, i => ({ accountNumber: '642' + i, accountName: 'Chi phí quản lý doanh nghiệp ' + i, nature: 'Dư Nợ', englishName: 'Expense', isActive: true })),
  partners: many(9, i => ({ kind: 'SUPPLIER', amisCode: 'NCC0000' + i, name: long, taxCodeOrIdentity: '0100109106-00' + i, address: 'Số 1 đường Mẫu, Hà Nội', department: '', ...pend })),
  projects: many(9, i => ({ projectCode: 'CT-HN-' + i, projectName: 'Nhà xưởng ' + long, contractNumber: 'HD-018/2026', customerName: long, status: 'Đang thi công', budget: 1e9, ...pend })),
  bankAccounts: many(3, i => ({ accountNumber: '11112222333' + i, bankName: 'Vietcombank', branch: 'Hà Nội', glAccount: '11211', ...pend })), fixedAssets: [], deltaHistory: [],
  rules: many(9, i => ({ ruleCode: 'QT0000' + i, groupName: 'Ngân hàng', transactionName: 'Thanh toán tiền hàng cho nhà cung cấp', detectionHint: 'Học từ Bước 5 (tra tien hang)', amisVoucherType: 'Ủy nhiệm chi', debitAccount: '331', creditAccount: '1121', partnerType: '', keywords: 'TRA TIEN HANG', notes: '', isTemplate: false, isActive: true })) };
const bankOverview = { companyTaxCode: mst, storageBackend: 'POSTGRES', accountCount: 2, statementCount: 9, transactionCount: 99, totalIn: 12345678901, totalOut: 9876543210, dataRevision: 'x',
  accounts: many(2, i => ({ accountId: 'a' + i, bankCode: 'VCB', bankName: 'Ngân hàng Ngoại thương Việt Nam', accountNumber: '11112222333' + i, glAccountCode: '11211', currencyCode: 'VND', statementCount: 4, transactionCount: 50, openingBalance: 1e9, totalIn: 5e9, totalOut: 4e9, calculatedClosingBalance: 2e9, statementClosingBalance: 2e9, difference: 0, isMatched: true, latestPeriod: '05/2026' })) };
const contract = i => ({ id: 'c' + i, projectCode: 'CT-HN-' + i, direction: 'PURCHASE', docType: 'HDKT', contractNo: 'HD-018/2026/THL-MT-' + i, contractType: 'Thi công', contractDate: '2026-04-12', partnerTaxCode: '0109999999', partnerName: long, siteAddress: 'Hà Nội', preTaxAmount: 1e9, vatRate: 8, vatAmount: 8e7, totalAmount: 1.08e9, paymentTerms: '30 ngày', status: 'APPROVED', fileName: 'hop-dong-thi-cong-so-018.pdf', engineUsed: 'MANUAL', approvedBy: 'test@example.com' });
const pnl = i => ({ projectCode: 'CT-HN-' + i, year: 2026, projectName: 'Nhà xưởng ' + i, contractType: 'Thi công', customerName: long, customerTaxCode: '0109999999', contractNo: 'HD-018', netRevenue: 1e9, outputVat: 8e7, totalRevenueWithVat: 1.08e9, openingWip154: 0, material621: 3e8, labor622: 1e8, overhead627: 1e8, subcontract331: 1e8, totalWip154Period: 6e8, costOfGoodsSold: 6e8, endingWip154: 0, grossProfit: 4e8, costToRevenueRatioPct: 60, status: 'ACTIVE', contractCount: 1, milestoneCount: 1 });
const invoice = i => ({ id: 'i' + i, invoiceType: 'PURCHASE', companyTaxCode: mst, khmshdon: 1, khhdon: 'C26TYY', shdon: 1000 + i, tdlap: at, nky: at, nbmst: '0100000001', nbten: long, nmmst: mst, nmten: long, tthai: 1, ttxly: 5, tgtcthue: 1e9, tgtthue: 8e7, tgtttbso: 1.08e9, dvtte: 'VND' });
const organization = { orgId: org, orgCode: 'THL', orgName: long, orgType: 'ACCOUNTING_FIRM', maxSeats: 20, isActive: true, createdAtUtc: at };
const vault = { vaultId: 'v1', orgId: org, driveAccountId: 'd1', vaultName: 'Kho chính', ownerEmail: 'kho.chung.tu.cong.ty@example.com', driveRootFolderId: 'r', storageQuotaLimitBytes: 1e11, storageQuotaUsageBytes: 4e10, freeBytes: 6e10, quotaStatus: 'OK', assignedCompaniesCount: 5, managerEmails: ['a@example.com'], updatedAtUtc: at };
const member = i => ({ memberId: 'm' + i, orgId: org, googleSub: 's' + i, email: 'nhan.vien.ke.toan.' + i + '@example.com', displayName: 'Nguyễn Văn Mẫu ' + i, primaryRoleCode: 'ACCOUNTANT', status: i === 1 ? 'PENDING' : 'ACTIVE', permissionVersion: 1, requestedAtUtc: at, teamIds: [], teamNames: ['Nhóm A'], managedVaultIds: [], permissionOverrides: [], companyOverrides: [] });
const companies = many(6, i => ({ companyId: 'c' + i, orgId: org, taxCode: '010000000' + i, companyName: long, linkedVaultId: 'v1', linkedVaultName: 'Kho chính', linkedOwnerEmail: vault.ownerEmail, quotaStatus: 'OK', freeBytes: 6e10, documentCount: 12, totalDocumentBytes: 1e8, teamNames: ['Nhóm A'] }));
const keys = ['INVOICE', 'TAX', 'BANK', 'PAYROLL', 'CONTRACT', 'CLASSIFY', 'AMIS'];
const overview = { taxCode: mst, companyName: long, year: 2026, focusMonth: 4, months: many(12, month => ({ month, ended: month <= 4, approvalStatus: month < 4 ? 'APPROVED' : 'DRAFT', cells: Object.fromEntries(keys.map(k => [k, { status: month < 4 ? 'OK' : 'TODO', text: month < 4 ? '✓' : 'Hỏi 12', detail: '' }])),
  tasks: month === 4 ? [{ row: 'BANK', action: 'UPLOAD', title: 'Gửi sao kê Vietcombank tháng 4 (số tài khoản cuối 3333)', detail: 'Đã có 2/3 tài khoản.', canSkip: true }, { row: 'CLASSIFY', action: 'ANSWER', title: 'Trả lời 12 khoản tiền chưa rõ', detail: 'Web chưa biết các khoản này thu, chi cho việc gì.', canSkip: false }] : [] })) };
const questions = many(12, i => ({ entryId: 'BANK:a:' + i, isIncome: i % 2 === 0, date: '2026-04-10', amount: 1234567890, partnerName: long, description: 'CHUYEN TIEN THEO HOP DONG SO 12 2026 KY THANG 04', suggestion: 'Tiền vay', suggestionFrom: 'CONTENT', answer: i % 3 ? '' : 'Tạm ứng', answeredBy: '', answeredAtUtc: null }));

const reply = (p) => {
  if (p.endsWith('/overview/questions')) return questions;
  if (p.endsWith(`/accounting-flow/${mst}/overview`)) return overview;
  if (p.endsWith('/step5')) return step5;
  if (p.endsWith('/master/' + mst)) return master;
  if (p.endsWith('/bank/catalog')) return [{ code: 'VCB', name: 'Vietcombank', shortName: 'Vietcombank' }];
  if (p.includes('/bank/') && p.endsWith('/overview')) return bankOverview;
  if (p.includes('/bank/') && p.endsWith('/transactions')) return many(12, i => ({ id: 't' + i, statementId: 's1', companyTaxCode: mst, accountNumber: '111122223333', txDate: '2026-05-10', valueDate: null, refNo: 'FT2613000' + i, debitAmount: 12500000, creditAmount: 0, runningBalance: 987654321, currencyCode: 'VND', description: 'THANH TOAN TIEN HANG THEO HOP DONG SO 018', counterpartyName: long, matchedStatus: 'UNMATCHED' }));
  if (/\/bank\/[^/]+(\/statements)?$/.test(p)) return many(12, i => ({ id: 's' + i, fileName: 'sao-ke-vietcombank-thang-05-2026.xlsx', bankCode: 'VCB', bankName: 'Vietcombank', accountNumber: '111122223333', year: 2026, month: 5, drivePath: '02_SaoKe/2026', bytes: 20480, created: at, uploadedBy: 'test@example.com' }));
  if (p.endsWith('/contracts/waiting')) return [{ id: 'd1', fileName: '04_HDKT_HOP_DONG_THI_CONG_NHA_XUONG_202604.pdf', uploadedAtUtc: at }];
  if (p.endsWith('/files/d1')) return '%PDF-1.4';
  if (p.endsWith('/contracts/extract')) return { sampleId: 's1', fileSha256: 'abc', draft: { docType: 'HDKT', direction: 'PURCHASE', contractNo: 'HD-018/2026', contractType: 'Thi công', contractDate: '2026-04-12', partnerTaxCode: '0109999999', partnerName: long, siteAddress: 'Hà Nội', suggestedProjectCode: 'CT-HN-1', preTaxAmount: 1e9, vatRate: 8, vatAmount: 8e7, totalAmount: 1.08e9, paymentTerms: '30 ngày', warrantyMonths: null, warnings: ['Kiểm tra lại số tiền'] } };
  if (p.endsWith('/projects/pnl')) return many(8, pnl);
  if (p.endsWith('/projects')) return many(3, i => ({ projectCode: 'CT-HN-' + i, projectName: long }));
  if (p.endsWith('/contracts')) return many(8, contract);
  if (p.endsWith('/status') && p.includes('/drive/')) return { taxCode: mst, isLinked: true, vaultName: 'Kho chính', ownerEmail: vault.ownerEmail, limitBytes: 1e11, usageBytes: 4e10, freeBytes: 6e10, quotaStatus: 'OK', documentCount: 12, totalDocumentBytes: 1e8 };
  if (p.endsWith('/files') && p.includes('/drive/')) return many(12, i => ({ id: 'f' + i, name: '03_BangLuong_CONG_TY_XAY_DUNG_MIEN_TRUNG_20260' + (i % 9 + 1) + '.xlsx', bytes: 20480, created: at, category: '03_BangLuong', uploadedBy: 'test@example.com' }));
  if (p.endsWith('/dashboard')) return { organization, activeMembersCount: 8, pendingMembersCount: 1, companiesCount: 6, driveVaultsCount: 1, driveVaults: [vault], pendingMembers: [member(1)] };
  if (p.endsWith('/organizations')) return [organization];
  if (p.endsWith('/members')) return many(8, member);
  if (p.endsWith('/teams')) return many(3, i => ({ teamId: 'g' + i, orgId: org, teamName: 'Nhóm kế toán ' + i, defaultRoleCode: 'ACCOUNTANT', memberCount: 4, companyCount: 5 }));
  if (p.endsWith('/drives')) return [vault];
  if (p.includes('/orgs/') && p.endsWith('/companies')) return { registered: companies, availableFromEtax: [] };
  if (p.endsWith('/invoices')) return { items: many(12, invoice), total: 12, totalPreTax: 1.2e10, totalTax: 9.6e8, totalAmount: 1.3e10 };
  if (p.endsWith('/suppliers')) return many(8, i => ({ taxCode: '010000000' + i, name: long, address: 'Hà Nội', status: 'Đang hoạt động', isRisky: false, invoiceCount: 3 }));
  if (p.endsWith('/etax/companies') || p.endsWith('/fdi/companies') || /\/companies$/.test(p)) return [{ taxCode: mst, companyName: long, hasToken: true, gdtUsername: mst }];
  if (/latest|catch|stats|state|bootstrap|manifest|queue-summary/i.test(p)) return null;
  return [];
};

const sidebar = (page, name) => page.locator('.ws-sidebar .sb-item').filter({ hasText: name }).click();
const panel = (tag, name) => page => page.locator(tag).getByRole('button', { name }).first().click();
// Mỗi màn: tên, cách mở, rồi các tab con.
const screens = [
  ['TONG_QUAN', p => p.locator('[data-tour="btn-mode"]').click(), [['khoan-tien', p => p.getByRole('button', { name: 'Trả lời', exact: true }).first().click()]], p => p.locator('[data-tour="btn-mode"]').click()],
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
  ['TONG_QUAN_DL', p => sidebar(p, /^\s*Tổng quan/), [['12-thang', panel('app-etax-workspace', /Chi tiết 12 tháng/)]]],
  ['HOP_THOAI', p => p.getByRole('button', { name: 'Phản hồi' }).click(), [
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
  if (head && W >= 345 && head.getBoundingClientRect().height > 62) out.push('đầu trang rớt xuống hàng hai');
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

const problems = [];
const only = process.env.ONLY?.split(',');
const rights = ['DRIVE:READ', 'DRIVE:WRITE', 'DRIVE:MANAGE', 'EINVOICE:VIEW', 'EINVOICE:SYNC', 'ETAX:VIEW', 'ETAX:SYNC', 'GNT:VIEW'];
const workspace = { orgId: org, orgName: 'Công ty Tư vấn Mẫu Việt Nam', role: 'OWNER', permissions: ['DRIVE:MANAGE', 'IAM:MANAGE'], companies: { [mst]: rights } };
const open = async signedIn => {
  const page = await browser.newPage({ viewport: { width: 1366, height: 768 } });
  page.setDefaultTimeout(6000);
  page.on('pageerror', e => problems.push('lỗi trang: ' + e.message));
  await page.route('**/api/**', route => {
    const p = decodeURIComponent(new URL(route.request().url()).pathname);
    if (p.endsWith('/identity/workspaces')) return route.fulfill(signedIn ? { json: { email: 'test.nhan.vien@example.com', workspaces: [workspace] } } : { status: 401, json: {} });
    return route.fulfill({ json: reply(p) });
  });
  await page.addInitScript(() => { if (top !== self) return; for (const k of ['thl.tour.hidden.test.nhan.vien@example.com', 'thl.tour.home.hidden.test.nhan.vien@example.com']) localStorage.setItem(k, '1'); localStorage.setItem('thl.home.mode', '0'); });
  await page.goto(`http://127.0.0.1:${app.address().port}/${signedIn ? '' : 'login'}`);
  return page;
};
const measure = async (page, label) => {
  for (const [width, height] of sizes) {
    await page.setViewportSize({ width, height });
    await page.waitForTimeout(width === 320 || label.endsWith('huong-dan') ? 450 : 60);
    for (const p of await page.evaluate(inspect)) problems.push(`${label} @${width}x${height}: ${p}`);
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
  await page.getByRole('button', { name: 'Thêm lựa chọn' }).click();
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
