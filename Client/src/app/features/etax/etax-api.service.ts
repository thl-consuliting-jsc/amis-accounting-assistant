import { HttpClient, HttpParams } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { firstValueFrom, map } from 'rxjs';
import { apiBaseUrl, isDesktopApp } from '../../core/api-base-url';

export interface FdiInvoiceExportReport {
  assets: { format: string; expected: number; included: number; missing: number }[];
  warnings: string[];
}

export interface OriginalLookup {
  provider: string;
  url?: string | null;
  key?: string | null;
  sellerTaxCode: string;
  supportsImageChallenge?: boolean;
  challengeKind?: 'IMAGE' | 'SLIDER' | null;
}
export interface OriginalChallenge {
  sessionId: string;
  image: string;
  kind?: 'IMAGE' | 'SLIDER';
  puzzleImage?: string | null;
  offsetY?: number | null;
}
export interface OriginalInvoiceSetting {
  companyTaxCode?: string;
  sellerTaxCode: string;
  provider?: string | null;
  lookupUrl: string;
  updatedAt?: string;
}
export interface FdiSuiteInvoice {
  id: string;
  invoiceType: 'SOLD' | 'PURCHASE';
  companyTaxCode?: string;
  ghiChu?: string;
  khmshdon: number;
  khhdon: string;
  shdon: number;
  tdlap?: string;
  nky?: string;
  mhdon?: string;
  dvtte?: string;
  tgia?: number;
  nbmst?: string;
  nbten?: string;
  nbdchi?: string;
  nbstkhoan?: string;
  nbtnhang?: string;
  nbsdthoai?: string;
  nbwebsite?: string;
  nmmst?: string;
  nmten?: string;
  nmtnmua?: string;
  nmdchi?: string;
  nmstkhoan?: string;
  nmcmnd?: string;
  tthai: number;
  ttxly: number;
  tchat?: number;
  ladhddt?: number;
  tgtcthue?: number;
  tgtthue?: number;
  ttcktmai?: number;
  tgtphi?: number;
  tgtttbso?: number;
  tgtttbchu?: string;
  thttoan?: string;
  cqt?: string;
  khmshdgoc?: string;
  khhdgoc?: string;
  shdgoc?: number;
  relativeInvoiceGroupId?: string;
  relativeInvoices?: unknown[];
  traCuuUrl?: string;
  traCuuKey?: string;
  tvandnkntt?: string;
  ngcnhat?: string;
  originalPdfStatus?: string;
  originalPdfProvider?: string;
  originalPdfDriveFileId?: string;
  originalPdfFileName?: string;
  originalPdfSize?: number;
  originalPdfError?: string;
  originalPdfUpdatedAt?: string;
  cqtcks?: string;
  fileName?: string;
  folderUrl?: string;
  isTuChoiKeKhai: boolean;
  isKhongDuDieuKienKhauTru: boolean;
  isNotForDeclaration: boolean;
  isErrorInvoice?: boolean;
  trangThaiHoatDongNNT?: string;
  createdAt?: string;
  updatedAt?: string;
  lines: FdiSuiteLine[];
}

export interface FdiSuiteLine {
  id: string;
  invoiceId?: string;
  stt?: number;
  tchat?: number;
  mhhdvu?: string;
  ten?: string;
  dvtinh?: string;
  sluong?: number;
  dgia?: number;
  tlckhau?: number;
  stckhau?: number;
  thtien?: number;
  ltsuat?: string;
  tsuat?: number;
  tthue?: number;
  dvtte?: string;
  tgia?: number;
  sxep?: number;
  ttkhac?: unknown[];
  tthhdtrung?: unknown[];
}

