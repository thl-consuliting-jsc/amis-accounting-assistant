import { MonthTargetStore } from '../../core/work/month-target';
import { ScreenHistory } from '../../core/work/screen-history';
import { CommonModule } from '@angular/common';
import { Component, computed, effect, inject, input, OnDestroy, output, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { DomSanitizer, SafeResourceUrl, SafeUrl } from '@angular/platform-browser';
import { Router } from '@angular/router';
import { firstValueFrom, forkJoin, map, of } from 'rxjs';
import { RunningWorkService, ServerWork } from '../../core/work/running-work.service';
import { DocumentsFolderService } from '../../core/storage/documents-folder.service';
import { PgliteVaultService } from '../../core/storage/pglite-vault.service';
import { CompanyVaultService, DriveVaultCategory, DriveVaultFile } from '../../core/auth/company-vault.service';
import { AuthService } from '../../core/auth/auth.service';
import { Access } from '../../core/auth/workspace';
import {
  FdiInvoicePreset, FdiParityReport, FdiRetryQueueItem, FdiSchedulerQueueSummary, FdiScheduleRunStatus, FdiScheduleUpsertPayload, FdiScheduleView,
  FdiStreamCoverageSummary, ETaxApiService, FdiSuiteCompany, FdiSuiteFilter, FdiSuiteHistory,
  FdiSuiteInvoice, OriginalLookup, FdiSuiteSupplier, FdiSuiteSyncJob, FdiSyncDepth, FdiInvoiceExportReport
} from './etax-api.service';
import { OriginalLookupDialogComponent } from './original-lookup-dialog.component';
import { httpErrorMessage } from '../../shared/http-error-message';
import { extractZipBlobToDirectory, pickExportDirectory, supportsDirectoryExport } from './zip-folder-export';
import { BankStatementsPanelComponent } from '../bank/bank-statements-panel.component';
import { CFlowContractsPanelComponent } from '../cflow/cflow-contracts-panel.component';
import { MasterDataPanelComponent } from '../master-data/master-data-panel.component';
import { Step5PanelComponent } from '../accounting-flow/step5-panel.component';
import { StepDocumentsPanelComponent } from '../drive/step-documents-panel.component';
import { DateFieldComponent } from '../../shared/date-field.component';
import { PageStat, PageTab, PageTabsComponent, StatStripComponent } from '../../shared/page';
import { ActionColumn, BulkActionsComponent, DataGridComponent, DateColumn, GridCellDirective, LocalGrid, NumberColumn, PillColumn, RemoteGrid, TextColumn } from '../../shared/data-grid';
import { LoginAlertComponent } from './login-alert.component';
import { groupReasons, splitReasons, LoginPortal, jobLoginProblem, scheduleLoginProblem, syncStatusLabel } from './login-problem';
import { InvoiceValidationResult, validateInvoice } from './invoice-validation';
import { BulkDownloadService } from '../../core/storage/bulk-download.service';

/** Màn có bảng riêng, tự tải dữ liệu của nó. */
const OWN_PANEL = ['BANK', 'STEP3', 'STEP4', 'STEP5', 'MASTER_A'];
const SCREENS_HERE = ['INVOICES', 'SUPPLIERS', 'TAX', 'SCHEDULES', 'HISTORY', 'OVERVIEW', ...OWN_PANEL];

@Component({
  selector: 'app-etax-workspace',
  standalone: true,
  imports: [CommonModule, FormsModule, OriginalLookupDialogComponent, BulkActionsComponent, DataGridComponent, GridCellDirective, PageTabsComponent, StatStripComponent, DateFieldComponent, LoginAlertComponent, BankStatementsPanelComponent, CFlowContractsPanelComponent, StepDocumentsPanelComponent, MasterDataPanelComponent, Step5PanelComponent],
  templateUrl: './etax-workspace.component.html',
  styleUrl: './etax-workspace.component.css'
})
export class ETaxWorkspaceComponent implements OnDestroy {
  readonly taxCode = input.required<string>();
  readonly rights = input<string[]>([]);
  readonly hideTopTabs = input<boolean>(false);
  readonly sectionChange = output<string>();
  private readonly access = inject(Access);
  can(permission: string, code = this.currentTaxCode()) {
    const assigned = this.access.current()?.companies[code] ?? (code === this.taxCode() ? this.rights() : []);
    return assigned.includes(permission);
  }
  canViewCombined(code = this.currentTaxCode()) {
    return this.can('EINVOICE:VIEW', code) && this.can('ETAX:VIEW', code) && this.can('GNT:VIEW', code);
  }
  canManageSchedule(code = this.currentTaxCode()) {
    return this.canViewCombined(code) && this.can('EINVOICE:SYNC', code) && this.can('ETAX:SYNC', code) && this.can('GNT:SYNC', code);
  }
  canStoreCredentials(code = this.currentTaxCode()) {
    return this.access.current()?.role === 'OWNER' && this.can('SECRET:MANAGE', code);
  }
  readonly invoiceSyncCompanies = computed(() => this.companies().filter(c =>
    this.can('EINVOICE:VIEW', c.taxCode) && this.can('EINVOICE:SYNC', c.taxCode)));
  readonly scheduleCompanies = computed(() => this.companies().filter(c => this.canManageSchedule(c.taxCode)));
  readonly editableSchedules = computed(() => this.allSchedules().filter(s => this.canManageSchedule(s.companyTaxCode)));
  readonly scheduleError = signal('');
  private scheduleTargetCode = '';
  readonly companyName = input<string>('');
  readonly api = inject(ETaxApiService);
  readonly documentsFolder = inject(DocumentsFolderService);
  readonly pgliteVault = inject(PgliteVaultService);
  readonly vault = inject(CompanyVaultService);
  readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  readonly driveLinkError = signal<string | null>(null);

  readonly currentCompanyRole = computed(() => {
    const sub = this.auth.currentUser()?.googleSub;
    if (!sub) return null;
    const member = this.vault.members().find(m => m.googleSub === sub && m.status === 'APPROVED');
    return member?.role ?? this.auth.currentUser()?.role ?? null;
  });

  readonly isVaultOwner = computed(() => this.currentCompanyRole() === 'OWNER');
  readonly canApproveGate3 = computed(() => {
    const iamRole = this.access.current()?.role;
    return iamRole === 'OWNER' || iamRole === 'CHIEF_ACCOUNTANT'; // đúng quyền mà máy chủ kiểm tra
  });
  readonly canManageVaultMembers = computed(() => {
    const r = this.currentCompanyRole();
    return r === 'OWNER' || r === 'ADMIN';
  });
  readonly sanitizer = inject(DomSanitizer);

  readonly companies = signal<FdiSuiteCompany[]>([]);
  readonly selectedTaxCode = signal('');
  readonly currentTaxCode = computed(() => this.selectedTaxCode() || this.taxCode());
  readonly section = signal<'INVOICES' | 'TAX' | 'BANK' | 'STEP3' | 'STEP4' | 'STEP5' | 'MASTER_A' | 'SCHEDULES' | 'OVERVIEW' | 'SUPPLIERS' | 'HISTORY' | 'EXPORT' | 'PARITY' | 'VAULT'>('INVOICES');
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

  readonly invoiceTotals = signal<{ preTax: number; tax: number; total: number } | null>(null);
  readonly kpiSummary = computed(() => {
    const srv = this.invoiceTotals();
    const items = this.invoices();
    return {
      count: this.total() || items.length,
      preTax: srv ? srv.preTax : items.reduce((s, x) => s + (x.tgtcthue || 0), 0),
      tax: srv ? srv.tax : items.reduce((s, x) => s + (x.tgtthue || 0), 0),
      total: srv ? srv.total : items.reduce((s, x) => s + (x.tgtttbso || 0), 0)
    };
  });

  readonly invoiceTabs: PageTab<'SOLD' | 'PURCHASE' | 'SUPPLIERS'>[] = [
    { key: 'SOLD', label: 'Bán ra' }, { key: 'PURCHASE', label: 'Mua vào' }, { key: 'SUPPLIERS', label: 'Kiểm tra nhà cung cấp' }];
  readonly scheduleTabs: PageTab<'SCHEDULES' | 'HISTORY'>[] = [
    { key: 'SCHEDULES', label: 'Lịch & tiến độ' }, { key: 'HISTORY', label: 'Lịch sử đồng bộ' }];
  readonly vaultTabs: PageTab<'VAULT' | 'EXPORT' | 'PARITY'>[] = [
    { key: 'VAULT', label: 'Kho Drive 10GB & Phân quyền' }, { key: 'EXPORT', label: 'Xuất bộ hồ sơ ZIP' }, { key: 'PARITY', label: 'Đối chiếu dữ liệu' }];
  readonly taxTabs = computed(() => {
    const declarations = this.can('ETAX:VIEW'), vouchers = this.can('GNT:VIEW');
    const all: PageTab<'DVC' | 'TDT' | 'GNT'>[] = [
      { key: 'DVC', label: 'Tờ khai (Dịch vụ công)' }, { key: 'TDT', label: 'Tờ khai (Thuế điện tử)' }, { key: 'GNT', label: 'Giấy nộp tiền' }];
    return all.filter(t => t.key === 'GNT' ? vouchers : declarations);
  });
  readonly overviewTabs = computed<PageTab<'ALL_COMPANIES' | 'MONTHLY_12'>[]>(() => [
    { key: 'ALL_COMPANIES', label: 'Toàn bộ công ty' },
    { key: 'MONTHLY_12', label: `Chi tiết 12 tháng (${this.overviewTaxCode() || this.currentTaxCode()})` }
  ]);

  readonly invoiceStats = computed<PageStat[]>(() => {
    const k = this.kpiSummary();
    return [
      { label: 'Số hóa đơn', value: k.count, icon: 'fa-regular fa-file-lines', tone: 'teal' },
      { label: 'Tổng chưa thuế', value: `${this.format(k.preTax)} đ`, icon: 'fa-solid fa-coins', tone: 'green' },
      { label: 'Tổng tiền thuế', value: `${this.format(k.tax)} đ`, icon: 'fa-solid fa-percent', tone: 'amber' },
      { label: 'Tổng thanh toán', value: `${this.format(k.total)} đ`, icon: 'fa-solid fa-calculator', tone: 'blue' }
    ];
  });
  /** Bấm vào ô thì bảng bên dưới chỉ còn các nhà cung cấp đó. */
  readonly supplierStatCards = computed<PageStat[]>(() => {
    const s = this.supplierStats();
    const only = (status: 'ALL' | 'ACTIVE' | 'UNCHECKED' | 'RISKY') => () => { this.supplierStatusFilter.set(status); this.onlyRiskySuppliers.set(false); };
    return [
      { label: 'Tổng nhà cung cấp', value: s.total, icon: 'fa-solid fa-building', tone: 'teal', run: only('ALL') },
      { label: 'Đang hoạt động', value: s.active, icon: 'fa-solid fa-circle-check', tone: 'green', run: only('ACTIVE') },
      { label: 'Chưa kiểm tra', value: s.unchecked, icon: 'fa-regular fa-clock', tone: 'blue', run: only('UNCHECKED') },
      { label: 'Rủi ro / Ngừng HĐ', value: s.risky, icon: 'fa-solid fa-triangle-exclamation', tone: 'amber', run: only('RISKY') }
    ];
  });
  readonly taxStats = computed<PageStat[]>(() => {
    const k = this.taxKpi(), tab = this.taxSubTab();
    const source: PageStat = { label: 'Nguồn hồ sơ', value: tab === 'DVC' ? 'Dịch vụ công' : 'Thuế điện tử', icon: 'fa-solid fa-desktop', tone: 'blue' };
    return tab === 'GNT' ? [
      { label: 'Tổng giấy nộp tiền', value: k.gntCount, icon: 'fa-solid fa-file-invoice-dollar', tone: 'teal' },
      { label: 'Nộp thuế thành công', value: `${k.gntSuccess}/${k.gntCount}`, icon: 'fa-regular fa-circle-check', tone: 'green' },
      { label: 'Tổng số tiền đã nộp', value: `${this.format(k.gntTotal)} đ`, icon: 'fa-solid fa-coins', tone: 'amber' },
      source
    ] : [
      { label: 'Tờ khai hiển thị', value: k.count, icon: 'fa-regular fa-file-lines', tone: 'teal' },
      { label: 'CQT đã chấp nhận', value: `${k.accepted}/${k.count}`, icon: 'fa-regular fa-circle-check', tone: 'green' },
      { label: 'Thông báo & tệp đính kèm', value: `${k.notifCount} thông báo · ${k.attCount} tệp`, icon: 'fa-solid fa-paperclip', tone: 'blue' },
      source
    ];
  });
  readonly overviewStatCards = computed<PageStat[]>(() => {
    const s = this.overviewStats();
    return [
      { label: 'Doanh nghiệp', value: `${s.companies} doanh nghiệp`, note: `Đủ TK: ${s.withAuth} - Thiếu TK: ${s.missingAuth}`, icon: 'fa-solid fa-building', tone: 'teal' },
      { label: 'Hóa đơn bán ra', value: `${s.soldCount} hóa đơn`, note: `Tổng: ${this.format(s.soldTotal)} đ`, icon: 'fa-solid fa-arrow-trend-up', tone: 'blue' },
      { label: 'Hóa đơn mua vào', value: `${s.purchaseCount} hóa đơn`, note: `Tổng: ${this.format(s.purchaseTotal)} đ`, icon: 'fa-solid fa-cart-shopping', tone: 'green' },
      { label: 'Tờ khai & XML gốc', value: `${s.taxDocs} tờ khai & GNT`, note: `Thiếu XML: ${s.missingXml} HĐ - ${s.missingData} Cty thiếu kỳ`, icon: 'fa-regular fa-file-lines', tone: 'amber' }
    ];
  });
  readonly companyStatCards = computed<PageStat[]>(() => {
    const co = this.selectedOverviewCompany();
    return co ? [
      { label: 'Hóa đơn Bán ra', value: `${co.soldCount} HĐ`, note: `${this.format(co.soldTotal)} đ (Thường ${co.soldRegularCount} - MTT ${co.soldScoCount})`, icon: 'fa-solid fa-arrow-trend-up', tone: 'blue' },
      { label: 'Hóa đơn Mua vào', value: `${co.purchaseCount} HĐ`, note: `${this.format(co.purchaseTotal)} đ (Thường ${co.purchaseRegularCount} - MTT ${co.purchaseScoCount})`, icon: 'fa-solid fa-cart-shopping', tone: 'green' },
      { label: 'XML gốc & Dòng hàng', value: co.missingXmlCount === 0 ? 'Đủ 100%' : `Thiếu ${co.missingXmlCount} HĐ`, note: `Thiếu ${co.missingXmlCount} XML`, icon: 'fa-regular fa-file-code', tone: 'amber', loud: co.missingXmlCount > 0 },
      { label: 'Tờ khai & Giấy nộp tiền', value: `${co.toKhaiCount + co.gntCount} chứng từ`, note: `DVC: ${co.dvcCount} - TĐT: ${co.tdtCount} - GNT: ${co.gntCount}`, icon: 'fa-regular fa-file-lines', tone: 'teal' },
      { label: 'Nhà cung cấp đầu vào', value: `${co.supplierCount} NCC`, note: `Đã kiểm tra: ${co.verifiedSupplierCount}`, icon: 'fa-solid fa-building', tone: 'teal' }
    ] : [];
  });

  // Searchable Company Picker (giống WPF)
  readonly companyPickerOpen = signal(false);
  readonly companyPickerSearch = signal('');
  readonly utilitiesMenuOpen = signal(false);
  readonly currentCompanyObj = computed(() =>
    this.companies().find(c => c.taxCode === this.currentTaxCode()) || null
  );
  readonly filteredPickerCompanies = computed(() => {
    const q = this.normalizeVi(this.companyPickerSearch());
    const list = this.companies();
    if (!q) return list;
    return list.filter(c =>
      this.normalizeVi(c.companyName).includes(q) || c.taxCode.toLowerCase().includes(q));
  });

  // Lọc 4 trạng thái NCC & Đồng bộ NCC theo khoảng ngày (WPF SyncSuppliersByDateWindow)
  readonly supplierStatusFilter = signal<'ALL' | 'UNCHECKED' | 'ACTIVE' | 'RISKY'>('ALL');
  readonly supplierByDateModalOpen = signal(false);
  supplierByDateForm = { from: this.date(-30), to: this.date(0), onlyMissing: true };

  // Modal Xuất đối soát Thuế (Gộp DVC + TĐT như FDI) & Xóa dữ liệu Thuế (WPF TaxExportWindow / TaxDeleteWindow)
  readonly directoryExportSupported = supportsDirectoryExport();
  readonly taxExportModalOpen = signal(false);
  taxExportForm = { source: 'ALL' as 'ALL' | 'DICH_VU_CONG' | 'THUE_DIEN_TU', from: `${new Date().getFullYear()}-01-01`, to: this.date(0) };
  readonly taxDeleteModalOpen = signal(false);
  taxDeleteForm = { dataType: 'ALL' as 'ALL' | 'tokhai' | 'giayNopTien', from: `${new Date().getFullYear()}-01-01`, to: this.date(0) };

  // Đồng bộ NHIỀU CÔNG TY song song (WPF SyncWindow Multi-Company) & Chi tiết lỗi (SyncResultWindow)
  readonly batchSyncModalOpen = signal(false);
  batchSyncSelected = new Set<string>();
  batchSyncParallelism = 4;
  batchSyncForm = { from: this.date(-30), to: this.date(0) };
  readonly batchSyncJob = signal<{
    id: string; status: string; parallelism: number; createdAt: string; finishedAt?: string;
    items: Array<{ taxCode: string; companyName: string; status: string; fetched: number; inserted: number; updated: number; message?: string; warnings?: string[] }>;
  } | null>(null);
  private batchSyncTimer: ReturnType<typeof setInterval> | null = null;
  readonly syncWarningsModalOpen = signal(false);

  private normalizeVi(text: string): string {
    return (text || '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/đ/g, 'd').replace(/Đ/g, 'D').toLowerCase().trim();
  }

  toggleCompanyPicker() {
    const next = !this.companyPickerOpen();
    this.companyPickerOpen.set(next);
    if (next) {
      this.utilitiesMenuOpen.set(false);
      window.setTimeout(() => {
        (document.querySelector('.company-search-input') as HTMLInputElement | null)?.focus();
        document.querySelector('.company-opt-row.selected')?.scrollIntoView({ block: 'nearest' });
      }, 20);
    } else {
      this.companyPickerSearch.set('');
    }
  }

  closeCompanyPicker() {
    this.companyPickerOpen.set(false);
    this.companyPickerSearch.set('');
  }

  pickCompany(taxCode: string) {
    this.selectCompany(taxCode);
    this.closeCompanyPicker();
  }

  companyInitials(c?: FdiSuiteCompany | null): string {
    if (!c) return 'DN';
    const raw = (c.companyName || '').trim();
    if (!raw || /^mst\s*\d+/i.test(raw)) {
      return (c.taxCode || 'DN').slice(-2);
    }
    const cleaned = raw
      .replace(/^(công\s*ty|cong\s*ty|cty|hộ\s*kinh\s*doanh|ho\s*kinh\s*doanh|hkd|doanh\s*nghiệp|chi\s*nhánh)\b/gi, '')
      .replace(/\b(tnhh|cổ\s*phần|co\s*phan|cp|mtv|tm|dv|thương\s*mại|dịch\s*vụ| một\s*thành\s*viên)\b/gi, ' ')
      .trim();
    const source = cleaned || raw;
    const words = source.split(/\s+/).filter(Boolean);
    if (words.length >= 2) {
      return (words[0][0] + words[words.length - 1][0]).toUpperCase();
    }
    return source.slice(0, 2).toUpperCase();
  }

  printPreview() {
    const iframe = document.querySelector('.preview-frame') as HTMLIFrameElement | null;
    if (iframe?.contentWindow) {
      iframe.contentWindow.focus();
      iframe.contentWindow.print();
    } else {
      window.print();
    }
  }

  openPreviewInNewTab() {
    const html = this.previewHtml();
    if (!html) return;
    const blob = new Blob([html], { type: 'text/html;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    window.open(url, '_blank', 'noopener');
    window.setTimeout(() => URL.revokeObjectURL(url), 60_000);
  }

  cancelActiveSyncJob() {
    const job = this.syncJob();
    const taxCode = this.currentTaxCode();
    if (!job || !taxCode) return;
    this.api.cancelSyncJob(taxCode, job.id).subscribe({
      next: () => {
        this.stopPolling();
        this.syncJob.set({ ...job, status: 'CANCELLED', error: 'Đã dừng đồng bộ.', progressMessage: 'Đã dừng đồng bộ.' });
        this.notice('Đã dừng tác vụ đồng bộ GDT.');
      },
      error: e => this.failed(e, 'Không dừng được tác vụ đồng bộ.')
    });
  }

  cancelActiveScheduleRun() {
    const taxCode = this.currentTaxCode();
    const run = this.activeScheduleRun();
    if (!taxCode || !run) return;
    this.api.cancelCompanyScheduleRun(taxCode).subscribe({
      next: () => {
        this.stopSchedulePolling();
        this.activeScheduleRun.set({ ...run, status: 'CANCELLED', phase: 'DONE', progressMessage: 'Đã dừng đồng bộ lịch theo yêu cầu.' });
        this.loadSchedules();
        this.loadQueueSummary();
        this.notice(`Đã dừng luồng đồng bộ lịch của MST ${taxCode}.`);
      },
      error: e => this.failed(e, 'Không dừng được luồng lịch đồng bộ.')
    });
  }

  stopAllBackgroundSchedules() {
    this.api.stopAllScheduleRuns().subscribe({
      next: res => {
        this.stopSchedulePolling();
        const cur = this.activeScheduleRun();
        if (cur && (cur.status === 'RUNNING' || cur.status === 'PENDING')) {
          this.activeScheduleRun.set({ ...cur, status: 'CANCELLED', phase: 'DONE', progressMessage: 'Đã dừng toàn bộ hàng đợi đồng bộ.' });
        }
        this.loadSchedules();
        this.loadQueueSummary();
        this.notice(`Đã dừng và xả hàng đợi đồng bộ nền (${res.stoppedCount} doanh nghiệp).`);
      },
      error: e => this.failed(e, 'Không dừng được hàng đợi đồng bộ.')
    });
  }

  openBatchSync(preselectTaxCodes?: string[]) {
    this.batchSyncSelected = new Set(this.invoiceSyncCompanies()
      .filter(c => preselectTaxCodes ? preselectTaxCodes.includes(c.taxCode) : c.hasToken)
      .map(c => c.taxCode));
    this.batchSyncJob.set(null);
    this.batchSyncModalOpen.set(true);
  }

  openBatchSyncMissingCompanies() {
    const missing = this.companyOverviewRows()
      .filter(r => r.missingXmlCount > 0 || r.coveredMonths < 12)
      .map(r => r.taxCode);
    this.openBatchSync(missing);
  }

  toggleBatchSyncCompany(taxCode: string) {
    if (this.batchSyncSelected.has(taxCode)) this.batchSyncSelected.delete(taxCode);
    else this.batchSyncSelected.add(taxCode);
  }

  selectCompaniesWithToken() {
    this.batchSyncSelected = new Set(this.invoiceSyncCompanies().filter(c => c.hasToken).map(c => c.taxCode));
  }

  startBatchSyncRun() {
    const taxCodes = Array.from(this.batchSyncSelected);
    if (!taxCodes.length) { this.notice('Vui lòng chọn ít nhất 1 doanh nghiệp.', true); return; }
    this.busy.set(true);
    this.api.startBatchSync({
      taxCodes,
      parallelism: this.batchSyncParallelism,
      template: {
        token: taxCodes.length === 1 && taxCodes[0] === this.currentTaxCode() ? this.token || '' : '',
        type: 'ALL',
        from: this.batchSyncForm.from,
        to: this.batchSyncForm.to,
        includeLines: true,
        downloadXml: true,
        syncDepth: 'FULL',
        forceRefresh: false,
        autoVerifySuppliers: false,
        soldRegular: true,
        soldSco: true,
        purchaseRegular: true,
        purchaseSco: true
      }
    }).subscribe({
      next: batch => {
        this.busy.set(false);
        this.batchSyncJob.set(batch);
        this.pollBatchSync(batch.id);
      },
      error: e => this.failed(e, 'Không khởi tạo được đồng bộ nhiều công ty.')
    });
  }

  private pollBatchSync(batchId: string) {
    if (this.batchSyncTimer) clearInterval(this.batchSyncTimer);
    this.batchSyncTimer = setInterval(() => {
      this.api.batchSyncStatus(batchId).subscribe({
        next: b => {
          this.batchSyncJob.set(b);
          if (b.status !== 'RUNNING') {
            const failed = b.items.filter(i => i.status === 'FAILED');
            if (failed.length) this.notice(`${failed.length} công ty chưa đồng bộ được: ${failed.map(i => i.taxCode).join(', ')}. Mở lại Đồng bộ nhiều công ty để xem lý do.`, true);
            if (this.batchSyncTimer) { clearInterval(this.batchSyncTimer); this.batchSyncTimer = null; }
            this.load();
          }
        },
        error: () => {
          if (this.batchSyncTimer) { clearInterval(this.batchSyncTimer); this.batchSyncTimer = null; }
        }
      });
    }, 2000);
  }

  cancelBatchSyncRun() {
    const b = this.batchSyncJob();
    if (!b) return;
    this.api.cancelBatchSync(b.id).subscribe({
      next: () => this.notice('Đã gửi lệnh hủy đồng bộ nhiều công ty.'),
      error: e => this.failed(e, 'Không hủy được đợt đồng bộ.')
    });
  }

  async runTaxExportModal() {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    const tag = this.taxExportForm.source === 'ALL'
      ? 'DVC_TDT'
      : (this.taxExportForm.source === 'THUE_DIEN_TU' ? 'TDT' : 'DVC');
    const fileName = `DoiSoat_Thue_${tag}_${taxCode}.zip`;
    const handle = await this.api.pickSaveFile(fileName);
    if (handle === 'cancelled') return;

    this.busy.set(true);
    try {
      const blob = await firstValueFrom(this.api.taxExport(taxCode, {
        source: this.taxExportForm.source,
        from: this.taxExportForm.from,
        to: this.taxExportForm.to
      }));
      this.busy.set(false);
      this.taxExportModalOpen.set(false);
      await this.api.saveBlob(blob, fileName, handle);
      this.notice(`Đã xuất gói đối soát Thuế (${tag}) thành công.`);
    } catch (e) {
      this.failed(e, 'Không xuất được gói đối soát Thuế.');
    }
  }

  async runTaxExportFolder() {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    if (!this.directoryExportSupported) {
      this.runTaxExportModal();
      return;
    }
    let dirHandle;
    try {
      dirHandle = await pickExportDirectory();
    } catch (err) {
      if ((err as { name?: string })?.name === 'AbortError') return;
      this.notice('Không thể mở hộp thoại chọn thư mục. Đang chuyển sang tải ZIP.', true);
      this.runTaxExportModal();
      return;
    }

    this.busy.set(true);
    try {
      const blob = await firstValueFrom(this.api.taxExport(taxCode, {
        source: this.taxExportForm.source,
        from: this.taxExportForm.from,
        to: this.taxExportForm.to
      }));
      const pickedSameMst = dirHandle.name.toLowerCase() === taxCode.toLowerCase();
      const { fileCount } = await extractZipBlobToDirectory(
        blob,
        dirHandle,
        pickedSameMst ? { stripPrefix: taxCode } : undefined
      );
      this.busy.set(false);
      this.taxExportModalOpen.set(false);
      const targetName = pickedSameMst ? dirHandle.name : `${dirHandle.name}/${taxCode}`;
      this.notice(`Đã xuất ${fileCount} tệp Thuế điện tử vào thư mục "${targetName}".`);
    } catch (e) {
      this.failed(e, 'Không xuất được thư mục đối soát Thuế.');
    }
  }

  runTaxDeleteModal() {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    this.busy.set(true);
    this.api.deleteTaxData(taxCode, {
      dataType: this.taxDeleteForm.dataType,
      from: this.taxDeleteForm.from,
      to: this.taxDeleteForm.to,
      deleteFiles: true
    }).subscribe({
      next: res => {
        this.busy.set(false);
        this.taxDeleteModalOpen.set(false);
        this.notice(`Đã xóa ${res.deletedToKhai} tờ khai và ${res.deletedGiayNopTien} giấy nộp tiền.`);
        this.load();
      },
      error: e => this.failed(e, 'Không xóa được dữ liệu Thuế.')
    });
  }

  runSuppliersSyncByDate() {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    this.busy.set(true);
    this.api.syncSuppliersByDate(
      taxCode,
      this.supplierByDateForm.from,
      this.supplierByDateForm.to,
      this.supplierByDateForm.onlyMissing
    ).subscribe({
      next: res => {
        this.busy.set(false);
        this.supplierByDateModalOpen.set(false);
        this.pgliteVault.invalidateSyncCheck(taxCode);
        this.notice(`Đã trích xuất ${res.extracted} NCC, kiểm tra ${res.checkedCount} MST (${res.riskyCount} rủi ro).`);
        this.load(true);
      },
      error: e => this.failed(e, 'Không đồng bộ được NCC theo khoảng ngày.')
    });
  }

  readonly overviewSubTab = signal<'ALL_COMPANIES' | 'MONTHLY_12'>('ALL_COMPANIES');
  readonly overviewTaxCode = signal('');
  overviewYear = new Date().getFullYear();
  readonly companyOverviewRows = signal<Array<{
    taxCode: string; companyName: string; hasGdtAccount: boolean; hasTdtAccount: boolean;
    soldCount: number; soldTotal: number; soldRegularCount: number; soldScoCount: number;
    purchaseCount: number; purchaseTotal: number; purchaseRegularCount: number; purchaseScoCount: number;
    totalInvoices: number; missingXmlCount: number; coveredMonths: number;
    toKhaiCount: number; gntCount: number; dvcCount: number; tdtCount: number;
    supplierCount: number; verifiedSupplierCount: number;
  }>>([]);
  readonly monthlyOverviewRows = signal<Array<{
    month: number; year: number; soldCount: number; soldTotal: number;
    purchaseCount: number; purchaseTotal: number; missingXmlCount: number;
    toKhaiCount: number; gntCount: number;
  }>>([]);
  readonly selectedOverviewCompany = computed(() =>
    this.companyOverviewRows().find(r => r.taxCode === (this.overviewTaxCode() || this.currentTaxCode())) || null
  );
  readonly taxMenuOpen = signal(false);
  readonly activeQuickPeriod = signal<'THIS_MONTH' | 'THIS_QUARTER' | 'THIS_YEAR' | 'LAST_YEAR' | 'FROM_2022' | ''>('THIS_MONTH');
  readonly showInvoiceFlags = signal(false);
  readonly checkDetailsOpen = signal(false);

  readonly selectedValidation = computed<InvoiceValidationResult | null>(() => {
    const inv = this.selected();
    if (!inv) return null;
    return this.checkInvoice(inv);
  });

  checkInvoice(invoice: FdiSuiteInvoice): InvoiceValidationResult {
    return validateInvoice(invoice, this.currentTaxCode(), this.currentCompanyObj()?.companyName || this.companyName());
  }

  invoiceCheckTooltip(invoice: FdiSuiteInvoice): string {
    const res = this.checkInvoice(invoice);
    const issues = res.checks.filter(c => c.severity !== 'ok').map(c => c.label);
    return issues.length ? issues.join(' • ') : 'Đầy đủ thông tin & cân khớp';
  }

  readonly monthlyInvoiceChart = computed(() => {
    const rows = this.monthlyOverviewRows();
    const isPurchase = this.filter.type === 'PURCHASE';
    const points = rows.map(r => ({
      month: r.month,
      label: `Tháng ${r.month}/${r.year}`,
      count: isPurchase ? r.purchaseCount : r.soldCount
    }));
    const active = points.filter(p => p.count > 0);
    const display = active.length >= 2
      ? points.slice(Math.max(0, points.findIndex(p => p.count > 0)), Math.min(12, points.map(p => p.count > 0).lastIndexOf(true) + 1)).slice(-6)
      : points.slice(0, 6);
    const hasData = display.some(p => p.count > 0);
    const rawMax = Math.max(4, ...display.map(p => p.count));
    const niceStep = Math.max(1, Math.ceil(rawMax / 4));
    const maxVal = niceStep * 4;
    const w = 820;
    const h = 94;
    const padLeft = 44;
    const padRight = 32;
    const padTop = 18;
    const padBottom = 22;
    const plotH = h - padTop - padBottom;
    const step = display.length > 1 ? (w - padLeft - padRight) / (display.length - 1) : 0;
    const yTicks = [4, 3, 2, 1].map(mult => {
      const val = niceStep * mult;
      const y = Math.round(padTop + plotH - ((val / maxVal) * plotH));
      return { val, label: this.format(val), y };
    });
    const baseY = padTop + plotH;
    const coords = display.map((p, i) => {
      const x = padLeft + i * step;
      const y = baseY - ((p.count / maxVal) * plotH);
      return { ...p, x: Math.round(x), y: Math.round(y) };
    });
    const linePath = coords.map((c, i) => `${i === 0 ? 'M' : 'L'}${c.x},${c.y}`).join(' ');
    const areaPath = coords.length
      ? `${linePath} L${coords[coords.length - 1].x},${baseY} L${coords[0].x},${baseY} Z`
      : '';
    return { hasData, coords, yTicks, padLeft, padRight, baseY, linePath, areaPath, width: w, height: h };
  });

  private readonly bulkDownload = inject(BulkDownloadService);
  /** Tải hàng loạt: `lanes` là 1 với PDF hóa đơn vì máy chủ phải dựng từng tờ. */
  private downloadInvoices(rows: FdiSuiteInvoice[], kind: 'pdf' | 'xml' | 'original-pdf'): void {
    const taxCode = this.currentTaxCode(), standard = this.standard();
    const label = kind === 'original-pdf' ? 'PDF gốc NCC' : kind.toUpperCase();
    const ext = kind === 'xml' ? 'xml' : 'pdf';
    const prefix = kind === 'original-pdf' ? 'HoaDonGoc_NCC' : `HoaDon_${kind.toUpperCase()}`;
    this.bulkDownload.start(taxCode, `Tải ${rows.length} hóa đơn (${label})`, `${prefix}_${taxCode}`, rows.map(x => ({
      name: `${x.nbmst || taxCode}_${x.khmshdon}_${x.khhdon}_${x.shdon}.${ext}`,
      get: () => kind === 'original-pdf'
        ? this.api.originalPdf(taxCode, x.id)
        : (kind === 'pdf' ? this.api.pdf(taxCode, x.id, standard) : this.api.xml(taxCode, x.id))
    })), kind === 'pdf' ? 1 : 3);
  }
  private downloadDeclarations(rows: Array<{ id: string; maGiaoDich: string }>): void {
    const taxCode = this.currentTaxCode();
    this.bulkDownload.start(taxCode, `Tải ${rows.length} tờ khai`, `ToKhai_${taxCode}`,
      rows.map(x => ({ name: `ToKhai_${x.maGiaoDich || x.id}.pdf`, get: () => this.api.downloadToKhaiFile(taxCode, x.id) })));
  }
  private downloadVouchers(rows: Array<{ id: string; soGnt: string }>): void {
    const taxCode = this.currentTaxCode();
    this.bulkDownload.start(taxCode, `Tải ${rows.length} giấy nộp tiền`, `GiayNopTien_${taxCode}`,
      rows.map(x => ({ name: `GNT_${x.soGnt || x.id}.pdf`, get: () => this.api.downloadGntFile(taxCode, x.id) })));
  }

  /** Máy chủ trả từng trang hóa đơn, nên trang, số dòng và cách sắp xếp nằm trong bộ lọc gửi đi. */
  readonly invoiceGrid = new RemoteGrid<FdiSuiteInvoice>({
    unit: 'hóa đơn', empty: 'Không có hóa đơn phù hợp điều kiện lọc.', id: x => x.id,
    bulkScope: () => this.currentTaxCode() + this.filter.type,
    bulk: [
      { icon: 'fa-solid fa-file-arrow-down', label: 'PDF gốc', title: 'Tải hóa đơn gốc PDF của nhà cung cấp (tự động lưu kho Drive)', hidden: () => !this.can('EINVOICE:EXPORT'), run: rows => this.downloadInvoices(rows, 'original-pdf') },
      { icon: 'fa-solid fa-download', label: 'PDF', title: 'Tải PDF mẫu hệ thống', hidden: () => !this.can('EINVOICE:EXPORT'), run: rows => this.downloadInvoices(rows, 'pdf') },
      { icon: 'fa-solid fa-download', label: 'XML', title: 'Tải XML', hidden: () => !this.can('EINVOICE:EXPORT'), run: rows => this.downloadInvoices(rows, 'xml') }
    ],
    rows: () => this.invoices(), total: () => this.total(),
    state: () => ({ page: Math.floor(this.filter.offset / (this.filter.limit || 20)) + 1, pageSize: this.filter.limit }),
    load: ({ page, pageSize, sort }) => {
      this.filter.limit = pageSize;
      this.filter.offset = (page - 1) * pageSize;
      this.filter.sortBy = sort?.key;
      this.filter.sortDir = sort ? (sort.direction === 1 ? 'asc' : 'desc') : undefined;
      this.load();
    },
    columns: [
      new TextColumn({ key: 'shdon', label: 'Số HĐ', value: x => x.shdon }),
      new TextColumn({ key: 'khhdon', label: 'Ký hiệu', value: x => x.khhdon }),
      new DateColumn({ key: 'tdlap', label: 'Ngày lập', value: x => x.tdlap }),
      new TextColumn({ key: 'partnerName', label: () => this.filter.type === 'PURCHASE' ? 'Tên bên bán' : 'Tên bên mua', sortable: false, maxWidth: 320, minWidth: 110, value: x => this.filter.type === 'PURCHASE' ? x.nbten : x.nmten }),
      new TextColumn({ key: 'partnerTaxCode', label: () => this.filter.type === 'PURCHASE' ? 'MST bên bán' : 'MST bên mua', value: x => this.filter.type === 'PURCHASE' ? x.nbmst : x.nmmst }),
      new NumberColumn({ key: 'tgtcthue', label: 'Chưa thuế', value: x => x.tgtcthue, text: x => this.format(x.tgtcthue) }),
      new NumberColumn({ key: 'tgtthue', label: 'Thuế', value: x => x.tgtthue, text: x => this.format(x.tgtthue) }),
      new NumberColumn({ key: 'tgtttbso', label: 'Thanh toán', look: 'strong', value: x => x.tgtttbso, text: x => this.format(x.tgtttbso) }),
      new PillColumn({ key: 'tthai', label: 'Trạng thái', pill: x => ({
        text: this.invoiceStatusLabel(x.tthai),
        tone: x.tthai === 1 ? 'ok' : x.tthai === 6 ? 'danger' : 'info',
        icon: x.tthai === 1 ? 'fa-circle' : x.tthai === 6 ? 'fa-xmark' : 'fa-rotate'
      }) }),
      new TextColumn({ key: 'check', label: 'Kiểm tra', sortable: false, value: () => '' }),
      new TextColumn({ key: 'originalPdf', label: 'HĐ gốc', sortable: false, align: 'center', value: () => '' }),
      new TextColumn({ key: 'khmshdon', label: 'Mẫu', sortable: false, hidden: () => !this.showInvoiceFlags(), value: x => x.khmshdon }),
      ...([['notDeclared', 'Không KK'], ['rejected', 'Từ chối KK'], ['notDeductible', 'Không ĐK KT']] as const).map(([key, label]) =>
        new TextColumn<FdiSuiteInvoice>({ key, label, sortable: false, align: 'center', hidden: () => !this.showInvoiceFlags(), value: () => '' })),
      new ActionColumn({ key: 'open', label: 'Xem / In', actions: [
        { icon: 'fa-regular fa-eye', title: 'Xem hóa đơn', run: x => this.openInvoice(x) },
        { icon: 'fa-solid fa-print', title: 'In / Xuất', run: x => this.openInvoice(x, true) }
      ] })
    ]
  });

  readonly lineGrid = new LocalGrid<ReturnType<typeof this.flatLines>[number]>({
    unit: 'dòng', empty: 'Chưa có dòng chi tiết hóa đơn trong kỳ đã chọn.', id: (_, i) => i, pageSize: 50, rows: () => this.flatLines(),
    columns: [
      new TextColumn({ key: 'khmshdon', label: 'Mẫu', value: x => x.khmshdon }),
      new TextColumn({ key: 'khhdon', label: 'Ký hiệu', value: x => x.khhdon }),
      new TextColumn({ key: 'shdon', label: 'Số HĐ', value: x => x.shdon }),
      new DateColumn({ key: 'tdlap', label: 'Ngày lập', value: x => x.tdlap }),
      new TextColumn({ key: 'partnerTaxCode', label: 'MST đối tác', value: x => x.partnerTaxCode }),
      new TextColumn({ key: 'mhhdvu', label: 'Mã hàng', value: x => x.mhhdvu }),
      new TextColumn({ key: 'ten', label: 'Tên hàng hóa, dịch vụ', maxWidth: 320, value: x => x.ten }),
      new TextColumn({ key: 'dvtinh', label: 'ĐVT', value: x => x.dvtinh }),
      new NumberColumn({ key: 'sluong', label: 'SL', value: x => x.sluong }),
      new NumberColumn({ key: 'dgia', label: 'Đơn giá', value: x => x.dgia, text: x => this.format(x.dgia) }),
      new NumberColumn({ key: 'thtien', label: 'Thành tiền', value: x => x.thtien, text: x => this.format(x.thtien) }),
      new TextColumn({ key: 'ltsuat', label: 'Thuế suất', value: x => x.ltsuat }),
      new NumberColumn({ key: 'tthue', label: 'Tiền thuế', value: x => x.tthue, text: x => this.format(x.tthue) })
    ]
  });

  readonly activeTaxRows = computed(() =>
    this.taxSubTab() === 'DVC' ? this.dvcDeclarations() : this.tdtDeclarations()
  );

  readonly declarationGrid = new LocalGrid<ReturnType<typeof this.activeTaxRows>[number]>({
    unit: 'tờ khai', empty: 'Chưa có dữ liệu tờ khai trong kỳ đã chọn.', id: x => x.id, pageSize: 10, rows: () => this.activeTaxRows(),
    bulkScope: () => this.currentTaxCode() + this.taxSubTab(),
    bulk: [{ icon: 'fa-solid fa-download', label: 'Tải tệp', hidden: () => !this.can('ETAX:EXPORT'), run: rows => this.downloadDeclarations(rows) }],
    columns: [
      new TextColumn({ key: 'maGiaoDich', label: 'Mã giao dịch', value: x => x.maGiaoDich }),
      new TextColumn({ key: 'toKhai', label: 'Tờ khai / Phụ lục', look: 'strong', wrap: true, maxWidth: 320, value: x => x.toKhai }),
      new TextColumn({ key: 'kyTinhThue', label: 'Kỳ tính thuế', value: x => x.kyTinhThue }),
      new TextColumn({ key: 'loaiToKhai', label: 'Loại tờ khai', value: x => x.loaiToKhai }),
      new TextColumn({ key: 'lanNop', label: 'Lần nộp', value: x => x.lanNop }),
      new DateColumn({ key: 'ngayNop', label: 'Ngày nộp', time: true, value: x => x.ngayNop }),
      new PillColumn({ key: 'trangThai', label: 'Trạng thái', pill: x => {
        const accepted = (x.trangThai || '').toLowerCase().includes('chấp nhận');
        return { text: x.trangThai || '', tone: accepted ? 'ok' : 'warn', icon: accepted ? 'fa-circle-check' : 'fa-clock' };
      } }),
      new ActionColumn({ key: 'files', label: 'Tệp & Thông báo', actions: [
        { icon: 'fa-solid fa-download', title: 'Tải tệp tờ khai', hidden: () => !this.can('ETAX:EXPORT'), run: x => this.downloadToKhai(x.id) },
        { icon: 'fa-regular fa-bell', title: 'Xem thông báo và tệp đính kèm', run: x => this.selectedTaxDeclaration.set(x) }
      ] })
    ]
  });

  readonly voucherGrid = new LocalGrid<ReturnType<typeof this.filteredTaxVouchers>[number]>({
    unit: 'chứng từ', empty: 'Chưa có giấy nộp tiền trong kỳ đã chọn.', id: x => x.id, pageSize: 10, rows: () => this.filteredTaxVouchers(),
    bulkScope: () => this.currentTaxCode(),
    bulk: [{ icon: 'fa-solid fa-download', label: 'Tải tệp', hidden: () => !this.can('GNT:EXPORT'), run: rows => this.downloadVouchers(rows) }],
    columns: [
      new TextColumn({ key: 'maGiaoDich', label: 'Mã giao dịch', value: x => x.maGiaoDich }),
      new TextColumn({ key: 'soGnt', label: 'Số giấy nộp tiền', value: x => x.soGnt }),
      new NumberColumn({ key: 'soTien', label: 'Số tiền', look: 'strong', value: x => x.soTien }),
      new TextColumn({ key: 'loaiTien', label: 'Loại tiền', value: x => x.loaiTien }),
      new PillColumn({ key: 'trangThai', label: 'Trạng thái', pill: x => ({ text: x.trangThai || '', tone: 'ok', icon: 'fa-circle-check' }) }),
      new DateColumn({ key: 'ngayLapGNT', label: 'Ngày lập GNT', value: x => x.ngayLapGNT }),
      new TextColumn({ key: 'ngayNopThue', label: 'Ngày nộp thuế', value: x => x.ngayNopThue }),
      new TextColumn({ key: 'nganHang', label: 'Ngân hàng', maxWidth: 260, value: x => x.nganHang }),
      new ActionColumn({ key: 'files', label: 'Tệp', actions: [
        { icon: 'fa-solid fa-download', title: 'Tải tệp giấy nộp tiền', hidden: () => !this.can('GNT:EXPORT'), run: x => this.downloadGnt(x.id) }
      ] })
    ]
  });

  resetTaxPages(): void { this.declarationGrid.reset(); this.voucherGrid.reset(); }

  async exportPgliteSnapshot() {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    try {
      const { blob, fileName, rowCount } = await this.pgliteVault.exportSnapshotBlob(taxCode);
      await this.api.saveBlob(blob, fileName);
      this.notice(`Đã xuất gói đồng bộ PGlite (${rowCount} hóa đơn) dạng ${fileName}.`);
    } catch (err) {
      this.failed(err, 'Không xuất được gói đồng bộ PGlite.');
    }
  }

  async importPgliteSnapshot(event: Event) {
    const input = event.target as HTMLInputElement | null;
    const file = input?.files?.[0];
    if (input) input.value = '';
    const taxCode = this.currentTaxCode();
    if (!file || !taxCode) return;
    try {
      const { importedCount } = await this.pgliteVault.importSnapshotBlob(taxCode, file);
      this.notice(`Đã nạp ${importedCount} hóa đơn vào PGlite cục bộ cho MST ${taxCode}.`);
      this.load();
    } catch (err) {
      this.failed(err, 'Không nạp được gói đồng bộ PGlite.');
    }
  }

  async clearPgliteLocalDb() {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    try {
      await this.pgliteVault.clearCompanyDb(taxCode);
      this.notice(`Đã xóa cache PGlite cục bộ của MST ${taxCode}.`);
    } catch (err) {
      this.failed(err, 'Không xóa được cache PGlite.');
    }
  }

  selectDriveCategory(category: DriveVaultCategory) {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    void this.vault.loadDriveFiles(taxCode, category);
  }

  refreshVaultPanel() {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    void this.vault.loadVault(taxCode);
  }

  async linkCompanyDriveVault() {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    this.driveLinkError.set(null);
    const companyName = this.companies().find(c => c.taxCode === taxCode)?.companyName || taxCode;
    try {
      await this.auth.startLinkCompanyDriveVault(taxCode, companyName, '/etax');
    } catch (err: unknown) {
      const msg = (err as { error?: { message?: string }; message?: string })?.error?.message
        || (err as { message?: string })?.message
        || 'Không khởi tạo được luồng liên kết Google Drive.';
      this.driveLinkError.set(msg);
      this.notice(msg, true);
    }
  }

  async uploadFileToDrive(event: Event) {
    const input = event.target as HTMLInputElement | null;
    const file = input?.files?.[0];
    if (input) input.value = '';
    const taxCode = this.currentTaxCode();
    if (!file || !taxCode) return;
    try {
      const uploaded = await this.vault.uploadDriveFile(taxCode, this.vault.driveCategory(), file);
      this.notice(`Đã tải "${uploaded.name}" lên thư mục ${uploaded.folderCategory} trên Google Drive.`);
    } catch (err) {
      this.failed(err, 'Không tải được tệp lên Google Drive.');
    }
  }

  async pushPgliteToDrive() {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    try {
      const res = await this.pgliteVault.pushCompanySnapshotToDrive(taxCode, true);
      if (!res) {
        this.notice('Chưa có dữ liệu trong PGlite cục bộ để đẩy lên Google Drive.', true);
        return;
      }
      if (res.duplicate) {
        this.notice(`Gói dữ liệu trên Google Drive đã khớp mới nhất (${res.meta.rowCount} bản ghi).`);
      } else {
        this.notice(`Đã đẩy gói PGlite chuẩn (${res.meta.rowCount} bản ghi: ${res.meta.fileName}) lên Google Drive.`);
      }
    } catch (err) {
      this.failed(err, 'Không đẩy được gói PGlite lên Google Drive.');
    }
  }

  async pullLatestPgliteFromDrive() {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    try {
      const { importedCount } = await this.pgliteVault.pullCompanySnapshotFromDrive(taxCode);
      this.notice(`Đã tự động tải và nạp ${importedCount} bản ghi mới nhất từ Kho Google Drive vào PGlite cục bộ.`);
      this.load(false);
    } catch (err) {
      this.failed(err, 'Chưa có gói đồng bộ trên Kho Google Drive hoặc không tải được.');
    }
  }

  async downloadFileFromDrive(item: DriveVaultFile) {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    try {
      const blob = await firstValueFrom(this.vault.downloadDriveFileBlob(taxCode, item.fileId));
      await this.api.saveBlob(blob, item.name);
      this.notice(`Đã tải tệp "${item.name}" từ Google Drive.`);
    } catch (err) {
      this.failed(err, `Không tải được tệp "${item.name}" từ Google Drive.`);
    }
  }

  async restorePgliteFromDrive(item: DriveVaultFile) {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    try {
      const blob = await firstValueFrom(this.vault.downloadDriveFileBlob(taxCode, item.fileId));
      const file = new File([blob], item.name, { type: item.mimeType || 'application/gzip' });
      const { importedCount } = await this.pgliteVault.importSnapshotBlob(taxCode, file);
      this.notice(`Đã nạp ${importedCount} hóa đơn từ Drive "${item.name}" vào PGlite cục bộ.`);
      this.load();
    } catch (err) {
      this.failed(err, `Không nạp được gói "${item.name}" từ Google Drive.`);
    }
  }

  formatDriveSize(bytes: number): string {
    if (!bytes) return '—';
    if (bytes < 1024) return `${bytes} B`;
    if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
    return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
  }

  invoiceStreamCount(item: FdiScheduleView): number {
    return (item.purchaseRegular ? 1 : 0) + (item.purchaseSco ? 1 : 0) + (item.soldRegular ? 1 : 0) + (item.soldSco ? 1 : 0);
  }

  invoiceStreamTooltip(item: FdiScheduleView): string {
    const names = [
      item.purchaseRegular ? 'Mua vào thường' : '',
      item.purchaseSco ? 'Mua vào máy tính tiền' : '',
      item.soldRegular ? 'Bán ra thường' : '',
      item.soldSco ? 'Bán ra máy tính tiền' : ''
    ].filter(Boolean);
    return names.length ? names.join(', ') : 'Chưa bật luồng hóa đơn';
  }

  taxStreamCount(item: FdiScheduleView): number {
    return (item.taxToKhaiDvc ? 1 : 0) + (item.taxToKhaiTdt ? 1 : 0) + (item.taxGiayNopTien ? 1 : 0);
  }

  taxStreamTooltip(item: FdiScheduleView): string {
    const names = [
      item.taxToKhaiDvc ? 'Tờ khai Dịch vụ công' : '',
      item.taxToKhaiTdt ? 'Tờ khai Thuế điện tử' : '',
      item.taxGiayNopTien ? 'Giấy nộp tiền' : ''
    ].filter(Boolean);
    return names.length ? names.join(', ') : 'Chưa bật luồng tờ khai & GNT';
  }

  streamIconClass(stream: string): string {
    switch (stream) {
      case 'PURCHASE_REGULAR': return 'fa-solid fa-download';
      case 'PURCHASE_SCO': return 'fa-solid fa-cash-register';
      case 'SOLD_REGULAR': return 'fa-solid fa-upload';
      case 'SOLD_SCO': return 'fa-solid fa-store';
      case 'TO_KHAI_DVC': return 'fa-solid fa-landmark';
      case 'TO_KHAI_TDT': return 'fa-solid fa-file-invoice';
      case 'GIAY_NOP_TIEN': return 'fa-solid fa-money-bill-wave';
      default: return 'fa-regular fa-file-lines';
    }
  }

  streamIconTone(stream: string): string {
    if (stream.startsWith('PURCHASE')) return 'teal';
    if (stream.startsWith('SOLD')) return 'green';
    if (stream.startsWith('TO_KHAI')) return 'blue';
    return 'amber';
  }

  readonly taxSubTab = signal<'DVC' | 'TDT' | 'GNT'>('DVC');
  readonly exportModalOpen = signal(false);
  readonly pendingInvoiceExport = signal<{
    taxCode: string; report: FdiInvoiceExportReport; save: () => Promise<string | null>
  } | null>(null);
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
      missingXml: rows.reduce((s, r) => s + r.missingXmlCount, 0),
      taxDocs: rows.reduce((s, r) => s + (r.toKhaiCount || 0) + (r.gntCount || 0), 0)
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
    const mode = this.supplierStatusFilter();
    return list.filter(s => {
      const st = (s.status || '').toLowerCase();
      const isChecked = Boolean(st) && !st.includes('chưa kiểm tra');
      const isActive = st.includes('đang hoạt động');
      const isRisky = isChecked && !isActive;
      if (this.onlyRiskySuppliers() || mode === 'RISKY') return isRisky;
      if (mode === 'ACTIVE') return isActive;
      if (mode === 'UNCHECKED') return !isChecked;
      return true;
    });
  });
  readonly supplierStats = computed(() => {
    const list = this.suppliers();
    let active = 0;
    let risky = 0;
    let unchecked = 0;
    for (const s of list) {
      const st = (s.status || '').toLowerCase();
      if (!st || st.includes('chưa kiểm tra')) unchecked++;
      else if (st.includes('đang hoạt động')) active++;
      else risky++;
    }
    return { total: list.length, active, risky, unchecked };
  });

  supplierStatusTone(status?: string): 'ok' | 'reauth' | 'off' {
    const st = (status || '').toLowerCase();
    if (!st || st.includes('chưa kiểm tra')) return 'off';
    if (st.includes('đang hoạt động')) return 'ok';
    return 'reauth';
  }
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
  readonly dvcCaptchaOcrStatus = signal('');
  private dvcCaptchaVersion = 0;
  private dvcCaptchaRetry?: ReturnType<typeof setTimeout>;
  tdtSessionId = '';
  tdtCaptchaImg = signal('');
  tdtCaptchaValue = '';
  readonly tdtCaptchaOcrStatus = signal('');
  private tdtCaptchaVersion = 0;
  private tdtCaptchaRetry?: ReturnType<typeof setTimeout>;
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
  readonly queueSummary = signal<FdiSchedulerQueueSummary | null>(null);
  readonly scheduleModalOpen = signal(false);
  readonly advancedScheduleOpen = signal(false);
  readonly syncToastMinimized = signal(false);
  readonly taxSyncToastMinimized = signal(false);
  readonly activeTaxJobs = signal<Array<{
    id: string;
    taxCode: string;
    status: string;
    documentType: string;
    totalItems: number;
    processedItems: number;
    progressMessage?: string;
    error?: string;
  }>>([]);
  readonly floatingTaxSyncProgress = computed(() => {
    const jobs = this.activeTaxJobs();
    if (jobs.length === 0) return null;
    const running = jobs.filter(j => !['COMPLETED', 'PARTIAL', 'FAILED', 'CANCELLED'].includes((j.status || '').toUpperCase()));
    if (running.length === 0) return null;

    const totalStreams = jobs.length;
    const doneStreams = totalStreams - running.length;
    const active = running.find(j => (j.status || '').toUpperCase() === 'RUNNING') || running[0];

    let activeRatio = (active.status || '').toUpperCase() === 'PENDING' ? 0.08 : 0.25;
    if (active.totalItems > 0) {
      activeRatio = Math.min(0.96, Math.max(0.12, active.processedItems / active.totalItems));
    } else {
      const m = /(\d+)\s*\/\s*(\d+)/.exec(active.progressMessage || '');
      if (m) {
        activeRatio = Math.min(0.96, Math.max(0.12, Number(m[1]) / Math.max(1, Number(m[2]))));
      }
    }

    const overallPct = Math.round(((doneStreams + activeRatio) / Math.max(1, totalStreams)) * 100);
    const totalProcessed = jobs.reduce((acc, j) => acc + Math.max(0, Number(j.processedItems || 0)), 0);
    const docLabels: Record<string, string> = {
      TO_KHAI_DICH_VU_CONG: 'Tờ khai (DVC)',
      TO_KHAI_THUE_DIEN_TU: 'Tờ khai (TĐT)',
      GIAY_NOP_TIEN: 'Giấy nộp tiền'
    };
    const activeLabel = docLabels[active.documentType] || 'Thuế điện tử';
    const title = totalStreams > 1 ? 'Đang đồng bộ Tờ khai & GNT' : `Đang đồng bộ ${activeLabel}`;

    return {
      title,
      mstTag: active.taxCode,
      percent: Math.max(6, Math.min(98, overallPct)),
      extraBadge: totalProcessed > 0
        ? `${totalProcessed} hồ sơ`
        : (totalStreams > 1 ? `${doneStreams}/${totalStreams} luồng` : activeLabel),
      subtitle: this.cleanToastSubtitle(active.progressMessage) || `Đang quét ${activeLabel}...`
    };
  });
  readonly syncDoneToast = signal<{ title: string; details: string[]; tone: 'ok' | 'warn' | 'err' } | null>(null);
  private noticeTimer?: ReturnType<typeof setTimeout>;
  private doneToastTimer?: ReturnType<typeof setTimeout>;

  readonly syncIssueBadgeCount = computed(() => {
    const jobErrs = (this.syncJob()?.warnings || []).filter(w => !/^ok\s/i.test(w)).length;
    const schedErrs = this.allSchedules().filter(s =>
      s.enabled && (s.connectionState === 'NEED_REAUTH' || s.lastRunStatus === 'FAILED' || s.lastRunStatus === 'PARTIAL')).length;
    return jobErrs + schedErrs;
  });

  readonly syncJobErrorWarnings = computed(() =>
    (this.syncJob()?.warnings || []).filter(w => !/^ok\s/i.test(w))
  );

  private cleanToastSubtitle(raw?: string): string {
    if (!raw) return '';
    return raw
      .replace(/^\[Luồng\s*#\d+[^\]]*\]\s*/i, '')
      .replace(/\s*·\s*Tạm tính\s+\d+\s*HĐ\.?$/i, '')
      .replace(/\.{3}$/, '')
      .trim();
  }

  readonly floatingSyncProgress = computed(() => {
    const job = this.syncJob();
    const srun = this.activeScheduleRun();
    const qsum = this.queueSummary();

    if (job && (job.status === 'RUNNING' || job.status === 'PENDING')) {
      const m = /(\d+)\s*\/\s*(\d+)/.exec(job.progressMessage || '');
      const isXmlPhase = /XML|chi tiết/i.test(job.progressMessage || '');
      let pct = job.status === 'PENDING' ? 5 : 15;
      if (m) {
        const done = Number(m[1]);
        const total = Math.max(1, Number(m[2]));
        const ratio = Math.min(1, done / total);
        pct = isXmlPhase ? Math.round(55 + ratio * 42) : Math.round(10 + ratio * 45);
      }
      return {
        kind: 'MANUAL' as const,
        title: 'Đang đồng bộ GDT',
        mstTag: job.companyTaxCode,
        subtitle: this.cleanToastSubtitle(job.progressMessage) || (job.fetched > 0 ? `Đã quét ${job.fetched} hóa đơn` : 'Đang kết nối cổng Thuế'),
        percent: Math.max(4, Math.min(98, pct)),
        extraBadge: job.fetched > 0 ? `${job.fetched} HĐ` : ''
      };
    }

    if (srun && (srun.status === 'RUNNING' || srun.status === 'PENDING')) {
      const done = (srun.completedChunks || 0) + (srun.skippedChunks || 0);
      const total = srun.totalChunks || 0;
      const pct = total > 0
        ? Math.max(5, Math.min(98, Math.round((done / total) * 100)))
        : (srun.status === 'PENDING' ? 5 : 12);
      const parallelCount = qsum?.runningCount || 1;
      const queuedCount = qsum?.queuedCount || 0;
      return {
        kind: 'SCHEDULE' as const,
        title: srun.mode === 'ONBOARDING' ? 'Khởi tạo công ty' : 'Đồng bộ tự động',
        mstTag: srun.companyTaxCode,
        subtitle: this.cleanToastSubtitle(srun.progressMessage) || 'Đang xử lý dữ liệu',
        percent: pct,
        extraBadge: parallelCount > 1 || queuedCount > 0
          ? `${parallelCount} luồng${queuedCount > 0 ? ' · +' + queuedCount : ''}`
          : (total > 0 ? `${done}/${total} lát` : '')
      };
    }

    if (qsum && (qsum.runningCount > 0 || qsum.queuedCount > 0)) {
      const active = qsum.activeRuns?.[0];
      const done = active ? (active.completedChunks + active.skippedChunks) : 0;
      const total = active?.totalChunks || 0;
      const pct = total > 0 ? Math.max(6, Math.min(98, Math.round((done / total) * 100))) : 20;
      return {
        kind: 'GLOBAL_QUEUE' as const,
        title: `Đồng bộ ${qsum.runningCount}/${qsum.workerCount} luồng`,
        mstTag: active?.companyTaxCode || '',
        subtitle: this.cleanToastSubtitle(active?.progressMessage) || `Đang chạy: ${qsum.runningCompanies.join(', ')}`,
        percent: pct,
        extraBadge: qsum.queuedCount > 0 ? `+${qsum.queuedCount} chờ` : `${qsum.runningCount} Cty`
      };
    }

    return null;
  });

  readonly total = signal(0);
  readonly selected = signal<FdiSuiteInvoice | null>(null);
  readonly previewHtml = signal('');
  readonly previewFrameUrl = signal<SafeResourceUrl | null>(null);
  readonly previewStatusText = signal('Sẵn sàng in hoặc lưu PDF');
  private previewBlobRawUrl: string | null = null;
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
  addCompanyForm = {
    taxCode: '',
    companyName: '',
    companyType: 'DN' as 'DN' | 'CN',
    gdtUsername: '',
    gdtPassword: '',
    tdtUsername: '',
    tdtPassword: '',
    gdtUserCustom: false,
    tdtUserCustom: false,
    samePasswordForTax: false
  };
  readonly showNewGdtPassword = signal(false);
  readonly showNewTdtPassword = signal(false);
  readonly showSyncGdtPassword = signal(false);
  readonly gdtPasswordSavedHint = signal(false);
  rememberGdtPassword = true;
  readonly lookingUpMst = signal(false);
  readonly addCompanyFormError = signal('');
  readonly mstLookupHint = signal<{ status: string; address: string; isWarn?: boolean } | null>(null);
  username = '';
  password = '';
  captchaKey = '';
  captchaValue = '';
  token = '';

  // Bộ chọn đồng bộ thủ công / Khởi tạo công ty mới
  manualMode: 'RANGE' | 'ONBOARDING' = 'RANGE';
  onboardingScope: 'CURRENT_QUARTER' | 'CURRENT_YEAR' | 'TWO_YEARS' | 'CUSTOM' = 'CURRENT_YEAR';
  syncPreset: FdiInvoicePreset = 'FULL_ALL';
  syncPurchaseRegular = true;
  syncPurchaseSco = true;
  syncSoldRegular = true;
  syncSoldSco = true;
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
    const list = this.scheduleCompanies();
    if (!q) return list;
    return list.filter(c =>
      c.taxCode.toLowerCase().includes(q) ||
      (c.companyName || '').toLowerCase().includes(q));
  });

  readonly allSchedulesSelected = computed(() => {
    const list = this.editableSchedules();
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
  private readonly autoCatchUpChecked = new Set<string>();
  private syncLeaseHeartbeatTimer: ReturnType<typeof setInterval> | null = null;
  private syncLeaseTaxCode: string | null = null;
  readonly syncLeaseHolder = signal<{ email: string; name: string; isMine: boolean } | null>(null);
  private autoSearchTimer?: ReturnType<typeof setTimeout>;
  private autoTaxFilterTimer?: ReturnType<typeof setTimeout>;

  readonly currentCompanySchedule = computed(() => {
    const tax = this.currentTaxCode();
    return this.allSchedules().find(x => x.companyTaxCode.toLowerCase() === tax.toLowerCase()) || null;
  });

  readonly statusLabel = syncStatusLabel;
  /** Lần đồng bộ hỏng mà sau đó người dùng đã đăng nhập lại được. */
  private readonly loginFixedJob = signal('');
  readonly loginProblem = computed(() => {
    const schedule = this.currentCompanySchedule();
    const job = this.syncJob();
    const mine = job && job.companyTaxCode.toLowerCase() === this.currentTaxCode().toLowerCase() && job.id !== this.loginFixedJob();
    // Lịch tự động chạy tốt sau lần hỏng đó thì không báo nữa.
    const recovered = schedule?.lastRunStatus === 'COMPLETED' && Date.parse(schedule.lastRunAt || '') > Date.parse(job?.createdAt || '');
    return (mine && !recovered ? jobLoginProblem(job) : null) ?? scheduleLoginProblem(schedule);
  });
  /** Thông báo ngay trong hộp đồng bộ, vì thông báo góc màn hình bị hộp che mất. */
  readonly dialogNotice = signal<{ text: string; error: boolean } | null>(null);

  fixLogin(portal: LoginPortal) {
    if (portal === 'GDT') this.openSync('RANGE');
    else this.openTaxSync();
  }

  private readonly work = inject(RunningWorkService);
  private readonly monthTargets = inject(MonthTargetStore);

  /** Các việc máy chủ đang làm cho công ty này, để khung trang hỏi trước khi chuyển tab. */
  private readonly serverWork = computed<ServerWork[]>(() => {
    const active = (s?: string) => ['PENDING', 'RUNNING'].includes((s || '').toUpperCase());
    const bad = (s?: string) => ['FAILED', 'NEED_REAUTH'].includes((s || '').toUpperCase());
    const list: ServerWork[] = [];
    const job = this.syncJob();
    if (job && active(job.status)) {
      const { companyTaxCode: mst, id } = job;
      list.push({
        id: `gdt:${id}`, label: 'Đồng bộ hóa đơn', taxCode: mst,
        cancel: () => this.api.cancelSyncJob(mst, id),
        poll: () => this.api.syncJob(mst, id).pipe(map(j => ({ running: active(j.status), failed: bad(j.status), message: j.progressMessage })))
      });
    }
    const run = this.activeScheduleRun();
    if (run && active(run.status)) {
      const { companyTaxCode: mst, runId } = run;
      list.push({
        id: `run:${runId}`, label: run.mode === 'ONBOARDING' ? 'Khởi tạo công ty' : 'Đồng bộ tự động', taxCode: mst,
        cancel: () => this.api.cancelCompanyScheduleRun(mst),
        poll: () => this.api.latestScheduleRun(mst).pipe(map(r => ({
          running: r?.runId === runId && active(r.status), failed: r?.runId === runId && bad(r.status), message: r?.progressMessage
        })))
      });
    }
    const tax = this.activeTaxJobs().filter(j => active(j.status));
    if (tax.length) {
      const mst = tax[0].taxCode;
      const ids = this.activeTaxJobs().map(j => j.id);
      list.push({
        id: `tax:${ids.join(',')}`, label: 'Đồng bộ tờ khai, giấy nộp tiền', taxCode: mst,
        poll: () => forkJoin(ids.map(id => this.api.taxJobStatus(mst, id))).pipe(map(all => ({
          running: all.some(j => active(j.status)), failed: all.every(j => bad(j.status)),
          message: all.find(j => active(j.status))?.progressMessage
        })))
      });
    }
    const batch = this.batchSyncJob();
    if (batch && active(batch.status)) {
      list.push({
        id: `batch:${batch.id}`, label: `Đồng bộ ${batch.items.length} công ty`, taxCode: '',
        cancel: () => this.api.cancelBatchSync(batch.id),
        poll: () => this.api.batchSyncStatus(batch.id).pipe(map(b => ({ running: active(b.status), failed: bad(b.status) })))
      });
    }
    return list;
  });

  constructor() {
    effect(() => {
      const list = this.serverWork();
      untracked(() => this.work.setServerWork(list));
    });

    void this.auth.loadSession();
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
          if (!this.can('EINVOICE:VIEW')) this.section.set('TAX');
          if (!this.can('ETAX:VIEW')) this.taxSubTab.set('GNT');
          const target = this.monthTargets.take(taxCode, 'INVOICES', 'TAX');
          const screen = this.screens.screen();
          if (!target && screen !== 'INVOICES' && SCREENS_HERE.includes(screen)) this.section.set(screen as ReturnType<typeof this.section>);
          if (!target) this.setView(this.screens.initial(screen), screen);
          if (target) {
            const last = new Date(target.year, target.month, 0).getDate();
            const prefix = `${target.year}-${String(target.month).padStart(2, '0')}`;
            this.filter.from = this.taxSyncFrom = `${prefix}-01`;
            this.filter.to = this.taxSyncTo = `${prefix}-${last}`;
            this.section.set(target.section as 'INVOICES' | 'TAX');
          }
          if (!OWN_PANEL.includes(this.section())) this.load();
          this.loadLoginState(taxCode);
          if (target?.action === 'RUN' && target.section === 'INVOICES' && this.can('EINVOICE:SYNC')) {
            this.syncMonthNow(taxCode);
            return;
          }
          if (this.can('EINVOICE:SYNC')) this.loadLatestJob(taxCode);
          this.checkLoginCatchUp(taxCode);
          if (target?.action === 'RUN' && target.section === 'TAX' && this.can('ETAX:SYNC') && this.can('GNT:SYNC')) this.openTaxSyncWithAccount(taxCode);
        });
      }
    });
    effect(() => {
      const taxCode = this.currentTaxCode();
      const list = this.companies();
      if (taxCode) {
        untracked(() => {
          // Danh sách tải xong muộn không được xóa mật khẩu người dùng đang gõ trong hộp đồng bộ.
          if ((this.syncOpen() && this.password) || (this.taxSyncOpen() && this.taxPassword)) return;
          this.applyStoredCredentials(taxCode, list);
        });
      }
    });
    this.screens.bind(s => ['INVOICES', 'TAX', 'OVERVIEW'].includes(s), (screen): Record<string, string | number> => {
      const { type, from, to, year } = this.viewed();
      if (screen === 'OVERVIEW') return { tab: this.overviewSubTab() === 'ALL_COMPANIES' ? '' : this.overviewSubTab(), nam: year };
      if (!from) return {};
      if (screen === 'TAX') return { tab: this.taxSubTab() === 'DVC' ? '' : this.taxSubTab(), tu: from, den: to };
      return { tab: type === 'SOLD' ? '' : type, tu: from, den: to };
    }, (v, screen) => this.setView(v, screen));
  }

  private readonly screens = inject(ScreenHistory);
  /** Kỳ và loại hóa đơn của lần tải gần nhất, để ghi lên địa chỉ. */
  private readonly viewed = signal({ type: 'SOLD', from: '', to: '', year: new Date().getFullYear() }, {
    equal: (a, b) => a.type === b.type && a.from === b.from && a.to === b.to && a.year === b.year
  });

  /** Đặt lại tab và kỳ theo địa chỉ. Không tự tải, khung trang gọi navigateFromSidebar ngay sau đó. */
  private setView(v: Record<string, string>, screen: string): void {
    const isDate = (d: string) => /^\d{4}-\d{2}-\d{2}$/.test(d);
    if ((screen === 'INVOICES' || screen === 'TAX') && isDate(v['tu']) && isDate(v['den'])) {
      if (v['tu'] !== this.filter.from || v['den'] !== this.filter.to) this.activeQuickPeriod.set('');
      this.filter.from = v['tu'];
      this.filter.to = v['den'];
      this.filter.offset = 0;
    }
    if (screen === 'INVOICES' && Object.keys(v).length) {
      this.filter.type = v['tab'] === 'PURCHASE' ? 'PURCHASE' : 'SOLD';
      this.invoiceSubTab.set(this.filter.type);
    } else if (screen === 'SUPPLIERS') this.invoiceSubTab.set('SUPPLIERS');
    else if (screen === 'TAX' && Object.keys(v).length) {
      const tab = v['tab'] === 'TDT' || v['tab'] === 'GNT' ? v['tab'] : 'DVC';
      this.taxSubTab.set(tab !== 'GNT' && !this.can('ETAX:VIEW') ? 'GNT' : tab);
      this.resetTaxPages();
    } else if (screen === 'SCHEDULES' || screen === 'HISTORY') this.scheduleSubTab.set(screen);
    else if (screen === 'OVERVIEW' && Object.keys(v).length) {
      this.overviewSubTab.set(v['tab'] === 'MONTHLY_12' ? 'MONTHLY_12' : 'ALL_COMPANIES');
      if (/^20\d{2}$/.test(v['nam'])) this.overviewYear = Number(v['nam']);
      this.viewed.set({ ...this.viewed(), year: this.overviewYear });
    }
  }

  /** Lấy hóa đơn của tháng đang lọc. Máy chủ đã giữ tài khoản thì chạy luôn, chưa có thì mở hộp đăng nhập. */
  private syncMonthNow(taxCode: string) {
    forkJoin({ companies: this.api.companies(), job: this.api.latestSyncJob(taxCode) }).subscribe({
      next: ({ companies, job }) => {
        if (this.currentTaxCode() !== taxCode) return;
        this.companies.set(companies);
        this.syncJob.set(job);
        if (job && ['PENDING', 'RUNNING'].includes(job.status)) {
          this.beginPolling(taxCode, job.id);
          this.notice('Web đang lấy hóa đơn cho công ty này rồi. Chờ xong rồi bấm lại nếu tháng vẫn thiếu.');
          return;
        }
        const company = companies.find(c => c.taxCode.toLowerCase() === taxCode.toLowerCase());
        if (company?.hasToken || company?.gdtPassword) this.sync();
        else this.openSync('RANGE');
      },
      error: value => this.failed(value, 'Chưa bắt đầu lấy hóa đơn được. Hãy bấm "Đồng bộ GDT" để thử lại.')
    });
  }

  /** Cổng thuế đòi mã CAPTCHA nên không tự chạy được, chỉ mở sẵn hộp đồng bộ đúng tháng. */
  private openTaxSyncWithAccount(taxCode: string) {
    this.api.companies().subscribe({
      next: list => {
        if (this.currentTaxCode() !== taxCode) return;
        this.companies.set(list);
        this.openTaxSync();
      },
      error: () => { if (this.currentTaxCode() === taxCode) this.openTaxSync(); }
    });
  }

  private checkLoginCatchUp(taxCode: string) {
    const key = (taxCode || '').trim().toUpperCase();
    if (!key || this.autoCatchUpChecked.has(key) || !this.canManageSchedule(key)) return;
    this.autoCatchUpChecked.add(key);

    this.api.catchUpIfMissing(key).subscribe({
      next: res => {
        if (res?.skippedReason === 'LEASE_HELD_BY_OTHER' && res.holderEmail) {
          this.syncLeaseHolder.set({
            email: res.holderEmail,
            name: res.holderName || res.holderEmail,
            isMine: false
          });
          if (res.run) {
            this.activeScheduleRun.set(res.run);
            this.beginSchedulePolling(key);
          }
          return;
        }
        if (res?.triggered && res.run) {
          this.syncLeaseHolder.set({
            email: res.holderEmail || this.access.email || 'Bạn',
            name: res.holderName || this.access.email || 'Bạn',
            isMine: true
          });
          this.startSyncLeaseHeartbeat(key);
          this.activeScheduleRun.set(res.run);
          this.beginSchedulePolling(key);
          this.loadSchedules();
          this.loadCoverage(key);
        }
      },
      error: () => {
        // Không làm phiền người dùng nếu máy chủ đang bận hoặc MST chưa có lịch tự động
      }
    });
  }

  private startSyncLeaseHeartbeat(taxCode: string) {
    this.stopSyncLeaseHeartbeat(false);
    this.syncLeaseTaxCode = taxCode;
    this.syncLeaseHeartbeatTimer = setInterval(() => {
      const cur = this.activeScheduleRun();
      if (!cur || (cur.status !== 'RUNNING' && cur.status !== 'PENDING')) {
        this.stopSyncLeaseHeartbeat(true);
        return;
      }
      this.api.syncLeaseHeartbeat(taxCode).subscribe({
        next: res => {
          if (!res?.isMine) this.stopSyncLeaseHeartbeat(false);
        },
        error: () => {}
      });
    }, 25_000);
  }

  private stopSyncLeaseHeartbeat(releaseOnServer: boolean) {
    if (this.syncLeaseHeartbeatTimer) {
      clearInterval(this.syncLeaseHeartbeatTimer);
      this.syncLeaseHeartbeatTimer = null;
    }
    const code = this.syncLeaseTaxCode;
    this.syncLeaseTaxCode = null;
    if (releaseOnServer && code) {
      this.api.syncLeaseRelease(code).subscribe({ error: () => {} });
      if (this.syncLeaseHolder()?.isMine) {
        this.syncLeaseHolder.set(null);
      }
    }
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
      invoicePreset: 'FULL_ALL',
      purchaseRegular: true,
      purchaseSco: true,
      soldRegular: true,
      soldSco: true,
      syncDepth: 'FULL',
      autoVerifySuppliers: true,
      taxToKhaiDvc: true,
      taxToKhaiTdt: true,
      taxGiayNopTien: true,
      taxSeasonPeakDaily: true,
      anchorFromDate: firstOfMonth
    };
  }

  /** Tài khoản đã lưu để điền sẵn hộp đồng bộ, và lịch tự động có đang hỏng đăng nhập không. Lỗi mạng thì bỏ qua. */
  private loadLoginState(taxCode: string) {
    if (this.can('EINVOICE:SYNC') || this.can('ETAX:SYNC')) {
      this.api.companies().subscribe({ next: list => this.companies.set(list), error: () => {} });
    }
    if (this.canViewCombined() && this.section() !== 'SCHEDULES') {
      this.api.companySchedules(taxCode).subscribe({
        next: list => this.allSchedules.update(all => [...all.filter(s => s.companyTaxCode !== taxCode), ...(list || [])]),
        error: () => {}
      });
    }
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
    if (!this.canViewCombined()) return;
    this.api.schedules().subscribe({
      next: list => {
        this.scheduleError.set('');
        this.allSchedules.set(list);
        const editable = new Set(this.editableSchedules().map(s => s.id));
        this.selectedScheduleIds.update(ids => ids.filter(id => editable.has(id)));
      },
      error: error => {
        this.allSchedules.set([]);
        this.selectedScheduleIds.set([]);
        this.scheduleError.set(error.status === 403 ? 'Bạn không còn quyền xem lịch đồng bộ.' : 'Không tải được lịch đồng bộ. Vui lòng thử lại.');
      }
    });
    this.loadQueueSummary();
  }

  loadQueueSummary() {
    if (!this.canViewCombined()) return;
    this.api.scheduleQueueSummary().subscribe({
      next: summary => {
        this.queueSummary.set(summary);
        if ((summary.runningCount > 0 || summary.queuedCount > 0) && !this.schedulePollHandle) {
          this.beginSchedulePolling(this.currentTaxCode() || summary.runningCompanies[0] || summary.queuedCompanies[0] || '');
        }
      },
      error: () => this.queueSummary.set(null)
    });
  }

  readonly retryQueueItems = signal<FdiRetryQueueItem[]>([]);

  loadCoverage(taxCode = this.currentTaxCode()) {
    if (!taxCode) return;
    if (this.canViewCombined(taxCode)) {
      this.api.coverage(taxCode).subscribe({
        next: list => this.coverageList.set(list),
        error: () => this.coverageList.set([])
      });
    }
    this.loadRetryQueue(taxCode);
  }

  loadRetryQueue(taxCode = this.currentTaxCode()) {
    if (!taxCode || !this.can('EINVOICE:VIEW', taxCode)) {
      this.retryQueueItems.set([]);
      return;
    }
    this.api.retryQueue(taxCode).subscribe({
      next: list => this.retryQueueItems.set(list || []),
      error: () => this.retryQueueItems.set([])
    });
  }

  triggerRetryQueueNow() {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    this.api.runRetryQueueNow(taxCode).subscribe({
      next: res => {
        this.notice(
          res.queuedCount > 0
            ? `Đã kích hoạt thử lại ngay ${res.queuedCount} mục lỗi cho MST ${taxCode}.`
            : 'Không có mục lỗi nào cần thử lại.'
        );
        this.loadRetryQueue(taxCode);
      },
      error: err => this.failed(err, 'Không kích hoạt được thử lại hàng đợi lỗi.')
    });
  }

  dismissRetryItem(itemId: string) {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    this.api.dismissRetryQueueItem(taxCode, itemId).subscribe({
      next: () => this.loadRetryQueue(taxCode),
      error: err => this.failed(err, 'Không xóa được mục khỏi hàng đợi lỗi.')
    });
  }

  formatRetryStream(stream: string): string {
    const map: Record<string, string> = {
      PURCHASE_REGULAR: 'Mua vào thông thường',
      PURCHASE_SCO: 'Mua vào máy tính tiền',
      SOLD_REGULAR: 'Bán ra thông thường',
      SOLD_SCO: 'Bán ra máy tính tiền',
      PURCHASE_ALL: 'Mua vào (XML gốc)',
      SOLD_ALL: 'Bán ra (XML gốc)'
    };
    return map[stream] || stream;
  }

  selectCompany(taxCode: string) { this.selectedTaxCode.set(taxCode); }

  private date(offset: number) {
    const value = new Date();
    value.setDate(value.getDate() + offset);
    return value.toLocaleDateString('sv-SE');
  }
  private notice(text: string, error = false) {
    if (this.noticeTimer) clearTimeout(this.noticeTimer);
    // Không đẩy lỗi mạng rải rác ("Failed to fetch", "Http failure") thành banner đỏ chình ình trên đầu trang
    if (error && /Failed to fetch|Http failure response|0 Unknown Error/i.test(text || '')) {
      return;
    }
    if (text && (this.syncOpen() || this.taxSyncOpen())) {
      this.dialogNotice.set({ text, error });
      return;
    }
    this.message.set(text);
    this.error.set(error);
    if (text) {
      this.noticeTimer = setTimeout(() => {
        if (this.message() === text) this.message.set('');
      }, error ? 6500 : 4200);
    }
  }
  dismissNotice() {
    if (this.noticeTimer) clearTimeout(this.noticeTimer);
    this.message.set('');
  }
  private showSyncDoneToast(title: string, tone: 'ok' | 'warn' | 'err' = 'ok', why = '') {
    if (this.doneToastTimer) clearTimeout(this.doneToastTimer);
    this.syncDoneToast.set({ title, tone, details: groupReasons(splitReasons(why)) });
    this.doneToastTimer = setTimeout(() => this.syncDoneToast.set(null), tone === 'ok' ? 6000 : 10000);
  }
  openSyncDiagnosticsTab() {
    this.syncDoneToast.set(null);
    this.utilitiesMenuOpen.set(false);
    this.scheduleSubTab.set('SCHEDULES');
    this.show('SCHEDULES');
  }
  private failed(error: unknown, fallback: string) {
    const result = error as { status?: number; message?: string; error?: { message?: string } | string };
    const rawMsg = typeof result?.error === 'string' ? result.error : (result?.error?.message || result?.message || '');
    this.busy.set(false);
    this.loading.set(false);
    if (result?.status === 0 || /Failed to fetch|NetworkError|0 Unknown Error/i.test(rawMsg)) {
      this.notice('Máy chủ đang bận hoặc vừa khởi động lại, vui lòng thử lại sau giây lát.', true);
      return;
    }
    this.notice(rawMsg || fallback, true);
  }

  navigateFromSidebar(target: 'INVOICES' | 'TAX' | 'BANK' | 'STEP3' | 'STEP4' | 'STEP5' | 'MASTER_A' | 'SCHEDULES' | 'OVERVIEW' | 'SUPPLIERS' | 'HISTORY') {
    if (target === 'BANK' || target === 'STEP3' || target === 'STEP4' || target === 'STEP5' || target === 'MASTER_A') {
      this.section.set(target);
      this.sectionChange.emit(target);
      return;
    }
    this.show(target);
    this.sectionChange.emit(this.section());
  }

  show(section: 'INVOICES' | 'TAX' | 'BANK' | 'STEP3' | 'STEP4' | 'STEP5' | 'MASTER_A' | 'SCHEDULES' | 'OVERVIEW' | 'SUPPLIERS' | 'HISTORY' | 'EXPORT' | 'PARITY' | 'VAULT') {
    if (section === 'SCHEDULES' || section === 'HISTORY' || section === 'OVERVIEW') {
      if (!this.canViewCombined()) return;
      this.loadCompanies();
    }
    this.section.set(section);
    this.sectionChange.emit(section);
    if (section !== 'BANK' && section !== 'STEP3' && section !== 'STEP4' && section !== 'STEP5' && section !== 'MASTER_A') {
      this.load();
    }
  }

  refreshScheduleOrHistory(): void {
    if (this.section() !== 'HISTORY') {
      this.load();
      return;
    }
    const taxCode = this.currentTaxCode();
    if (!taxCode || !this.canViewCombined(taxCode)) return;
    this.loading.set(true);
    forkJoin({ invoices: this.api.history(taxCode), tax: this.api.taxHistory(taxCode) }).subscribe({
      next: ({ invoices, tax }) => {
        if (this.currentTaxCode() !== taxCode || this.section() !== 'HISTORY') return;
        this.history.set(invoices);
        this.taxHistory.set(tax);
        this.loading.set(false);
      },
      error: error => this.failed(error, 'Không tải được lịch sử đồng bộ.')
    });
  }

  load(forceServerSync = false) {
    if (this.section() !== 'OVERVIEW') this.viewed.set({ ...this.viewed(), type: this.filter.type, from: this.filter.from, to: this.filter.to });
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
      void this.pgliteVault.syncCompanyWithServer(taxCode, this.api, forceServerSync).then(() =>
        this.pgliteVault.refreshStats(taxCode)
      );
      return;
    }
    if (this.filter.from > this.filter.to) { this.notice('Khoảng ngày không hợp lệ.', true); return; }
    if (this.section() === 'EXPORT' || this.section() === 'PARITY') return;
    this.loading.set(true);
    if (this.section() === 'INVOICES') {
      if (this.invoiceViewMode() === 'LINES') {
        void this.pgliteVault.syncCompanyWithServer(taxCode, this.api, forceServerSync).then(async synced => {
          if (synced) {
            const localLines = await this.pgliteVault.queryFlatLines(taxCode, this.filter);
            if (this.currentTaxCode() !== taxCode) return;
            this.flatLines.set(localLines as any);
            this.loading.set(false);
            return;
          }
          this.api.lines(taxCode, this.filter).subscribe({
            next: value => { this.flatLines.set(value as any); this.loading.set(false); },
            error: value => this.failed(value, 'Không tải được chi tiết dòng hàng.')
          });
        }).catch(() => {
          this.api.lines(taxCode, this.filter).subscribe({
            next: value => { this.flatLines.set(value as any); this.loading.set(false); },
            error: value => this.failed(value, 'Không tải được chi tiết dòng hàng.')
          });
        });
      } else {
        void this.pgliteVault.syncCompanyWithServer(taxCode, this.api, forceServerSync).then(async synced => {
          if (synced) {
            const local = await this.pgliteVault.queryInvoices(taxCode, this.filter);
            if (this.currentTaxCode() !== taxCode) return;
            this.invoices.set(local.items);
            this.total.set(local.total);
            this.invoiceTotals.set({
              preTax: local.totalPreTax,
              tax: local.totalTax,
              total: local.totalAmount
            });
            this.loading.set(false);
            return;
          }

          this.api.invoices(taxCode, this.filter).subscribe({
            next: value => {
              this.invoices.set(value.items);
              this.total.set(value.total);
              if (value.totalAmount !== undefined) {
                this.invoiceTotals.set({
                  preTax: value.totalPreTax ?? 0,
                  tax: value.totalTax ?? 0,
                  total: value.totalAmount ?? 0
                });
              } else {
                this.invoiceTotals.set(null);
              }
              this.loading.set(false);
              if (value.items.length > 0) {
                void this.pgliteVault.upsertInvoices(taxCode, value.items);
              }
            },
            error: value => this.failed(value, 'Không tải được danh sách hóa đơn.')
          });
        }).catch(() => {
          this.api.invoices(taxCode, this.filter).subscribe({
            next: value => {
              this.invoices.set(value.items);
              this.total.set(value.total);
              this.loading.set(false);
            },
            error: value => this.failed(value, 'Không tải được danh sách hóa đơn.')
          });
        });
      }
    } else if (this.section() === 'TAX') {
      void this.pgliteVault.syncCompanyWithServer(taxCode, this.api, forceServerSync).then(async synced => {
        if (synced) {
          const [decls, gnts] = await Promise.all([
            this.can('ETAX:VIEW')
              ? this.pgliteVault.queryTaxDeclarations(taxCode, {
                  from: this.filter.from,
                  to: this.filter.to,
                  source: this.taxSourceFilter
                })
              : Promise.resolve([]),
            this.can('GNT:VIEW')
              ? this.pgliteVault.queryPaymentVouchers(taxCode, {
                  from: this.filter.from,
                  to: this.filter.to
                })
              : Promise.resolve([])
          ]);
          if (this.currentTaxCode() !== taxCode) return;
          this.taxDeclarations.set(decls);
          this.taxVouchers.set(gnts);
          this.loading.set(false);
          return;
        }

        (this.can("ETAX:VIEW") ? this.api.taxDeclarations(taxCode, { from: this.filter.from, to: this.filter.to, source: this.taxSourceFilter }) : of([])).subscribe({
          next: value => {
            this.taxDeclarations.set(value);
            if (!this.can("GNT:VIEW")) { this.loading.set(false); return; }
            this.api.taxPaymentVouchers(taxCode, { from: this.filter.from, to: this.filter.to }).subscribe({
              next: gnt => { this.taxVouchers.set(gnt); this.loading.set(false); },
              error: value2 => this.failed(value2, 'Không tải được giấy nộp tiền.')
            });
          },
          error: value => this.failed(value, 'Không tải được danh sách tờ khai thuế.')
        });
      }).catch(() => {
        (this.can("ETAX:VIEW") ? this.api.taxDeclarations(taxCode, { from: this.filter.from, to: this.filter.to, source: this.taxSourceFilter }) : of([])).subscribe({
          next: value => {
            this.taxDeclarations.set(value);
            if (!this.can("GNT:VIEW")) { this.loading.set(false); return; }
            this.api.taxPaymentVouchers(taxCode, { from: this.filter.from, to: this.filter.to }).subscribe({
              next: gnt => { this.taxVouchers.set(gnt); this.loading.set(false); },
              error: value2 => this.failed(value2, 'Không tải được giấy nộp tiền.')
            });
          },
          error: value => this.failed(value, 'Không tải được danh sách tờ khai thuế.')
        });
      });
    } else if (this.section() === 'SUPPLIERS') {
      void this.pgliteVault.syncCompanyWithServer(taxCode, this.api, forceServerSync).then(async synced => {
        if (synced) {
          const localSuppliers = await this.pgliteVault.querySuppliers(taxCode, this.supplierSearch);
          if (this.currentTaxCode() !== taxCode) return;
          this.suppliers.set(localSuppliers);
          this.loading.set(false);
          return;
        }
        this.api.suppliers(taxCode, this.supplierSearch).subscribe({
          next: value => { this.suppliers.set(value); this.loading.set(false); },
          error: value => this.failed(value, 'Không tải được nhà cung cấp.')
        });
      }).catch(() => {
        this.api.suppliers(taxCode, this.supplierSearch).subscribe({
          next: value => { this.suppliers.set(value); this.loading.set(false); },
          error: value => this.failed(value, 'Không tải được nhà cung cấp.')
        });
      });
    } else {
      void this.pgliteVault.syncCompanyWithServer(taxCode, this.api, forceServerSync).then(async synced => {
        if (synced) {
          const [hddtHist, tdtHist] = await Promise.all([
            this.pgliteVault.querySyncHistories(taxCode, 'HDDT'),
            this.pgliteVault.querySyncHistories(taxCode, 'TDT')
          ]);
          if (this.currentTaxCode() !== taxCode) return;
          if (hddtHist.length > 0 || tdtHist.length > 0) {
            this.history.set(hddtHist);
            this.taxHistory.set(tdtHist);
            this.loading.set(false);
            return;
          }
        }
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
      }).catch(() => {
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
      });
    }
  }

  search() { this.filter.offset = 0; this.load(); }

  openAddCompanyModal(prefill?: FdiSuiteCompany) {
    this.companyPickerOpen.set(false);
    this.addCompanyFormError.set('');
    this.mstLookupHint.set(null);
    this.showNewGdtPassword.set(false);
    this.showNewTdtPassword.set(false);
    if (prefill) {
      this.prefillFromExistingCompany(prefill);
    } else {
      this.addCompanyForm = {
        taxCode: '',
        companyName: '',
        companyType: 'DN',
        gdtUsername: '',
        gdtPassword: '',
        tdtUsername: '',
        tdtPassword: '',
        gdtUserCustom: false,
        tdtUserCustom: false,
        samePasswordForTax: false
      };
    }
    this.showAddCompanyForm.set(true);
  }

  prefillFromExistingCompany(c: FdiSuiteCompany) {
    const type: 'DN' | 'CN' = c.companyType === 'CN' ? 'CN' : 'DN';
    const defaultGdt = c.taxCode;
    const defaultTdt = type === 'CN' ? c.taxCode : `${c.taxCode}-ql`;
    const gdtUser = c.gdtUsername || defaultGdt;
    const tdtUser = c.tdtUsername || defaultTdt;
    this.addCompanyForm = {
      taxCode: c.taxCode,
      companyName: c.companyName || '',
      companyType: type,
      gdtUsername: gdtUser,
      gdtPassword: c.gdtPassword || '',
      tdtUsername: tdtUser,
      tdtPassword: c.tdtPassword || '',
      gdtUserCustom: gdtUser.toLowerCase() !== defaultGdt.toLowerCase(),
      tdtUserCustom: Boolean(c.tdtUsername) && tdtUser.toLowerCase() !== defaultTdt.toLowerCase(),
      samePasswordForTax: Boolean(c.gdtPassword && c.tdtPassword && c.gdtPassword === c.tdtPassword)
    };
    this.addCompanyFormError.set('');
  }

  existingMatchedCompany(): FdiSuiteCompany | null {
    const clean = this.addCompanyForm.taxCode.trim().toLowerCase();
    if (!clean) return null;
    return this.companies().find(c => c.taxCode.toLowerCase() === clean) || null;
  }

  onNewTaxCodeInput(raw: string) {
    const clean = (raw || '').replace(/\s+/g, '');
    this.addCompanyForm.taxCode = clean;
    this.addCompanyFormError.set('');
    this.mstLookupHint.set(null);
    if (!this.addCompanyForm.gdtUserCustom) {
      this.addCompanyForm.gdtUsername = clean;
    }
    if (!this.addCompanyForm.tdtUserCustom) {
      this.addCompanyForm.tdtUsername = clean
        ? (this.addCompanyForm.companyType === 'CN' ? clean : `${clean}-ql`)
        : '';
    }
  }

  onNewCompanyTypeChange(type: 'DN' | 'CN') {
    this.addCompanyForm.companyType = type;
    const clean = this.addCompanyForm.taxCode.trim();
    if (!this.addCompanyForm.tdtUserCustom) {
      this.addCompanyForm.tdtUsername = clean ? (type === 'CN' ? clean : `${clean}-ql`) : '';
    }
  }

  onNewGdtUsernameInput(val: string) {
    this.addCompanyForm.gdtUsername = val;
    const clean = this.addCompanyForm.taxCode.trim();
    this.addCompanyForm.gdtUserCustom = val.trim().toLowerCase() !== clean.toLowerCase();
  }

  onNewTdtUsernameInput(val: string) {
    this.addCompanyForm.tdtUsername = val;
    const clean = this.addCompanyForm.taxCode.trim();
    const expected = clean ? (this.addCompanyForm.companyType === 'CN' ? clean : `${clean}-ql`) : '';
    this.addCompanyForm.tdtUserCustom = val.trim().toLowerCase() !== expected.toLowerCase();
  }

  resetNewGdtUsername() {
    this.addCompanyForm.gdtUserCustom = false;
    this.addCompanyForm.gdtUsername = this.addCompanyForm.taxCode.trim();
  }

  resetNewTdtUsername() {
    this.addCompanyForm.tdtUserCustom = false;
    const clean = this.addCompanyForm.taxCode.trim();
    this.addCompanyForm.tdtUsername = clean
      ? (this.addCompanyForm.companyType === 'CN' ? clean : `${clean}-ql`)
      : '';
  }

  clearNewTdtAccount() {
    this.addCompanyForm.tdtUserCustom = true;
    this.addCompanyForm.tdtUsername = '';
    this.addCompanyForm.tdtPassword = '';
    this.addCompanyForm.samePasswordForTax = false;
  }

  onNewGdtPasswordInput(val: string) {
    this.addCompanyForm.gdtPassword = val;
    if (this.addCompanyForm.samePasswordForTax) {
      this.addCompanyForm.tdtPassword = val;
    }
  }

  onNewTdtPasswordInput(val: string) {
    this.addCompanyForm.tdtPassword = val;
    if (this.addCompanyForm.samePasswordForTax && val !== this.addCompanyForm.gdtPassword) {
      this.addCompanyForm.samePasswordForTax = false;
    }
  }

  onToggleSamePasswordForTax(checked: boolean) {
    this.addCompanyForm.samePasswordForTax = checked;
    if (checked) {
      this.addCompanyForm.tdtPassword = this.addCompanyForm.gdtPassword;
      if (!this.addCompanyForm.tdtUsername.trim() && this.addCompanyForm.taxCode.trim()) {
        this.resetNewTdtUsername();
      }
    }
  }

  onNewTaxCodeBlur() {
    const clean = this.addCompanyForm.taxCode.trim();
    if (/^\d{10}(-?\d{3})?$/.test(clean) && !this.addCompanyForm.companyName.trim() && !this.existingMatchedCompany()) {
      this.lookupNewTaxCode(true);
    }
  }

  lookupNewTaxCode(silent = false) {
    const taxCode = this.addCompanyForm.taxCode.trim();
    if (!/^\d{10}(-?\d{3})?$/.test(taxCode)) {
      if (!silent) {
        this.addCompanyFormError.set('Nhập đúng Mã số thuế 10 hoặc 13 số trước khi tra cứu.');
      }
      return;
    }
    this.addCompanyFormError.set('');
    this.lookingUpMst.set(true);
    this.api.lookupCompany(taxCode).subscribe({
      next: res => {
        this.lookingUpMst.set(false);
        if (res.companyName) {
          if (!silent || !this.addCompanyForm.companyName.trim()) {
            this.addCompanyForm.companyName = res.companyName;
          }
          this.mstLookupHint.set({
            status: res.status || 'Đã tìm thấy thông tin NNT',
            address: res.address || ''
          });
        } else if (!silent) {
          this.mstLookupHint.set({
            status: 'Không tìm thấy tên tự động — bạn có thể nhập tay tên công ty bên dưới.',
            address: '',
            isWarn: true
          });
        }
      },
      error: () => {
        this.lookingUpMst.set(false);
        if (!silent) {
          this.mstLookupHint.set({
            status: 'Chưa kết nối được dịch vụ tra cứu MST — vui lòng nhập tay tên công ty.',
            address: '',
            isWarn: true
          });
        }
      }
    });
  }

  registerCompany(afterAction: 'NONE' | 'SYNC_INVOICE' | 'SYNC_TAX' = 'NONE') {
    const taxCode = (this.addCompanyForm.taxCode.trim() || this.newTaxCode.trim());
    if (!taxCode) {
      this.addCompanyFormError.set('Vui lòng nhập Mã số thuế doanh nghiệp (10 hoặc 13 chữ số).');
      return;
    }
    if (!/^\d{10}(-?\d{3})?$/.test(taxCode)) {
      this.addCompanyFormError.set('Mã số thuế không hợp lệ. Vui lòng nhập 10 số hoặc 13 số (VD: 0101234567 hoặc 0101234567-001).');
      return;
    }

    const companyName = (this.addCompanyForm.companyName.trim() || this.newCompanyName.trim() || `MST ${taxCode}`);
    const companyType = this.addCompanyForm.companyType || 'DN';
    const gdtUsername = this.addCompanyForm.gdtUsername.trim() || taxCode;
    const gdtPassword = this.addCompanyForm.gdtPassword;
    const tdtPassword = this.addCompanyForm.samePasswordForTax
      ? this.addCompanyForm.gdtPassword
      : this.addCompanyForm.tdtPassword;
    const tdtUsername = this.addCompanyForm.tdtUsername.trim();

    this.addCompanyFormError.set('');
    this.busy.set(true);
    this.api.saveCompany(taxCode, {
      companyName,
      companyType,
      gdtUsername,
      gdtPassword: gdtPassword || undefined,
      tdtUsername: tdtUsername || undefined,
      tdtPassword: tdtPassword || undefined
    }).subscribe({
      next: saved => {
        this.busy.set(false);
        this.newTaxCode = '';
        this.newCompanyName = '';
        const merged: FdiSuiteCompany = {
          taxCode: saved?.taxCode || taxCode,
          companyName: saved?.companyName || companyName,
          companyType: saved?.companyType || companyType,
          gdtUsername: saved?.gdtUsername || gdtUsername,
          gdtPassword: saved?.gdtPassword ?? (gdtPassword || undefined),
          tdtUsername: saved?.tdtUsername ?? (tdtUsername || undefined),
          tdtPassword: saved?.tdtPassword ?? (tdtPassword || undefined),
          hasToken: saved?.hasToken,
          tokenUpdatedAt: saved?.tokenUpdatedAt
        };
        const list = this.companies();
        const idx = list.findIndex(x => x.taxCode.toLowerCase() === merged.taxCode.toLowerCase());
        const updatedList = idx >= 0
          ? list.map((x, i) => (i === idx ? merged : x))
          : [...list, merged].sort((a, b) => a.taxCode.localeCompare(b.taxCode));
        this.companies.set(updatedList);
        this.selectedTaxCode.set(merged.taxCode);
        this.applyStoredCredentials(merged.taxCode, updatedList);
        this.showAddCompanyForm.set(false);
        this.loadCompanies();
        this.notice(`Đã lưu công ty "${merged.companyName}" (${merged.taxCode}) kèm cấu hình tài khoản Hóa đơn & Tờ khai.`);

        if (afterAction === 'SYNC_INVOICE') {
          this.section.set('INVOICES');
          this.load();
          this.openSync('RANGE');
        } else if (afterAction === 'SYNC_TAX') {
          this.section.set('TAX');
          this.load();
          this.openTaxSync();
        } else {
          this.load();
        }
      },
      error: value => {
        this.failed(value, 'Không lưu được thông tin công ty.');
        this.addCompanyFormError.set(this.message());
      }
    });
  }

  openAccountsModal() {
    this.editingAccount = null;
    this.accountsModalOpen.set(true);
    this.loadCompanies();
  }

  startEditAccount(c: FdiSuiteCompany) {
    const type = c.companyType === 'CN' ? 'CN' : 'DN';
    this.editingAccount = {
      taxCode: c.taxCode,
      companyName: c.companyName || '',
      companyType: type,
      gdtUsername: c.gdtUsername || c.taxCode,
      gdtPassword: c.gdtPassword || '',
      tdtUsername: c.tdtUsername || (type === 'CN' ? c.taxCode : `${c.taxCode}-ql`),
      tdtPassword: c.tdtPassword || ''
    };
  }

  onEditingAccountTypeChange() {
    if (!this.editingAccount) return;
    const mst = this.editingAccount.taxCode.trim();
    const cur = this.editingAccount.tdtUsername.trim();
    if (this.editingAccount.companyType === 'CN' && cur.toLowerCase() === `${mst}-ql`.toLowerCase()) {
      this.editingAccount.tdtUsername = mst;
    } else if (this.editingAccount.companyType === 'DN' && (!cur || cur.toLowerCase() === mst.toLowerCase())) {
      this.editingAccount.tdtUsername = `${mst}-ql`;
    }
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
    const taxCode = this.currentTaxCode();
    if (!files.length || !taxCode) return;
    this.busy.set(true);
    this.api.import(taxCode, files).subscribe({
      next: result => {
        this.busy.set(false);
        this.pgliteVault.invalidateSyncCheck(taxCode);
        this.notice(`Đã đọc ${result.parsed} hóa đơn: ${result.inserted} mới, ${result.updated} cập nhật.`);
        this.load(true);
      },
      error: value => this.failed(value, 'Không nhập được XML/ZIP.')
    });
  }

  // ==================== BỘ CHỌN PRESET 4 LUỒNG HÓA ĐƠN ====================
  applySyncPreset(preset: FdiInvoicePreset) {
    this.syncPreset = preset;
    if (preset === 'FULL_ALL') {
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
    if (preset === 'FULL_ALL') {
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
    this.scheduleTargetCode = target?.companyTaxCode || this.currentTaxCode();
    if (!this.canManageSchedule(this.scheduleTargetCode)) return;
    if (target) {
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
            const curMst = this.currentTaxCode();
            const targetPoll = savedList.some(s => s.companyTaxCode.toLowerCase() === curMst.toLowerCase())
              ? curMst : savedList[0].companyTaxCode;
            this.loadLatestScheduleRun(targetPoll);
            this.notice(`Đã áp dụng lịch cho ${savedList.length} công ty và kích hoạt chạy song song nhiều luồng.`);
          } else {
            this.notice(`Đã lưu cấu hình lịch đồng bộ tự động cho ${savedList.length} doanh nghiệp.`);
          }
        },
        error: value => this.failed(value, 'Không lưu được lịch hàng loạt.')
      });
      return;
    }

    const taxCode = this.scheduleTargetCode;
    if (!taxCode || !this.canManageSchedule(taxCode)) return;
    this.busy.set(true);
    this.api.saveSchedule(taxCode, this.scheduleForm).subscribe({
      next: saved => {
        this.busy.set(false);
        this.scheduleModalOpen.set(false);
        this.loadSchedules();
        this.loadCoverage();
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
    this.selectedScheduleIds.set(checked ? this.editableSchedules().map(s => s.id) : []);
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
          const curMst = this.currentTaxCode();
          const curRun = runs.find(r => r.companyTaxCode.toLowerCase() === curMst.toLowerCase()) || runs[0];
          if (curRun.companyTaxCode.toLowerCase() === curMst.toLowerCase()) {
            this.activeScheduleRun.set(curRun);
          }
          this.beginSchedulePolling(curRun.companyTaxCode);
        }
        this.notice(`Đã kích hoạt đồng bộ song song đa luồng cho ${runs.length} doanh nghiệp.`);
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
    if (!this.canManageSchedule(item.companyTaxCode)) return;
    this.busy.set(true);
    const cleanToken = item.companyTaxCode === this.currentTaxCode() ? this.token.trim().replace(/^Bearer\s+/i, '') : '';
    this.api.runScheduleNow(item.id, cleanToken ? { token: cleanToken } : {}).subscribe({
      next: run => {
        this.busy.set(false);
        if (item.companyTaxCode === this.currentTaxCode()) this.activeScheduleRun.set(run);
        this.notice(`Đã kích hoạt chạy đồng bộ ngay cho ${item.companyName}.`);
        this.beginSchedulePolling(item.companyTaxCode);
      },
      error: value => this.failed(value, 'Không kích hoạt được tác vụ đồng bộ.')
    });
  }

  // ==================== ĐỒNG BỘ THỦ CÔNG & KHỞI TẠO CÔNG TY MỚI ====================
  openSync(mode: 'RANGE' | 'ONBOARDING' = 'RANGE') {
    this.manualMode = mode;
    this.showSyncGdtPassword.set(false);
    this.gdtPasswordSavedHint.set(false);
    if (this.currentTaxCode()) {
      this.applyStoredCredentials(this.currentTaxCode());
    }
    this.dialogNotice.set(null);
    this.syncOpen.set(true);
    this.refreshCaptcha();
  }

  onSyncGdtCredentialBlur() {
    const taxCode = this.currentTaxCode();
    if (taxCode) {
      this.persistGdtCredentialsIfNeeded(taxCode);
    }
  }

  onRememberGdtPasswordChange(enabled: boolean) {
    this.rememberGdtPassword = enabled;
    if (!enabled) {
      this.gdtPasswordSavedHint.set(false);
      return;
    }
    const taxCode = this.currentTaxCode();
    if (taxCode) {
      this.persistGdtCredentialsIfNeeded(taxCode);
    }
  }

  private persistGdtCredentialsIfNeeded(taxCode: string) {
    if (!this.canStoreCredentials(taxCode) || !this.rememberGdtPassword || !taxCode || !this.password) return;
    const gdtUsername = this.username.trim() || taxCode;
    const gdtPassword = this.password;
    const comp = this.companies().find(c => c.taxCode.toLowerCase() === taxCode.toLowerCase());
    if (comp?.gdtPassword === gdtPassword && (comp?.gdtUsername || taxCode) === gdtUsername) {
      this.gdtPasswordSavedHint.set(true);
      return;
    }

    this.api.saveCompanyCredentials(taxCode, {
      companyName: comp?.companyName,
      companyType: comp?.companyType,
      gdtUsername,
      gdtPassword
    }).subscribe({
      next: saved => {
        this.companies.update(list => {
          const exists = list.some(c => c.taxCode.toLowerCase() === taxCode.toLowerCase());
          return exists
            ? list.map(c => c.taxCode.toLowerCase() === taxCode.toLowerCase() ? { ...c, ...saved } : c)
            : [...list, saved];
        });
        this.gdtPasswordSavedHint.set(true);
      },
      error: () => this.notice('Không lưu được mật khẩu GDT. Vui lòng kiểm tra quyền lưu tài khoản.', true)
    });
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
        this.captchaOcrStatus.set('');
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
                  this.captchaOcrStatus.set('');
                } else if (result.answer) {
                  this.captchaValue = result.answer;
                  this.captchaOcrStatus.set('');
                } else {
                  this.captchaOcrStatus.set(result.message || 'Chưa nhận diện được; hãy nhập mã trong ảnh.');
                }
              },
              error: () => { if (version === this.captchaVersion) this.captchaOcrStatus.set(''); }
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

  /** Nói đúng ô nào còn trống thay vì nhắc chung chung. */
  private missingText(fields: [string, unknown][]) {
    const missing = fields.filter(([, value]) => !String(value || '').trim()).map(([name]) => name);
    return missing.length ? `Chưa đồng bộ được: bạn chưa nhập ${missing.join(', ')}.` : '';
  }

  login() {
    this.dialogNotice.set(null);
    const missing = this.missingText([['tài khoản GDT', this.username], ['mật khẩu', this.password], ['mã CAPTCHA', this.captchaKey && this.captchaValue]]);
    if (missing) { this.notice(missing, true); return; }
    const taxCode = this.currentTaxCode();
    if (taxCode) this.persistGdtCredentialsIfNeeded(taxCode);
    this.busy.set(true);
    this.api.login(this.username, this.password, this.captchaKey, this.captchaValue, taxCode, this.syncOpen()).subscribe({
      next: value => {
        this.busy.set(false);
        if (value.success) {
          this.token = value.token;
          this.loginFixedJob.set(this.syncJob()?.id || '');
          this.loadCompanies();
          this.loadSchedules();
          if (!this.syncOpen() && taxCode) {
            window.setTimeout(() => this.loadLatestScheduleRun(taxCode), 1400);
            this.notice('Đăng nhập GDT thành công! Nếu công ty có lịch tạm dừng chờ Token, hệ thống sẽ tự chạy bù.');
          } else {
            this.notice('Đăng nhập GDT thành công! Đã lưu Token & mật khẩu — bấm "Bắt đầu đồng bộ" để chạy ngay.');
          }
        } else {
          this.notice(value.message || 'Đăng nhập GDT thất bại.', true);
          this.refreshCaptcha();
        }
      },
      error: value => this.failed(value, 'Đăng nhập GDT thất bại.')
    });
  }

  sync(accountsChecked = false) {
    this.dialogNotice.set(null);
    const cleanToken = this.token.trim().replace(/^Bearer\s+/i, '');
    const taxCode = this.currentTaxCode();
    if (!taxCode) { this.notice('Chưa chọn công ty.', true); return; }
    this.persistGdtCredentialsIfNeeded(taxCode);
    if (!this.syncPurchaseRegular && !this.syncPurchaseSco && !this.syncSoldRegular && !this.syncSoldSco) {
      this.notice('Hãy tích chọn ít nhất 1 luồng hóa đơn cần lấy.', true); return;
    }

    const curComp = this.companies().find(c => c.taxCode.toLowerCase() === taxCode.toLowerCase());
    const canServerAutoAuth = Boolean(curComp?.hasToken || curComp?.gdtPassword);

    if (!cleanToken) {
      if (this.username.trim() && this.password && this.captchaKey && this.captchaValue.trim()) {
        this.busy.set(true);
        this.api.login(this.username.trim(), this.password, this.captchaKey, this.captchaValue.trim(), taxCode, true).subscribe({
          next: res => {
            if (res.success && res.token) {
              this.token = res.token;
              this.loginFixedJob.set(this.syncJob()?.id || '');
              this.busy.set(false);
              this.sync();
            } else {
              this.busy.set(false);
              this.notice(res.message || 'Đăng nhập GDT thất bại.', true);
              this.refreshCaptcha();
            }
          },
          error: err => {
            this.failed(err, 'Đăng nhập GDT thất bại.');
            this.refreshCaptcha();
          }
        });
        return;
      }
      if (!curComp && !accountsChecked) {
        // Chưa biết công ty đã lưu tài khoản chưa thì hỏi máy chủ trước, không vội báo thiếu.
        this.busy.set(true);
        this.api.companies().subscribe({
          next: list => {
            this.busy.set(false);
            this.companies.set(list);
            if (this.currentTaxCode() === taxCode) this.sync(true);
          },
          error: e => this.failed(e, 'Không kiểm tra được tài khoản đã lưu. Vui lòng thử lại.')
        });
        return;
      }
      if (!canServerAutoAuth) {
        this.notice(this.missingText([['tài khoản GDT', this.username], ['mật khẩu', this.password], ['mã CAPTCHA', this.captchaKey && this.captchaValue]])
          || 'Chưa đăng nhập được cổng hóa đơn. Hãy bấm Đổi mã rồi thử lại.', true);
        return;
      }
    }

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
        this.syncToastMinimized.set(false);
        this.syncDoneToast.set(null);
        this.syncJob.set(job);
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
        if (job) this.beginPolling(taxCode, job.id);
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

  private taxPollHandle?: ReturnType<typeof setInterval>;

  private beginTaxJobsPolling(
    taxCode: string,
    started: Array<{ id: string; documentType: string }>
  ) {
    if (this.taxPollHandle) clearInterval(this.taxPollHandle);
    const valid = started.filter(x => Boolean(x.id));
    if (valid.length === 0) return;

    const pending = new Set(valid.map(x => x.id));
    this.taxSyncToastMinimized.set(false);
    this.activeTaxJobs.set(
      valid.map(x => ({
        id: x.id,
        taxCode,
        status: 'PENDING',
        documentType: x.documentType,
        totalItems: 0,
        processedItems: 0,
        progressMessage: 'Đang kết nối cổng Thuế điện tử...'
      }))
    );

    const finishIfAllDone = () => {
      if (pending.size > 0) return;
      if (this.taxPollHandle) {
        clearInterval(this.taxPollHandle);
        this.taxPollHandle = undefined;
      }
      const finalJobs = this.activeTaxJobs();
      const totalProcessed = finalJobs.reduce((acc, j) => acc + Math.max(0, Number(j.processedItems || 0)), 0);
      const failedCount = finalJobs.filter(j => (j.status || '').toUpperCase() === 'FAILED').length;
      const partialCount = finalJobs.filter(j => (j.status || '').toUpperCase() === 'PARTIAL').length;
      const warnCount = failedCount + partialCount;
      const firstErr = finalJobs.find(j => j.error)?.error;
      this.activeTaxJobs.set([]);
      if (failedCount > 0 && failedCount === finalJobs.length) {
        this.notice(firstErr || 'Đồng bộ Tờ khai & Giấy nộp tiền gặp lỗi.', true);
      } else {
        this.showSyncDoneToast(warnCount > 0 ? 'Mới đồng bộ được một phần thuế điện tử' : 'Đã đồng bộ tờ khai và giấy nộp tiền',
          warnCount > 0 ? 'warn' : 'ok', `Lấy được ${totalProcessed} hồ sơ${warnCount > 0 ? `, ${warnCount} phần bị lỗi` : ''}.`);
      }
    };

    const pollOnce = () => {
      for (const jid of Array.from(pending)) {
        this.api.taxJobStatus(taxCode, jid).subscribe({
          next: st => {
            this.activeTaxJobs.update(list =>
              list.map(item =>
                item.id === jid
                  ? {
                      ...item,
                      status: st.status || item.status,
                      documentType: st.documentType || item.documentType,
                      totalItems: Number(st.totalItems || 0),
                      processedItems: Number(st.processedItems || 0),
                      progressMessage: st.progressMessage || item.progressMessage,
                      error: st.error
                    }
                  : item
              )
            );
            if (['COMPLETED', 'PARTIAL', 'FAILED', 'CANCELLED'].includes((st.status || '').toUpperCase())) {
              pending.delete(jid);
              this.pgliteVault.invalidateSyncCheck(taxCode);
              if (this.currentTaxCode() === taxCode) {
                this.load(true);
              }
              finishIfAllDone();
            }
          },
          error: () => {
            pending.delete(jid);
            finishIfAllDone();
          }
        });
      }
    };

    pollOnce();
    this.taxPollHandle = setInterval(pollOnce, 1800);
  }

  private beginPolling(taxCode: string, id: string) {
    this.stopPolling();
    if (['COMPLETED', 'PARTIAL', 'FAILED', 'CANCELLED'].includes(this.syncJob()?.status || '')) return;
    this.pollTaxCode = taxCode;
    this.pollHandle = setInterval(() => this.api.syncJob(taxCode, id).subscribe({
      next: job => {
        this.syncJob.set(job);
        if (['COMPLETED', 'PARTIAL', 'FAILED', 'CANCELLED'].includes(job.status)) {
          this.stopPolling();
          this.pgliteVault.invalidateSyncCheck(taxCode);
          if (this.currentTaxCode() === taxCode) {
            this.load(true);
            this.loadCoverage(taxCode);
          }
          this.loadCompanies();
          this.loadSchedules();
          if (job.status !== 'CANCELLED') {
            const errCount = (job.warnings || []).filter(w => !/^ok\s/i.test(w)).length;
            if (job.status === 'FAILED') this.showSyncDoneToast(`Chưa đồng bộ được MST ${taxCode}`, 'err', job.error || 'Cổng thuế báo lỗi.');
            else if (job.error) this.showSyncDoneToast(`Mới lấy được một phần MST ${taxCode}`, 'warn', `Lấy được ${job.fetched} hóa đơn. | ${job.error}`);
            else this.showSyncDoneToast(`Đã đồng bộ MST ${taxCode}`, errCount > 0 ? 'warn' : 'ok', `${job.fetched} hóa đơn: ${job.inserted} mới, ${job.updated} cập nhật.`);
          }
        }
      },
      error: () => {
        // Bỏ qua lỗi mạng chớp nhoáng khi poll ngầm để không làm phiền người dùng bằng thông báo lỗi đỏ
      }
    }), 1500);
  }

  private beginSchedulePolling(taxCode: string) {
    this.stopSchedulePolling();
    const current = this.activeScheduleRun();
    const q = this.queueSummary();
    const hasGlobalQueue = Boolean(q && (q.runningCount > 0 || q.queuedCount > 0));
    if (current && !['PENDING', 'RUNNING'].includes(current.status) && !hasGlobalQueue) return;
    this.schedulePollTaxCode = taxCode;
    this.schedulePollHandle = setInterval(() => {
      const targetMst = this.currentTaxCode() || taxCode;
      this.loadSchedules();
      this.api.latestScheduleRun(targetMst).subscribe({
        next: run => {
          const prevStatus = this.activeScheduleRun()?.status;
          const prevFast = this.activeScheduleRun()?.fastReadyCompleted;
          this.activeScheduleRun.set(run);
          if (run && !prevFast && run.fastReadyCompleted && this.currentTaxCode() === targetMst) {
            this.pgliteVault.invalidateSyncCheck(targetMst);
            this.load(true);
            this.loadCoverage(targetMst);
          }
          const summary = this.queueSummary();
          const globalActive = Boolean(summary && (summary.runningCount > 0 || summary.queuedCount > 0));
          const curActive = Boolean(run && ['PENDING', 'RUNNING'].includes(run.status));
          if (!curActive && (prevStatus === 'RUNNING' || prevStatus === 'PENDING') && run) {
            this.pgliteVault.invalidateSyncCheck(targetMst);
            if (this.currentTaxCode() === targetMst) {
              this.load(true);
              this.loadCoverage(targetMst);
            }
            this.loadCompanies();
            if (run.status !== 'CANCELLED') {
              const why = run.error || (run.status === 'SKIPPED' ? 'Công ty chưa lưu mật khẩu cổng thuế.' : run.progressMessage) || '';
              if (run.status === 'COMPLETED') this.showSyncDoneToast(`Đã đồng bộ MST ${targetMst}`, 'ok', `Lấy được ${run.totalFetched} chứng từ.`);
              else if (run.status === 'PARTIAL') this.showSyncDoneToast(`Mới đồng bộ được một phần MST ${targetMst}`, 'warn', `Lấy được ${run.totalFetched} chứng từ. | ${why}`);
              else this.showSyncDoneToast(`Chưa đồng bộ được MST ${targetMst}`, 'err', why);
            }
          }
          if (!curActive && !globalActive) {
            this.stopSchedulePolling();
          }
        },
        error: () => {}
      });
    }, 1800);
  }

  stopFloatingSync() {
    const p = this.floatingSyncProgress();
    if (!p) return;
    if (p.kind === 'MANUAL') this.cancelActiveSyncJob();
    else if (p.kind === 'SCHEDULE') this.cancelActiveScheduleRun();
    else this.stopAllBackgroundSchedules();
  }

  private stopPolling() { if (this.pollHandle) clearInterval(this.pollHandle); this.pollHandle = undefined; this.pollTaxCode = ''; }
  private stopSchedulePolling() { if (this.schedulePollHandle) clearInterval(this.schedulePollHandle); this.schedulePollHandle = undefined; this.schedulePollTaxCode = ''; }
  ngOnDestroy() {
    this.work.followServerWork();
    if (this.batchSyncTimer) clearInterval(this.batchSyncTimer);
    this.stopTaxCaptchaRetries();
    this.stopPolling();
    this.stopSchedulePolling();
    this.stopSyncLeaseHeartbeat(true);
    if (this.taxPollHandle) clearInterval(this.taxPollHandle);
    if (this.noticeTimer) clearTimeout(this.noticeTimer);
    if (this.doneToastTimer) clearTimeout(this.doneToastTimer);
  }

  weekdaySummary(days: number[]) {
    if (!days?.length) return 'T2–T6';
    if (days.length === 7) return 'Cả tuần (T2–CN)';
    if (days.length === 5 && [1, 2, 3, 4, 5].every(d => days.includes(d))) return 'T2–T6';
    const map: Record<number, string> = { 1: 'T2', 2: 'T3', 3: 'T4', 4: 'T5', 5: 'T6', 6: 'T7', 0: 'CN' };
    return days.map(d => map[d] || '').filter(Boolean).join(', ');
  }

  statusBadgeLabel(item: FdiScheduleView) {
    if (!item.enabled) return 'Tạm dừng';
    if (item.activeRun?.status === 'RUNNING') return 'Đang chạy song song...';
    if (item.activeRun?.status === 'PENDING') return 'Chờ luồng trống...';
    if (item.connectionState === 'SKIPPED_NO_ACCOUNT' || item.lastRunStatus === 'SKIPPED') return 'Bỏ qua (Chưa có TK)';
    if (item.connectionState === 'NEED_REAUTH') return 'Không đăng nhập được';
    if (item.retryCount > 0 && item.nextRetryAt) return `Chờ thử lại (${item.retryCount}/4)`;
    if (item.lastRunStatus === 'PARTIAL') return 'Đủ một phần (Chờ lấy bù)';
    return 'Đang hoạt động';
  }

  openInvoice(invoice: FdiSuiteInvoice, autoPrint = false) {
    this.previewStatusText.set('Đang tải chi tiết hóa đơn...');
    this.api.detail(this.currentTaxCode(), invoice.id).subscribe({
      next: result => { this.selected.set(result); this.renderPreview(autoPrint); },
      error: value => this.failed(value, 'Không tải được hóa đơn.')
    });
  }
  renderPreview(autoPrint = false) {
    const invoice = this.selected();
    if (!invoice) return;
    this.previewStatusText.set('Đang dựng bản thể hiện hóa đơn...');
    this.api.html(this.currentTaxCode(), invoice.id, this.standard()).subscribe({
      next: value => {
        this.previewHtml.set(value);
        if (this.previewBlobRawUrl) {
          URL.revokeObjectURL(this.previewBlobRawUrl);
          this.previewBlobRawUrl = null;
        }
        const blob = new Blob([value], { type: 'text/html;charset=utf-8' });
        this.previewBlobRawUrl = URL.createObjectURL(blob);
        this.previewFrameUrl.set(this.sanitizer.bypassSecurityTrustResourceUrl(this.previewBlobRawUrl));
        this.previewStatusText.set('Sẵn sàng in hoặc lưu PDF');
        if (autoPrint) {
          window.setTimeout(() => this.printPreview(), 450);
        }
      },
      error: value => {
        this.previewStatusText.set('Không dựng được bản xem trước');
        this.failed(value, 'Không tạo được bản xem trước.');
      }
    });
  }
  closeInvoice() {
    this.selected.set(null);
    this.previewHtml.set('');
    this.previewFrameUrl.set(null);
    if (this.previewBlobRawUrl) {
      URL.revokeObjectURL(this.previewBlobRawUrl);
      this.previewBlobRawUrl = null;
    }
  }
  async downloadPdf() {
    const invoice = this.selected();
    if (!invoice) return;
    const fileName = `HoaDon_${invoice.shdon}.pdf`;
    const handle = await this.api.pickSaveFile(fileName);
    if (handle === 'cancelled') return;

    this.previewStatusText.set('Đang kết xuất tệp PDF chuẩn...');
    try {
      const blob = await firstValueFrom(this.api.pdf(this.currentTaxCode(), invoice.id, this.standard()));
      await this.api.saveBlob(blob, fileName, handle);
      this.previewStatusText.set('Đã tải tệp PDF thành công');
    } catch (value) {
      this.previewStatusText.set('Lỗi khi tạo PDF');
      this.failed(value, 'Không tạo được PDF.');
    }
  }
  async downloadXml() {
    const invoice = this.selected();
    if (!invoice) return;
    const fileName = `HoaDon_${invoice.shdon}.xml`;
    const handle = await this.api.pickSaveFile(fileName);
    if (handle === 'cancelled') return;

    this.previewStatusText.set('Đang lấy tệp XML gốc...');
    try {
      const blob = await firstValueFrom(this.api.xml(this.currentTaxCode(), invoice.id));
      await this.api.saveBlob(blob, fileName, handle);
      this.previewStatusText.set('Đã tải tệp XML gốc');
    } catch (value) {
      this.previewStatusText.set('Hóa đơn chưa có tệp XML gốc trên máy chủ');
      this.failed(value, 'Hóa đơn chưa có XML gốc.');
    }
  }
  readonly openingOriginalPdfId = signal<string | null>(null);
  originalPdfTooltip(invoice: FdiSuiteInvoice): string {
    if (invoice.originalPdfStatus === 'DOWNLOADED' || invoice.originalPdfStatus === 'MANUAL_UPLOADED') {
      return 'Đã lưu PDF gốc NCC trên kho Drive — bấm để mở xem ở tab mới';
    }
    if (invoice.originalPdfStatus === 'UNSUPPORTED') {
      return invoice.originalPdfError || 'NCC chưa hỗ trợ tải tự động — bấm để thử lại hoặc dùng nút tải lên tay bên cạnh';
    }
    if (invoice.originalPdfStatus === 'FAILED') {
      return invoice.originalPdfError || 'Lần tải trước gặp lỗi cổng NCC — bấm để thử tải lại và mở tab mới';
    }
    return 'Bấm để tải hóa đơn gốc NCC, lưu vào Google Drive và mở xem ở tab mới';
  }
  readonly originalLookup = signal<{ taxCode: string; invoice: FdiSuiteInvoice; lookup: OriginalLookup; reason: string } | null>(null);
  async openOriginalPdfInTab(invoice: FdiSuiteInvoice) {
    const taxCode = this.currentTaxCode();
    if (!taxCode || this.openingOriginalPdfId() === invoice.id) return;

    // Mở tab trước khi await để trình duyệt không chặn popup
    const tab = window.open('about:blank', '_blank');
    if (tab) {
      tab.document.title = `Hóa đơn gốc ${invoice.khhdon}-${invoice.shdon}`;
      tab.document.body.innerHTML =
        `<div style="font-family:system-ui,-apple-system,sans-serif;display:flex;align-items:center;justify-content:center;height:90vh;color:#1e293b;flex-direction:column;gap:8px;">` +
        `<div style="font-size:16px;font-weight:600;">Đang mở hóa đơn gốc số ${invoice.shdon}...</div>` +
        `<div style="font-size:13px;color:#64748b;">Hệ thống đang lấy tệp từ kho Google Drive / cổng nhà cung cấp.</div>` +
        `</div>`;
    }

    this.openingOriginalPdfId.set(invoice.id);
    try {
      const blob = await firstValueFrom(this.api.originalPdf(taxCode, invoice.id));
      const pdfBlob = blob.type === 'application/pdf' ? blob : new Blob([blob], { type: 'application/pdf' });
      const blobUrl = URL.createObjectURL(pdfBlob);
      if (tab && !tab.closed) {
        tab.location.href = blobUrl;
      } else {
        window.open(blobUrl, '_blank');
      }
      setTimeout(() => URL.revokeObjectURL(blobUrl), 5 * 60 * 1000);
      if (invoice.originalPdfStatus !== 'DOWNLOADED' && invoice.originalPdfStatus !== 'MANUAL_UPLOADED') {
        invoice.originalPdfStatus = 'DOWNLOADED';
      }
    } catch (err) {
      if (tab && !tab.closed) tab.close();
      const fallback = `Chưa tải tự động được hóa đơn gốc số ${invoice.shdon}. Bạn có thể tải lên PDF gốc bằng nút bên cạnh.`;
      const status = (err as { status?: number })?.status;
      const message = await httpErrorMessage(err, fallback);
      const lookup = status === 422 ? await firstValueFrom(this.api.originalLookup(taxCode, invoice.id)).catch(() => null) : null;
      if (taxCode !== this.currentTaxCode() || this.openingOriginalPdfId() !== invoice.id) return;
      if (lookup && (lookup.url || lookup.key || lookup.supportsImageChallenge)) this.originalLookup.set({ taxCode, invoice, lookup, reason: message });
      else this.failed({ status, error: { message } }, fallback);
    } finally {
      if (this.openingOriginalPdfId() === invoice.id) this.openingOriginalPdfId.set(null);
    }
  }
  originalDownloaded(invoice: FdiSuiteInvoice, taxCode: string) {
    invoice.originalPdfStatus = 'DOWNLOADED';
    invoice.originalPdfError = undefined;
    this.originalLookup.set(null);
    if (taxCode === this.currentTaxCode()) this.notice(`Đã lưu PDF gốc của hóa đơn số ${invoice.shdon}.`);
  }
  pickAndUploadOriginalPdf(invoice: FdiSuiteInvoice, taxCode = this.currentTaxCode()) {
    const input = document.createElement('input');
    input.type = 'file';
    input.accept = '.pdf,application/pdf';
    input.onchange = async () => {
      const file = input.files?.[0];
      if (!file) return;
      try {
        await firstValueFrom(this.api.uploadOriginalPdf(taxCode, invoice.id, file));
        this.originalLookup.set(null);
        this.notice(`Đã tải lên PDF gốc NCC cho hóa đơn số ${invoice.shdon} và lưu vào kho Drive.`);
        this.load(true);
      } catch (err) {
        this.failed(err, 'Không tải lên được tệp PDF gốc NCC.');
      }
    };
    input.click();
  }
  setFlag(invoice: FdiSuiteInvoice, key: string, checked: boolean) {
    const taxCode = this.currentTaxCode();
    this.api.flags(taxCode, invoice.id, { [key]: checked }).subscribe({
      next: () => {
        void this.pgliteVault.updateLocalInvoiceFlag(taxCode, invoice.id, { [key]: checked }).then(() => {
          this.load(true);
        });
        if (this.selected()?.id === invoice.id) this.openInvoice(invoice);
      },
      error: value => this.failed(value, 'Không lưu được trạng thái kê khai.')
    });
  }
  extractSuppliers() {
    const taxCode = this.currentTaxCode();
    this.busy.set(true);
    this.api.extractSuppliers(taxCode).subscribe({
      next: value => {
        this.busy.set(false);
        this.pgliteVault.invalidateSyncCheck(taxCode);
        this.notice(`Đã trích xuất ${value.count} nhà cung cấp.`);
        this.load(true);
      },
      error: value => this.failed(value, 'Không trích xuất được nhà cung cấp.')
    });
  }
  verifySuppliers() {
    const taxCode = this.currentTaxCode();
    this.busy.set(true);
    this.api.verifySuppliers(taxCode).subscribe({
      next: value => {
        this.busy.set(false);
        this.pgliteVault.invalidateSyncCheck(taxCode);
        this.notice(`Đã kiểm tra ${value.checkedCount} nhà cung cấp; ${value.riskyCount} cần rà soát.`);
        this.load(true);
      },
      error: value => this.failed(value, 'Không kiểm tra được MST nhà cung cấp.')
    });
  }
  async exportSuppliers() {
    const fileName = `Nha_Cung_Cap_${this.currentTaxCode()}.xlsx`;
    const handle = await this.api.pickSaveFile(fileName);
    if (handle === 'cancelled') return;

    try {
      const blob = await firstValueFrom(this.api.suppliersExcel(this.currentTaxCode()));
      await this.api.saveBlob(blob, fileName, handle);
    } catch (value) {
      this.failed(value, 'Không xuất được Excel nhà cung cấp.');
    }
  }
  async exportPackage() {
    if (!this.filter.from || !this.filter.to || this.filter.from > this.filter.to) {
      this.notice('Khoảng ngày không hợp lệ.', true);
      return;
    }
    const taxCode = this.currentTaxCode();
    if (!taxCode || this.busy() || this.pendingInvoiceExport()) return;
    const request = {
      type: this.exportType, from: this.filter.from, to: this.filter.to,
      includeHtml: this.includeHtml, includeXml: this.includeXml, includePdf: this.includePdf
    };
    let save: (blob: Blob) => Promise<string | null>;

    if (this.directoryExportSupported) {
      let dirHandle;
      try {
        dirHandle = await pickExportDirectory();
      } catch (err) {
        if ((err as { name?: string })?.name === 'AbortError') return;
        this.notice('Không thể mở hộp thoại chọn thư mục.', true);
        return;
      }

      save = async blob => {
        const pickedSameMst = dirHandle.name.toLowerCase() === taxCode.toLowerCase();
        const mstDir = pickedSameMst
          ? dirHandle
          : await dirHandle.getDirectoryHandle(taxCode, { create: true });
        const { fileCount } = await extractZipBlobToDirectory(blob, mstDir);
        const targetName = pickedSameMst ? dirHandle.name : `${dirHandle.name}/${taxCode}`;
        return `Đã xuất ${fileCount} tệp hóa đơn điện tử vào thư mục "${targetName}".`;
      };
    } else {
      const fileName = `ETax_${taxCode}_${request.from}_${request.to}.zip`;
      const handle = await this.api.pickSaveFile(fileName);
      if (handle === 'cancelled') return;
      save = async blob => await this.api.saveBlob(blob, fileName, handle)
        ? 'Đã xuất gói hóa đơn điện tử.' : null;
    }

    this.exportModalOpen.set(false);
    this.busy.set(true);
    try {
      const { blob, report } = await this.api.export(taxCode, request);
      if (taxCode !== this.currentTaxCode()) return;
      if (report.warnings.length || report.assets.some(asset => asset.missing > 0)) {
        this.pendingInvoiceExport.set({ taxCode, report, save: () => save(blob) });
        return;
      }
      const message = await save(blob);
      if (message) this.notice(message);
    } catch (value) {
      this.failed(value, 'Không xuất được gói hồ sơ eTax.');
    } finally {
      this.busy.set(false);
    }
  }

  async saveIncompleteInvoiceExport() {
    const pending = this.pendingInvoiceExport();
    this.pendingInvoiceExport.set(null);
    if (!pending || pending.taxCode !== this.currentTaxCode()) return;
    this.busy.set(true);
    try {
      const message = await pending.save();
      if (message) this.notice(`${message} Gói có cảnh báo, cần kiểm tra lại trước khi sử dụng.`, true);
    } catch (value) {
      this.failed(value, 'Không lưu được các tệp hóa đơn.');
    } finally {
      this.busy.set(false);
    }
  }
  compare() {
    this.busy.set(true);
    this.api.parity(this.currentTaxCode()).subscribe({
      next: value => { this.busy.set(false); this.parity.set(value); },
      error: value => this.failed(value, 'Không đối chiếu được cơ sở dữ liệu tham chiếu.')
    });
  }

  // ==================== TỜ KHAI THUẾ, GNT & KHO DRIVE ====================
  async downloadToKhai(id: string) {
    const fileName = `ToKhai_${id}.pdf`;
    const handle = await this.api.pickSaveFile(fileName);
    if (handle === 'cancelled') return;

    try {
      const blob = await firstValueFrom(this.api.downloadToKhaiFile(this.currentTaxCode(), id));
      await this.api.saveBlob(blob, fileName, handle);
    } catch (value) {
      this.failed(value, 'Chưa có tệp tờ khai đính kèm.');
    }
  }
  async downloadTaxNotification(declarationId: string, notifId: string) {
    const fileName = `ThongBao_${notifId}.pdf`;
    const handle = await this.api.pickSaveFile(fileName);
    if (handle === 'cancelled') return;

    try {
      const blob = await firstValueFrom(this.api.downloadTaxNotificationFile(this.currentTaxCode(), declarationId, notifId));
      await this.api.saveBlob(blob, fileName, handle);
    } catch (value) {
      this.failed(value, 'Chưa có tệp thông báo CQT.');
    }
  }
  async downloadTaxAttachment(declarationId: string, attId: string, fileName: string) {
    const targetName = fileName || `DinhKem_${attId}`;
    const handle = await this.api.pickSaveFile(targetName);
    if (handle === 'cancelled') return;

    try {
      const blob = await firstValueFrom(this.api.downloadTaxAttachmentFile(this.currentTaxCode(), declarationId, attId));
      await this.api.saveBlob(blob, targetName, handle);
    } catch (value) {
      this.failed(value, 'Chưa có tệp đính kèm.');
    }
  }
  async downloadGnt(id: string) {
    const fileName = `GNT_${id}.pdf`;
    const handle = await this.api.pickSaveFile(fileName);
    if (handle === 'cancelled') return;

    try {
      const blob = await firstValueFrom(this.api.downloadGntFile(this.currentTaxCode(), id));
      await this.api.saveBlob(blob, fileName, handle);
    } catch (value) {
      this.failed(value, 'Chưa có tệp giấy nộp tiền đính kèm.');
    }
  }
  async exportTaxZip() {
    if (this.directoryExportSupported) {
      await this.runTaxExportFolder();
      return;
    }
    const fileName = `ToKhai_GNT_${this.currentTaxCode()}.zip`;
    const handle = await this.api.pickSaveFile(fileName);
    if (handle === 'cancelled') return;

    this.busy.set(true);
    try {
      const blob = await firstValueFrom(this.api.taxExport(this.currentTaxCode(), { from: this.filter.from, to: this.filter.to }));
      this.busy.set(false);
      await this.api.saveBlob(blob, fileName, handle);
      this.notice('Đã xuất gói Tờ khai & Giấy nộp tiền.');
    } catch (value) {
      this.failed(value, 'Không xuất được gói Tờ khai & GNT.');
    }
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
    if (!this.needsDvcPortal()) {
      this.stopTaxCaptchaRetry('DICH_VU_CONG');
      ++this.dvcCaptchaVersion;
      this.dvcCaptchaImg.set('');
      this.dvcSessionId = '';
      this.dvcCaptchaValue = '';
    }
    if (!this.needsTdtPortal()) {
      this.stopTaxCaptchaRetry('THUE_DIEN_TU');
      ++this.tdtCaptchaVersion;
      this.tdtCaptchaImg.set('');
      this.tdtSessionId = '';
      this.tdtCaptchaValue = '';
    }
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
    this.stopTaxCaptchaRetries();
    const taxCode = this.currentTaxCode();
    if (taxCode) {
      this.applyStoredCredentials(taxCode);
      const comp = this.companies().find(c => c.taxCode.toLowerCase() === taxCode.toLowerCase());
      this.taxAccountType = (comp?.companyType === 'CN' ? 'CN' : 'DN');
      this.api.taxHistory(taxCode).subscribe({ next: h => this.taxHistory.set(h), error: () => {} });
    }
    if (!this.taxSyncFrom) this.taxSyncFrom = this.filter.from || `${new Date().getFullYear()}-01-01`;
    if (!this.taxSyncTo) this.taxSyncTo = this.filter.to || this.date(0);
    this.applyStoredCredentials(this.currentTaxCode());
    this.dvcCaptchaValue = '';
    this.tdtCaptchaValue = '';
    this.dialogNotice.set(null);
    this.taxSyncOpen.set(true);
    if (this.needsDvcPortal()) this.refreshDvcCaptcha(true);
    if (this.needsTdtPortal()) this.refreshTdtCaptcha(true);
  }
  refreshDvcCaptcha(forceNew = true) {
    this.stopTaxCaptchaRetry('DICH_VU_CONG');
    const version = ++this.dvcCaptchaVersion;
    const sessionId = forceNew ? undefined : (this.dvcSessionId || undefined);
    this.dvcSessionId = '';
    this.dvcCaptchaValue = '';
    this.dvcCaptchaImg.set('');
    this.dvcCaptchaOcrStatus.set('Đang tải CAPTCHA...');
    this.api.taxCaptcha('DICH_VU_CONG', sessionId).subscribe({
      next: res => {
        if (version !== this.dvcCaptchaVersion) return;
        this.dvcSessionId = res.sessionId;
        const image = res.captchaBase64 || '';
        this.dvcCaptchaImg.set(image);
        if (res.success && image) this.recognizeTaxCaptcha('DICH_VU_CONG', image, version);
        else this.dvcCaptchaOcrStatus.set(res.message || 'Không tải được CAPTCHA.');
      },
      error: value => {
        if (version !== this.dvcCaptchaVersion) return;
        this.dvcCaptchaOcrStatus.set('Không tải được CAPTCHA.');
        this.failed(value, 'Không lấy được Captcha cổng Dịch vụ công.');
      }
    });
  }
  refreshTdtCaptcha(forceNew = true) {
    this.stopTaxCaptchaRetry('THUE_DIEN_TU');
    const portal = this.tdtPortalCode();
    const version = ++this.tdtCaptchaVersion;
    const sessionId = forceNew ? undefined : (this.tdtSessionId || undefined);
    this.tdtSessionId = '';
    this.tdtCaptchaValue = '';
    this.tdtCaptchaImg.set('');
    this.tdtCaptchaOcrStatus.set('Đang tải CAPTCHA...');
    this.api.taxCaptcha(portal, sessionId).subscribe({
      next: res => {
        if (version !== this.tdtCaptchaVersion) return;
        this.tdtSessionId = res.sessionId;
        const image = res.captchaBase64 || '';
        this.tdtCaptchaImg.set(image);
        if (res.success && image) this.recognizeTaxCaptcha(portal, image, version);
        else this.tdtCaptchaOcrStatus.set(res.message || 'Không tải được CAPTCHA.');
      },
      error: value => {
        if (version !== this.tdtCaptchaVersion) return;
        this.tdtCaptchaOcrStatus.set('Không tải được CAPTCHA.');
        this.failed(value, 'Không lấy được Captcha cổng Thuế điện tử.');
      }
    });
  }
  private recognizeTaxCaptcha(portal: 'DICH_VU_CONG' | 'THUE_DIEN_TU' | 'CA_NHAN',
    imageUrl: string, version: number) {
    const isDvc = portal === 'DICH_VU_CONG';
    const current = () => this.taxSyncOpen() &&
      (isDvc ? this.needsDvcPortal() && version === this.dvcCaptchaVersion
        : this.needsTdtPortal() && portal === this.tdtPortalCode() && version === this.tdtCaptchaVersion);
    const status = isDvc ? this.dvcCaptchaOcrStatus : this.tdtCaptchaOcrStatus;
    if (!/^data:image\/(png|jpeg);base64,/.test(imageUrl)) {
      status.set('Ảnh CAPTCHA không hợp lệ; hãy đổi mã.');
      return;
    }
    status.set('');
    const image = new Image();
    image.onload = () => {
      if (!current()) return;
      try {
        const canvas = document.createElement('canvas');
        canvas.width = image.naturalWidth;
        canvas.height = image.naturalHeight;
        const context = canvas.getContext('2d');
        if (!context) throw new Error('Canvas không khả dụng');
        context.fillStyle = '#fff';
        context.fillRect(0, 0, canvas.width, canvas.height);
        context.drawImage(image, 0, 0);
        const imageBase64 = canvas.toDataURL('image/png').split(',')[1];
        this.api.recognizeTaxCaptcha(portal, imageBase64).subscribe({
          next: result => {
            if (!current()) return;
            if ((isDvc ? this.dvcCaptchaValue : this.tdtCaptchaValue).trim()) {
              status.set('');
            } else if (result.answer) {
              if (isDvc) this.dvcCaptchaValue = result.answer;
              else this.tdtCaptchaValue = result.answer;
              status.set('');
            } else {
              if (result.message) status.set(result.message);
              else this.scheduleTaxCaptchaRetry(portal, version);
            }
          },
          error: () => { if (current()) status.set(''); }
        });
      } catch {
        status.set('Không xử lý được ảnh; hãy nhập mã trong ảnh.');
      }
    };
    image.onerror = () => { if (current()) status.set('Không xử lý được ảnh; hãy nhập mã trong ảnh.'); };
    image.src = imageUrl;
  }
  private scheduleTaxCaptchaRetry(portal: 'DICH_VU_CONG' | 'THUE_DIEN_TU' | 'CA_NHAN', version: number) {
    const isDvc = portal === 'DICH_VU_CONG';
    const delay = isDvc ? 5000 : 2000;
    const status = isDvc ? this.dvcCaptchaOcrStatus : this.tdtCaptchaOcrStatus;
    status.set(`Chưa nhận diện được; tự đổi mã sau ${delay / 1000} giây. Bạn vẫn có thể nhập tay.`);
    const timer = setTimeout(() => {
      if (!this.taxSyncOpen()) return;
      if (isDvc) {
        this.dvcCaptchaRetry = undefined;
        if (version === this.dvcCaptchaVersion && this.needsDvcPortal() && !this.dvcCaptchaValue.trim())
          this.refreshDvcCaptcha(true);
      } else {
        this.tdtCaptchaRetry = undefined;
        if (version === this.tdtCaptchaVersion && portal === this.tdtPortalCode() &&
            this.needsTdtPortal() && !this.tdtCaptchaValue.trim()) this.refreshTdtCaptcha(true);
      }
    }, delay);
    if (isDvc) this.dvcCaptchaRetry = timer;
    else this.tdtCaptchaRetry = timer;
  }
  private stopTaxCaptchaRetry(portal: 'DICH_VU_CONG' | 'THUE_DIEN_TU') {
    if (portal === 'DICH_VU_CONG' && this.dvcCaptchaRetry) clearTimeout(this.dvcCaptchaRetry);
    if (portal === 'THUE_DIEN_TU' && this.tdtCaptchaRetry) clearTimeout(this.tdtCaptchaRetry);
    if (portal === 'DICH_VU_CONG') this.dvcCaptchaRetry = undefined;
    else this.tdtCaptchaRetry = undefined;
  }
  private stopTaxCaptchaRetries() {
    this.stopTaxCaptchaRetry('DICH_VU_CONG');
    this.stopTaxCaptchaRetry('THUE_DIEN_TU');
  }
  closeTaxSync() {
    this.taxSyncOpen.set(false);
    this.stopTaxCaptchaRetries();
    ++this.dvcCaptchaVersion;
    ++this.tdtCaptchaVersion;
  }
  onTaxCaptchaManualInput(portal: 'DICH_VU_CONG' | 'THUE_DIEN_TU', value: string) {
    if (portal === 'DICH_VU_CONG') this.dvcCaptchaValue = value;
    else this.tdtCaptchaValue = value;
    if (value.trim()) {
      this.stopTaxCaptchaRetry(portal);
      (portal === 'DICH_VU_CONG' ? this.dvcCaptchaOcrStatus : this.tdtCaptchaOcrStatus)
        .set('Đã giữ mã bạn nhập.');
    }
  }
  runTaxSync() {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    this.dialogNotice.set(null);
    const tdtName = this.taxAccountType === 'CN' ? 'cổng Thuế cá nhân' : 'cổng Thuế điện tử';
    const missing = this.missingText([
      ['tên đăng nhập', this.taxUsername], ['mật khẩu cổng thuế', this.taxPassword],
      ...(this.needsDvcPortal() ? [['mã Captcha cổng Dịch vụ công', this.dvcSessionId && this.dvcCaptchaValue] as [string, unknown]] : []),
      ...(this.needsTdtPortal() ? [[`mã Captcha ${tdtName}`, this.tdtSessionId && this.tdtCaptchaValue] as [string, unknown]] : [])
    ]);
    if (missing) { this.notice(missing, true); return; }
    // Mã Captcha chỉ dùng được một lần nên đăng nhập hỏng là phải lấy mã mới.
    const newCaptchas = () => {
      if (needDvc) this.refreshDvcCaptcha(true);
      if (needTdt) this.refreshTdtCaptcha(true);
    };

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
        const names = [...(needDvc ? ['Cổng Dịch vụ công'] : []), ...(needTdt ? [tdtName.replace('cổng', 'Cổng')] : [])];
        const failed = results.map((r, i) => r.success ? '' : `${names[i]}: ${r.message || 'không đăng nhập được, kiểm tra lại tên đăng nhập và mật khẩu.'}`).filter(Boolean);
        if (failed.length) {
          this.busy.set(false);
          this.notice('Chưa đồng bộ. ' + failed.join(' '), true);
          newCaptchas();
          return;
        }
        let idx = 0;
        const dvcSid = needDvc ? results[idx++].sessionId : '';
        const tdtSid = needTdt ? results[idx++].sessionId : '';

        if (this.canStoreCredentials(taxCode)) {
          this.api.saveCompanyCredentials(taxCode, {
            companyType: this.taxAccountType,
            tdtUsername: this.taxUsername.trim(),
            tdtPassword: this.taxPassword
          }).subscribe({
            next: () => this.loadCompanies(),
            error: () => this.notice('Không lưu được mật khẩu eTax. Vui lòng kiểm tra quyền lưu tài khoản.', true)
          });
        }

        const jobs: Array<ReturnType<ETaxApiService['startTaxSyncJob']>> = [];
        const docTypes: string[] = [];
        if (this.taxDocType === 'ALL' || this.taxDocType === 'TO_KHAI_DICH_VU_CONG') {
          docTypes.push('TO_KHAI_DICH_VU_CONG');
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
          docTypes.push('TO_KHAI_THUE_DIEN_TU');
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
          docTypes.push('GIAY_NOP_TIEN');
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
          next: startedJobs => {
            this.busy.set(false);
            this.closeTaxSync();
            this.notice(`Đã gửi ${jobs.length} luồng đồng bộ Tờ khai & Giấy nộp tiền chạy nền.`);
            this.beginTaxJobsPolling(
              taxCode,
              startedJobs.map((j, idx) => ({ id: j.id, documentType: docTypes[idx] || 'TO_KHAI_DICH_VU_CONG' }))
            );
            this.load(true);
          },
          error: err => this.failed(err, 'Không khởi tạo được tác vụ đồng bộ Thuế.')
        });
      },
      error: err => {
        this.failed(err, 'Đăng nhập cổng Thuế thất bại.');
        newCaptchas();
      }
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
        this.pgliteVault.invalidateSyncCheck(taxCode);
        this.notice(`Đã xóa ${res.deletedToKhai} tờ khai và ${res.deletedGiayNopTien} giấy nộp tiền.`);
        this.load(true);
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
  scheduleAutoSearch() {
    if (this.autoSearchTimer) clearTimeout(this.autoSearchTimer);
    this.autoSearchTimer = setTimeout(() => {
      this.search();
    }, 250);
  }

  scheduleAutoTaxFilter() {
    if (this.autoTaxFilterTimer) clearTimeout(this.autoTaxFilterTimer);
    this.autoTaxFilterTimer = setTimeout(() => {
      this.resetTaxPages();
      this.load();
    }, 250);
  }

  private resolveVaultActorSub(): string {
    return (
      this.auth.currentUser()?.googleSub ||
      this.vault.vaultStatus()?.ownerGoogleSub ||
      this.vaultActorSub
    );
  }

  async logoutGoogleSession() {
    await this.auth.logout();
    await this.router.navigateByUrl('/login');
  }

  async approveVaultMember(memberId: string, role: 'ADMIN' | 'ACCOUNTANT' | 'VIEWER') {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    try {
      await this.vault.approveMember(taxCode, memberId, this.resolveVaultActorSub(), role);
      this.notice('Đã duyệt quyền truy cập kho công ty.');
    } catch (e: any) {
      this.notice(e?.error?.message || 'Không duyệt được thành viên.', true);
    }
  }
  async revokeVaultMember(memberId: string) {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    try {
      await this.vault.revokeMember(taxCode, memberId, this.resolveVaultActorSub());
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
    if (!this.canViewCombined()) return;
    this.viewed.set({ ...this.viewed(), year: this.overviewYear });
    this.loading.set(true);
    this.monthlyOverviewRows.set([]);
    this.api.overview(this.overviewYear).subscribe({
      next: rows => {
        this.companyOverviewRows.set(rows);
        const taxCode = this.overviewTaxCode() || this.currentTaxCode();
        if (taxCode && rows.some(row => row.taxCode === taxCode)) {
          this.api.companyMonthlyOverview(taxCode, this.overviewYear).subscribe({
            next: m => {
              if (taxCode === (this.overviewTaxCode() || this.currentTaxCode())) this.monthlyOverviewRows.set(m);
              this.loading.set(false);
            },
            error: err => this.failed(err, 'Không tải được chi tiết 12 tháng.')
          });
        } else {
          this.loading.set(false);
        }
      },
      error: err => {
        this.companyOverviewRows.set([]);
        this.failed(err, 'Không tải được tổng quan dữ liệu.');
      }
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
        this.pgliteVault.invalidateSyncCheck(taxCode);
        this.notice(`Đã xóa ${res.deletedToKhai} tờ khai và ${res.deletedGiayNopTien} giấy nộp tiền.`);
        this.load(true);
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
    this.activeQuickPeriod.set(preset);
    this.resetTaxPages();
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
