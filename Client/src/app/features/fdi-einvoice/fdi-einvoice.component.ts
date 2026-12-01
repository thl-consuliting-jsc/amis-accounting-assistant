import { CommonModule } from '@angular/common';
import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { AccountingService } from '../accounting/services/accounting.service';
import { FdiFlatLine, FdiInvoice, FdiInvoiceType, FdiSyncRequest } from './fdi-einvoice.models';
import { FdiEInvoiceService } from './fdi-einvoice.service';
import { GdtSyncModalComponent } from './gdt-sync-modal.component';
import { InvoicePreviewModalComponent } from './invoice-preview-modal.component';

@Component({ selector: 'app-fdi-einvoice', standalone: true,
  imports: [CommonModule, FormsModule, GdtSyncModalComponent, InvoicePreviewModalComponent],
  templateUrl: './fdi-einvoice.component.html', styleUrl: './fdi-einvoice.component.css' })
export class FdiEInvoiceComponent {
  readonly selectedMonth = input<number>(new Date().getMonth() + 1);
  readonly selectedYear = input<number>(new Date().getFullYear());
  readonly accounting = inject(AccountingService);
  private readonly api = inject(FdiEInvoiceService);
  readonly tab = signal<FdiInvoiceType | 'LINES'>('OUT');
  readonly invoices = signal<FdiInvoice[]>([]);
  readonly summaryInvoices = signal<FdiInvoice[]>([]);
  readonly lines = signal<FdiFlatLine[]>([]);
  readonly loading = signal(false); readonly busy = signal(false);
  readonly message = signal(''); readonly messageError = signal(false);
  readonly syncOpen = signal(false); readonly preview = signal<FdiInvoice | null>(null);
  readonly total = computed(() => this.summaryInvoices().reduce((sum, invoice) => sum + invoice.totalAmount, 0));
  readonly purchaseCount = computed(() => this.summaryInvoices().filter(x => x.invoiceType === 'IN').length);
  readonly soldCount = computed(() => this.summaryInvoices().filter(x => x.invoiceType === 'OUT').length);
  fromDate = ''; toDate = ''; search = '';

  constructor() {
    effect(() => {
      const company = this.accounting.selectedCompany();
      const month = this.selectedMonth(); const year = this.selectedYear();
      this.fromDate = `${year}-${String(month).padStart(2, '0')}-01`;
      this.toDate = new Date(year, month, 0).toLocaleDateString('sv-SE');
      if (company?.id) untracked(() => this.load());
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
    const type = this.tab() === 'LINES' ? 'ALL' : this.tab();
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
    this.syncOpen.set(false); this.busy.set(true); this.notice('Đang đồng bộ GDT. Vui lòng chờ…');
    this.api.sync(companyId, payload).subscribe({ next: result => {
      this.busy.set(false); this.notice(result.message || 'Đồng bộ hoàn tất.', !result.success); this.load();
    }, error: () => { this.busy.set(false); this.notice('Đồng bộ GDT thất bại.', true); } });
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
  private notice(text: string, error = false) { this.message.set(text); this.messageError.set(error); }
}
