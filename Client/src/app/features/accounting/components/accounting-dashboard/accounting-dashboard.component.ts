import { CommonModule } from '@angular/common';
import { Component, OnInit, inject, signal, computed, effect } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { NgIcon } from '@ng-icons/core';
import {
  phosphorHouse,
  phosphorBank,
  phosphorMoney,
  phosphorShoppingCart,
  phosphorTag,
  phosphorArchive,
  phosphorWrench,
  phosphorBuildings,
  phosphorUsers,
  phosphorFileText,
  phosphorChartLine,
  phosphorListBullets,
  phosphorScroll,
  phosphorPlay,
  phosphorGear,
  phosphorFolder,
  phosphorCheckCircle,
  phosphorArrowsClockwise,
  phosphorCaretDown,
  phosphorWindowsLogo
} from '@ng-icons/phosphor-icons/regular';
import { AccountingService } from '../../services/accounting.service';
import {
  BankTransaction,
  BankAccount,
  GeneratedFile,
  Invoice,
  CcdcItem,
  Partner,
  GenerateContractRequest,
  ContractDocument
} from '../../models/accounting.model';
import { OverviewTabComponent } from '../tabs/overview/overview-tab.component';
import { BankingTabComponent } from '../tabs/banking/banking-tab.component';
import { DocumentsTabComponent } from '../tabs/documents/documents-tab.component';
import { CashFlowTabComponent } from '../tabs/cash-flow/cash-flow-tab.component';
import { CustomerPortalTabComponent } from '../tabs/customer-portal/customer-portal-tab.component';
import { PurchasesTabComponent } from '../tabs/purchases/purchases-tab.component';
import { SalesTabComponent } from '../tabs/sales/sales-tab.component';
import { EInvoiceTabComponent } from '../tabs/einvoice/einvoice-tab.component';
import { FdiEInvoiceComponent } from '../../../fdi-einvoice/fdi-einvoice.component';
import { ToolsSuppliesTabComponent } from '../tabs/tools-supplies/tools-supplies-tab.component';
import { VatTaxTabComponent } from '../tabs/vat-tax/vat-tax-tab.component';
import { MasterDataTabComponent } from '../tabs/master-data/master-data-tab.component';
import { AuditLogsTabComponent } from '../tabs/audit-logs/audit-logs-tab.component';
import { PlaceholderTabComponent } from '../tabs/placeholder/placeholder-tab.component';
import { LinkDataTabComponent } from '../tabs/link-data/link-data-tab.component';
import { CompanyManagerModalComponent } from '../modals/company/company-manager-modal.component';
import { AccountingRulesModalComponent } from '../modals/accounting-rules/accounting-rules-modal.component';
import { PartnerFormModalComponent } from '../modals/partner/partner-form-modal.component';
import { BankAccountFormModalComponent } from '../modals/banking/bank-account-form-modal.component';
import { TransactionFormModalComponent } from '../modals/banking/transaction-form-modal.component';
import { InvoiceFormModalComponent } from '../modals/invoicing/invoice-form-modal.component';
import { ToolsSuppliesFormModalComponent } from '../modals/fixed-assets/tools-supplies-form-modal.component';
import { FilePreviewModalComponent } from '../modals/engine/file-preview-modal.component';
import { EngineUploadModalComponent } from '../modals/engine/engine-upload-modal.component';
import { DesktopDownloadModalComponent } from '../modals/system/desktop-download-modal.component';
import { ContractGenerateModalComponent } from '../modals/documents/contract-generate-modal.component';
import { CashFlowFormModalComponent } from '../modals/cash-flow/cash-flow-form-modal.component';
import { FolderPromptModalComponent } from '../modals/system/folder-prompt-modal.component';
import { FolderConfigModalComponent } from '../modals/system/folder-config-modal.component';

export type NavModule =
  | 'tong-quan'
  | 'tien-mat'
  | 'tien-gui'
  | 'mua-hang'
  | 'ban-hang'
  | 'hoa-don'
  | 'fdi-einvoice'
  | 'soan-thao'
  | 'du-kien-thu-chi'
  | 'khach-hang'
  | 'kho'
  | 'ccdc'
  | 'tscd'
  | 'luong'
  | 'thue'
  | 'bao-cao'
  | 'link-data'
  | 'danh-muc'
  | 'nhat-ky';

