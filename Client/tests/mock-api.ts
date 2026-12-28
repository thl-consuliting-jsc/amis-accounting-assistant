// Dữ liệu mẫu cho kiểm tra giao diện và bản xem thử. Không có dữ liệu khách.
const mst = '0123456789', org = '11111111-1111-4111-8111-111111111111', at = '2026-05-10T03:00:00Z';
const long = 'Công ty Cổ phần Đầu tư Xây dựng và Thương mại Dịch vụ Miền Trung';
export const many = (n, make) => Array.from({ length: n }, (_, i) => make(i + 1));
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

export const reply = (p) => {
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

const rights = ['DRIVE:READ', 'DRIVE:WRITE', 'DRIVE:MANAGE', 'EINVOICE:VIEW', 'EINVOICE:SYNC', 'ETAX:VIEW', 'ETAX:SYNC', 'GNT:VIEW'];
export const workspace = { orgId: org, orgName: 'Công ty Tư vấn Mẫu Việt Nam', role: 'OWNER', permissions: ['DRIVE:MANAGE', 'IAM:MANAGE'], companies: { [mst]: rights } };
