import { HttpClient, HttpParams } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { apiBaseUrl, isDesktopApp } from '../../core/api-base-url';

export interface FdiSuiteInvoice {
  id: string;
  invoiceType: 'SOLD' | 'PURCHASE';
  khmshdon: number;
  khhdon: string;
  shdon: number;
  tdlap?: string;
  nbmst?: string;
  nbten?: string;
  nmmst?: string;
  nmten?: string;
  nmcmnd?: string;
  tthai: number;
  ttxly: number;
  tgtcthue?: number;
  tgtthue?: number;
  tgtttbso?: number;
  isTuChoiKeKhai: boolean;
  isKhongDuDieuKienKhauTru: boolean;
  isNotForDeclaration: boolean;
  trangThaiHoatDongNNT?: string;
  lines: FdiSuiteLine[];
}

export interface FdiSuiteLine {
  id: string;
  stt?: number;
  mhhdvu?: string;
  ten?: string;
  dvtinh?: string;
  sluong?: number;
  dgia?: number;
  thtien?: number;
  ltsuat?: string;
  tthue?: number;
}

export interface FdiSuiteSupplier {
  mst: string;
  newMst?: string;
  name?: string;
  address?: string;
  status?: string;
  invoiceCount: number;
  totalAmount: number;
  updatedAt?: string;
}

export interface FdiSuiteCompany {
  taxCode: string;
  companyName: string;
  companyType?: string;
  gdtUsername?: string;
  gdtPassword?: string;
  tdtUsername?: string;
  tdtPassword?: string;
  hasToken?: boolean;
  tokenUpdatedAt?: string;
}

export interface FdiSuiteHistory {
  id: string;
  createdAt?: string;
  type: string;
  documentTye: string;
  dateFrom: string;
  dateTo: string;
  totalDocument: number;
  syncedDocument: number;
  status: string;
  description: string;
}

export interface FdiParityReport {
  expectedCount: number;
  actualCount: number;
  matchedInvoices: number;
  isFullParity: boolean;
  differences: Array<{ invoiceKey: string; field: string; expectedFdi: string; actualCSharp: string }>;
}

export interface FdiSuiteSyncJob {
  id: string;
  companyTaxCode: string;
  status: 'PENDING' | 'RUNNING' | 'PARTIAL' | 'COMPLETED' | 'FAILED';
  createdAt: string;
  fetched: number;
  inserted: number;
  updated: number;
  warnings?: string[];
  error?: string;
}

export type FdiInvoicePreset = 'STANDARD_B2B' | 'FULL_ALL' | 'PURCHASE_ONLY' | 'SOLD_ONLY' | 'SCO_ONLY' | 'CUSTOM';
export type FdiSyncDepth = 'FULL' | 'HEADER_ONLY' | 'STATUS_ONLY';

export interface FdiStreamCoverageSummary {
  stream: string;
  streamLabel: string;
  enabled: boolean;
  confirmedWatermark?: string;
  missingDaysCount: number;
  plannedFrom?: string;
  plannedTo?: string;
  lastStatus: string;
  lastError?: string;
}

export interface FdiScheduleRunStatus {
  runId: string;
  companyTaxCode: string;
  mode: 'SCHEDULED' | 'MANUAL_NOW' | 'ONBOARDING' | 'AUTH_RESUME';
  status: 'PENDING' | 'RUNNING' | 'COMPLETED' | 'PARTIAL' | 'FAILED' | 'NEED_REAUTH' | 'SKIPPED';
  phase: 'FAST_READY' | 'BACKFILL' | 'INCREMENTAL' | 'FINALIZING' | 'DONE';
  totalChunks: number;
  completedChunks: number;
  skippedChunks: number;
  totalFetched: number;
  fastReadyCompleted: boolean;
  progressMessage: string;
  startedAtUtc: string;
  finishedAtUtc?: string;
  error?: string;
}