@Component({
  selector: 'app-accounting-dashboard',
  standalone: true,
  imports: [
    CommonModule,
    FormsModule,
    NgIcon,
    OverviewTabComponent,
    BankingTabComponent,
    DocumentsTabComponent,
    CashFlowTabComponent,
    CustomerPortalTabComponent,
    PurchasesTabComponent,
    SalesTabComponent,
    EInvoiceTabComponent,
    FdiEInvoiceComponent,
    ToolsSuppliesTabComponent,
    VatTaxTabComponent,
    MasterDataTabComponent,
    AuditLogsTabComponent,
    PlaceholderTabComponent,
    LinkDataTabComponent,
    CompanyManagerModalComponent,
    AccountingRulesModalComponent,
    PartnerFormModalComponent,
    BankAccountFormModalComponent,
    TransactionFormModalComponent,
    InvoiceFormModalComponent,
    ToolsSuppliesFormModalComponent,
    FilePreviewModalComponent,
    EngineUploadModalComponent,
    DesktopDownloadModalComponent,
    ContractGenerateModalComponent,
    CashFlowFormModalComponent,
    FolderPromptModalComponent,
    FolderConfigModalComponent
  ],
  templateUrl: './accounting-dashboard.component.html',
  styleUrl: './accounting-dashboard.component.scss'
})
export class AccountingDashboardComponent implements OnInit {
  protected readonly svc = inject(AccountingService);

  // Phosphor Icons used directly in template
  protected readonly listIcon = phosphorListBullets;
  protected readonly playIcon = phosphorPlay;
  protected readonly gearIcon = phosphorGear;
  protected readonly folderIcon = phosphorFolder;
  protected readonly checkCircleIcon = phosphorCheckCircle;
  protected readonly syncIcon = phosphorArrowsClockwise;
  protected readonly caretIcon = phosphorCaretDown;
  protected readonly fileTextIcon = phosphorFileText;
  protected readonly windowsIcon = phosphorWindowsLogo;

  // Navigation Groups
  protected readonly navGroups: {
    title: string;
    items: { id: NavModule; label: string; sub: string; icon: any; badge?: string }[];
  }[] = [
    {
      title: 'TỔNG QUAN',
      items: [
        { id: 'tong-quan', label: 'Tổng quan', sub: 'Tình hình chung của kỳ kế toán', icon: phosphorHouse }
      ]
    },
    {
      title: 'NGHIỆP VỤ PHÁT SINH',
      items: [
        { id: 'tien-mat', label: 'Tiền mặt', sub: 'Quỹ tiền mặt – thu chi tiền mặt', icon: phosphorMoney },
        { id: 'tien-gui', label: 'Tiền gửi', sub: 'Sao kê ngân hàng – phiếu thu, chi, chuyển tiền', icon: phosphorBank, badge: '3 cần rà' },
        { id: 'mua-hang', label: 'Mua hàng', sub: 'Bảng kê mua vào – chứng từ mua dịch vụ', icon: phosphorShoppingCart },
        { id: 'ban-hang', label: 'Bán hàng', sub: 'Bảng kê bán ra – chứng từ ghi nhận doanh thu', icon: phosphorTag },
        { id: 'hoa-don', label: 'Hóa đơn điện tử', sub: 'XML NĐ123, Cổng TCT & Map mã MISA', icon: phosphorFileText, badge: 'Mới' },
        { id: 'fdi-einvoice', label: 'Hóa đơn điện tử (FDI)', sub: 'Bán ra, mua vào, bản in và dữ liệu GDT', icon: phosphorFileText, badge: 'FDI' },
        { id: 'soan-thao', label: 'Soạn thảo văn bản', sub: 'Sinh tự động HĐLĐ, Vay vốn, Thuê OS, HĐ đầu ra', icon: phosphorFileText },
        { id: 'du-kien-thu-chi', label: 'Dự kiến thu chi', sub: 'Báo cáo AMIS – Trình duyệt & sinh hợp đồng', icon: phosphorChartLine },
        { id: 'kho', label: 'Kho', sub: 'Nhập – xuất – tồn kho', icon: phosphorArchive },
        { id: 'ccdc', label: 'Công cụ dụng cụ', sub: 'Ghi tăng và phân bổ CCDC', icon: phosphorWrench },
        { id: 'tscd', label: 'Tài sản cố định', sub: 'Ghi tăng và khấu hao TSCĐ', icon: phosphorBuildings },
        { id: 'luong', label: 'Tiền lương', sub: 'Bảng lương – chứng từ nghiệp vụ khác', icon: phosphorUsers }
      ]
    },
    {
      title: 'KHÁCH HÀNG & DỊCH VỤ',
      items: [
        { id: 'khach-hang', label: 'Cổng Khách hàng', sub: 'Tra cứu Tồn kho, Công nợ & Hỏi đáp AI', icon: phosphorUsers }
      ]
    },
    {
      title: 'BÁO CÁO & LINK DATA',
      items: [
        { id: 'link-data', label: 'Link Data', sub: 'Báo cáo MISA AMIS & Dữ liệu đồng bộ trực tiếp', icon: phosphorArrowsClockwise, badge: 'Live MISA' },
        { id: 'thue', label: 'Thuế GTGT', sub: 'Bảng kê VAT và số liệu tờ khai', icon: phosphorFileText },
        { id: 'bao-cao', label: 'Báo cáo', sub: 'Báo cáo tháng gửi khách hàng', icon: phosphorChartLine }
      ]
    },
    {
      title: 'HỆ THỐNG',
      items: [
        { id: 'danh-muc', label: 'Danh mục', sub: 'Đối tượng khách hàng, NCC, nhân viên', icon: phosphorListBullets },
        { id: 'nhat-ky', label: 'Nhật ký', sub: 'Toàn bộ quá trình chạy', icon: phosphorScroll }
      ]
    }
  ];

