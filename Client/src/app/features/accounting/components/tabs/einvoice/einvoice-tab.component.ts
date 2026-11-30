import { CommonModule } from '@angular/common';
import { Component, OnInit, computed, effect, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { DomSanitizer, SafeHtml } from '@angular/platform-browser';
import { NgIcon } from '@ng-icons/core';
import {
  phosphorArrowsClockwise,
  phosphorDownloadSimple,
  phosphorUploadSimple,
  phosphorMagnifyingGlass,
  phosphorShieldCheck
} from '@ng-icons/phosphor-icons/regular';
import { AccountingService } from '../../../services/accounting.service';
import { EInvoiceItem, EInvoiceRecord } from '../../../models/accounting.model';

@Component({
  selector: 'app-einvoice-tab',
  standalone: true,
  imports: [CommonModule, FormsModule, NgIcon],
  templateUrl: './einvoice-tab.component.html',
  styleUrl: './einvoice-tab.component.scss'
})
export class EInvoiceTabComponent implements OnInit {
  public readonly svc = inject(AccountingService);
  private readonly sanitizer = inject(DomSanitizer);

  public readonly selectedMonth = input<number>(10);
  public readonly selectedYear = input<number>(2026);

  protected readonly syncIcon = phosphorArrowsClockwise;
  protected readonly downloadIcon = phosphorDownloadSimple;
  protected readonly uploadIcon = phosphorUploadSimple;
  protected readonly searchIcon = phosphorMagnifyingGlass;
  protected readonly shieldIcon = phosphorShieldCheck;

  // Main 3 Tabs matching FDI: SOLD | PURCHASE | SUPPLIERS
  protected mainTab = signal<'OUT' | 'IN' | 'SUPPLIERS'>('OUT');
  // Sub-tabs inside SOLD/PURCHASE: SUMMARY (Tổng quát) | DETAILS (Chi tiết hoá đơn)
  protected subTab = signal<'SUMMARY' | 'DETAILS'>('SUMMARY');

  // Filter bar matching FDI
  protected filterFromDate = signal<string>('');
  protected filterToDate = signal<string>('');
  protected filterSearch = signal<string>('');
  protected filterOnlyMissing = signal<boolean>(false);
  protected supplierSearch = signal<string>('');

  protected isBusy = signal<boolean>(false);
  protected feedbackBanner = signal<{ type: 'success' | 'error' | 'warn'; text: string } | null>(null);

  // Computed supplier metrics (Tổng / Chưa kiểm tra / Đang hoạt động)
  protected supplierStats = computed(() => {
    const list = this.svc.eInvoiceSuppliers();
    const total = list.length;
    const active = list.filter(s => (s.taxStatus || '').includes('đang hoạt động')).length;
    const risky = list.filter(s => s.isRisky).length;
    const unchecked = total - active - risky;
    return { total, active, risky, unchecked };
  });

  // Detail & Mapping modal state
  protected selectedInvoice = signal<EInvoiceRecord | null>(null);
  protected editingItem = signal<{ invoiceId: number; itemId: number; lineNo: number; itemName: string } | null>(null);
  protected mapMisaCode = signal<string>('');
  protected mapMisaName = signal<string>('');
  protected mapAccountCode = signal<string>('');
  protected mapRememberRule = signal<boolean>(true);
  protected mapPartnerOnly = signal<boolean>(true);

  // GDT Portal modal state
  protected isGdtModalOpen = signal<boolean>(false);
  protected gdtUsername = signal<string>('');
  protected gdtPassword = signal<string>('');
  protected gdtCaptchaKey = signal<string>('');
  protected gdtCaptchaSvg = signal<SafeHtml | null>(null);
  protected gdtCaptchaInput = signal<string>('');
  protected gdtToken = signal<string>('');
  protected gdtManualTokenInput = signal<string>('');
  protected gdtFromDate = signal<string>('');
  protected gdtToDate = signal<string>('');
  protected gdtInvoiceType = signal<'ALL' | 'IN' | 'OUT'>('ALL');
  protected gdtDownloadXml = signal<boolean>(true);

  // MISA Export mode
  protected exportMode = signal<'BAN_HANG' | 'MUA_DICH_VU' | 'MUA_QUA_KHO' | 'MUA_KHONG_QUA_KHO'>('BAN_HANG');
  protected missingPopupWarnings = signal<any[]>([]);

  constructor() {
    effect(() => {
      const comp = this.svc.selectedCompany();
      const m = this.selectedMonth();
      const y = this.selectedYear();
      if (comp?.id) {
        this.gdtUsername.set(comp.taxCode || '');
        const start = new Date(y, m - 1, 1);
        const end = new Date(y, m, 0);
        const isoStart = this.toIsoDate(start);
        const isoEnd = this.toIsoDate(end);
        this.filterFromDate.set(isoStart);
        this.filterToDate.set(isoEnd);
        this.gdtFromDate.set(isoStart);
        this.gdtToDate.set(isoEnd);
        this.reloadCurrentView();
      }
    }, { allowSignalWrites: true });
  }

  ngOnInit(): void {
    this.reloadCurrentView();
  }

  private toIsoDate(d: Date): string {
    const yyyy = d.getFullYear();
    const mm = String(d.getMonth() + 1).padStart(2, '0');
    const dd = String(d.getDate()).padStart(2, '0');
    return `${yyyy}-${mm}-${dd}`;
  }

  switchMainTab(tab: 'OUT' | 'IN' | 'SUPPLIERS'): void {
    this.mainTab.set(tab);
    if (tab === 'OUT') this.exportMode.set('BAN_HANG');
    if (tab === 'IN') this.exportMode.set('MUA_KHONG_QUA_KHO');
    this.reloadCurrentView();
  }

  switchSubTab(sub: 'SUMMARY' | 'DETAILS'): void {
    this.subTab.set(sub);
    this.reloadCurrentView();
  }

  clearFilters(): void {
    this.filterSearch.set('');
    this.filterOnlyMissing.set(false);
    this.reloadCurrentView();
  }

  reloadCurrentView(): void {
    const compId = this.svc.selectedCompany()?.id;
    if (!compId) return;

    const tab = this.mainTab();
    if (tab === 'SUPPLIERS') {
      this.svc.loadEInvoiceSuppliers(compId, this.supplierSearch()).subscribe();
      return;
    }

    const params = {
      type: tab,
      fromDate: this.filterFromDate() || undefined,
      toDate: this.filterToDate() || undefined,
      search: this.filterSearch() || undefined,
      mappingStatus: this.filterOnlyMissing() ? 'MISSING_CODE' : undefined
    };

    if (this.subTab() === 'SUMMARY') {
      this.svc.loadEInvoices(compId, params).subscribe();
    } else {
      this.svc.loadEInvoiceLines(compId, params).subscribe();
    }

    this.svc.loadMissingEInvoiceMappings(compId, tab, this.selectedMonth(), this.selectedYear()).subscribe();
  }

  onFilesSelected(event: Event): void {
    const inputEl = event.target as HTMLInputElement;
    if (!inputEl.files || inputEl.files.length === 0) return;
    const compId = this.svc.selectedCompany()?.id;
    if (!compId) return;

    const files = Array.from(inputEl.files);
    this.isBusy.set(true);
    this.feedbackBanner.set(null);

    this.svc.importEInvoiceXml(compId, files).subscribe({
      next: res => {
        this.isBusy.set(false);
        const warnCount = res.data?.missingCodeCount || 0;
        this.feedbackBanner.set({
          type: warnCount > 0 ? 'warn' : 'success',
          text: res.message || 'Đã nhập hóa đơn XML thành công.'
        });
        this.reloadCurrentView();
      },
      error: err => {
        this.isBusy.set(false);
        this.feedbackBanner.set({
          type: 'error',
          text: err?.error?.message || 'Lỗi khi đọc tệp XML/ZIP hóa đơn.'
        });
      }
    });
    inputEl.value = '';
  }

  openGdtModal(): void {
    this.isGdtModalOpen.set(true);
    this.refreshCaptcha();
  }

  refreshCaptcha(): void {
    this.svc.getGdtCaptcha().subscribe({
      next: res => {
        if (res.success) {
          this.gdtCaptchaKey.set(res.key || '');
          this.gdtCaptchaSvg.set(this.sanitizer.bypassSecurityTrustHtml(res.svgContent || ''));
        } else {
          this.feedbackBanner.set({ type: 'error', text: res.message || 'Không lấy được CAPTCHA từ cổng TCT.' });
        }
      },
      error: () => {
        this.feedbackBanner.set({ type: 'error', text: 'Không kết nối được tới server để tải CAPTCHA.' });
      }
    });
  }

  loginGdt(): void {
    if (!this.gdtUsername() || !this.gdtPassword() || !this.gdtCaptchaInput()) {
      alert('Vui lòng nhập đầy đủ Tên đăng nhập, Mật khẩu và Mã Captcha.');
      return;
    }
    this.isBusy.set(true);
    this.svc.loginGdt({
      username: this.gdtUsername(),
      password: this.gdtPassword(),
      captchaKey: this.gdtCaptchaKey(),
      captchaValue: this.gdtCaptchaInput()
    }).subscribe({
      next: res => {
        this.isBusy.set(false);
        if (res.success && res.token) {
          this.gdtToken.set(res.token);
          this.feedbackBanner.set({ type: 'success', text: 'Đăng nhập cổng Hóa đơn điện tử thành công! Bấm "Bắt đầu đồng bộ" để kéo dữ liệu.' });
        } else {
          alert(res.message || 'Đăng nhập thất bại. Vui lòng thử lại mã Captcha mới.');
          this.refreshCaptcha();
        }
      },
      error: err => {
        this.isBusy.set(false);
        alert(err?.error?.message || 'Lỗi kết nối cổng TCT.');
      }
    });
  }

  useManualToken(): void {
    const raw = (this.gdtManualTokenInput() || '').trim().replace(/^Bearer\s+/i, '');
    if (!raw) {
      alert('Vui lòng dán Token hợp lệ.');
      return;
    }
    this.gdtToken.set(raw);
    this.gdtManualTokenInput.set('');
  }

  runGdtSync(): void {
    const compId = this.svc.selectedCompany()?.id;
    if (!compId || !this.gdtToken()) return;

    this.isBusy.set(true);
    this.svc.syncEInvoicesFromGdt(compId, {
      token: this.gdtToken(),
      invoiceType: this.gdtInvoiceType(),
      dateFrom: this.gdtFromDate(),
      dateTo: this.gdtToDate(),
      includeLineDetails: true,
      downloadXml: this.gdtDownloadXml()
    }).subscribe({
      next: res => {
        this.isBusy.set(false);
        if (res.success) {
          this.isGdtModalOpen.set(false);
          this.feedbackBanner.set({
            type: (res.data?.missingCodeCount || 0) > 0 ? 'warn' : 'success',
            text: res.message || 'Đồng bộ hóa đơn từ cổng Tổng cục Thuế hoàn tất!'
          });
          this.reloadCurrentView();
        } else {
          alert(res.message || 'Đồng bộ thất bại.');
        }
      },
      error: err => {
        this.isBusy.set(false);
        alert(err?.error?.message || 'Lỗi khi đồng bộ từ cổng TCT.');
      }
    });
  }

  openDetail(inv: EInvoiceRecord): void {
    this.svc.getEInvoiceDetail(inv.id).subscribe(res => {
      if (res.success && res.data) {
        this.selectedInvoice.set(res.data);
      }
    });
  }

  startMapItemFromModal(item: EInvoiceItem): void {
    const inv = this.selectedInvoice();
    if (!inv) return;
    this.editingItem.set({
      invoiceId: inv.id,
      itemId: item.id,
      lineNo: item.lineNo,
      itemName: item.itemName
    });
    this.mapMisaCode.set(item.mappedMisaItemCode || '');
    this.mapMisaName.set(item.mappedMisaItemName || item.itemName || '');
    this.mapAccountCode.set(item.mappedAccountCode || (inv.invoiceType === 'OUT' ? '5118' : '6427'));
  }

  startMapFlatLine(line: any): void {
    this.editingItem.set({
      invoiceId: line.invoiceId,
      itemId: line.itemId,
      lineNo: line.lineNo,
      itemName: line.itemName
    });
    this.mapMisaCode.set(line.mappedMisaItemCode || '');
    this.mapMisaName.set(line.mappedMisaItemName || line.itemName || '');
    this.mapAccountCode.set(line.mappedAccountCode || (line.invoiceType === 'OUT' ? '5118' : '6427'));
  }

  saveItemMapping(): void {
    const ed = this.editingItem();
    if (!ed) return;

    this.svc.saveEInvoiceItemMapping(ed.invoiceId, ed.itemId, {
      misaItemCode: this.mapMisaCode(),
      misaItemName: this.mapMisaName(),
      accountCode: this.mapAccountCode(),
      rememberRule: this.mapRememberRule(),
      applyToPartnerOnly: this.mapPartnerOnly()
    }).subscribe(res => {
      if (res.success) {
        this.editingItem.set(null);
        const sel = this.selectedInvoice();
        if (sel && sel.id === ed.invoiceId) {
          this.openDetail(sel);
        }
        this.reloadCurrentView();
      }
    });
  }

  toggleNotDeductible(inv: EInvoiceRecord): void {
    this.svc.updateEInvoiceFlags(inv.id, { isNotDeductible: !inv.isNotDeductible }).subscribe(() => {
      this.reloadCurrentView();
    });
  }

  toggleRejectedDeclaration(inv: EInvoiceRecord): void {
    this.svc.updateEInvoiceFlags(inv.id, { isRejectedForDeclaration: !inv.isRejectedForDeclaration }).subscribe(() => {
      this.reloadCurrentView();
    });
  }

  checkSuppliers(): void {
    const compId = this.svc.selectedCompany()?.id;
    if (!compId) return;
    this.isBusy.set(true);
    this.svc.checkEInvoiceSuppliers(compId).subscribe({
      next: res => {
        this.isBusy.set(false);
        this.feedbackBanner.set({
          type: res.riskyCount > 0 ? 'warn' : 'success',
          text: res.message
        });
        this.reloadCurrentView();
      },
      error: () => this.isBusy.set(false)
    });
  }

  openHtmlPreview(inv: EInvoiceRecord): void {
    window.open(this.svc.getEInvoiceHtmlUrl(inv.id), '_blank');
  }

  exportMisa(strict = true): void {
    const compId = this.svc.selectedCompany()?.id;
    if (!compId) return;
    const typeParam = this.exportMode() === 'BAN_HANG' ? 'OUT' : 'IN';

    this.svc.exportMisaEInvoiceExcel(compId, this.exportMode(), typeParam, this.selectedMonth(), this.selectedYear(), strict)
      .subscribe({
        next: blob => {
          const url = URL.createObjectURL(blob);
          const a = document.createElement('a');
          a.href = url;
          a.download = `MISA_${this.exportMode()}_${this.selectedMonth()}_${this.selectedYear()}.xlsx`;
          a.click();
          URL.revokeObjectURL(url);
          this.missingPopupWarnings.set([]);
          this.feedbackBanner.set({ type: 'success', text: 'Xuất file Excel chuẩn MISA thành công!' });
        },
        error: async err => {
          if (err.status === 422 && err.error instanceof Blob) {
            try {
              const txt = await err.error.text();
              const parsed = JSON.parse(txt);
              this.missingPopupWarnings.set(parsed.warnings || []);
              this.feedbackBanner.set({ type: 'error', text: parsed.message });
              return;
            } catch {}
          }
          this.feedbackBanner.set({ type: 'error', text: 'Không thể xuất file MISA.' });
        }
      });
  }
}