export interface FdiScheduleView {
  id: string;
  companyTaxCode: string;
  companyName: string;
  scheduleName: string;
  targetGroup: 'ALL' | 'INVOICE' | 'TAX';
  enabled: boolean;
  frequency: 'DAILY' | 'WEEKLY' | 'TAX_SEASON_HYBRID' | 'ONCE';
  timeSlots: string[];
  daysOfWeek: number[];
  catchUpOnStartup: boolean;
  autoResumeOnLogin: boolean;
  overlapDays: number;
  chunkDays: number;
  invoicePreset: FdiInvoicePreset;
  purchaseRegular: boolean;
  purchaseSco: boolean;
  soldRegular: boolean;
  soldSco: boolean;
  syncDepth: FdiSyncDepth;
  autoVerifySuppliers: boolean;
  taxToKhaiDvc: boolean;
  taxToKhaiTdt: boolean;
  taxGiayNopTien: boolean;
  taxSeasonPeakDaily: boolean;
  anchorFromDate?: string;
  initialSyncCompleted: boolean;
  connectionState: 'READY' | 'NEED_REAUTH' | 'SKIPPED_NO_ACCOUNT';
  lastRunStatus: string;
  lastRunAt?: string;
  lastError?: string;
  retryCount: number;
  nextRetryAt?: string;
  nextScheduledAt?: string;
  isTaxPeakSeasonNow: boolean;
  nextPlannedRangeText: string;
  streams: FdiStreamCoverageSummary[];
  activeRun?: FdiScheduleRunStatus;
}

export interface FdiScheduleUpsertPayload {
  id?: string;
  scheduleName?: string;
  targetGroup: 'ALL' | 'INVOICE' | 'TAX';
  enabled: boolean;
  frequency: 'DAILY' | 'WEEKLY' | 'TAX_SEASON_HYBRID' | 'ONCE';
  timeSlots: string[];
  daysOfWeek: number[];
  catchUpOnStartup: boolean;
  autoResumeOnLogin: boolean;
  overlapDays: number;
  chunkDays: number;
  invoicePreset: FdiInvoicePreset;
  purchaseRegular: boolean;
  purchaseSco: boolean;
  soldRegular: boolean;
  soldSco: boolean;
  syncDepth: FdiSyncDepth;
  autoVerifySuppliers: boolean;
  taxToKhaiDvc: boolean;
  taxToKhaiTdt: boolean;
  taxGiayNopTien: boolean;
  taxSeasonPeakDaily: boolean;
  anchorFromDate?: string;
}

export interface FdiOnboardingPayload {
  token?: string;
  scope: 'CURRENT_QUARTER' | 'CURRENT_YEAR' | 'TWO_YEARS' | 'CUSTOM';
  customFrom?: string;
  invoicePreset: FdiInvoicePreset;
  purchaseRegular: boolean;
  purchaseSco: boolean;
  soldRegular: boolean;
  soldSco: boolean;
  syncDepth: FdiSyncDepth;
  chunkDays: number;
  includeTaxPortals: boolean;
  autoEnableDailySchedule: boolean;
  autoVerifySuppliers: boolean;
}

export interface FdiGranularSyncRequest {
  token: string;
  type: string;
  from: string;
  to: string;
  includeLines: boolean;
  downloadXml: boolean;
  preset?: FdiInvoicePreset;
  purchaseRegular?: boolean;
  purchaseSco?: boolean;
  soldRegular?: boolean;
  soldSco?: boolean;
  syncDepth?: FdiSyncDepth;
  autoVerifySuppliers?: boolean;
  forceRefresh?: boolean;
}

export interface FdiSuiteFilter {
  type: 'SOLD' | 'PURCHASE';
  from: string;
  to: string;
  partnerTaxCode: string;
  buyerCccd: string;
  invoiceState: string;
  processingStatus: string;
  templateCode: string;
  symbol: string;
  invoiceNumber: string;
  onlyAuthorized: boolean;
  limit: number;
  offset: number;
}

@Injectable({ providedIn: 'root' })
export class ETaxApiService {
  private readonly http = inject(HttpClient);
  private readonly base = `${typeof window !== 'undefined' && !isDesktopApp()
    && window.location.port !== '4200' && window.location.port !== '1420' && window.location.port !== '9092'
    ? `${window.location.origin}/api` : apiBaseUrl()}/etax`;
  private company(taxCode: string) { return `${this.base}/companies/${encodeURIComponent(taxCode)}`; }

  companies() { return this.http.get<FdiSuiteCompany[]>(`${this.base}/companies`); }
  saveCompany(taxCode: string, companyName: string) {
    return this.http.post(this.company(taxCode), { companyName });
  }
  saveCompanyCredentials(taxCode: string, payload: Partial<FdiSuiteCompany>) {
    return this.http.put<FdiSuiteCompany>(`${this.company(taxCode)}/credentials`, payload);
  }
  captcha() {
    return this.http.get<{ success: boolean; key: string; svg: string; message: string }>(
      `${this.base}/gdt/captcha`);
  }
  recognizeCaptcha(imageBase64: string) {
    return this.http.post<{ answer: string; message?: string }>(
      `${this.base}/gdt/captcha/recognize`, { imageBase64 });
  }
  login(username: string, password: string, captchaKey: string, captchaValue: string, taxCode?: string) {
    return this.http.post<{ success: boolean; token: string; message: string }>(
      `${this.base}/gdt/login`, { username, password, captchaKey, captchaValue, taxCode });
  }