  protected get navItems() {
    return this.navGroups.flatMap(g => g.items);
  }

  // Shell State
  protected isSidebarCollapsed = signal<boolean>(false);
  protected activeModule = signal<NavModule>('tong-quan');
  public readonly isMisaMode = computed<boolean>(() => false);
  protected toastMessage = signal<string>('');

  // Period State
  protected isAutoPeriod = signal<boolean>(true);
  protected selectedMonth = signal<number>(new Date().getMonth() + 1);
  protected selectedYear = signal<number>(new Date().getFullYear());
  protected readonly months = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
  protected readonly years = [2024, 2025, 2026, 2027];

  // Modals Open/Close & Input Payload State
  protected isDownloadModalOpen = signal<boolean>(false);
  protected isUploadModalOpen = signal<boolean>(false);
  protected isCompanyModalOpen = signal<boolean>(false);
  protected isRulesModalOpen = signal<boolean>(false);
  protected isPartnerModalOpen = signal<boolean>(false);
  protected isBankAccountModalOpen = signal<boolean>(false);
  protected isTransactionModalOpen = signal<boolean>(false);
  protected isInvoiceModalOpen = signal<boolean>(false);
  protected isCcdcModalOpen = signal<boolean>(false);
  protected isContractModalOpen = signal<boolean>(false);
  protected isCashFlowModalOpen = signal<boolean>(false);
  protected previewFile = signal<GeneratedFile | null>(null);

  protected defaultInvoiceType = signal<'IN' | 'OUT'>('IN');
  protected partnerFormData: Partial<Partner> = {};
  protected bankAccountFormData: Partial<BankAccount> = {};
  protected transactionFormData: Partial<BankTransaction> = {};
  protected invoiceFormData: Partial<Invoice> = {};
  protected ccdcFormData: Partial<CcdcItem> = {};
  protected contractFormData: GenerateContractRequest = {
    companyId: 0,
    templateCode: 'HDLD',
    title: '',
    partnerName: '',
    partnerTaxCode: '',
    partnerAddress: '',
    representative: '',
    position: 'Đại diện',
    contractValue: 0,
    signDate: new Date().toISOString().substring(0, 10),
    effectiveDate: new Date().toISOString().substring(0, 10),
    expireDate: new Date(Date.now() + 365 * 24 * 3600 * 1000).toISOString().substring(0, 10),
    details: ''
  };

  // Download Folder Prompt & Config State
  protected isFolderPromptModalOpen = signal<boolean>(false);
  protected isFolderConfigModalOpen = signal<boolean>(false);
  protected targetDownloadFolder = signal<string>('');
  protected autoSavePreference = signal<boolean>(false);
  protected openExplorerAfterDownload = signal<boolean>(true);
  protected pendingDownloadBlob = signal<{ blob: Blob; fileName: string } | null>(null);
  protected suggestedResultsFolder = signal<string>('');
  protected suggestedDownloadsFolder = signal<string>('');
  protected suggestedDesktopFolder = signal<string>('');
  protected isBrowsingFolder = signal<boolean>(false);
  protected isSavingDownload = signal<boolean>(false);