export interface FdiSuiteSupplier {
  id?: string;
  mst: string;
  newMst?: string;
  name?: string;
  internationalName?: string;
  shortName?: string;
  address?: string;
  status?: string;
  statusChecked?: boolean;
  invoiceCount: number;
  totalAmount: number;
  createdAt?: string;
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

export interface FdiSaveCompanyPayload {
  companyName: string;
  companyType?: string;
  gdtUsername?: string;
  gdtPassword?: string;
  tdtUsername?: string;
  tdtPassword?: string;
}

export interface FdiTaxpayerLookupResult {
  taxCode: string;
  companyName: string;
  address: string;
  status: string;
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
  status: 'PENDING' | 'RUNNING' | 'PARTIAL' | 'COMPLETED' | 'FAILED' | 'CANCELLED';
  createdAt: string;
  fetched: number;
  inserted: number;
  updated: number;
  warnings?: string[];
  error?: string;
  progressMessage?: string;
}

export interface FdiSchedulerQueueSummary {
  workerCount: number;
  runningCount: number;
  queuedCount: number;
  runningCompanies: string[];
  queuedCompanies: string[];
  activeRuns: FdiScheduleRunStatus[];
}

export type FdiInvoicePreset = 'FULL_ALL' | 'PURCHASE_ONLY' | 'SOLD_ONLY' | 'SCO_ONLY' | 'CUSTOM';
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
  status: 'PENDING' | 'RUNNING' | 'COMPLETED' | 'PARTIAL' | 'FAILED' | 'NEED_REAUTH' | 'SKIPPED' | 'CANCELLED';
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
  sortBy?: string;
  sortDir?: 'asc' | 'desc';
}

export interface SaveFileHandleLike {
  name?: string;
  createWritable(): Promise<{
    write(data: BufferSource | Blob | string): Promise<void>;
    close(): Promise<void>;
  }>;
}

type ShowSaveFilePickerFn = (options?: {
  suggestedName?: string;
  types?: Array<{
    description?: string;
    accept: Record<string, string[]>;
  }>;
}) => Promise<SaveFileHandleLike>;

@Injectable({ providedIn: 'root' })
export class ETaxApiService {
  private readonly http = inject(HttpClient);
  private readonly base = `${typeof window !== 'undefined' && !isDesktopApp()
    && window.location.port !== '4200' && window.location.port !== '1420' && window.location.port !== '9092'
    ? `${window.location.origin}/api` : apiBaseUrl()}/etax`;
  private company(taxCode: string) { return `${this.base}/companies/${encodeURIComponent(taxCode)}`; }

