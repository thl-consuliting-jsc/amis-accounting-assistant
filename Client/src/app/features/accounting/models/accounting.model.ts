export interface Company {
  id: number;
  tenantId: number;
  taxCode: string;
  companyName: string;
  name?: string;
  companyAddress?: string;
  address?: string;
  dataFolder?: string;
  rulesPath?: string;
  fiscalYear: number;
  autoFindPartner: boolean;
  bankAccountCount?: number;
  ruleCount?: number;
  partnerCount?: number;
}

export interface BankAccount {
  id: number;
  companyId: number;
  bankProfileId: number;
  bankName: string;
  bankCode: string;
  accountNumber: string;
  accountName: string;
  glAccount: string;
  voucherPrefixReceipt: string;
  voucherPrefixPayment: string;
  initialBalance: number;
  currentBalance: number;
  isActive: boolean;
}

export interface AccountingRule {
  id: number;
  companyId: number;
  priority: number;
  ruleName: string;
  transactionDirection: 'IN' | 'OUT' | 'ALL';
  keywords: string;
  excludeKeywords?: string;
  partnerKeywords?: string;
  partnerCode?: string;
  partnerName?: string;
  debitAccount: string;
  creditAccount: string;
  descriptionPattern?: string;
  isInternalTransfer: boolean;
  isCardPayment: boolean;
  isCcdc: boolean;
  ruleType: string;
  note?: string;
  isActive: boolean;
}

export interface BankTransaction {
  id: number;
  batchId: number;
  bankAccountId: number;
  bankName: string;
  accountNumber: string;
  transactionDate: string;
  refNo?: string;
  amount: number;
  direction: 'IN' | 'OUT';
  description: string;
  partnerNameRaw?: string;
  balanceAfter: number;
  debitAccount?: string;
  creditAccount?: string;
  partnerCode?: string;
  partnerName?: string;
  finalDescription?: string;
  voucherNo?: string;
  voucherType?: string;
  status: 'Matched' | 'Unclassified' | 'Ignored' | 'PendingReview';
  notes?: string;
}

export interface BankReconciliationSummary {
  bankAccountId: number;
  bankName: string;
  accountNumber: string;
  glAccount: string;
  openingBalance: number;
  totalIn: number;
  totalOut: number;
  internalTransferIn?: number;
  internalTransferOut?: number;
  calculatedClosingBalance: number;
  statementClosingBalance: number;
  difference: number;
  isMatched: boolean;
}

export interface ReconciliationSummary {
  batchId: number;
  periodName: string;
  status: string;
  isReconciled: boolean;
  summaryNotes?: string;
  accounts: BankReconciliationSummary[];
}

export interface GeneratedFile {
  fileName: string;
  filePath: string;
  fileSizeBytes: number;
  formattedSize: string;
  amisTarget: string;
  description: string;
  lastModified?: string;
  exists?: boolean;
  downloadUrl?: string;
}

export interface Partner {
  id: number;
  companyId: number;
  partnerCode: string;
  partnerName: string;
  normalizedName?: string;
  taxCode?: string;
  partnerType: 'KH' | 'NCC' | 'NV' | 'KH_NCC';
  defaultDebitAccount?: string;
  defaultCreditAccount?: string;
}

export interface Invoice {
  id: number;
  companyId?: number;
  invoiceNo: string;
  invoiceSymbol?: string;
  invoiceDate: string;
  partnerCode: string;
  partnerName: string;
  taxCode: string;
  itemName?: string;
  taxRate?: string;
  preTaxAmount: number;
  taxAmount: number;
  totalAmount: number;
  debitAccount: string;
  creditAccount: string;
  invoiceType: 'IN' | 'OUT';
  status: string;
  note?: string;
  pdfFileName?: string;
  hasPdf?: boolean;
  lookupUrl?: string;
  lookupCode?: string;
  rawFileSource?: string;
  month?: number;
  year?: number;
}

// 1. Soạn thảo văn bản & Hợp đồng tự động
export interface ContractTemplate {
  code: string;
  name: string;
  category: string;
  description: string;
  requiredFields: string[];
}

export interface ContractDocument {
  id: number;
  companyId: number;
  contractCode: string;
  title: string;
  templateCode: string;
  templateName?: string;
  category: string;
  partnerName: string;
  partnerTaxCode: string;
  partnerAddress: string;
  representative: string;
  contractValue: number;
  signDate: string;
  effectiveDate?: string;
  expireDate?: string;
  status: 'Draft' | 'Signed' | 'Expired';
  contentHtml?: string;
  fileName?: string;
  createdAt: string;
}

export interface GenerateContractRequest {
  companyId: number;
  templateCode: string;
  title: string;
  partnerName: string;
  partnerTaxCode: string;
  partnerAddress: string;
  representative: string;
  position: string;
  contractValue: number;
  signDate: string;
  effectiveDate?: string;
  expireDate?: string;
  details: string;
  cashFlowId?: number;
}