  constructor() {
    effect(() => {
      const msg = this.svc.toastNotification();
      if (msg) {
        this.showToast(msg);
      }
    });
  }

  ngOnInit(): void {
    if (window.location.pathname === '/fdi-einvoice') this.activeModule.set('fdi-einvoice');
    const initSettings = this.svc.getDownloadFolderSettings();
    this.targetDownloadFolder.set(initSettings.folderPath);
    this.autoSavePreference.set(initSettings.autoSave);
    this.openExplorerAfterDownload.set(initSettings.openExplorerAfterDownload ?? true);
    this.svc.loadCompanies().subscribe();
  }

  // ==========================================
  // Navigation & Period
  // ==========================================
  protected toggleSidebar(): void {
    this.isSidebarCollapsed.update(v => !v);
  }

  protected selectModule(id: NavModule): void {
    this.activeModule.set(id);
    const comp = this.svc.selectedCompany();
    if (!comp) return;

    const m = this.selectedMonth();
    const y = this.selectedYear();
    if (id === 'hoa-don') {
      this.svc.loadEInvoices(comp.id, { type: 'ALL', month: m, year: y }).subscribe();
    } else if (id === 'mua-hang') {
      this.svc.loadInvoices(comp.id, 'IN', m, y).subscribe();
    } else if (id === 'ban-hang') {
      this.svc.loadInvoices(comp.id, 'OUT', m, y).subscribe();
    } else if (id === 'soan-thao') {
      this.svc.loadContractTemplates().subscribe();
      this.svc.loadContracts(comp.id).subscribe();
    } else if (id === 'du-kien-thu-chi') {
      this.svc.loadCashFlowPlans(comp.id, m, y).subscribe();
    } else if (id === 'khach-hang') {
      this.svc.loadCustomerDebts(comp.id).subscribe();
      this.svc.loadInventory(comp.id).subscribe();
    } else if (id === 'ccdc') {
      this.svc.loadCcdc(comp.id, m, y).subscribe();
    } else if (id === 'danh-muc') {
      this.svc.loadPartners(comp.id).subscribe();
    } else if (id === 'tien-gui') {
      this.svc.loadBankAccounts(comp.id).subscribe();
      this.svc.loadTransactions(comp.id).subscribe();
    } else if (id === 'nhat-ky') {
      this.svc.loadLogs(comp.id, m, y).subscribe();
    }
  }

  protected getCurrentNav() {
    return this.navItems.find(n => n.id === this.activeModule()) ?? this.navItems[0];
  }

  protected onCompanyChange(companyId: any): void {
    const id = Number(companyId);
    const comp = this.svc.companies().find(c => c.id === id);
    if (comp) {
      this.svc.selectCompany(comp);
      this.showToast(`Đã chuyển sang công ty: ${comp.companyName}`);
    }
  }

  protected onMonthChange(m: number): void {
    this.selectedMonth.set(m);
    this.svc.selectedMonth.set(m);
    this.reloadPeriodData();
  }

  protected onYearChange(y: number): void {
    this.selectedYear.set(y);
    this.svc.selectedYear.set(y);
    this.reloadPeriodData();
  }

  protected reloadPeriodData(): void {
    const comp = this.svc.selectedCompany();
    if (!comp) return;
    const m = this.selectedMonth();
    const y = this.selectedYear();
    this.svc.loadGeneratedFiles(comp.id, m, y).subscribe();
    this.svc.loadInvoices(comp.id, this.activeModule() === 'ban-hang' ? 'OUT' : 'IN', m, y).subscribe();
    this.svc.loadCcdc(comp.id, m, y).subscribe();
    this.svc.loadVatReport(comp.id, m, y).subscribe();
    this.svc.loadLogs(comp.id, m, y).subscribe();
  }

  // ==========================================
  // Primary Action: ▶ LẬP FILE
  // ==========================================
  protected onRunEngine(): void {
    const comp = this.svc.selectedCompany();
    if (!comp) {
      alert('Vui lòng chọn một công ty trước khi lập file!');
      return;
    }
    if (this.svc.isRemoteHost) {
      this.isUploadModalOpen.set(true);
      return;
    }
    this.runDirectEngine(comp.id, this.selectedMonth(), this.selectedYear());
  }

