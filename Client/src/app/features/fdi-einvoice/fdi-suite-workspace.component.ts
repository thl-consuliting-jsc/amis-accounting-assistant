import { CommonModule } from '@angular/common';
import { Component, computed, effect, inject, input, OnDestroy, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { DomSanitizer, SafeUrl } from '@angular/platform-browser';
import {
  FdiParityReport, FdiSuiteApiService, FdiSuiteCompany, FdiSuiteFilter, FdiSuiteHistory, FdiSuiteInvoice,
  FdiSuiteSupplier, FdiSuiteSyncJob
} from './fdi-suite-api.service';

@Component({
  selector: 'app-fdi-suite-workspace',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './fdi-suite-workspace.component.html',
  styleUrl: './fdi-suite-workspace.component.css'
})
export class FdiSuiteWorkspaceComponent implements OnDestroy {
  readonly taxCode = input.required<string>();
  readonly companyName = input<string>('');
  readonly api = inject(FdiSuiteApiService);
  readonly sanitizer = inject(DomSanitizer);
  readonly companies = signal<FdiSuiteCompany[]>([]);
  readonly selectedTaxCode = signal('');
  readonly currentTaxCode = computed(() => this.selectedTaxCode() || this.taxCode());
  readonly section = signal<'INVOICES' | 'SUPPLIERS' | 'HISTORY' | 'EXPORT' | 'PARITY'>('INVOICES');
  readonly invoices = signal<FdiSuiteInvoice[]>([]);
  readonly suppliers = signal<FdiSuiteSupplier[]>([]);
  readonly history = signal<FdiSuiteHistory[]>([]);
  readonly parity = signal<FdiParityReport | null>(null);
  readonly syncJob = signal<FdiSuiteSyncJob | null>(null);
  readonly total = signal(0);
  readonly selected = signal<FdiSuiteInvoice | null>(null);
  readonly previewHtml = signal('');
  readonly standard = signal(true);
  readonly syncOpen = signal(false);
  readonly captchaUrl = signal<SafeUrl | null>(null);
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
  syncType = 'ALL';
  downloadSyncXml = true;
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

  constructor() {
    this.loadCompanies();
    effect(() => {
      const parentTaxCode = this.taxCode();
      if (parentTaxCode) this.selectedTaxCode.set(parentTaxCode);
    });
    effect(() => {
      const taxCode = this.currentTaxCode();
      if (taxCode) { this.load(); this.loadLatestJob(taxCode); }
    });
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

  show(section: 'INVOICES' | 'SUPPLIERS' | 'HISTORY' | 'EXPORT' | 'PARITY') {
    this.section.set(section);
    this.load();
  }
  load() {
    const taxCode = this.currentTaxCode();
    if (!taxCode) return;
    if (this.filter.from > this.filter.to) { this.notice('Khoảng ngày không hợp lệ.', true); return; }
    if (this.section() === 'EXPORT' || this.section() === 'PARITY') return;
    this.loading.set(true);
    if (this.section() === 'INVOICES') {
      this.api.invoices(taxCode, this.filter).subscribe({
        next: value => { this.invoices.set(value.items); this.total.set(value.total); this.loading.set(false); },
        error: value => this.failed(value, 'Không tải được hóa đơn FDI.')
      });
    } else if (this.section() === 'SUPPLIERS') {
      this.api.suppliers(taxCode, this.supplierSearch).subscribe({
        next: value => { this.suppliers.set(value); this.loading.set(false); },
        error: value => this.failed(value, 'Không tải được nhà cung cấp.')
      });
    } else {
      this.api.history(taxCode).subscribe({
        next: value => { this.history.set(value); this.loading.set(false); },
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
        this.notice('Đã lưu công ty trong kho FDI.');
        this.load();
      },
      error: value => this.failed(value, 'Không lưu được công ty.')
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
  openSync() { this.syncOpen.set(true); this.refreshCaptcha(); }
  refreshCaptcha() {
    this.api.captcha().subscribe({
      next: value => {
        if (!value.success) { this.notice(value.message || 'Không tải được CAPTCHA.', true); return; }
        this.captchaKey = value.key;
        this.captchaUrl.set(this.sanitizer.bypassSecurityTrustUrl(
          'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(value.svg)));
      },
      error: value => this.failed(value, 'Không tải được CAPTCHA.')
    });
  }
  login() {
    if (!this.username || !this.password || !this.captchaValue || !this.captchaKey) {
      this.notice('Nhập tài khoản, mật khẩu và CAPTCHA.', true); return;
    }
    this.busy.set(true);
    this.api.login(this.username, this.password, this.captchaKey, this.captchaValue).subscribe({
      next: value => {
        this.busy.set(false);
        if (value.success) { this.token = value.token; this.notice('Đăng nhập GDT thành công.'); }
        else { this.notice(value.message || 'Đăng nhập GDT thất bại.', true); this.refreshCaptcha(); }
      },
      error: value => this.failed(value, 'Đăng nhập GDT thất bại.')
    });
  }
  sync() {
    if (!this.token.trim()) { this.notice('Đăng nhập hoặc nhập token GDT.', true); return; }
    this.busy.set(true);
    this.api.startSyncJob(this.currentTaxCode(), {
      token: this.token.trim().replace(/^Bearer\s+/i, ''), type: this.syncType,
      from: this.filter.from, to: this.filter.to,
      includeLines: true, downloadXml: this.downloadSyncXml
    }).subscribe({
      next: job => {
        this.busy.set(false);
        this.syncOpen.set(false);
        this.syncJob.set(job);
        this.notice('Đã tạo tác vụ đồng bộ. Có thể chuyển trang và quay lại để xem kết quả.');
        this.beginPolling(this.currentTaxCode(), job.id);
      },
      error: value => this.failed(value, 'Không đồng bộ được GDT.')
    });
  }
  private loadLatestJob(taxCode: string) {
    this.stopPolling();
    this.api.latestSyncJob(taxCode).subscribe({
      next: job => {
        if (this.currentTaxCode() !== taxCode) return;
        this.syncJob.set(job);
        this.beginPolling(taxCode, job.id);
      },
      error: () => this.syncJob.set(null)
    });
  }
  private beginPolling(taxCode: string, id: string) {
    this.stopPolling();
    if (['COMPLETED', 'PARTIAL', 'FAILED'].includes(this.syncJob()?.status || '')) return;
    this.pollHandle = setInterval(() => this.api.syncJob(taxCode, id).subscribe({
      next: job => {
        if (this.currentTaxCode() !== taxCode) return;
        this.syncJob.set(job);
        if (['COMPLETED', 'PARTIAL', 'FAILED'].includes(job.status)) {
          this.stopPolling();
          this.load();
          this.notice(job.status === 'FAILED'
            ? `Đồng bộ thất bại: ${job.error || 'Không rõ lỗi'}`
            : `Đã lấy ${job.fetched} hóa đơn, thêm ${job.inserted}, cập nhật ${job.updated}.` +
              (job.warnings?.length ? ` Cảnh báo: ${job.warnings.join(' | ')}` : ''),
            job.status !== 'COMPLETED');
        }
      },
      error: () => { this.stopPolling(); this.notice('Mất kết nối theo dõi tác vụ. Tải lại trang để xem.', true); }
    }), 2000);
  }
  private stopPolling() { if (this.pollHandle) clearInterval(this.pollHandle); this.pollHandle = undefined; }
  ngOnDestroy() { this.stopPolling(); }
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
        this.api.download(blob, `FDI_${this.currentTaxCode()}_${this.filter.from}_${this.filter.to}.zip`);
        this.notice('Đã tạo gói FDI. Xem ket-qua.json trong ZIP để kiểm tra cảnh báo.');
      },
      error: value => this.failed(value, 'Không xuất được gói FDI.')
    });
  }
  compare() {
    this.busy.set(true);
    this.api.parity(this.currentTaxCode()).subscribe({
      next: value => { this.busy.set(false); this.parity.set(value); },
      error: value => this.failed(value, 'Không đối chiếu được cơ sở dữ liệu FDI tham chiếu.')
    });
  }
}
