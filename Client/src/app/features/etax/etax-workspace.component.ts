import { CommonModule } from '@angular/common';
import { Component, computed, effect, inject, input, OnDestroy, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { DomSanitizer, SafeUrl } from '@angular/platform-browser';
import { forkJoin } from 'rxjs';
import { DocumentsFolderService } from '../../core/storage/documents-folder.service';
import { CompanyVaultService } from '../../core/auth/company-vault.service';
import {
  FdiInvoicePreset, FdiParityReport, FdiScheduleRunStatus, FdiScheduleUpsertPayload, FdiScheduleView,
  FdiStreamCoverageSummary, ETaxApiService, FdiSuiteCompany, FdiSuiteFilter, FdiSuiteHistory,
  FdiSuiteInvoice, FdiSuiteSupplier, FdiSuiteSyncJob, FdiSyncDepth
} from './etax-api.service';

@Component({
  selector: 'app-etax-workspace',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './etax-workspace.component.html',
  styleUrl: './etax-workspace.component.css'
})
export class ETaxWorkspaceComponent implements OnDestroy {
  readonly taxCode = input.required<string>();
  readonly companyName = input<string>('');
  readonly api = inject(ETaxApiService);
  readonly documentsFolder = inject(DocumentsFolderService);
  readonly vault = inject(CompanyVaultService);
  readonly sanitizer = inject(DomSanitizer);

  readonly companies = signal<FdiSuiteCompany[]>([]);
  readonly selectedTaxCode = signal('');
  readonly currentTaxCode = computed(() => this.selectedTaxCode() || this.taxCode());
  readonly section = signal<'INVOICES' | 'TAX' | 'SCHEDULES' | 'OVERVIEW' | 'SUPPLIERS' | 'HISTORY' | 'EXPORT' | 'PARITY' | 'VAULT'>('INVOICES');
  readonly invoiceViewMode = signal<'SUMMARY' | 'LINES'>('SUMMARY');
  readonly showAdvancedFilters = signal(false);
  readonly invoiceSubTab = signal<'SOLD' | 'PURCHASE' | 'SUPPLIERS'>('SOLD');
  readonly scheduleSubTab = signal<'SCHEDULES' | 'HISTORY'>('SCHEDULES');
  readonly vaultSubTab = signal<'VAULT' | 'EXPORT' | 'PARITY'>('VAULT');
  readonly showAddCompanyForm = signal(false);
  readonly flatLines = signal<Array<{
    id?: string; invoiceId?: string; khmshdon?: number; khhdon?: string; shdon?: number;
    tdlap?: string; partnerTaxCode?: string; partnerName?: string; stt?: number;
    mhhdvu?: string; ten?: string; dvtinh?: string; sluong?: number; dgia?: number;
    thtien?: number; ltsuat?: string; tthue?: number;
  }>>([]);

  readonly kpiSummary = computed(() => {
    const items = this.invoices();
    return {
      count: this.total() || items.length,
      preTax: items.reduce((s, x) => s + (x.tgtcthue || 0), 0),
      tax: items.reduce((s, x) => s + (x.tgtthue || 0), 0),
      total: items.reduce((s, x) => s + (x.tgtttbso || 0), 0)
    };
  });

  readonly overviewSubTab = signal<'ALL_COMPANIES' | 'MONTHLY_12'>('ALL_COMPANIES');
  overviewYear = new Date().getFullYear();
  readonly companyOverviewRows = signal<Array<{
    taxCode: string; companyName: string; hasGdtAccount: boolean; hasTdtAccount: boolean;
    soldCount: number; soldTotal: number; purchaseCount: number; purchaseTotal: number;
    totalInvoices: number; missingXmlCount: number; coveredMonths: number;
  }>>([]);
  readonly monthlyOverviewRows = signal<Array<{
    month: number; year: number; soldCount: number; soldTotal: number;
    purchaseCount: number; purchaseTotal: number; missingXmlCount: number;
  }>>([]);

  readonly taxSubTab = signal<'DVC' | 'TDT' | 'GNT'>('DVC');
  readonly exportModalOpen = signal(false);
  readonly accountsModalOpen = signal(false);
  readonly showAccountPasswords = signal(false);
  editingAccount: {
    taxCode: string;
    companyName: string;
    companyType: string;
    gdtUsername: string;
    gdtPassword: string;
    tdtUsername: string;
    tdtPassword: string;
  } | null = null;
  readonly overviewFilterMode = signal<'ALL' | 'MISSING' | 'NO_AUTH' | 'COMPLETE'>('ALL');
  overviewSearch = '';
  taxFilter = { maGiaoDich: '', toKhai: '', kyTinhThue: '', loaiToKhai: '', noiNop: '', soChungTu: '' };

  readonly dvcDeclarations = computed(() =>
    this.taxDeclarations().filter(x => (x.source || 'DICH_VU_CONG') === 'DICH_VU_CONG' && this.matchesTaxFilter(x)));
  readonly tdtDeclarations = computed(() =>
    this.taxDeclarations().filter(x => x.source === 'THUE_DIEN_TU' && this.matchesTaxFilter(x)));
  readonly filteredTaxVouchers = computed(() => {
    const ref = this.taxFilter.maGiaoDich.trim().toLowerCase();
    const ct = this.taxFilter.soChungTu.trim().toLowerCase();
    return this.taxVouchers().filter(g =>
      (!ref || (g.maGiaoDich || '').toLowerCase().includes(ref) || (g.soGnt || '').toLowerCase().includes(ref))
      && (!ct || (g.soGnt || '').toLowerCase().includes(ct)));
  });
  readonly taxKpi = computed(() => {
    const list = this.taxSubTab() === 'DVC' ? this.dvcDeclarations() : this.tdtDeclarations();
    const accepted = list.filter(x => (x.trangThai || '').toLowerCase().includes('chấp nhận')).length;
    const notifCount = list.reduce((s, x) => s + (x.notifications?.length || 0), 0);
    const attCount = list.reduce((s, x) => s + (x.attachments?.length || 0), 0);
    const gntList = this.filteredTaxVouchers();
    const gntSuccess = gntList.filter(x => (x.trangThai || '').toLowerCase().includes('thành công')).length;
    const gntTotal = gntList.reduce((s, x) => s + (Number(String(x.soTien || '0').replace(/[^\d.-]/g, '')) || 0), 0);
    return { count: list.length, accepted, notifCount, attCount, gntCount: gntList.length, gntSuccess, gntTotal };
  });

  readonly filteredOverviewRows = computed(() => {
    const q = this.overviewSearch.trim().toLowerCase();
    const mode = this.overviewFilterMode();
    return this.companyOverviewRows().filter(r => {
      if (q && !r.companyName.toLowerCase().includes(q) && !r.taxCode.toLowerCase().includes(q)) return false;
      if (mode === 'MISSING') return r.missingXmlCount > 0 || r.coveredMonths < 12;
      if (mode === 'NO_AUTH') return !r.hasGdtAccount || !r.hasTdtAccount;
      if (mode === 'COMPLETE') return r.hasGdtAccount && r.missingXmlCount === 0 && r.coveredMonths === 12;
      return true;
    });
  });

  readonly overviewStats = computed(() => {
    const rows = this.companyOverviewRows();
    return {
      companies: rows.length,
      withAuth: rows.filter(r => r.hasGdtAccount && r.hasTdtAccount).length,
      missingAuth: rows.filter(r => !r.hasGdtAccount || !r.hasTdtAccount).length,
      missingData: rows.filter(r => r.missingXmlCount > 0 || r.coveredMonths < 12).length,
      complete: rows.filter(r => r.hasGdtAccount && r.missingXmlCount === 0 && r.coveredMonths === 12).length,
      soldCount: rows.reduce((s, r) => s + r.soldCount, 0),
      soldTotal: rows.reduce((s, r) => s + r.soldTotal, 0),
      purchaseCount: rows.reduce((s, r) => s + r.purchaseCount, 0),
      purchaseTotal: rows.reduce((s, r) => s + r.purchaseTotal, 0),
      missingXml: rows.reduce((s, r) => s + r.missingXmlCount, 0)
    };
  });
  readonly taxDeclarations = signal<Array<{
    id: string; maGiaoDich: string; toKhai: string; kyTinhThue: string; loaiToKhai: string;
    lanNop: string; ngayNop: string; trangThai: string; source: string;
    notifications?: Array<{ id: string; stt: string; soThongBao: string; tieuDe: string; ngayGui: string; nguoiGui: string }>;
    attachments?: Array<{ id: string; maTep: string; tenTep: string; dinhDangTep: string }>;
  }>>([]);
  readonly selectedTaxDeclaration = signal<{
    id: string; maGiaoDich: string; toKhai: string; kyTinhThue: string;
    notifications?: Array<{ id: string; stt: string; soThongBao: string; tieuDe: string; ngayGui: string; nguoiGui: string }>;
    attachments?: Array<{ id: string; maTep: string; tenTep: string; dinhDangTep: string }>;
  } | null>(null);
  readonly taxHistory = signal<FdiSuiteHistory[]>([]);
  readonly onlyRiskySuppliers = signal(false);
  readonly filteredSuppliers = computed(() => {
    const list = this.suppliers();
    return this.onlyRiskySuppliers()
      ? list.filter(s => s.status && !s.status.toLowerCase().includes('đang hoạt động'))
      : list;
  });
  readonly supplierStats = computed(() => {
    const list = this.suppliers();
    const active = list.filter(s => s.status && s.status.toLowerCase().includes('đang hoạt động')).length;
    const risky = list.filter(s => s.status && !s.status.toLowerCase().includes('đang hoạt động')).length;
    return { total: list.length, active, risky };
  });
  readonly taxVouchers = signal<Array<{
    id: string; maGiaoDich: string; soGnt: string; soTien: string; loaiTien: string;
    trangThai: string; ngayLapGNT: string; ngayNopThue: string; nganHang: string;
  }>>([]);
  taxSourceFilter = '';
  taxPortal: 'DICH_VU_CONG' | 'THUE_DIEN_TU' = 'DICH_VU_CONG';
  taxSyncOpen = signal(false);
  taxDocType: 'ALL' | 'TO_KHAI_DICH_VU_CONG' | 'TO_KHAI_THUE_DIEN_TU' | 'GIAY_NOP_TIEN' = 'ALL';
  taxAccountType: 'DN' | 'CN' = 'DN';
  taxSyncFrom = '';
  taxSyncTo = '';
  dvcSessionId = '';
  dvcCaptchaImg = signal('');
  dvcCaptchaValue = '';
  tdtSessionId = '';
  tdtCaptchaImg = signal('');
  tdtCaptchaValue = '';
  taxUsername = '';
  taxPassword = '';
  vaultActorSub = 'owner-sub';

  readonly invoices = signal<FdiSuiteInvoice[]>([]);
  readonly suppliers = signal<FdiSuiteSupplier[]>([]);
  readonly history = signal<FdiSuiteHistory[]>([]);
  readonly parity = signal<FdiParityReport | null>(null);
  readonly syncJob = signal<FdiSuiteSyncJob | null>(null);

  // Lịch đồng bộ & Độ phủ 7 luồng
  readonly allSchedules = signal<FdiScheduleView[]>([]);
  readonly coverageList = signal<FdiStreamCoverageSummary[]>([]);
  readonly activeScheduleRun = signal<FdiScheduleRunStatus | null>(null);
  readonly scheduleModalOpen = signal(false);
  readonly advancedScheduleOpen = signal(false);

  readonly total = signal(0);
  readonly selected = signal<FdiSuiteInvoice | null>(null);
  readonly previewHtml = signal('');
  readonly standard = signal(true);
  readonly syncOpen = signal(false);
  readonly captchaUrl = signal<SafeUrl | null>(null);
  readonly captchaOcrStatus = signal('');
  private captchaVersion = 0;
  readonly busy = signal(false);
  readonly loading = signal(false);
  readonly message = signal('');
  readonly error = signal(false);

  supplierSearch = '';
  newTaxCode = '';
  newCompanyName = '';
  username = '';
  password = '';
  captchaKey = '';
  captchaValue = '';
  token = '';

  // Bộ chọn đồng bộ thủ công / Khởi tạo công ty mới
  manualMode: 'RANGE' | 'ONBOARDING' = 'RANGE';
  onboardingScope: 'CURRENT_QUARTER' | 'CURRENT_YEAR' | 'TWO_YEARS' | 'CUSTOM' = 'CURRENT_YEAR';
  syncPreset: FdiInvoicePreset = 'STANDARD_B2B';
  syncPurchaseRegular = true;
  syncPurchaseSco = true;
  syncSoldRegular = true;
  syncSoldSco = false;
  syncDepth: FdiSyncDepth = 'FULL';
  syncAutoVerifySuppliers = true;
  syncForceRefresh = false;
  onboardingAutoSchedule = true;

  // Biểu mẫu cấu hình Lịch đồng bộ tự động
  scheduleForm: FdiScheduleUpsertPayload = this.defaultScheduleForm();
  customTimeSlot = '08:30';
  scheduleTargetMode: 'SINGLE' | 'MULTI' = 'SINGLE';
  readonly batchCompanyFilter = signal('');
  readonly selectedBatchTaxCodes = signal<string[]>([]);
  readonly selectedScheduleIds = signal<string[]>([]);

  readonly filteredBatchCompanies = computed(() => {
    const q = this.batchCompanyFilter().trim().toLowerCase();
    const list = this.companies();
    if (!q) return list;
    return list.filter(c =>
      c.taxCode.toLowerCase().includes(q) ||
      (c.companyName || '').toLowerCase().includes(q));
  });

  readonly allSchedulesSelected = computed(() => {
    const list = this.allSchedules();
    return list.length > 0 && list.every(s => this.selectedScheduleIds().includes(s.id));
  });

  readonly weekdayOptions = [
    { day: 1, label: 'T2' },
    { day: 2, label: 'T3' },
    { day: 3, label: 'T4' },
    { day: 4, label: 'T5' },
    { day: 5, label: 'T6' },
    { day: 6, label: 'T7' },
    { day: 0, label: 'CN' }
  ];

  readonly quickTimeSlots = [
    { slot: '12:00', desc: 'Nghỉ trưa' },
    { slot: '17:30', desc: 'Cuối ngày' },
    { slot: '22:00', desc: 'Tối / VPS' }
  ];

  readonly filter: FdiSuiteFilter = {
    type: 'SOLD', from: this.date(-30), to: this.date(0),
    partnerTaxCode: '', buyerCccd: '', invoiceState: '', processingStatus: '',
    templateCode: '', symbol: '', invoiceNumber: '', onlyAuthorized: false,
    limit: 100, offset: 0
  };

  exportType = 'ALL';
  includeHtml = true;
  includeXml = true;
  includePdf = true;
  readonly format = (value?: number) => new Intl.NumberFormat('vi-VN').format(value || 0);
  private pollHandle?: ReturnType<typeof setInterval>;
  private pollTaxCode = '';
  private schedulePollHandle?: ReturnType<typeof setInterval>;
  private schedulePollTaxCode = '';

  readonly currentCompanySchedule = computed(() => {
    const tax = this.currentTaxCode();
    return this.allSchedules().find(x => x.companyTaxCode.toLowerCase() === tax.toLowerCase()) || null;
  });

  constructor() {
    this.loadCompanies();
    this.loadSchedules();
    effect(() => {
      const parentTaxCode = this.taxCode();
      if (parentTaxCode) {
        untracked(() => this.selectedTaxCode.set(parentTaxCode));
      }
    });
    effect(() => {
      const taxCode = this.currentTaxCode();
      if (taxCode) {
        untracked(() => {
          this.load();
          this.loadLatestJob(taxCode);
          this.loadCoverage(taxCode);
          this.loadLatestScheduleRun(taxCode);
        });
      }
    });
    effect(() => {
      const taxCode = this.currentTaxCode();
      const list = this.companies();
      if (taxCode) {
        untracked(() => this.applyStoredCredentials(taxCode, list));
      }
    });
  }

  private applyStoredCredentials(taxCode: string, list: FdiSuiteCompany[] = this.companies()) {
    const comp = list.find(c => c.taxCode.toLowerCase() === taxCode.toLowerCase());
    this.username = comp?.gdtUsername || taxCode;
    this.password = comp?.gdtPassword || '';
    this.taxUsername = comp?.tdtUsername || (comp?.tdtPassword ? `${taxCode}-ql` : taxCode);
    this.taxPassword = comp?.tdtPassword || '';
  }

  private defaultScheduleForm(): FdiScheduleUpsertPayload {
    const now = new Date();
    const firstOfMonth = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-01`;
    return {
      targetGroup: 'ALL',
      enabled: true,
      frequency: 'DAILY',
      timeSlots: ['12:00', '17:30'],
      daysOfWeek: [1, 2, 3, 4, 5],
      catchUpOnStartup: true,
      autoResumeOnLogin: true,
      overlapDays: 15,
      chunkDays: 7,
      invoicePreset: 'STANDARD_B2B',
      purchaseRegular: true,
      purchaseSco: true,
      soldRegular: true,
      soldSco: false,
      syncDepth: 'FULL',
      autoVerifySuppliers: true,
      taxToKhaiDvc: true,
      taxToKhaiTdt: true,
      taxGiayNopTien: true,
      taxSeasonPeakDaily: true,
      anchorFromDate: firstOfMonth
    };
  }

  private loadCompanies() {
    this.api.companies().subscribe({
      next: list => {
        this.companies.set(list);
        if (!this.currentTaxCode() && list.length) this.selectedTaxCode.set(list[0].taxCode);
      },
      error: value => this.failed(value, 'Không tải được danh sách công ty FDI.')
    });
  }

  loadSchedules() {
    this.api.schedules().subscribe({
      next: list => this.allSchedules.set(list),
      error: () => {}
    });
  }

  loadCoverage(taxCode = this.currentTaxCode()) {
    if (!taxCode) return;
    this.api.coverage(taxCode).subscribe({
      next: list => this.coverageList.set(list),
      error: () => this.coverageList.set([])
    });
  }

  selectCompany(taxCode: string) { this.selectedTaxCode.set(taxCode); }

  private date(offset: number) {
    const value = new Date();
    value.setDate(value.getDate() + offset);
    return value.toLocaleDateString('sv-SE');
  }
  private notice(text: string, error = false) {
    this.message.set(text);
    this.error.set(error);
  }
  private failed(error: unknown, fallback: string) {
    const result = error as { error?: { message?: string } | string };
    const message = typeof result.error === 'string' ? result.error : result.error?.message;
    this.busy.set(false);
    this.loading.set(false);
    this.notice(message || fallback, true);
  }

  show(section: 'INVOICES' | 'TAX' | 'SCHEDULES' | 'OVERVIEW' | 'SUPPLIERS' | 'HISTORY' | 'EXPORT' | 'PARITY' | 'VAULT') {
    this.section.set(section);
    this.load();
  }

  load() {
    const taxCode = this.currentTaxCode();
    if (this.section() === 'OVERVIEW') {
      this.loadOverview();
      return;
    }
    if (!taxCode) return;
    if (this.section() === 'SCHEDULES') {
      this.loadSchedules();
      this.loadCoverage(taxCode);
      return;
    }
    if (this.section() === 'VAULT') {
      void this.vault.loadVault(taxCode);
      return;
    }
    if (this.filter.from > this.filter.to) { this.notice('Khoảng ngày không hợp lệ.', true); return; }
    if (this.section() === 'EXPORT' || this.section() === 'PARITY') return;
    this.loading.set(true);
    if (this.section() === 'INVOICES') {
      if (this.invoiceViewMode() === 'LINES') {
        this.api.lines(taxCode, this.filter).subscribe({
          next: value => { this.flatLines.set(value as any); this.loading.set(false); },
          error: value => this.failed(value, 'Không tải được chi tiết dòng hàng.')
        });
      } else {
        this.api.invoices(taxCode, this.filter).subscribe({
          next: value => { this.invoices.set(value.items); this.total.set(value.total); this.loading.set(false); },
          error: value => this.failed(value, 'Không tải được danh sách hóa đơn.')
        });
      }
    } else if (this.section() === 'TAX') {
      this.api.taxDeclarations(taxCode, { from: this.filter.from, to: this.filter.to, source: this.taxSourceFilter }).subscribe({
        next: value => {
          this.taxDeclarations.set(value);
          this.api.taxPaymentVouchers(taxCode, { from: this.filter.from, to: this.filter.to }).subscribe({
            next: gnt => { this.taxVouchers.set(gnt); this.loading.set(false); },
            error: value2 => this.failed(value2, 'Không tải được giấy nộp tiền.')
          });
        },
        error: value => this.failed(value, 'Không tải được danh sách tờ khai thuế.')
      });
    } else if (this.section() === 'SUPPLIERS') {
      this.api.suppliers(taxCode, this.supplierSearch).subscribe({
        next: value => { this.suppliers.set(value); this.loading.set(false); },
        error: value => this.failed(value, 'Không tải được nhà cung cấp.')
      });
    } else {
      this.api.history(taxCode).subscribe({
        next: value => {
          this.history.set(value);
          this.api.taxHistory(taxCode).subscribe({
            next: th => { this.taxHistory.set(th); this.loading.set(false); },
            error: () => this.loading.set(false)
          });
        },
        error: value => this.failed(value, 'Không tải được lịch sử đồng bộ.')
      });
    }
  }

  search() { this.filter.offset = 0; this.load(); }
  nextPage() { this.filter.offset += this.filter.limit; this.load(); }
  previousPage() { this.filter.offset = Math.max(0, this.filter.offset - this.filter.limit); this.load(); }

  registerCompany() {
    const taxCode = this.newTaxCode.trim() || this.currentTaxCode();
    if (!taxCode) return;
    this.busy.set(true);
    this.api.saveCompany(taxCode, this.newCompanyName.trim() || this.companyName() || taxCode).subscribe({
      next: () => {
        this.busy.set(false);
        this.newTaxCode = '';
        this.newCompanyName = '';
        this.selectedTaxCode.set(taxCode);
        this.loadCompanies();
        this.notice('Đã lưu công ty trong kho eTax.');
        this.load();
      },
      error: value => this.failed(value, 'Không lưu được công ty.')
    });
  }

  openAccountsModal() {
    this.editingAccount = null;
    this.accountsModalOpen.set(true);
    this.loadCompanies();
  }

  startEditAccount(c: FdiSuiteCompany) {
    this.editingAccount = {
      taxCode: c.taxCode,
      companyName: c.companyName || '',
      companyType: c.companyType || 'DN',
      gdtUsername: c.gdtUsername || c.taxCode,
      gdtPassword: c.gdtPassword || '',
      tdtUsername: c.tdtUsername || `${c.taxCode}-ql`,
      tdtPassword: c.tdtPassword || ''
    };
  }

  saveEditingAccount() {
    if (!this.editingAccount) return;
    const req = this.editingAccount;
    this.busy.set(true);
    this.api.saveCompanyCredentials(req.taxCode, {
      companyName: req.companyName,
      companyType: req.companyType,
      gdtUsername: req.gdtUsername,
      gdtPassword: req.gdtPassword,
      tdtUsername: req.tdtUsername,
      tdtPassword: req.tdtPassword
    }).subscribe({
      next: () => {
        this.busy.set(false);
        this.editingAccount = null;
        this.loadCompanies();
        this.notice(`Đã lưu tài khoản & mật khẩu cho MST ${req.taxCode}.`);
      },
      error: value => this.failed(value, 'Không lưu được thông tin tài khoản.')
    });
  }

  importFiles(event: Event) {
    const input = event.target as HTMLInputElement;
    const files = Array.from(input.files || []);
    input.value = '';
    if (!files.length || !this.currentTaxCode()) return;
    this.busy.set(true);
    this.api.import(this.currentTaxCode(), files).subscribe({
      next: result => {
        this.busy.set(false);
        this.notice(`Đã đọc ${result.parsed} hóa đơn: ${result.inserted} mới, ${result.updated} cập nhật.`);
        this.load();
      },
      error: value => this.failed(value, 'Không nhập được XML/ZIP.')
    });
  }

  // ==================== BỘ CHỌN PRESET 4 LUỒNG HÓA ĐƠN ====================
  applySyncPreset(preset: FdiInvoicePreset) {
    this.syncPreset = preset;
    if (preset === 'STANDARD_B2B') {
      this.syncPurchaseRegular = true; this.syncPurchaseSco = true;
      this.syncSoldRegular = true; this.syncSoldSco = false;
    } else if (preset === 'FULL_ALL') {
      this.syncPurchaseRegular = true; this.syncPurchaseSco = true;
      this.syncSoldRegular = true; this.syncSoldSco = true;
    } else if (preset === 'PURCHASE_ONLY') {
      this.syncPurchaseRegular = true; this.syncPurchaseSco = true;
      this.syncSoldRegular = false; this.syncSoldSco = false;
    } else if (preset === 'SOLD_ONLY') {
      this.syncPurchaseRegular = false; this.syncPurchaseSco = false;
      this.syncSoldRegular = true; this.syncSoldSco = false;
    } else if (preset === 'SCO_ONLY') {
      this.syncPurchaseRegular = false; this.syncPurchaseSco = true;
      this.syncSoldRegular = false; this.syncSoldSco = true;
    }
  }

  onSyncStreamToggle() {
    this.syncPreset = this.detectPreset(
      this.syncPurchaseRegular, this.syncPurchaseSco, this.syncSoldRegular, this.syncSoldSco);
  }

  applySchedulePreset(preset: FdiInvoicePreset) {
    this.scheduleForm.invoicePreset = preset;
    if (preset === 'STANDARD_B2B') {
      this.scheduleForm.purchaseRegular = true; this.scheduleForm.purchaseSco = true;
      this.scheduleForm.soldRegular = true; this.scheduleForm.soldSco = false;
    } else if (preset === 'FULL_ALL') {
      this.scheduleForm.purchaseRegular = true; this.scheduleForm.purchaseSco = true;
      this.scheduleForm.soldRegular = true; this.scheduleForm.soldSco = true;
    } else if (preset === 'PURCHASE_ONLY') {
      this.scheduleForm.purchaseRegular = true; this.scheduleForm.purchaseSco = true;
      this.scheduleForm.soldRegular = false; this.scheduleForm.soldSco = false;
    } else if (preset === 'SOLD_ONLY') {
      this.scheduleForm.purchaseRegular = false; this.scheduleForm.purchaseSco = false;
      this.scheduleForm.soldRegular = true; this.scheduleForm.soldSco = false;
    } else if (preset === 'SCO_ONLY') {
      this.scheduleForm.purchaseRegular = false; this.scheduleForm.purchaseSco = true;
      this.scheduleForm.soldRegular = false; this.scheduleForm.soldSco = true;
    }
  }

  onScheduleStreamToggle() {
    this.scheduleForm.invoicePreset = this.detectPreset(
      this.scheduleForm.purchaseRegular, this.scheduleForm.purchaseSco,
      this.scheduleForm.soldRegular, this.scheduleForm.soldSco);
  }

  private detectPreset(pr: boolean, ps: boolean, sr: boolean, ss: boolean): FdiInvoicePreset {
    if (pr && ps && sr && !ss) return 'STANDARD_B2B';
    if (pr && ps && sr && ss) return 'FULL_ALL';
    if (pr && ps && !sr && !ss) return 'PURCHASE_ONLY';
    if (!pr && !ps && sr && !ss) return 'SOLD_ONLY';
    if (!pr && ps && !sr && ss) return 'SCO_ONLY';
    return 'CUSTOM';
  }

  // ==================== QUẢN LÝ MODAL HẸN GIỜ TỰ ĐỘNG ====================
  openScheduleModal(existing?: FdiScheduleView | null) {
    this.scheduleTargetMode = 'SINGLE';
    this.batchCompanyFilter.set('');
    const target = existing ?? this.currentCompanySchedule();
    if (target) {
      this.selectedTaxCode.set(target.companyTaxCode);
      this.selectedBatchTaxCodes.set([target.companyTaxCode]);
      this.scheduleForm = {
        id: target.id,
        scheduleName: target.scheduleName,
        targetGroup: target.targetGroup,
        enabled: target.enabled,
        frequency: target.frequency,
        timeSlots: [...target.timeSlots],
        daysOfWeek: [...target.daysOfWeek],
        catchUpOnStartup: target.catchUpOnStartup,
        autoResumeOnLogin: target.autoResumeOnLogin,
        overlapDays: target.overlapDays,
        chunkDays: target.chunkDays,
        invoicePreset: target.invoicePreset,
        purchaseRegular: target.purchaseRegular,
        purchaseSco: target.purchaseSco,
        soldRegular: target.soldRegular,
        soldSco: target.soldSco,
        syncDepth: target.syncDepth,
        autoVerifySuppliers: target.autoVerifySuppliers,
        taxToKhaiDvc: target.taxToKhaiDvc,
        taxToKhaiTdt: target.taxToKhaiTdt,
        taxGiayNopTien: target.taxGiayNopTien,
        taxSeasonPeakDaily: target.taxSeasonPeakDaily,
        anchorFromDate: target.anchorFromDate ? target.anchorFromDate.slice(0, 10) : undefined
      };
    } else {
      this.scheduleForm = this.defaultScheduleForm();
      const comp = this.companies().find(c => c.taxCode === this.currentTaxCode());
      this.scheduleForm.scheduleName = comp?.companyName || this.companyName() || this.currentTaxCode();
      this.selectedBatchTaxCodes.set(this.currentTaxCode() ? [this.currentTaxCode()] : []);
    }
    this.scheduleModalOpen.set(true);
  }

  openBatchScheduleModal(preselectedTaxCodes?: string[]) {
    this.openScheduleModal(null);
    this.scheduleTargetMode = 'MULTI';
    const initial = preselectedTaxCodes && preselectedTaxCodes.length > 0
      ? preselectedTaxCodes
      : this.companies().map(c => c.taxCode);
    this.selectedBatchTaxCodes.set([...new Set(initial)]);
  }

  isBatchCompanySelected(taxCode: string) {
    return this.selectedBatchTaxCodes().includes(taxCode);
  }

  toggleBatchCompany(taxCode: string) {
    const cur = this.selectedBatchTaxCodes();
    if (cur.includes(taxCode)) {
      this.selectedBatchTaxCodes.set(cur.filter(x => x !== taxCode));
    } else {
      this.selectedBatchTaxCodes.set([...cur, taxCode]);
    }
  }

  selectAllBatchCompanies() {
    const visible = this.filteredBatchCompanies().map(c => c.taxCode);
    this.selectedBatchTaxCodes.set([...new Set([...this.selectedBatchTaxCodes(), ...visible])]);
  }

  clearBatchCompanies() {
    this.selectedBatchTaxCodes.set([]);
  }

  hasTimeSlot(slot: string) {
    return this.scheduleForm.timeSlots.includes(slot);
  }

  toggleTimeSlot(slot: string) {
    if (this.hasTimeSlot(slot)) {
      if (this.scheduleForm.timeSlots.length > 1) {
        this.scheduleForm.timeSlots = this.scheduleForm.timeSlots.filter(x => x !== slot);
      }
    } else {
      this.scheduleForm.timeSlots = [...this.scheduleForm.timeSlots, slot].sort();
    }
  }

  addCustomTimeSlot() {
    const val = (this.customTimeSlot || '').trim();
    if (!/^\d{2}:\d{2}$/.test(val)) return;
    if (!this.scheduleForm.timeSlots.includes(val)) {
      this.scheduleForm.timeSlots = [...this.scheduleForm.timeSlots, val].sort();
    }
  }

  hasWeekday(day: number) {
    return this.scheduleForm.daysOfWeek.includes(day);
  }

  toggleWeekday(day: number) {
    if (this.hasWeekday(day)) {
      if (this.scheduleForm.daysOfWeek.length > 1) {
        this.scheduleForm.daysOfWeek = this.scheduleForm.daysOfWeek.filter(d => d !== day);
      }
    } else {
      this.scheduleForm.daysOfWeek = [...this.scheduleForm.daysOfWeek, day];
    }
  }

  saveSchedule(andRunNow = false) {
    if (this.scheduleTargetMode === 'MULTI') {
      const targets = this.selectedBatchTaxCodes();
      if (targets.length === 0) {
        this.notice('Vui lòng tích chọn ít nhất 1 doanh nghiệp trong danh sách.', true);
        return;
      }
      this.busy.set(true);
      this.api.batchSaveSchedules(targets, this.scheduleForm, andRunNow).subscribe({
        next: savedList => {
          this.busy.set(false);
          this.scheduleModalOpen.set(false);
          this.loadSchedules();
          this.loadCoverage();
          if (andRunNow && savedList.length > 0) {
            this.beginSchedulePolling(savedList[0].companyTaxCode);
            this.notice(`Đã áp dụng lịch cho ${savedList.length} công ty và đưa vào hàng đợi đồng bộ tuần tự.`);
          } else {
            this.notice(`Đã lưu cấu hình lịch đồng bộ tự động cho ${savedList.length} doanh nghiệp.`);
          }
        },
        error: value => this.failed(value, 'Không lưu được lịch hàng loạt.')
      });
      return;
    }

    const taxCode = this.currentTaxCode();
    if (!taxCode) { this.notice('Vui lòng chọn hoặc nhập MST công ty trước.', true); return; }
    this.busy.set(true);
    this.api.saveSchedule(taxCode, this.scheduleForm).subscribe({
      next: saved => {
        this.busy.set(false);
        this.scheduleModalOpen.set(false);
        this.loadSchedules();
        this.loadCoverage(taxCode);
        if (andRunNow) {
          this.runScheduleNow(saved);
        } else {
          this.notice(`Đã lưu lịch tự động cho ${saved.companyName}. ${saved.nextPlannedRangeText}.`);
        }
      },
      error: value => this.failed(value, 'Không lưu được lịch đồng bộ.')
    });
  }

  isScheduleRowSelected(id: string) {
    return this.selectedScheduleIds().includes(id);
  }

  toggleScheduleRow(id: string) {
    const cur = this.selectedScheduleIds();
    if (cur.includes(id)) {
      this.selectedScheduleIds.set(cur.filter(x => x !== id));
    } else {
      this.selectedScheduleIds.set([...cur, id]);
    }
  }

  toggleAllScheduleRows(checked: boolean) {
    this.selectedScheduleIds.set(checked ? this.allSchedules().map(s => s.id) : []);
  }

  batchRunSelectedSchedules() {
    const ids = this.selectedScheduleIds();
    if (!ids.length) { this.notice('Vui lòng tích chọn ít nhất 1 lịch công ty trong bảng.', true); return; }
    this.busy.set(true);
    this.api.batchRunSchedules(ids).subscribe({
      next: runs => {
        this.busy.set(false);
        this.loadSchedules();
        if (runs.length > 0) {
          this.activeScheduleRun.set(runs[0]);
          this.beginSchedulePolling(runs[0].companyTaxCode);
        }
        this.notice(`Đã đưa ${runs.length} doanh nghiệp vào hàng đợi đồng bộ tuần tự.`);
      },
      error: value => this.failed(value, 'Không kích hoạt được đồng bộ hàng loạt.')
    });
  }

  batchEditSelectedSchedules() {
    const ids = this.selectedScheduleIds();
    if (!ids.length) { this.notice('Vui lòng tích chọn các công ty cần sửa lịch chung.', true); return; }
    const selectedRows = this.allSchedules().filter(s => ids.includes(s.id));
    if (selectedRows.length === 1) {
      this.openScheduleModal(selectedRows[0]);
      return;
    }
    this.openScheduleModal(selectedRows[0]);
    this.scheduleTargetMode = 'MULTI';
    this.selectedBatchTaxCodes.set([...new Set(selectedRows.map(s => s.companyTaxCode))]);
  }

  batchToggleSelectedSchedules(enabled: boolean) {
    const ids = this.selectedScheduleIds();
    if (!ids.length) { this.notice('Vui lòng tích chọn ít nhất 1 lịch trong bảng.', true); return; }
    this.busy.set(true);
    this.api.batchToggleSchedules(ids, enabled).subscribe({
      next: res => {
        this.busy.set(false);
        this.loadSchedules();
        this.notice(enabled
          ? `Đã bật lịch đồng bộ cho ${res.updatedCount} doanh nghiệp.`
          : `Đã tạm dừng lịch đồng bộ của ${res.updatedCount} doanh nghiệp.`);
      },
      error: value => this.failed(value, 'Không cập nhật được trạng thái hàng loạt.')
    });
  }

  batchDeleteSelectedSchedules() {
    const ids = this.selectedScheduleIds();
    if (!ids.length) { this.notice('Vui lòng tích chọn ít nhất 1 lịch trong bảng để xóa.', true); return; }
    this.busy.set(true);
    this.api.batchDeleteSchedules(ids).subscribe({
      next: res => {
        this.busy.set(false);
        this.selectedScheduleIds.set([]);
        this.loadSchedules();
        this.notice(`Đã xóa ${res.deletedCount} lịch đồng bộ đã chọn.`);
      },
      error: value => this.failed(value, 'Không xóa được các lịch đã chọn.')
    });
  }

  toggleScheduleActive(item: FdiScheduleView) {
    this.api.toggleSchedule(item.id, !item.enabled).subscribe({
      next: updated => {
        this.loadSchedules();
        this.notice(updated.enabled
          ? `Đã bật lịch đồng bộ cho ${updated.companyName}.`
          : `Đã tạm dừng lịch đồng bộ cho ${updated.companyName}.`);
      },
      error: value => this.failed(value, 'Không đổi được trạng thái lịch.')
    });
  }

  removeSchedule(item: FdiScheduleView) {
    this.api.deleteSchedule(item.id).subscribe({
      next: () => {
        this.loadSchedules();
        this.notice(`Đã xóa lịch của ${item.companyName}.`);
      },
      error: value => this.failed(value, 'Không xóa được lịch đồng bộ.')
    });
  }

  runScheduleNow(item: FdiScheduleView) {
    this.busy.set(true);
    const cleanToken = this.token.trim().replace(/^Bearer\s+/i, '');
    this.api.runScheduleNow(item.id, cleanToken ? { token: cleanToken } : {}).subscribe({
      next: run => {
        this.busy.set(false);
        this.selectedTaxCode.set(item.companyTaxCode);
        this.activeScheduleRun.set(run);
        this.notice(`Đã kích hoạt chạy đồng bộ ngay cho ${item.companyName}.`);
        this.beginSchedulePolling(item.companyTaxCode);
      },
      error: value => this.failed(value, 'Không kích hoạt được tác vụ đồng bộ.')
    });
  }

  // ==================== ĐỒNG BỘ THỦ CÔNG & KHỞI TẠO CÔNG TY MỚI ====================
  openSync(mode: 'RANGE' | 'ONBOARDING' = 'RANGE') {
    this.manualMode = mode;
    if (this.currentTaxCode()) {
      this.applyStoredCredentials(this.currentTaxCode());
    }
    this.syncOpen.set(true);
    this.refreshCaptcha();
  }

  refreshCaptcha() {
    const version = ++this.captchaVersion;
    this.captchaKey = '';
    this.captchaValue = '';
    this.captchaUrl.set(null);
    this.captchaOcrStatus.set('Đang tải CAPTCHA...');
    this.api.captcha().subscribe({
      next: value => {
        if (version !== this.captchaVersion) return;
        if (!value.success) { this.notice(value.message || 'Không tải được CAPTCHA.', true); return; }
        this.captchaKey = value.key;
        this.captchaUrl.set(this.sanitizer.bypassSecurityTrustUrl(
          'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(value.svg)));
        this.captchaOcrStatus.set('Đang nhận diện bằng RapidOCR...');
        const image = new Image();
        image.onload = () => {
          if (version !== this.captchaVersion) return;
          try {
            const canvas = document.createElement('canvas');
            canvas.width = image.naturalWidth || 200;
            canvas.height = image.naturalHeight || 40;
            const context = canvas.getContext('2d');
            if (!context) throw new Error('Canvas không khả dụng');
            context.fillStyle = '#fff';
            context.fillRect(0, 0, canvas.width, canvas.height);
            context.drawImage(image, 0, 0);
            const imageBase64 = canvas.toDataURL('image/png').split(',')[1];
            this.api.recognizeCaptcha(imageBase64).subscribe({
              next: result => {
                if (version !== this.captchaVersion) return;
                if (this.captchaValue.trim()) {
                  this.captchaOcrStatus.set('Đã giữ mã bạn nhập.');
                } else if (result.answer) {
                  this.captchaValue = result.answer;
                  this.captchaOcrStatus.set('RapidOCR đã điền mã; hãy kiểm tra trước khi đăng nhập.');
                } else {
                  this.captchaOcrStatus.set(result.message || 'Chưa nhận diện được; hãy nhập mã trong ảnh.');
                }
              },
              error: () => { if (version === this.captchaVersion) this.captchaOcrStatus.set('RapidOCR chưa sẵn sàng; hãy nhập mã trong ảnh.'); }
            });
          } catch {
            this.captchaOcrStatus.set('Không xử lý được ảnh; hãy nhập mã trong ảnh.');
          }
        };
        image.onerror = () => {
          if (version === this.captchaVersion) this.captchaOcrStatus.set('Không xử lý được ảnh; hãy nhập mã trong ảnh.');
        };
        image.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(value.svg);
      },
      error: value => {
        if (version !== this.captchaVersion) return;
        this.captchaOcrStatus.set('Không tải được CAPTCHA.');
        this.failed(value, 'Không tải được CAPTCHA.');
      }
    });
  }

  login() {
    if (!this.username || !this.password || !this.captchaValue || !this.captchaKey) {
      this.notice('Nhập tài khoản, mật khẩu và CAPTCHA.', true); return;
    }
    this.busy.set(true);
    this.api.login(this.username, this.password, this.captchaKey, this.captchaValue, this.currentTaxCode()).subscribe({
      next: value => {
        this.busy.set(false);
        if (value.success) {
          this.token = value.token;
          this.notice('Đăng nhập GDT thành công! Nếu công ty có lịch tạm dừng chờ Token, hệ thống sẽ tự chạy bù.');
          this.loadSchedules();
        } else {
          this.notice(value.message || 'Đăng nhập GDT thất bại.', true);
          this.refreshCaptcha();
        }
      },
      error: value => this.failed(value, 'Đăng nhập GDT thất bại.')
    });
  }

  sync() {
    const cleanToken = this.token.trim().replace(/^Bearer\s+/i, '');
    if (!cleanToken) { this.notice('Đăng nhập hoặc nhập token GDT.', true); return; }
    if (!this.syncPurchaseRegular && !this.syncPurchaseSco && !this.syncSoldRegular && !this.syncSoldSco) {
      this.notice('Hãy tích chọn ít nhất 1 luồng hóa đơn cần lấy.', true); return;
    }

    const taxCode = this.currentTaxCode();
    if (!taxCode) { this.notice('Chưa chọn công ty.', true); return; }

    this.busy.set(true);

    if (this.manualMode === 'ONBOARDING') {
      this.api.startOnboardingSync(taxCode, {
        token: cleanToken,
        scope: this.onboardingScope,
        customFrom: this.onboardingScope === 'CUSTOM' ? this.filter.from : undefined,
        invoicePreset: this.syncPreset,
        purchaseRegular: this.syncPurchaseRegular,
        purchaseSco: this.syncPurchaseSco,
        soldRegular: this.syncSoldRegular,
        soldSco: this.syncSoldSco,
        syncDepth: this.syncDepth,
        chunkDays: 7,
        includeTaxPortals: true,
        autoEnableDailySchedule: this.onboardingAutoSchedule,
        autoVerifySuppliers: this.syncAutoVerifySuppliers
      }).subscribe({
        next: run => {
          this.busy.set(false);
          this.syncOpen.set(false);
          this.activeScheduleRun.set(run);
          this.notice('Đã bắt đầu khởi tạo công ty mới (Ưu tiên lấy kỳ hiện tại trước → tải lùi lịch sử).');
          this.beginSchedulePolling(taxCode);
        },
        error: value => this.failed(value, 'Không bắt đầu được khởi tạo công ty mới.')
      });
      return;
    }

    this.api.startSyncJob(taxCode, {
      token: cleanToken,
      type: 'ALL',
      from: this.filter.from,
      to: this.filter.to,
      includeLines: this.syncDepth === 'FULL',
      downloadXml: this.syncDepth === 'FULL',
      preset: this.syncPreset,
      purchaseRegular: this.syncPurchaseRegular,
      purchaseSco: this.syncPurchaseSco,
      soldRegular: this.syncSoldRegular,
      soldSco: this.syncSoldSco,
      syncDepth: this.syncDepth,
      autoVerifySuppliers: this.syncAutoVerifySuppliers,
      forceRefresh: this.syncForceRefresh
    }).subscribe({
      next: job => {
        this.busy.set(false);
        this.syncOpen.set(false);
        this.syncJob.set(job);
        this.notice('Đã tạo tác vụ đồng bộ theo luồng đã chọn. Tiến độ đang cập nhật tự động.');
        this.beginPolling(taxCode, job.id);
      },
      error: value => this.failed(value, 'Không đồng bộ được GDT.')
    });
  }

  private loadLatestJob(taxCode: string) {
    const curJob = this.syncJob();
    if (this.pollHandle && curJob && ['PENDING', 'RUNNING'].includes(curJob.status) && this.pollTaxCode !== taxCode) {
      return;
    }
    this.stopPolling();
    this.api.latestSyncJob(taxCode).subscribe({
      next: job => {
        if (this.currentTaxCode() !== taxCode) return;
        this.syncJob.set(job);
        this.beginPolling(taxCode, job.id);
      },
      error: () => {
        if (!this.pollHandle) this.syncJob.set(null);
      }
    });
  }

  private loadLatestScheduleRun(taxCode: string) {
    const curRun = this.activeScheduleRun();
    if (this.schedulePollHandle && curRun && ['PENDING', 'RUNNING'].includes(curRun.status) && this.schedulePollTaxCode !== taxCode) {
      return;
    }
    this.stopSchedulePolling();
    this.api.latestScheduleRun(taxCode).subscribe({
      next: run => {
        if (this.currentTaxCode() !== taxCode) return;
        this.activeScheduleRun.set(run);
        this.beginSchedulePolling(taxCode);
      },
      error: () => {
        if (!this.schedulePollHandle) this.activeScheduleRun.set(null);
      }
    });
  }

  private beginPolling(taxCode: string, id: string) {
    this.stopPolling();
    if (['COMPLETED', 'PARTIAL', 'FAILED'].includes(this.syncJob()?.status || '')) return;
    this.pollTaxCode = taxCode;
    this.pollHandle = setInterval(() => this.api.syncJob(taxCode, id).subscribe({
      next: job => {
        this.syncJob.set(job);
        if (['COMPLETED', 'PARTIAL', 'FAILED'].includes(job.status)) {
          this.stopPolling();
          if (this.currentTaxCode() === taxCode) {
            this.load();
            this.loadCoverage(taxCode);
          }
          this.loadSchedules();
          this.notice(job.status === 'FAILED'
            ? `[${taxCode}] Đồng bộ thất bại: ${job.error || 'Không rõ lỗi'}`
            : `[${taxCode}] Đã lấy ${job.fetched} hóa đơn, thêm ${job.inserted}, cập nhật ${job.updated}.` +
              (job.warnings?.length ? ` Chi tiết: ${job.warnings.join(' | ')}` : ''),
            job.status === 'FAILED');
        }
      },
      error: () => { this.stopPolling(); this.notice('Mất kết nối theo dõi tác vụ. Tải lại trang để xem.', true); }
    }), 2000);
  }

  private beginSchedulePolling(taxCode: string) {
    this.stopSchedulePolling();
    const current = this.activeScheduleRun();
    if (current && !['PENDING', 'RUNNING'].includes(current.status)) return;
    this.schedulePollTaxCode = taxCode;
    this.schedulePollHandle = setInterval(() => this.api.latestScheduleRun(taxCode).subscribe({
      next: run => {
        const prevFast = this.activeScheduleRun()?.fastReadyCompleted;
        this.activeScheduleRun.set(run);
        this.loadSchedules();
        if (!prevFast && run.fastReadyCompleted && this.currentTaxCode() === taxCode) {
          this.load();
          this.loadCoverage(taxCode);
        }
        if (!['PENDING', 'RUNNING'].includes(run.status)) {
          this.stopSchedulePolling();
          if (this.currentTaxCode() === taxCode) {
            this.load();
            this.loadCoverage(taxCode);
          }
          this.loadSchedules();
          this.notice(run.progressMessage, run.status === 'FAILED' || run.status === 'NEED_REAUTH');
        }
      },
      error: () => this.stopSchedulePolling()
    }), 2000);
  }

  private stopPolling() { if (this.pollHandle) clearInterval(this.pollHandle); this.pollHandle = undefined; this.pollTaxCode = ''; }
  private stopSchedulePolling() { if (this.schedulePollHandle) clearInterval(this.schedulePollHandle); this.schedulePollHandle = undefined; this.schedulePollTaxCode = ''; }
  ngOnDestroy() { this.stopPolling(); this.stopSchedulePolling(); }

  weekdaySummary(days: number[]) {
    if (!days?.length) return 'T2–T6';
    if (days.length === 7) return 'Cả tuần (T2–CN)';
    if (days.length === 5 && [1, 2, 3, 4, 5].every(d => days.includes(d))) return 'T2–T6';
    const map: Record<number, string> = { 1: 'T2', 2: 'T3', 3: 'T4', 4: 'T5', 5: 'T6', 6: 'T7', 0: 'CN' };
    return days.map(d => map[d] || '').filter(Boolean).join(', ');
  }

  statusBadgeLabel(item: FdiScheduleView) {
    if (!item.enabled) return 'Tạm dừng';
    if (item.activeRun?.status === 'RUNNING') return 'Đang đồng bộ...';
    if (item.connectionState === 'SKIPPED_NO_ACCOUNT' || item.lastRunStatus === 'SKIPPED') return 'Bỏ qua (Chưa có TK)';
    if (item.connectionState === 'NEED_REAUTH') return 'Cần kết nối lại';
    if (item.retryCount > 0 && item.nextRetryAt) return `Chờ thử lại (${item.retryCount}/4)`;
    if (item.lastRunStatus === 'PARTIAL') return 'Đủ một phần (Chờ lấy bù)';
    return 'Đang hoạt động';
  }

  openInvoice(invoice: FdiSuiteInvoice) {
    this.api.detail(this.currentTaxCode(), invoice.id).subscribe({
      next: result => { this.selected.set(result); this.renderPreview(); },
      error: value => this.failed(value, 'Không tải được hóa đơn.')
    });
  }
  renderPreview() {
    const invoice = this.selected();
    if (!invoice) return;
    this.api.html(this.currentTaxCode(), invoice.id, this.standard()).subscribe({
      next: value => this.previewHtml.set(value),
      error: value => this.failed(value, 'Không tạo được bản xem trước.')
    });
  }
  closeInvoice() { this.selected.set(null); this.previewHtml.set(''); }
  downloadPdf() {
    const invoice = this.selected();
    if (!invoice) return;
    this.api.pdf(this.currentTaxCode(), invoice.id, this.standard()).subscribe({
      next: blob => this.api.download(blob, `HoaDon_${invoice.shdon}.pdf`),
      error: value => this.failed(value, 'Không tạo được PDF.')
    });
  }
  downloadXml() {
    const invoice = this.selected();
    if (!invoice) return;
    this.api.xml(this.currentTaxCode(), invoice.id).subscribe({
      next: blob => this.api.download(blob, `HoaDon_${invoice.shdon}.xml`),
      error: value => this.failed(value, 'Hóa đơn chưa có XML gốc.')
    });
  }
  setFlag(invoice: FdiSuiteInvoice, key: string, checked: boolean) {
    this.api.flags(this.currentTaxCode(), invoice.id, { [key]: checked }).subscribe({
      next: () => { this.load(); if (this.selected()?.id === invoice.id) this.openInvoice(invoice); },
      error: value => this.failed(value, 'Không lưu được trạng thái kê khai.')
    });
  }
  extractSuppliers() {
    this.busy.set(true);
    this.api.extractSuppliers(this.currentTaxCode()).subscribe({
      next: value => { this.busy.set(false); this.notice(`Đã trích xuất ${value.count} nhà cung cấp.`); this.load(); },
      error: value => this.failed(value, 'Không trích xuất được nhà cung cấp.')
    });
  }
  verifySuppliers() {
    this.busy.set(true);
    this.api.verifySuppliers(this.currentTaxCode()).subscribe({
      next: value => {
        this.busy.set(false);
        this.notice(`Đã kiểm tra ${value.checkedCount} nhà cung cấp; ${value.riskyCount} cần rà soát.`);
        this.load();
      },
      error: value => this.failed(value, 'Không kiểm tra được MST nhà cung cấp.')
    });
  }
  exportSuppliers() {
    this.api.suppliersExcel(this.currentTaxCode()).subscribe({
      next: blob => this.api.download(blob, `Nha_Cung_Cap_${this.currentTaxCode()}.xlsx`),
      error: value => this.failed(value, 'Không xuất được Excel nhà cung cấp.')
    });
  }
  exportPackage() {
    if (this.filter.from > this.filter.to) { this.notice('Khoảng ngày không hợp lệ.', true); return; }
    this.busy.set(true);
    this.api.export(this.currentTaxCode(), {
      type: this.exportType, from: this.filter.from, to: this.filter.to,
      includeHtml: this.includeHtml, includeXml: this.includeXml, includePdf: this.includePdf
    }).subscribe({
      next: blob => {
        this.busy.set(false);
        this.api.download(blob, `ETax_${this.currentTaxCode()}_${this.filter.from}_${this.filter.to}.zip`);
        this.notice('Đã tạo gói hồ sơ eTax. Xem ket-qua.json trong ZIP để kiểm tra cảnh báo.');
      },
      error: value => this.failed(value, 'Không xuất được gói hồ sơ eTax.')
    });
  }
  compare() {
    this.busy.set(true);
    this.api.parity(this.currentTaxCode()).subscribe({
      next: value => { this.busy.set(false); this.parity.set(value); },
      error: value => this.failed(value, 'Không đối chiếu được cơ sở dữ liệu tham chiếu.')
    });
  }

  // ==================== TỜ KHAI THUẾ, GNT & KHO DRIVE ====================
  downloadToKhai(id: string) {
    this.api.downloadToKhaiFile(this.currentTaxCode(), id).subscribe({
      next: blob => this.api.download(blob, `ToKhai_${id}.pdf`),
      error: value => this.failed(value, 'Chưa có tệp tờ khai đính kèm.')
    });
  }
  downloadTaxNotification(declarationId: string, notifId: string) {
    this.api.downloadTaxNotificationFile(this.currentTaxCode(), declarationId, notifId).subscribe({
      next: blob => this.api.download(blob, `ThongBao_${notifId}.pdf`),
      error: value => this.failed(value, 'Chưa có tệp thông báo CQT.')
    });
  }
  downloadTaxAttachment(declarationId: string, attId: string, fileName: string) {
    this.api.downloadTaxAttachmentFile(this.currentTaxCode(), declarationId, attId).subscribe({
      next: blob => this.api.download(blob, fileName || `DinhKem_${attId}`),
      error: value => this.failed(value, 'Chưa có tệp đính kèm.')
    });
  }
  downloadGnt(id: string) {
    this.api.downloadGntFile(this.currentTaxCode(), id).subscribe({
      next: blob => this.api.download(blob, `GNT_${id}.pdf`),
      error: value => this.failed(value, 'Chưa có tệp giấy nộp tiền đính kèm.')
    });
  }
  exportTaxZip() {
    this.busy.set(true);
    this.api.taxExport(this.currentTaxCode(), { from: this.filter.from, to: this.filter.to }).subscribe({
      next: blob => {
        this.busy.set(false);
        this.api.download(blob, `ToKhai_GNT_${this.currentTaxCode()}.zip`);
        this.notice('Đã xuất gói Tờ khai & Giấy nộp tiền.');
      },
      error: value => this.failed(value, 'Không xuất được gói Tờ khai & GNT.')
    });
  }
  needsDvcPortal(): boolean {
    return this.taxDocType === 'ALL' || this.taxDocType === 'TO_KHAI_DICH_VU_CONG';
  }
  needsTdtPortal(): boolean {
    return this.taxDocType === 'ALL' || this.taxDocType === 'TO_KHAI_THUE_DIEN_TU' || this.taxDocType === 'GIAY_NOP_TIEN';
  }
  tdtPortalCode(): 'THUE_DIEN_TU' | 'CA_NHAN' {
    return this.taxAccountType === 'CN' ? 'CA_NHAN' : 'THUE_DIEN_TU';
  }
  onTaxAccountTypeChange() {
    const baseMst = this.currentTaxCode().trim();
    const cur = this.taxUsername.trim();
    if (this.taxAccountType === 'DN' && (!cur || cur.toLowerCase() === baseMst.toLowerCase())) {
      this.taxUsername = `${baseMst}-ql`;
    } else if (this.taxAccountType === 'CN' && cur.toLowerCase() === `${baseMst}-ql`.toLowerCase()) {
      this.taxUsername = baseMst;
    }
    if (this.needsTdtPortal()) this.refreshTdtCaptcha(true);
  }
  onTaxDocTypeChange() {
    if (this.needsDvcPortal() && !this.dvcCaptchaImg()) this.refreshDvcCaptcha(false);
    if (this.needsTdtPortal() && !this.tdtCaptchaImg()) this.refreshTdtCaptcha(false);
  }
  applyTaxSyncQuickPeriod(preset: 'MONTH' | 'QUARTER' | 'YEAR' | 'LAST_YEAR' | 'SINCE_2022') {
    const now = new Date();
    const y = now.getFullYear();
    const m = now.getMonth();
    const fmt = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
    if (preset === 'MONTH') {
      this.taxSyncFrom = fmt(new Date(y, m, 1));
      this.taxSyncTo = fmt(now);
    } else if (preset === 'QUARTER') {
      const qStart = Math.floor(m / 3) * 3;
      this.taxSyncFrom = fmt(new Date(y, qStart, 1));
      this.taxSyncTo = fmt(now);
    } else if (preset === 'YEAR') {
      this.taxSyncFrom = `${y}-01-01`;
      this.taxSyncTo = fmt(now);
    } else if (preset === 'LAST_YEAR') {
      this.taxSyncFrom = `${y - 1}-01-01`;
      this.taxSyncTo = `${y - 1}-12-31`;
    } else {
      this.taxSyncFrom = '2022-01-01';
      this.taxSyncTo = fmt(now);
    }
  }
  openTaxSync() {
    const taxCode = this.currentTaxCode();
    if (taxCode) {
      this.applyStoredCredentials(taxCode);
      const comp = this.companies().find(c => c.taxCode.toLowerCase() === taxCode.toLowerCase());
      this.taxAccountType = (comp?.companyType === 'CN' ? 'CN' : 'DN');
      this.api.taxHistory(taxCode).subscribe({ next: h => this.taxHistory.set(h), error: () => {} });
    }
    if (!this.taxSyncFrom) this.taxSyncFrom = this.filter.from || `${new Date().getFullYear()}-01-01`;
    if (!this.taxSyncTo) this.taxSyncTo = this.filter.to || this.date(0);
    this.dvcCaptchaValue = '';
    this.tdtCaptchaValue = '';
    this.taxSyncOpen.set(true);
    if (this.needsDvcPortal()) this.refreshDvcCaptcha(true);
    if (this.needsTdtPortal()) this.refreshTdtCaptcha(true);
  }
  refreshDvcCaptcha(forceNew = true) {
    this.api.taxCaptcha('DICH_VU_CONG', forceNew ? undefined : (this.dvcSessionId || undefined)).subscribe({
      next: res => {
        this.dvcSessionId = res.sessionId;
        this.dvcCaptchaImg.set(res.captchaImageBase64 ? `data:image/png;base64,${res.captchaImageBase64}` : '');
      },
      error: value => this.failed(value, 'Không lấy được Captcha cổng Dịch vụ công.')
    });
  }
  refreshTdtCaptcha(forceNew = true) {
    const portal = this.tdtPortalCode();
    this.api.taxCaptcha(portal, forceNew ? undefined : (this.tdtSessionId || undefined)).subscribe({
      next: res => {
        this.tdtSessionId = res.sessionId;
        this.tdtCaptchaImg.set(res.captchaImageBase64 ? `data:image/png;base64,${res.captchaImageBase64}` : '');
      },
      error: value => this.failed(value, 'Không lấy được Captcha cổng Thuế điện tử.')
    });
  }
  runTaxSync() {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    if (!this.taxUsername.trim() || !this.taxPassword) {
      this.notice('Vui lòng nhập Tên đăng nhập và Mật khẩu cổng thuế.', true);
      return;
    }
    if (this.needsDvcPortal() && (!this.dvcSessionId || !this.dvcCaptchaValue.trim())) {
      this.notice('Vui lòng nhập mã Captcha cổng Dịch vụ công.', true);
      return;
    }
    if (this.needsTdtPortal() && (!this.tdtSessionId || !this.tdtCaptchaValue.trim())) {
      this.notice('Vui lòng nhập mã Captcha cổng Thuế điện tử.', true);
      return;
    }

    this.busy.set(true);
    const loginCalls: Array<ReturnType<ETaxApiService['taxPortalLogin']>> = [];
    const needDvc = this.needsDvcPortal();
    const needTdt = this.needsTdtPortal();
    if (needDvc) {
      loginCalls.push(this.api.taxPortalLogin({
        portal: 'DICH_VU_CONG',
        sessionId: this.dvcSessionId,
        taxCode,
        username: this.taxUsername.trim(),
        password: this.taxPassword,
        captchaCode: this.dvcCaptchaValue.trim(),
        accountType: this.taxAccountType
      }));
    }
    if (needTdt) {
      loginCalls.push(this.api.taxPortalLogin({
        portal: this.tdtPortalCode(),
        sessionId: this.tdtSessionId,
        taxCode,
        username: this.taxUsername.trim(),
        password: this.taxPassword,
        captchaCode: this.tdtCaptchaValue.trim(),
        accountType: this.taxAccountType
      }));
    }

    forkJoin(loginCalls).subscribe({
      next: results => {
        const failed = results.find(r => !r.success);
        if (failed) {
          this.busy.set(false);
          this.notice(failed.message || 'Đăng nhập cổng Thuế thất bại.', true);
          return;
        }
        let idx = 0;
        const dvcSid = needDvc ? results[idx++].sessionId : '';
        const tdtSid = needTdt ? results[idx++].sessionId : '';

        this.api.saveCompanyCredentials(taxCode, {
          companyType: this.taxAccountType,
          tdtUsername: this.taxUsername.trim(),
          tdtPassword: this.taxPassword
        }).subscribe({ next: () => this.loadCompanies(), error: () => {} });

        const jobs: Array<ReturnType<ETaxApiService['startTaxSyncJob']>> = [];
        if (this.taxDocType === 'ALL' || this.taxDocType === 'TO_KHAI_DICH_VU_CONG') {
          jobs.push(this.api.startTaxSyncJob(taxCode, {
            sessionId: dvcSid,
            documentType: 'TO_KHAI_DICH_VU_CONG',
            accountType: this.taxAccountType,
            tdtUsername: this.taxUsername.trim(),
            from: this.taxSyncFrom,
            to: this.taxSyncTo
          }));
        }
        if (this.taxDocType === 'ALL' || this.taxDocType === 'TO_KHAI_THUE_DIEN_TU') {
          jobs.push(this.api.startTaxSyncJob(taxCode, {
            sessionId: tdtSid,
            documentType: 'TO_KHAI_THUE_DIEN_TU',
            accountType: this.taxAccountType,
            tdtUsername: this.taxUsername.trim(),
            from: this.taxSyncFrom,
            to: this.taxSyncTo
          }));
        }
        if (this.taxDocType === 'GIAY_NOP_TIEN' || (this.taxDocType === 'ALL' && this.taxAccountType === 'DN')) {
          jobs.push(this.api.startTaxSyncJob(taxCode, {
            sessionId: tdtSid,
            documentType: 'GIAY_NOP_TIEN',
            accountType: this.taxAccountType,
            tdtUsername: this.taxUsername.trim(),
            from: this.taxSyncFrom,
            to: this.taxSyncTo
          }));
        }

        forkJoin(jobs).subscribe({
          next: () => {
            this.busy.set(false);
            this.taxSyncOpen.set(false);
            this.notice(`Đã gửi ${jobs.length} luồng đồng bộ Tờ khai & Giấy nộp tiền chạy nền.`);
            this.load();
          },
          error: err => this.failed(err, 'Không khởi tạo được tác vụ đồng bộ Thuế.')
        });
      },
      error: err => this.failed(err, 'Đăng nhập cổng Thuế thất bại.')
    });
  }
  deleteSyncedTaxData() {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    if (!confirm(`Xóa dữ liệu Tờ khai & Giấy nộp tiền đã đồng bộ của MST ${taxCode} từ ${this.taxSyncFrom} đến ${this.taxSyncTo}?`)) {
      return;
    }
    this.busy.set(true);
    this.api.deleteTaxData(taxCode, {
      dataType: 'ALL',
      from: this.taxSyncFrom,
      to: this.taxSyncTo,
      deleteFiles: true
    }).subscribe({
      next: res => {
        this.busy.set(false);
        this.notice(`Đã xóa ${res.deletedToKhai} tờ khai và ${res.deletedGiayNopTien} giấy nộp tiền.`);
        this.load();
      },
      error: err => this.failed(err, 'Không xóa được dữ liệu đã đồng bộ.')
    });
  }
  async pickLocalDocumentsFolder() {
    const ok = await this.documentsFolder.pickDocumentsFolder();
    this.notice(ok
      ? `Đã gắn thư mục lưu cục bộ: ${this.documentsFolder.linkedFolderName()}`
      : 'Trình duyệt chưa cấp quyền thư mục Documents.', !ok);
  }
  async approveVaultMember(memberId: string, role: 'ADMIN' | 'ACCOUNTANT' | 'VIEWER') {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    try {
      await this.vault.approveMember(taxCode, memberId, this.vaultActorSub, role);
      this.notice('Đã duyệt quyền truy cập kho công ty.');
    } catch (e: any) {
      this.notice(e?.error?.message || 'Không duyệt được thành viên.', true);
    }
  }
  async revokeVaultMember(memberId: string) {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    try {
      await this.vault.revokeMember(taxCode, memberId, this.vaultActorSub);
      this.notice('Đã thu hồi quyền truy cập kho.');
    } catch (e: any) {
      this.notice(e?.error?.message || 'Không thu hồi được quyền.', true);
    }
  }

  setInvoiceSubTab(tab: 'SOLD' | 'PURCHASE' | 'SUPPLIERS') {
    this.invoiceSubTab.set(tab);
    if (tab === 'SUPPLIERS') {
      this.section.set('SUPPLIERS');
      this.load();
    } else {
      this.section.set('INVOICES');
      this.filter.type = tab;
      this.search();
    }
  }

  setInvoiceView(mode: 'SUMMARY' | 'LINES') {
    this.invoiceViewMode.set(mode);
    this.load();
  }

  clearInvoiceFilters() {
    this.filter.partnerTaxCode = '';
    this.filter.buyerCccd = '';
    this.filter.invoiceState = '';
    this.filter.processingStatus = '';
    this.filter.templateCode = '';
    this.filter.symbol = '';
    this.filter.invoiceNumber = '';
    this.filter.onlyAuthorized = false;
    this.filter.offset = 0;
    this.load();
  }

  setPageSize(limit: number) {
    this.filter.limit = Number(limit) || 20;
    this.filter.offset = 0;
    this.load();
  }

  invoiceStatusLabel(tthai: number): string {
    switch (tthai) {
      case 2: return 'Thay thế';
      case 3: return 'Điều chỉnh';
      case 4: return 'Bị thay thế';
      case 5: return 'Bị điều chỉnh';
      case 6: return 'Đã hủy';
      default: return 'Mới';
    }
  }

  loadOverview() {
    this.loading.set(true);
    this.api.overview(this.overviewYear).subscribe({
      next: rows => {
        this.companyOverviewRows.set(rows);
        const taxCode = this.currentTaxCode();
        if (taxCode) {
          this.api.companyMonthlyOverview(taxCode, this.overviewYear).subscribe({
            next: m => { this.monthlyOverviewRows.set(m); this.loading.set(false); },
            error: () => this.loading.set(false)
          });
        } else {
          this.loading.set(false);
        }
      },
      error: err => this.failed(err, 'Không tải được tổng quan dữ liệu.')
    });
  }

  deleteTaxPeriodData() {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    if (!confirm(`Xóa dữ liệu Tờ khai & Giấy nộp tiền của MST ${taxCode} từ ${this.filter.from} đến ${this.filter.to}?`)) return;
    this.busy.set(true);
    this.api.deleteTaxData(taxCode, {
      dataType: 'ALL',
      from: this.filter.from,
      to: this.filter.to,
      deleteFiles: true
    }).subscribe({
      next: res => {
        this.busy.set(false);
        this.notice(`Đã xóa ${res.deletedToKhai} tờ khai và ${res.deletedGiayNopTien} giấy nộp tiền.`);
        this.load();
      },
      error: err => this.failed(err, 'Không xóa được dữ liệu Thuế.')
    });
  }

  private matchesTaxFilter(x: { maGiaoDich: string; toKhai: string; kyTinhThue: string; loaiToKhai: string }): boolean {
    const f = this.taxFilter;
    if (f.maGiaoDich && !(x.maGiaoDich || '').toLowerCase().includes(f.maGiaoDich.trim().toLowerCase())) return false;
    if (f.toKhai && !(x.toKhai || '').toLowerCase().includes(f.toKhai.trim().toLowerCase())) return false;
    if (f.kyTinhThue && !(x.kyTinhThue || '').toLowerCase().includes(f.kyTinhThue.trim().toLowerCase())) return false;
    if (f.loaiToKhai && !(x.loaiToKhai || '').toLowerCase().includes(f.loaiToKhai.trim().toLowerCase())) return false;
    return true;
  }

  applyQuickPeriod(preset: 'THIS_MONTH' | 'THIS_QUARTER' | 'THIS_YEAR' | 'LAST_YEAR' | 'FROM_2022') {
    const now = new Date();
    const y = now.getFullYear();
    const m = now.getMonth();
    const pad = (n: number) => String(n).padStart(2, '0');
    const toIso = (d: Date) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
    this.filter.to = toIso(now);
    if (preset === 'THIS_MONTH') this.filter.from = `${y}-${pad(m + 1)}-01`;
    else if (preset === 'THIS_QUARTER') this.filter.from = `${y}-${pad(Math.floor(m / 3) * 3 + 1)}-01`;
    else if (preset === 'THIS_YEAR') this.filter.from = `${y}-01-01`;
    else if (preset === 'LAST_YEAR') {
      this.filter.from = `${y - 1}-01-01`;
      this.filter.to = `${y - 1}-12-31`;
    } else {
      this.filter.from = '2022-01-01';
    }
    this.load();
  }

  clearTaxFilters() {
    this.taxFilter = { maGiaoDich: '', toKhai: '', kyTinhThue: '', loaiToKhai: '', noiNop: '', soChungTu: '' };
    this.applyQuickPeriod('THIS_YEAR');
  }

  syncMonthRange(month: number, year: number) {
    const pad = (n: number) => String(n).padStart(2, '0');
    const lastDay = new Date(year, month, 0).getDate();
    this.filter.from = `${year}-${pad(month)}-01`;
    this.filter.to = `${year}-${pad(month)}-${pad(lastDay)}`;
    this.openSync('RANGE');
  }
}