  protected runDirectEngine(companyId: number, month: number, year: number): void {
    this.svc.runEngine(companyId, month, year).subscribe({
      next: (res) => {
        if (res.success) {
          const count = res.files?.length || 0;
          this.showToast(res.message || `Lập file thành công! (${count} tệp AMIS)`);
          if (count === 0) {
            alert('Cảnh báo: Đã chạy công cụ nhưng không có tệp kết quả nào được tạo ra trong thư mục "4. UP PHAN MEM". Vui lòng kiểm tra lại sao kê và quy tắc.');
          }
        } else {
          alert(`LỖI KHI LẬP FILE AMIS:\n\n${res.message || 'Không thành công'}`);
          this.selectModule('tong-quan');
        }
      },
      error: (err) => {
        const msg = err.error?.message || err.message || 'Lỗi kết nối máy chủ khi lập file.';
        alert(`LỖI KHI CHẠY LẬP FILE:\n${msg}`);
      }
    });
  }

  protected onEngineUploadCompleted(res: any): void {
    const count = res?.files?.length || 0;
    this.showToast(res?.message || `Lập file thành công! (${count} tệp AMIS)`);
    this.selectModule('tong-quan');
  }

  // ==========================================
  // Modal Openers & Callbacks
  // ==========================================
  protected openCompanyModal(): void { this.isCompanyModalOpen.set(true); }
  protected closeCompanyModal(): void { this.isCompanyModalOpen.set(false); }

  protected openRulesModal(): void { this.isRulesModalOpen.set(true); }
  protected closeRulesModal(): void { this.isRulesModalOpen.set(false); }

  protected openCreatePartner(): void {
    const comp = this.svc.selectedCompany();
    this.partnerFormData = {
      companyId: comp?.id ?? 1,
      partnerCode: '',
      partnerName: '',
      taxCode: '',
      partnerType: 'KH',
      defaultDebitAccount: '131',
      defaultCreditAccount: '511'
    };
    this.isPartnerModalOpen.set(true);
  }

  protected openEditPartner(partner: Partner): void {
    this.partnerFormData = { ...partner };
    this.isPartnerModalOpen.set(true);
  }

  protected deletePartner(id: number): void {
    if (!confirm('Bạn có chắc muốn xóa đối tượng này?')) return;
    this.svc.deletePartner(id).subscribe({
      next: () => this.showToast('Đã xóa đối tượng thành công!'),
      error: (err) => alert('Lỗi khi xóa đối tượng: ' + (err.error?.message || err.message))
    });
  }

  protected openCreateBankAccount(): void {
    const comp = this.svc.selectedCompany();
    this.bankAccountFormData = {
      companyId: comp?.id ?? 1,
      bankName: '',
      bankCode: '',
      accountNumber: '',
      accountName: comp?.companyName || '',
      glAccount: '1121',
      voucherPrefixReceipt: 'PTNH',
      voucherPrefixPayment: 'PCNH',
      initialBalance: 0,
      isActive: true
    };
    this.isBankAccountModalOpen.set(true);
  }

  protected openCreateTransaction(): void {
    const firstAcc = this.svc.bankAccounts()[0];
    this.transactionFormData = {
      bankAccountId: firstAcc?.id ?? 1,
      bankName: firstAcc?.bankName ?? 'MB Bank',
      accountNumber: firstAcc?.accountNumber ?? '',
      direction: 'OUT',
      amount: 0,
      transactionDate: new Date().toISOString().substring(0, 10),
      description: '',
      partnerCode: '',
      partnerName: '',
      debitAccount: '6427',
      creditAccount: '1121',
      status: 'Matched'
    };
    this.isTransactionModalOpen.set(true);
  }

  protected openEditTransaction(t: BankTransaction): void {
    this.transactionFormData = { ...t };
    this.isTransactionModalOpen.set(true);
  }

  protected openCreateInvoice(type: 'IN' | 'OUT' = 'IN'): void {
    this.defaultInvoiceType.set(type);
    this.invoiceFormData = {
      invoiceNo: '',
      invoiceDate: new Date().toISOString().substring(0, 10),
      partnerCode: '',
      partnerName: '',
      taxCode: '',
      preTaxAmount: 0,
      taxAmount: 0,
      totalAmount: 0,
      debitAccount: type === 'IN' ? '1561' : '131',
      creditAccount: type === 'IN' ? '331' : '511',
      invoiceType: type,
      status: 'Approved'
    };
    this.isInvoiceModalOpen.set(true);
  }

  protected openCreateCcdc(): void {
    this.ccdcFormData = { code: '', name: '', originalPrice: 0, allocationPeriods: 12, invoiceRef: '', unit: 'Cái' };
    this.isCcdcModalOpen.set(true);
  }