// 2. Dự kiến thu chi & Phê duyệt chi
export interface CashFlowPlan {
  id: number;
  companyId: number;
  month: number;
  year: number;
  title: string;
  flowType: 'REVENUE' | 'EXPENSE';
  category: string;
  estimatedAmount: number;
  actualAmount: number;
  source: string;
  status: 'Pending' | 'Approved' | 'Rejected';
  note?: string;
  approvedBy?: string;
  approverName?: string;
  approvedAt?: string;
  generatedContractId?: number;
  contractCode?: string;
}

export interface ApproveCashFlowRequest {
  status: 'Approved' | 'Rejected';
  approverName?: string;
  note?: string;
  autoGenerateContract: boolean;
}

// 3. Cổng giao tiếp khách hàng & Trợ lý thông minh
export interface CustomerDebt {
  customerCode: string;
  customerName: string;
  taxCode: string;
  debtType?: string;
  beginningDebt?: number;
  openingBalance?: number;
  increaseDebt?: number;
  debitAmount?: number;
  decreaseDebt?: number;
  creditAmount?: number;
  endingDebt?: number;
  closingBalance?: number;
  unpaidInvoiceCount?: number;
  status: string;
}

export interface InventoryItem {
  itemCode: string;
  itemName: string;
  unit: string;
  openingQuantity?: number;
  inQuantity?: number;
  outQuantity?: number;
  closingQuantity?: number;
  quantity?: number;
  unitPrice: number;
  totalValue: number;
  warehouse: string;
  status: string;
}

export interface CustomerQueryResponse {
  answer: string;
  queryType: string;
  data?: any;
}

export interface CcdcItem {
  id: number;
  companyId?: number;
  code: string;
  name: string;
  originalPrice: number;
  allocationPeriods: number;
  invoiceRef: string;
  unit: string;
}

export interface VatIndicator {
  code: string;
  description: string;
  amount: number;
  taxAmount: number;
  note: string;
}

export interface DownloadFolderSettings {
  folderPath: string;
  autoSave: boolean;
  openExplorerAfterDownload: boolean;
}

export interface EInvoiceItem {
  id: number;
  invoiceId: number;
  lineNo: number;
  lineNature: number;
  itemCode: string;
  itemName: string;
  unit: string;
  quantity: number;
  unitPrice: number;
  discountRate: number;
  discountAmount: number;
  taxRateLabel: string;
  taxRate: number;
  preTaxAmount: number;
  taxAmount: number;
  totalAmount: number;
  mappedMisaItemCode?: string;
  mappedMisaItemName?: string;
  mappedAccountCode?: string;
  mappingStatus: 'MAPPED' | 'MISSING_CODE' | 'IGNORED';
}

export interface EInvoiceRecord {
  id: number;
  companyId: number;
  gdtInvoiceId?: string;
  invoiceNo: string;
  invoiceSymbol: string;
  templateCode: string;
  invoiceDate: string;
  signedDate?: string;
  taxAuthorityCode?: string;
  invoiceType: 'IN' | 'OUT';
  partnerCode: string;
  partnerName: string;
  taxCode: string;
  sellerTaxCode?: string;
  sellerName?: string;
  totalAmountInWords?: string;
  lookupKey?: string;
  lookupUrl?: string;
  relatedOriginalTemplateCode?: string;
  sellerAddress?: string;
  buyerTaxCode?: string;
  buyerName?: string;
  buyerAddress?: string;
  sellerTaxStatus?: string;
  currencyCode: string;
  exchangeRate: number;
  preTaxAmount: number;
  taxAmount: number;
  feeAmount: number;
  discountAmount: number;
  totalAmount: number;
  paymentMethod?: string;
  debitAccount: string;
  creditAccount: string;
  invoiceState: number;
  processingStatus: number;
  status: string;
  isNotForDeclaration: boolean;
  isRejectedForDeclaration: boolean;
  isNotDeductible: boolean;
  isErrorInvoice: boolean;
  relatedOriginalSymbol?: string;
  relatedOriginalNo?: string;
  hasXml?: boolean;
  rawFileSource?: string;
  note?: string;
  month: number;
  year: number;
  itemCount: number;
  missingCodeCount: number;
  mappingSummaryStatus: 'MAPPED' | 'MISSING_CODE' | 'NO_ITEMS';
  items: EInvoiceItem[];
}

export interface MisaMissingItemWarning {
  invoiceId: number;
  invoiceNo: string;
  invoiceSymbol: string;
  partnerName: string;
  itemId: number;
  lineNo: number;
  rawItemName: string;
  currentAccountCode?: string;
}

export interface EInvoiceSyncLog {
  id: number;
  companyId: number;
  sourceType: string;
  invoiceType: string;
  totalFetched: number;
  insertedCount: number;
  updatedCount: number;
  missingCodeCount: number;
  status: string;
  message?: string;
  createdAt: string;
}