  companies() { return this.http.get<FdiSuiteCompany[]>(`${this.base}/companies`); }
  lookupCompany(taxCode: string) {
    return this.http.get<FdiTaxpayerLookupResult>(`${this.base}/companies/lookup/${encodeURIComponent(taxCode)}`);
  }
  saveCompany(taxCode: string, payloadOrName: string | FdiSaveCompanyPayload) {
    const body: FdiSaveCompanyPayload = typeof payloadOrName === 'string'
      ? { companyName: payloadOrName }
      : payloadOrName;
    return this.http.post<FdiSuiteCompany>(this.company(taxCode), body);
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
  login(username: string, password: string, captchaKey: string, captchaValue: string, taxCode?: string, suppressAutoResume = false) {
    return this.http.post<{ success: boolean; token: string; message: string }>(
      `${this.base}/gdt/login`, { username, password, captchaKey, captchaValue, taxCode, suppressAutoResume });
  }

  invoices(taxCode: string, filter: FdiSuiteFilter) {
    let params = new HttpParams().set('type', filter.type).set('from', filter.from)
      .set('to', filter.to).set('limit', filter.limit).set('offset', filter.offset);
    for (const key of ['partnerTaxCode', 'buyerCccd', 'invoiceState', 'processingStatus',
      'templateCode', 'symbol', 'invoiceNumber', 'sortBy', 'sortDir'] as const) {
      if (filter[key]) params = params.set(key, filter[key]!);
    }
    if (filter.onlyAuthorized) params = params.set('onlyAuthorized', true);
    return this.http.get<{
      items: FdiSuiteInvoice[];
      total: number;
      totalPreTax?: number;
      totalTax?: number;
      totalAmount?: number;
    }>(`${this.company(taxCode)}/invoices`, { params });
  }

  clientSyncState(taxCode: string) {
    return this.http.get<{
      taxCode: string;
      schemaVersion: number;
      latestSequence: number;
      serverTimeUtc: string;
      streams: Record<string, {
        streamKey: string;
        rowCount: number;
        revision: string;
      }>;
    }>(`${this.company(taxCode)}/client-sync/state`);
  }

  clientSyncBootstrap(taxCode: string, streams?: string[]) {
    const params: Record<string, string> = {};
    if (streams && streams.length > 0) {
      params['streams'] = streams.join(',');
    }
    return this.http.get<{
      envelopeVersion: number;
      minSchemaVersion: number;
      moduleId: string;
      companyTaxCode: string;
      latestSequence: number;
      createdAtUtc: string;
      payloadSha256: string;
      compressedPayloadBase64: string;
      streams: Record<string, {
        streamKey: string;
        rowCount: number;
        revision: string;
      }>;
    }>(`${this.company(taxCode)}/client-sync/bootstrap`, { params });
  }

  clientSyncManifest(taxCode: string, afterSequence = 0) {
    return this.http.get<{
      taxCode: string;
      latestSequence?: number;
      items: Array<{
        sequenceNumber: number;
        companyTaxCode: string;
        streamKey: string;
        operation?: string;
        revision?: string;
        payloadSha256?: string;
        rowCount: number;
        createdAtUtc: string;
      }>;
    }>(`${this.company(taxCode)}/client-sync/manifest`, {
      params: { afterSequence: String(afterSequence) }
    });
  }

  clientSyncPackage(taxCode: string, sequenceNumber: number) {
    return this.http.get<{
      sequenceNumber: number;
      companyTaxCode: string;
      streamKey?: string;
      operation?: string;
      revision?: string;
      payloadSha256?: string;
      rowCount: number;
      compressedPayloadBase64: string;
    }>(`${this.company(taxCode)}/client-sync/packages/${sequenceNumber}`);
  }

  clientSyncAck(taxCode: string, upToSequenceNumber: number, clientSchemaVersion = 0) {
    return this.http.post<{ purged: boolean; upToSequenceNumber: number }>(
      `${this.company(taxCode)}/client-sync/ack`,
      { upToSequenceNumber, clientSchemaVersion }
    );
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
  originalPdf(taxCode: string, id: string, force = false) {
    return this.http.get(`${this.company(taxCode)}/invoices/${encodeURIComponent(id)}/original-pdf`,
      { params: force ? { force: 'true' } : {}, responseType: 'blob' });
  }
  originalLookup(taxCode: string, id: string) {
    return this.http.get<OriginalLookup>(`${this.company(taxCode)}/invoices/${encodeURIComponent(id)}/original-pdf/lookup`);
  }
  originalCaptcha(taxCode: string, id: string) {
    return this.http.post<OriginalChallenge>(`${this.company(taxCode)}/invoices/${encodeURIComponent(id)}/original-pdf/captcha`, {});
  }
  downloadVerifiedOriginal(taxCode: string, id: string, sessionId: string, answer: string, lookupKey: string, offsetX?: number | null) {
    const body: Record<string, unknown> = { sessionId, answer, lookupKey };
    if (offsetX != null) body['offsetX'] = offsetX;
    return this.http.post(`${this.company(taxCode)}/invoices/${encodeURIComponent(id)}/original-pdf/download`,
      body, { responseType: 'blob' });
  }
  originalSettings(taxCode: string) {
    return this.http.get<OriginalInvoiceSetting[]>(`${this.company(taxCode)}/original-pdf/settings`);
  }
  saveOriginalSetting(taxCode: string, setting: OriginalInvoiceSetting) {
    return this.http.put<OriginalInvoiceSetting>(`${this.company(taxCode)}/original-pdf/settings`, setting);
  }
  uploadOriginalPdf(taxCode: string, id: string, file: File) {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post<{
      id: string;
      originalPdfStatus?: string;
      originalPdfDriveFileId?: string;
      originalPdfFileName?: string;
      originalPdfSize?: number;
    }>(`${this.company(taxCode)}/invoices/${encodeURIComponent(id)}/original-pdf/upload`, form);
  }
  bulkOriginalPdf(taxCode: string, invoiceIds: string[], forceRedownload = false) {
    return this.http.post<{
      totalCandidates: number;
      downloaded: number;
      skippedExisting: number;
      unsupported: number;
      failed: number;
    }>(`${this.company(taxCode)}/invoices/original-pdf/bulk`, { invoiceIds, forceRedownload });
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
    return this.http.get<FdiSuiteSyncJob | null>(`${this.company(taxCode)}/gdt/jobs/latest`);
  }
  syncJob(taxCode: string, id: string) {
    return this.http.get<FdiSuiteSyncJob>(`${this.company(taxCode)}/gdt/jobs/${id}`);
  }
  cancelSyncJob(taxCode: string, id: string) {
    return this.http.post<{ cancelled: boolean }>(`${this.company(taxCode)}/gdt/jobs/${id}/cancel`, {});
  }
  startBatchSync(payload: { taxCodes: string[]; template: FdiGranularSyncRequest; parallelism: number }) {
    return this.http.post<{
      id: string; status: string; parallelism: number; createdAt: string; finishedAt?: string;
      items: Array<{ taxCode: string; companyName: string; status: string; fetched: number; inserted: number; updated: number; message?: string; warnings?: string[] }>;
    }>(`${this.base}/gdt/batch-jobs`, payload);
  }
  batchSyncStatus(id: string) {
    return this.http.get<{
      id: string; status: string; parallelism: number; createdAt: string; finishedAt?: string;
      items: Array<{ taxCode: string; companyName: string; status: string; fetched: number; inserted: number; updated: number; message?: string; warnings?: string[] }>;
    }>(`${this.base}/gdt/batch-jobs/${id}`);
  }
  cancelBatchSync(id: string) {
    return this.http.post<{ cancelled: boolean }>(`${this.base}/gdt/batch-jobs/${id}/cancel`, {});
  }
  suppliers(taxCode: string, search: string) {
    return this.http.get<FdiSuiteSupplier[]>(`${this.company(taxCode)}/suppliers`,
      { params: search ? { search } : {} });
  }
  extractSuppliers(taxCode: string) {
    return this.http.post<{ count: number }>(`${this.company(taxCode)}/suppliers/extract`, {});
  }
  verifySuppliers(taxCode: string, onlyMissing = false) {
    return this.http.post<{ checkedCount: number; riskyCount: number }>(
      `${this.company(taxCode)}/suppliers/verify`, {}, { params: { onlyMissing: String(onlyMissing) } });
  }
  syncSuppliersByDate(taxCode: string, from: string, to: string, onlyMissing = false) {
    return this.http.post<{ extracted: number; checkedCount: number; riskyCount: number }>(
      `${this.company(taxCode)}/suppliers/sync-by-date`, {}, { params: { from, to, onlyMissing: String(onlyMissing) } });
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
  async export(taxCode: string, request: {
    type: string; from: string; to: string; includeHtml: boolean; includeXml: boolean; includePdf: boolean
  }) {
    const response = await firstValueFrom(this.http.get(`${this.company(taxCode)}/export`, {
      params: { ...request, includeReport: true }, responseType: 'blob', observe: 'response'
    }));
    const contentType = response.headers.get('Content-Type') ?? '';
    const parts = await new Response(response.body, { headers: { 'Content-Type': contentType } }).formData();
    const blob = parts.get('archive');
    const summary = parts.get('report');
    if (!(blob instanceof Blob) || !blob.size || typeof summary !== 'string')
      throw new Error('Không nhận đủ gói hóa đơn và kết quả kiểm tra.');
    const report: FdiInvoiceExportReport = JSON.parse(summary);
    return { blob, report };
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
    return this.http.get<FdiScheduleRunStatus | null>(`${this.company(taxCode)}/schedule-runs/latest`);
  }
  scheduleQueueSummary() {
    return this.http.get<FdiSchedulerQueueSummary>(`${this.base}/schedules/queue-summary`);
  }
  cancelCompanyScheduleRun(taxCode: string) {
    return this.http.post<{ cancelled: boolean }>(`${this.company(taxCode)}/schedule-runs/cancel`, {});
  }
  stopAllScheduleRuns() {
    return this.http.post<{ stoppedCount: number }>(`${this.base}/schedules/stop-all`, {});
  }

  // ==================== TỜ KHAI THUẾ & GIẤY NỘP TIỀN (WPF -> WEB) ====================
  taxCaptcha(portal: 'DICH_VU_CONG' | 'THUE_DIEN_TU' | 'CA_NHAN', sessionId?: string) {
    let params = new HttpParams().set('portal', portal);
    if (sessionId) params = params.set('sessionId', sessionId);
    return this.http.get<{ success: boolean; sessionId: string; captchaBase64?: string; message?: string }>(
      `${this.base}/tax/portal/captcha`, { params });
  }
  recognizeTaxCaptcha(portal: 'DICH_VU_CONG' | 'THUE_DIEN_TU' | 'CA_NHAN', imageBase64: string) {
    return this.http.post<{ answer: string; message?: string }>(
      `${this.base}/tax/portal/captcha/recognize`, { portal, imageBase64 });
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
      id: string; maGiaoDich: string; tenTTHC?: string; toKhai: string; kyTinhThue: string; loaiToKhai: string;
      lanNop: string; lanBoSung?: string; ngayNop: string; noiNop?: string; trangThai: string; source: string;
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
      id: string; maGiaoDich: string; maGiaoDichDs?: string; lanNop?: string; soGnt: string;
      soTien: string; loaiTien: string; trangThai: string; soChungTu?: string;
      ngayLapGNT: string; ngayGuiGNT?: string; ngayNopThue: string; ngayNopDsChiTiet?: string;
      hinhThucNop?: string; nganHang: string;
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
  taxJobStatus(taxCode: string, id: string) {
    return this.http.get<{
      id: string; status: string; documentType: string;
      totalItems: number; processedItems: number; progressMessage?: string; error?: string;
    }>(`${this.company(taxCode)}/tax/jobs/${id}`);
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
      tdlap?: string; nbmst?: string; nbten?: string; nmmst?: string; nmten?: string; stt?: number;
      mhhdvu?: string; ten?: string; dvtinh?: string; sluong?: number; dgia?: number;
      thtien?: number; ltsuat?: string; tthue?: number;
    }>>(`${this.company(taxCode)}/lines`, { params }).pipe(
      // Máy chủ trả cả bên bán và bên mua, bảng chỉ cần bên kia của hóa đơn.
      map(rows => rows.map(x => filter.type === 'PURCHASE'
        ? { ...x, partnerTaxCode: x.nbmst, partnerName: x.nbten }
        : { ...x, partnerTaxCode: x.nmmst, partnerName: x.nmten })));
  }
  overview(year: number) {
    return this.http.get<Array<{
      taxCode: string; companyName: string; hasGdtAccount: boolean; hasTdtAccount: boolean;
      soldCount: number; soldTotal: number; soldRegularCount: number; soldScoCount: number;
      purchaseCount: number; purchaseTotal: number; purchaseRegularCount: number; purchaseScoCount: number;
      totalInvoices: number; missingXmlCount: number; coveredMonths: number;
      toKhaiCount: number; gntCount: number; dvcCount: number; tdtCount: number;
      supplierCount: number; verifiedSupplierCount: number;
      hasGdtToken?: boolean; riskySuppliers?: number; uncheckedSuppliers?: number;
    }>>(`${this.base}/overview`, { params: { year: String(year) } });
  }
  companyMonthlyOverview(taxCode: string, year: number) {
    return this.http.get<Array<{
      month: number; year: number; soldCount: number; soldTotal: number;
      purchaseCount: number; purchaseTotal: number; missingXmlCount: number;
      toKhaiCount: number; gntCount: number;
    }>>(`${this.company(taxCode)}/overview-12m`, { params: { year: String(year) } });
  }

  async pickSaveFile(suggestedName: string): Promise<SaveFileHandleLike | null | 'cancelled'> {
    if (typeof window === 'undefined') return null;
    const picker = (window as unknown as { showSaveFilePicker?: ShowSaveFilePickerFn }).showSaveFilePicker;
    if (typeof picker !== 'function') return null;

    const ext = suggestedName.includes('.') ? suggestedName.slice(suggestedName.lastIndexOf('.')).toLowerCase() : '';
    const types = ext === '.zip'
      ? [{ description: 'Gói nén ZIP', accept: { 'application/zip': ['.zip'] } }]
      : ext === '.xlsx'
        ? [{ description: 'Bảng tính Excel', accept: { 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet': ['.xlsx'] } }]
        : ext === '.pdf'
          ? [{ description: 'Tài liệu PDF', accept: { 'application/pdf': ['.pdf'] } }]
          : ext === '.xml'
            ? [{ description: 'Tệp XML', accept: { 'application/xml': ['.xml'] } }]
            : undefined;

    try {
      return await picker({ suggestedName, types });
    } catch (err) {
      if ((err as { name?: string })?.name === 'AbortError') {
        return 'cancelled';
      }
      return null;
    }
  }

  async saveBlob(blob: Blob, name: string, handle?: SaveFileHandleLike | null): Promise<boolean> {
    if (handle) {
      const writable = await handle.createWritable();
      await writable.write(blob);
      await writable.close();
      return true;
    }
    const picked = await this.pickSaveFile(name);
    if (picked === 'cancelled') return false;
    if (picked) {
      const writable = await picked.createWritable();
      await writable.write(blob);
      await writable.close();
      return true;
    }
    this.download(blob, name);
    return true;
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

  retryQueue(taxCode: string) {
    return this.http.get<FdiRetryQueueItem[]>(`${this.company(taxCode)}/retry-queue`);
  }

  catchUpIfMissing(taxCode: string) {
    return this.http.post<{
      triggered: boolean;
      tookOver?: boolean;
      skippedReason?: string | null;
      holderEmail?: string | null;
      holderName?: string | null;
      lease?: {
        companyTaxCode: string;
        holderSub: string;
        holderEmail: string;
        holderName: string;
        expiresAtUtc: string;
      } | null;
      run: FdiScheduleRunStatus | null;
    }>(
      `${this.company(taxCode)}/catch-up-if-missing`,
      {}
    );
  }

  syncLeaseHeartbeat(taxCode: string) {
    return this.http.post<{ active: boolean; isMine: boolean; lease: { holderEmail: string; holderName: string; expiresAtUtc: string } | null }>(
      `${this.company(taxCode)}/sync-lease/heartbeat`,
      {}
    );
  }

  syncLeaseRelease(taxCode: string) {
    return this.http.post<{ released: boolean }>(`${this.company(taxCode)}/sync-lease/release`, {});
  }

  runRetryQueueNow(taxCode: string) {
    return this.http.post<{ queuedCount: number }>(`${this.company(taxCode)}/retry-queue/run-now`, {});
  }

  dismissRetryQueueItem(taxCode: string, itemId: string) {
    return this.http.delete<{ removed: boolean }>(`${this.company(taxCode)}/retry-queue/${encodeURIComponent(itemId)}`);
  }
}

export interface FdiRetryQueueItem {
  id: string;
  kind: 'FAILED_SLICE' | 'MISSING_XML' | string;
  companyTaxCode: string;
  stream: string;
  dateFrom: string;
  dateTo: string;
  invoiceCount: number;
  lastError: string;
  status: 'PENDING' | 'RUNNING' | 'WAITING_AUTH' | 'EXHAUSTED' | string;
  attemptCount: number;
  maxAttempts: number;
  createdAtUtc: string;
  lastAttemptAtUtc?: string | null;
  nextRetryAtUtc?: string | null;
}