  protected openEditCcdc(item: CcdcItem): void {
    this.ccdcFormData = { ...item };
    this.isCcdcModalOpen.set(true);
  }

  protected deleteCcdc(id: number): void {
    if (!confirm('Bạn có chắc muốn xóa CCDC này?')) return;
    this.svc.deleteCcdc(id).subscribe({
      next: () => this.showToast('Đã xóa CCDC thành công!'),
      error: (err) => alert('Lỗi khi xóa CCDC: ' + (err.error?.message || err.message))
    });
  }

  protected openContractModal(templateCode?: string, prefill?: Partial<GenerateContractRequest>): void {
    const comp = this.svc.selectedCompany();
    this.contractFormData = {
      companyId: comp?.id ?? 1,
      templateCode: templateCode || 'HD_KINH_TE',
      title: prefill?.title || '',
      partnerName: prefill?.partnerName || '',
      partnerTaxCode: prefill?.partnerTaxCode || '',
      partnerAddress: prefill?.partnerAddress || '',
      representative: prefill?.representative || '',
      position: prefill?.position || 'Đại diện',
      contractValue: prefill?.contractValue || 0,
      signDate: new Date().toISOString().substring(0, 10),
      effectiveDate: new Date().toISOString().substring(0, 10),
      expireDate: new Date(Date.now() + 365 * 24 * 3600 * 1000).toISOString().substring(0, 10),
      details: prefill?.details || '',
      cashFlowId: prefill?.cashFlowId
    };
    this.isContractModalOpen.set(true);
  }

  protected closeContractModal(): void { this.isContractModalOpen.set(false); }
  protected openCashFlowModal(): void { this.isCashFlowModalOpen.set(true); }
  protected closeCashFlowModal(): void { this.isCashFlowModalOpen.set(false); }

  protected onPartnerSaved(_: any): void { this.showToast('Đã lưu thông tin đối tượng thành công!'); }
  protected onBankAccountSaved(_: any): void { this.showToast('Đã lưu tài khoản ngân hàng thành công!'); }
  protected onTransactionSaved(_: any): void { this.showToast('Đã lưu giao dịch thành công!'); }
  protected onInvoiceSaved(_: any): void { this.showToast('Đã lưu hóa đơn thành công!'); }
  protected onCcdcSaved(_: any): void { this.showToast('Đã lưu CCDC thành công!'); }
  protected onCashFlowSaved(_: any): void { this.showToast('Đã thêm khoản dự kiến thu chi!'); }
  protected onContractGenerated(_: any): void { this.showToast('Đã sinh hợp đồng thành công!'); }

  protected downloadContractDoc(contract: ContractDocument): void {
    const url = this.svc.getDownloadContractUrl(contract.id);
    this.svc.downloadBlob(url, contract.fileName || 'HopDong.doc').subscribe();
    this.showToast(`Đang tải tệp hợp đồng ${contract.contractCode}...`);
  }

  protected deleteContractDoc(id: number): void {
    const comp = this.svc.selectedCompany();
    if (!comp || !confirm('Bạn có chắc muốn xóa tài liệu này?')) return;
    this.svc.deleteContract(id, comp.id).subscribe({
      next: () => this.showToast('Đã xóa hợp đồng.')
    });
  }

  // ==========================================
  // File Downloads & Folder Configuration
  // ==========================================
  protected openFile(file: GeneratedFile): void {
    this.previewFile.set(file);
    const comp = this.svc.selectedCompany();
    if (comp) {
      const downloadUrl = file.downloadUrl || this.svc.getDownloadFileUrl(comp.id, file.fileName, this.selectedMonth(), this.selectedYear());
      this.downloadWithFolderChoice(downloadUrl, file.fileName);
    }
  }

  protected closeFilePreview(): void { this.previewFile.set(null); }

  protected downloadCurrentPreviewFile(): void {
    const f = this.previewFile();
    const comp = this.svc.selectedCompany();
    if (f && comp) {
      const downloadUrl = f.downloadUrl || this.svc.getDownloadFileUrl(comp.id, f.fileName, this.selectedMonth(), this.selectedYear());
      this.downloadWithFolderChoice(downloadUrl, f.fileName);
    }
  }

  protected downloadAllResultsZip(): void {
    const comp = this.svc.selectedCompany();
    if (!comp) {
      this.showToast('Vui lòng chọn công ty');
      return;
    }
    const zipUrl = this.svc.getDownloadResultsZipUrl(comp.id, this.selectedMonth(), this.selectedYear());
    this.downloadWithFolderChoice(zipUrl, `Ket_Qua_AMIS_Thang${String(this.selectedMonth()).padStart(2, '0')}_${this.selectedYear()}.zip`);
  }