  invoices(taxCode: string, filter: FdiSuiteFilter) {
    let params = new HttpParams().set('type', filter.type).set('from', filter.from)
      .set('to', filter.to).set('limit', filter.limit).set('offset', filter.offset);
    for (const key of ['partnerTaxCode', 'buyerCccd', 'invoiceState', 'processingStatus',
      'templateCode', 'symbol', 'invoiceNumber'] as const) {
      if (filter[key]) params = params.set(key, filter[key]);
    }
    if (filter.onlyAuthorized) params = params.set('onlyAuthorized', true);
    return this.http.get<{ items: FdiSuiteInvoice[]; total: number }>(
      `${this.company(taxCode)}/invoices`, { params });
  }

  detail(taxCode: string, id: string) {
    return this.http.get<FdiSuiteInvoice>(`${this.company(taxCode)}/invoices/${encodeURIComponent(id)}`);
  }
  flags(taxCode: string, id: string, payload: Record<string, boolean>) {
    return this.http.put(`${this.company(taxCode)}/invoices/${encodeURIComponent(id)}/flags`, payload);
  }
  html(taxCode: string, id: string, standard: boolean) {
    return this.http.get(`${this.company(taxCode)}/invoices/${encodeURIComponent(id)}/html`,
      { params: { standard }, responseType: 'text' });
  }
  pdf(taxCode: string, id: string, standard: boolean) {
    return this.http.get(`${this.company(taxCode)}/invoices/${encodeURIComponent(id)}/pdf`,
      { params: { standard }, responseType: 'blob' });
  }
  xml(taxCode: string, id: string) {
    return this.http.get(`${this.company(taxCode)}/invoices/${encodeURIComponent(id)}/xml`,
      { responseType: 'blob' });
  }
  import(taxCode: string, files: File[]) {
    const form = new FormData();
    files.forEach(file => form.append('files', file, file.name));
    return this.http.post<{ inserted: number; updated: number; parsed: number }>(
      `${this.company(taxCode)}/import`, form);
  }
  sync(taxCode: string, request: FdiGranularSyncRequest) {
    return this.http.post<{ fetched: number; inserted: number; updated: number; warnings: string[] }>(
      `${this.company(taxCode)}/gdt/sync`, request);
  }
  startSyncJob(taxCode: string, request: FdiGranularSyncRequest) {
    return this.http.post<FdiSuiteSyncJob>(`${this.company(taxCode)}/gdt/jobs`, request);
  }
  latestSyncJob(taxCode: string) {
    return this.http.get<FdiSuiteSyncJob>(`${this.company(taxCode)}/gdt/jobs/latest`);
  }
  syncJob(taxCode: string, id: string) {
    return this.http.get<FdiSuiteSyncJob>(`${this.company(taxCode)}/gdt/jobs/${id}`);
  }
  suppliers(taxCode: string, search: string) {
    return this.http.get<FdiSuiteSupplier[]>(`${this.company(taxCode)}/suppliers`,
      { params: search ? { search } : {} });
  }
  extractSuppliers(taxCode: string) {
    return this.http.post<{ count: number }>(`${this.company(taxCode)}/suppliers/extract`, {});
  }
  verifySuppliers(taxCode: string) {
    return this.http.post<{ checkedCount: number; riskyCount: number }>(
      `${this.company(taxCode)}/suppliers/verify`, {});
  }
  suppliersExcel(taxCode: string) {
    return this.http.get(`${this.company(taxCode)}/suppliers.xlsx`, { responseType: 'blob' });
  }
  history(taxCode: string) {
    return this.http.get<FdiSuiteHistory[]>(`${this.company(taxCode)}/history`);
  }
  parity(taxCode: string) {
    return this.http.get<FdiParityReport>(`${this.company(taxCode)}/parity`);
  }
  export(taxCode: string, request: {
    type: string; from: string; to: string; includeHtml: boolean; includeXml: boolean; includePdf: boolean
  }) {
    return this.http.get(`${this.company(taxCode)}/export`,
      { params: request, responseType: 'blob' });
  }

