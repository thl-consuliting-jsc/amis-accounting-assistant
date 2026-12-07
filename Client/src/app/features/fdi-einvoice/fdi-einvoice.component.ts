import { CommonModule } from '@angular/common';
import { Component, OnDestroy, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { AccountingService } from '../accounting/services/accounting.service';
import { FdiFlatLine, FdiInvoice, FdiInvoiceType, FdiSyncJob, FdiSyncRequest } from './fdi-einvoice.models';
import { FdiEInvoiceService } from './fdi-einvoice.service';
import { GdtSyncModalComponent } from './gdt-sync-modal.component';
import { InvoicePreviewModalComponent } from './invoice-preview-modal.component';
import { FdiSuiteWorkspaceComponent } from './fdi-suite-workspace.component';

@Component({ selector: 'app-fdi-einvoice', standalone: true,
  imports: [CommonModule, FormsModule, GdtSyncModalComponent, InvoicePreviewModalComponent, FdiSuiteWorkspaceComponent],
  templateUrl: './fdi-einvoice.component.html', styleUrl: './fdi-einvoice.component.css' })
export class FdiEInvoiceComponent implements OnDestroy {
  readonly selectedMonth = input<number>(new Date().getMonth() + 1);
  readonly selectedYear = input<number>(new Date().getFullYear());
  readonly accounting = inject(AccountingService);
  readonly api = inject(FdiEInvoiceService);
  readonly workspaceSection = signal<'EINVOICE' | 'SYNC_SCHEDULE'>('EINVOICE');
  readonly suiteOpen = signal(false);
  readonly tab = signal<FdiInvoiceType | 'LINES'>('OUT');
  readonly invoices = signal<FdiInvoice[]>([]);
  readonly summaryInvoices = signal<FdiInvoice[]>([]);
  readonly lines = signal<FdiFlatLine[]>([]);
  readonly loading = signal(false); readonly busy = signal(false);
  readonly message = signal(''); readonly messageError = signal(false);
  readonly syncOpen = signal(false); readonly preview = signal<FdiInvoice | null>(null);
  readonly syncJob = signal<FdiSyncJob | null>(null);
  readonly syncType = signal<FdiInvoiceType>('OUT');
  readonly syncSteps = computed(() => (this.syncJob()?.steps || []).filter(step => step.invoiceType === this.syncType()));
  private pollHandle?: ReturnType<typeof setInterval>;
  readonly total = computed(() => this.summaryInvoices().reduce((sum, invoice) => sum + invoice.totalAmount, 0));
  readonly purchaseCount = computed(() => this.summaryInvoices().filter(x => x.invoiceType === 'IN').length);
  readonly soldCount = computed(() => this.summaryInvoices().filter(x => x.invoiceType === 'OUT').length);
  fromDate = ''; toDate = ''; search = '';

  setWorkspaceSection(section: 'EINVOICE' | 'SYNC_SCHEDULE') {
    this.workspaceSection.set(section);
  }

  resetInvoiceFilters() {
    this.search = '';
    const month = this.selectedMonth(); const year = this.selectedYear();
    this.fromDate = `${year}-${String(month).padStart(2, '0')}-01`;
    this.toDate = new Date(year, month, 0).toLocaleDateString('sv-SE');
    this.load();
  }

  constructor() {
    effect(() => {
      const company = this.accounting.selectedCompany();
      const month = this.selectedMonth(); const year = this.selectedYear();
      this.fromDate = `${year}-${String(month).padStart(2, '0')}-01`;
      this.toDate = new Date(year, month, 0).toLocaleDateString('sv-SE');
      if (company?.id) untracked(() => { this.load(); this.loadLatestJob(company.id); });
    });
  }

  setTab(tab: FdiInvoiceType | 'LINES') { this.tab.set(tab); this.load(); }
  selectCompany(rawId: string) {
    const company = this.accounting.companies().find(x => x.id === Number(rawId));
    if (company) this.accounting.selectCompany(company);
  }
  load() {
    const companyId = this.accounting.selectedCompany()?.id;
    if (!companyId) return;
    if (this.fromDate > this.toDate) { this.notice('Khoảng ngày không hợp lệ.', true); return; }
    this.loading.set(true);
    this.api.list(companyId, 'ALL', this.fromDate, this.toDate, this.search).subscribe({
      next: res => this.summaryInvoices.set(res.data || []),
      error: () => this.summaryInvoices.set([])
    });
    const currentTab = this.tab();
    const type = currentTab === 'LINES' ? 'ALL' : currentTab;
    if (this.tab() === 'LINES') {
      this.api.lines(companyId, type, this.fromDate, this.toDate, this.search).subscribe({
        next: res => { this.lines.set(res.data || []); this.loading.set(false); },
        error: () => { this.loading.set(false); this.notice('Không tải được dòng hàng hóa.', true); }
      });
    } else {
      this.api.list(companyId, type, this.fromDate, this.toDate, this.search).subscribe({
        next: res => { this.invoices.set(res.data || []); this.loading.set(false); },
        error: () => { this.loading.set(false); this.notice('Không tải được danh sách hóa đơn.', true); }
      });
    }
  }
  importFiles(event: Event) {
    const input = event.target as HTMLInputElement;
    const files = Array.from(input.files || []);
    const companyId = this.accounting.selectedCompany()?.id;
    input.value = '';
    if (!companyId || !files.length) return;
    this.busy.set(true);
    this.api.importFiles(companyId, files).subscribe({ next: result => {
      this.busy.set(false); this.notice(result.message || `Đã nhập ${result.data?.insertedCount || 0} hóa đơn.`, !result.success); this.load();
    }, error: () => { this.busy.set(false); this.notice('Không nhập được XML/ZIP.', true); } });
  }
  sync(payload: FdiSyncRequest) {
    const companyId = this.accounting.selectedCompany()?.id;
    if (!companyId) return;
    this.busy.set(true);
    this.api.startSyncJob(companyId, payload).subscribe({ next: result => {
      this.busy.set(false); this.syncOpen.set(false);
      this.syncJob.set(result.data); this.syncType.set(payload.invoiceType === 'IN' ? 'IN' : 'OUT');
      this.notice(result.data.status === 'COMPLETED'
        ? 'Các khoảng ngày đã được kéo xong trước đó. Bật “Kéo lại” nếu cần cập nhật.'
        : 'Tác vụ đã chạy nền. Có thể chuyển tab hoặc đóng trang.');
      this.beginPolling(companyId, result.data.id);
    }, error: err => { this.busy.set(false); this.notice(err.error?.message || 'Không tạo được tác vụ đồng bộ.', true); } });
  }
  private loadLatestJob(companyId: number) {
    this.stopPolling(); this.syncJob.set(null);
    this.api.latestSyncJob(companyId).subscribe({
      next: result => {
        if (this.accounting.selectedCompany()?.id !== companyId) return;
        this.syncJob.set(result.data);
        this.syncType.set(result.data.steps[0]?.invoiceType || 'OUT');
        this.beginPolling(companyId, result.data.id);
      }, error: () => this.syncJob.set(null)
    });
  }
  private beginPolling(companyId: number, jobId: string) {
    this.stopPolling();
    if (this.syncJob()?.status === 'COMPLETED' || this.syncJob()?.status === 'FAILED') return;
    this.pollHandle = setInterval(() => this.api.syncJob(companyId, jobId).subscribe({
      next: result => {
        if (this.accounting.selectedCompany()?.id !== companyId) return;
        this.syncJob.set(result.data);
        if (result.data.status === 'COMPLETED' || result.data.status === 'FAILED') {
          this.stopPolling(); this.load();
          this.notice(result.data.status === 'COMPLETED'
            ? `Đồng bộ xong ${result.data.totalFetched} hóa đơn; bỏ qua ${result.data.skippedSteps} khoảng đã có.`
            : `Đồng bộ tạm dừng: ${result.data.error || 'Một khoảng ngày bị lỗi.'}`, result.data.status === 'FAILED');
        }
      }, error: () => { this.stopPolling(); this.notice('Mất kết nối theo dõi tác vụ. Mở lại trang để xem tiến độ.', true); }
    }), 2000);
  }
  private stopPolling() { if (this.pollHandle) clearInterval(this.pollHandle); this.pollHandle = undefined; }
  ngOnDestroy() { this.stopPolling(); }
  hasSyncType(type: FdiInvoiceType) { return !!this.syncJob()?.steps.some(step => step.invoiceType === type); }
  jobStatusLabel(status: FdiSyncJob['status']) {
    return ({ PENDING: 'Đang chờ', RUNNING: 'Đang chạy', COMPLETED: 'Hoàn tất', FAILED: 'Tạm dừng' })[status];
  }
  stepStatusLabel(status: FdiSyncJob['steps'][number]['status']) {
    return ({ PENDING: 'Chờ', RUNNING: 'Đang kéo', COMPLETED: 'Đã lưu', FAILED: 'Lỗi', SKIPPED: 'Đã có' })[status];
  }
  exportExcel() {
    const companyId = this.accounting.selectedCompany()?.id;
    if (!companyId) return;
    const details = this.tab() === 'LINES';
    this.api.excel(companyId, details ? 'ALL' : this.tab(), this.fromDate, this.toDate, details).subscribe({
      next: blob => this.api.download(blob, `FDI_${details ? 'ChiTiet' : this.tab()}_${this.fromDate}_${this.toDate}.xlsx`),
      error: () => this.notice('Không xuất được Excel.', true)
    });
  }
  updateFlag(invoice: FdiInvoice, flag: 'isNotForDeclaration' | 'isRejectedForDeclaration' | 'isNotDeductible', checked: boolean) {
    this.api.flags(invoice.id, { [flag]: checked }).subscribe({ next: () => this.load(), error: () => this.notice('Không lưu được trạng thái kê khai.', true) });
  }
  showPreview(invoice: FdiInvoice) { this.preview.set(invoice); }
  previewLine(line: FdiFlatLine) { this.showPreview({ id: line.invoiceId, invoiceNo: line.invoiceNo } as FdiInvoice); }
  readonly number = (value: number) => new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 0 }).format(value || 0);
  series(invoice: FdiInvoice) { return invoice.invoiceSymbol.startsWith(invoice.templateCode) ? invoice.invoiceSymbol.slice(invoice.templateCode.length) : invoice.invoiceSymbol; }
  notice(text: string, error = false) { this.message.set(text); this.messageError.set(error); }
}