  protected openResultsFolder(): void {
    const comp = this.svc.selectedCompany();
    if (!comp) {
      this.showToast('Vui lòng chọn công ty');
      return;
    }
    const month = this.selectedMonth();
    const year = this.selectedYear();
    const settings = this.svc.getDownloadFolderSettings();

    this.svc.openFolderOnHost(comp.id, month, year, settings.folderPath).subscribe({
      next: (res) => { if (res?.message) console.log(res.message); },
      error: (err) => console.warn('Không thể mở Explorer trên server:', err)
    });

    const zipUrl = this.svc.getDownloadResultsZipUrl(comp.id, month, year);
    this.downloadWithFolderChoice(zipUrl, `Ket_Qua_AMIS_Thang${String(month).padStart(2, '0')}_${year}.zip`);
    this.activeModule.set('tong-quan');
  }

  protected openNoteFile(): void {
    const comp = this.svc.selectedCompany();
    if (!comp) {
      this.showToast('Vui lòng chọn công ty');
      return;
    }
    const month = this.selectedMonth();
    const year = this.selectedYear();
    const noteUrl = this.svc.getDownloadNoteFileUrl(comp.id, month, year);
    this.downloadWithFolderChoice(noteUrl, `0. Ghi_chu_doi_chieu_T${String(month).padStart(2, '0')}.xlsx`);
    this.activeModule.set('tong-quan');
  }

  protected downloadInvoicePdf(inv: Invoice): void {
    const comp = this.svc.selectedCompany();
    if (!comp || !inv.pdfFileName) {
      this.showToast('Hóa đơn này không có file PDF đính kèm.');
      return;
    }
    const pdfUrl = this.svc.getInvoicePdfUrl(comp.id, inv.pdfFileName, inv.invoiceType, this.selectedMonth(), this.selectedYear());
    this.svc.downloadBlob(pdfUrl, inv.pdfFileName.endsWith('.pdf') ? inv.pdfFileName : `${inv.pdfFileName}.pdf`).subscribe();
    this.showToast(`Đang tải hóa đơn PDF: ${inv.pdfFileName}...`);
  }

  protected openDownloadFolderConfigModal(): void {
    const settings = this.svc.getDownloadFolderSettings();
    this.targetDownloadFolder.set(settings.folderPath);
    this.autoSavePreference.set(settings.autoSave);
    this.openExplorerAfterDownload.set(settings.openExplorerAfterDownload ?? true);

    const comp = this.svc.selectedCompany();
    if (comp) {
      this.svc.getSuggestedFolder(comp.id, this.selectedMonth(), this.selectedYear()).subscribe({
        next: (sug) => {
          this.suggestedResultsFolder.set(sug.folderPath);
          this.suggestedDownloadsFolder.set(sug.downloadsFolder);
          this.suggestedDesktopFolder.set(sug.desktopFolder);
          if (!this.targetDownloadFolder()) {
            this.targetDownloadFolder.set(settings.folderPath || sug.folderPath || sug.downloadsFolder || '');
          }
        }
      });
    }
    this.isFolderConfigModalOpen.set(true);
  }

  protected saveDownloadFolderConfig(): void {
    this.svc.saveDownloadFolderSettings({
      folderPath: this.targetDownloadFolder().trim(),
      autoSave: this.autoSavePreference(),
      openExplorerAfterDownload: this.openExplorerAfterDownload()
    });
    this.isFolderConfigModalOpen.set(false);
    this.showToast('Đã lưu cấu hình thư mục tải về thành công!');
  }

  protected async browseFolderForDownload(): Promise<void> {
    this.isBrowsingFolder.set(true);
    try {
      const chosen = await this.svc.browseFolderNative(this.targetDownloadFolder());
      if (chosen) {
        this.targetDownloadFolder.set(chosen);
      }
    } finally {
      this.isBrowsingFolder.set(false);
    }
  }