  // ==================== LỊCH ĐỒNG BỘ & ĐỘ PHỦ 7 LUỒNG ====================
  schedules() {
    return this.http.get<FdiScheduleView[]>(`${this.base}/schedules`);
  }
  companySchedules(taxCode: string) {
    return this.http.get<FdiScheduleView[]>(`${this.company(taxCode)}/schedules`);
  }
  saveSchedule(taxCode: string, payload: FdiScheduleUpsertPayload) {
    return this.http.put<FdiScheduleView>(`${this.company(taxCode)}/schedules`, payload);
  }
  toggleSchedule(id: string, enabled: boolean) {
    return this.http.post<FdiScheduleView>(`${this.base}/schedules/${encodeURIComponent(id)}/toggle`, { enabled });
  }
  deleteSchedule(id: string) {
    return this.http.delete<{ success: boolean }>(`${this.base}/schedules/${encodeURIComponent(id)}`);
  }
  runScheduleNow(id: string, payload?: { token?: string; taxSessionId?: string }) {
    return this.http.post<FdiScheduleRunStatus>(
      `${this.base}/schedules/${encodeURIComponent(id)}/run-now`, payload || {});
  }
  batchSaveSchedules(taxCodes: string[], config: FdiScheduleUpsertPayload, runNow: boolean) {
    return this.http.post<FdiScheduleView[]>(`${this.base}/schedules/batch-upsert`, { taxCodes, config, runNow });
  }
  batchRunSchedules(scheduleIds: string[]) {
    return this.http.post<FdiScheduleRunStatus[]>(`${this.base}/schedules/batch-run`, { scheduleIds });
  }
  batchToggleSchedules(scheduleIds: string[], enabled: boolean) {
    return this.http.post<{ updatedCount: number }>(`${this.base}/schedules/batch-toggle`, { scheduleIds, enabled });
  }
  batchDeleteSchedules(scheduleIds: string[]) {
    return this.http.post<{ deletedCount: number }>(`${this.base}/schedules/batch-delete`, { scheduleIds });
  }
  coverage(taxCode: string) {
    return this.http.get<FdiStreamCoverageSummary[]>(`${this.company(taxCode)}/coverage`);
  }
  startOnboardingSync(taxCode: string, payload: FdiOnboardingPayload) {
    return this.http.post<FdiScheduleRunStatus>(`${this.company(taxCode)}/onboarding-sync`, payload);
  }
  latestScheduleRun(taxCode: string) {
    return this.http.get<FdiScheduleRunStatus>(`${this.company(taxCode)}/schedule-runs/latest`);
  }