  protected openCurrentConfiguredFolder(): void {
    const folder = this.targetDownloadFolder().trim();
    if (!folder) {
      this.showToast('Chưa có thư mục nào được chọn.');
      return;
    }
    if (this.svc.isRemoteHost && !this.svc.isLocalAgentConnected()) {
      alert(`[LƯU Ý KHI TRUY CẬP WEB TỪ XA]\n\nBạn đang mở trang web từ xa qua máy chủ VPS (${window.location.hostname}).\nVì chính sách bảo mật trình duyệt, trang web trên Internet không thể tự động mở cửa sổ File Explorer trên máy tính cá nhân của bạn.\n\n👉 Để mở thư mục:\n1. Mở thư mục 'Downloads' của máy tính bạn (các tệp tải về được lưu tại đây).\n2. Hoặc mở trực tiếp trang web chạy tại máy: http://localhost:9092 để hệ thống tự động mở cửa sổ File Explorer trực tiếp!`);
      return;
    }
    this.svc.openPathLocally(folder).subscribe({
      next: (ok) => this.showToast(ok ? `Đã mở thư mục: ${folder}` : `Không thể mở thư mục: ${folder}`)
    });
  }

  protected downloadWithFolderChoice(url: string, defaultFileName: string): void {
    const settings = this.svc.getDownloadFolderSettings();
    this.showToast(`Đang nén và chuẩn bị tệp ${defaultFileName}...`);

    this.svc.fetchBlob(url, defaultFileName).subscribe({
      next: ({ blob, filename }) => {
        const targetName = filename || defaultFileName;
        if (settings.autoSave && settings.folderPath && settings.folderPath.trim().length > 0) {
          this.svc.saveBlobToFolder(blob, targetName, settings.folderPath, settings.openExplorerAfterDownload).subscribe({
            next: (res) => {
              if (res.success) {
                this.showToast(`Đã lưu ${targetName} vào ${res.filePath || settings.folderPath} và mở thư mục!`);
              }
            }
          });
          return;
        }

        this.pendingDownloadBlob.set({ blob, fileName: targetName });
        const comp = this.svc.selectedCompany();
        if (comp) {
          this.svc.getSuggestedFolder(comp.id, this.selectedMonth(), this.selectedYear()).subscribe({
            next: (sug) => {
              this.suggestedResultsFolder.set(sug.folderPath);
              this.suggestedDownloadsFolder.set(sug.downloadsFolder);
              this.suggestedDesktopFolder.set(sug.desktopFolder);
              if (!this.targetDownloadFolder()) {
                this.targetDownloadFolder.set(settings.folderPath || sug.folderPath || sug.downloadsFolder || '');
              }
            }
          });
        }
        this.targetDownloadFolder.set(settings.folderPath || this.suggestedResultsFolder() || '');
        this.autoSavePreference.set(settings.autoSave);
        this.openExplorerAfterDownload.set(settings.openExplorerAfterDownload ?? true);
        this.isFolderPromptModalOpen.set(true);
      },
      error: (err) => console.warn('Lỗi fetchBlob:', err)
    });
  }

  protected confirmDownloadSave(): void {
    const pending = this.pendingDownloadBlob();
    if (!pending) {
      this.isFolderPromptModalOpen.set(false);
      return;
    }
    const folder = this.targetDownloadFolder().trim();
    if (!folder) {
      this.showToast('Vui lòng chọn hoặc nhập thư mục lưu tệp!');
      return;
    }

    this.svc.saveDownloadFolderSettings({
      folderPath: folder,
      autoSave: this.autoSavePreference(),
      openExplorerAfterDownload: this.openExplorerAfterDownload()
    });

    this.isSavingDownload.set(true);
    this.svc.saveBlobToFolder(pending.blob, pending.fileName, folder, this.openExplorerAfterDownload()).subscribe({
      next: (res) => {
        this.isSavingDownload.set(false);
        this.isFolderPromptModalOpen.set(false);
        this.pendingDownloadBlob.set(null);
        if (res.success) {
          this.showToast(`Đã lưu tệp vào ${res.filePath || folder} và mở thư mục kết quả!`);
        }
      },
      error: () => {
        this.isSavingDownload.set(false);
        this.isFolderPromptModalOpen.set(false);
        this.pendingDownloadBlob.set(null);
      }
    });
  }

  // ==========================================
  // Utilities
  // ==========================================
  protected copyLogs(): void {
    navigator.clipboard?.writeText(this.svc.executionLog());
    this.showToast('Đã sao chép toàn bộ nhật ký vào clipboard!');
  }

  protected showToast(msg: string): void {
    this.toastMessage.set(msg);
    setTimeout(() => {
      if (this.toastMessage() === msg) {
        this.toastMessage.set('');
      }
    }, 4000);
  }
}