  // ==================== TỜ KHAI THUẾ & GIẤY NỘP TIỀN (WPF -> WEB) ====================
  taxCaptcha(portal: 'DICH_VU_CONG' | 'THUE_DIEN_TU' | 'CA_NHAN', sessionId?: string) {
    let params = new HttpParams().set('portal', portal);
    if (sessionId) params = params.set('sessionId', sessionId);
    return this.http.get<{ sessionId: string; captchaImageBase64?: string; message?: string }>(
      `${this.base}/tax/portal/captcha`, { params });
  }
  taxPortalLogin(payload: {
    portal: 'DICH_VU_CONG' | 'THUE_DIEN_TU' | 'CA_NHAN';
    sessionId: string;
    taxCode?: string;
    username: string;
    password: string;
    captchaCode: string;
    accountType?: 'DN' | 'CN';
  }) {
    return this.http.post<{ success: boolean; sessionId: string; message?: string }>(
      `${this.base}/tax/portal/login`, payload);
  }
  taxDeclarations(taxCode: string, query: { from?: string; to?: string; source?: string; search?: string }) {
    let params = new HttpParams();
    for (const [k, v] of Object.entries(query)) {
      if (v) params = params.set(k, v);
    }
    return this.http.get<Array<{
      id: string; maGiaoDich: string; toKhai: string; kyTinhThue: string; loaiToKhai: string;
      lanNop: string; ngayNop: string; trangThai: string; source: string;
      notifications?: Array<{ id: string; stt: string; soThongBao: string; tieuDe: string; ngayGui: string; nguoiGui: string }>;
      attachments?: Array<{ id: string; maTep: string; tenTep: string; dinhDangTep: string }>;
    }>>(`${this.company(taxCode)}/tax/declarations`, { params });
  }
  downloadToKhaiFile(taxCode: string, id: string) {
    return this.http.get(`${this.company(taxCode)}/tax/declarations/${encodeURIComponent(id)}/file`, { responseType: 'blob' });
  }
  downloadTaxNotificationFile(taxCode: string, declarationId: string, notifId: string) {
    return this.http.get(
      `${this.company(taxCode)}/tax/declarations/${encodeURIComponent(declarationId)}/notifications/${encodeURIComponent(notifId)}/file`,
      { responseType: 'blob' });
  }
  downloadTaxAttachmentFile(taxCode: string, declarationId: string, attId: string) {
    return this.http.get(
      `${this.company(taxCode)}/tax/declarations/${encodeURIComponent(declarationId)}/attachments/${encodeURIComponent(attId)}/file`,
      { responseType: 'blob' });
  }
  taxHistory(taxCode: string) {
    return this.http.get<FdiSuiteHistory[]>(`${this.company(taxCode)}/tax/history`);
  }
  taxPaymentVouchers(taxCode: string, query: { from?: string; to?: string; search?: string }) {
    let params = new HttpParams();
    for (const [k, v] of Object.entries(query)) {
      if (v) params = params.set(k, v);
    }
    return this.http.get<Array<{
      id: string; maGiaoDich: string; soGnt: string; soTien: string; loaiTien: string;
      trangThai: string; ngayLapGNT: string; ngayNopThue: string; nganHang: string;
    }>>(`${this.company(taxCode)}/tax/payment-vouchers`, { params });
  }
  downloadGntFile(taxCode: string, id: string) {
    return this.http.get(`${this.company(taxCode)}/tax/payment-vouchers/${encodeURIComponent(id)}/file`, { responseType: 'blob' });
  }
  startTaxSyncJob(taxCode: string, payload: {
    sessionId?: string;
    documentType: 'TO_KHAI_DICH_VU_CONG' | 'TO_KHAI_THUE_DIEN_TU' | 'GIAY_NOP_TIEN';
    accountType: 'DN' | 'CN';
    tdtUsername?: string;
    from: string;
    to: string;
  }) {
    return this.http.post<{ id: string; status: string }>(`${this.company(taxCode)}/tax/jobs`, payload);
  }
  taxExport(taxCode: string, query: { source?: string; from?: string; to?: string }) {
    let params = new HttpParams();
    if (query.source) params = params.set('source', query.source);
    if (query.from) params = params.set('from', query.from);
    if (query.to) params = params.set('to', query.to);
    return this.http.get(`${this.company(taxCode)}/tax/export`, { params, responseType: 'blob' });
  }
  deleteTaxData(taxCode: string, payload: { dataType: 'ALL' | 'tokhai' | 'giayNopTien'; from: string; to: string; deleteFiles?: boolean }) {
    return this.http.delete<{ success: boolean; deletedToKhai: number; deletedGiayNopTien: number }>(
      `${this.company(taxCode)}/tax/data`, { body: payload });
  }
  lines(taxCode: string, filter: FdiSuiteFilter) {
    let params = new HttpParams();
    for (const [k, v] of Object.entries(filter)) {
      if (v !== '' && v !== null && v !== undefined && v !== false) {
        params = params.set(k, String(v));
      }
    }
    return this.http.get<Array<{
      id?: string; invoiceId?: string; khmshdon?: number; khhdon?: string; shdon?: number;
      tdlap?: string; partnerTaxCode?: string; partnerName?: string; stt?: number;
      mhhdvu?: string; ten?: string; dvtinh?: string; sluong?: number; dgia?: number;
      thtien?: number; ltsuat?: string; tthue?: number;
    }>>(`${this.company(taxCode)}/lines`, { params });
  }
  overview(year: number) {
    return this.http.get<Array<{
      taxCode: string; companyName: string; hasGdtAccount: boolean; hasTdtAccount: boolean;
      soldCount: number; soldTotal: number; purchaseCount: number; purchaseTotal: number;
      totalInvoices: number; missingXmlCount: number; coveredMonths: number;
    }>>(`${this.base}/overview`, { params: { year: String(year) } });
  }
  companyMonthlyOverview(taxCode: string, year: number) {
    return this.http.get<Array<{
      month: number; year: number; soldCount: number; soldTotal: number;
      purchaseCount: number; purchaseTotal: number; missingXmlCount: number;
    }>>(`${this.company(taxCode)}/overview-12m`, { params: { year: String(year) } });
  }

  download(blob: Blob, name: string) {
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url;
    link.download = name;
    document.body.appendChild(link);
    link.click();
    link.remove();
    window.setTimeout(() => URL.revokeObjectURL(url), 30_000);
  }
}
