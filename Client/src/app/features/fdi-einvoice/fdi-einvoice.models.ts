import { EInvoiceItem, EInvoiceRecord } from '../accounting/models/accounting.model';

export type FdiInvoice = EInvoiceRecord;
export type FdiInvoiceLine = EInvoiceItem;
export type FdiInvoiceType = 'OUT' | 'IN';
export interface FdiFlatLine {
  itemId: number; invoiceId: number; invoiceType: FdiInvoiceType; templateCode: string; invoiceSymbol: string; invoiceNo: string;
  invoiceDate: string; partnerTaxCode: string; partnerName: string; lineNo: number; itemCode: string; itemName: string;
  unit: string; quantity: number; unitPrice: number; taxRateLabel: string; preTaxAmount: number; taxAmount: number;
}
export interface FdiApiResult<T> { success: boolean; data: T; message?: string }
export interface FdiSyncResult { totalFetched: number; insertedCount: number; updatedCount: number; missingCodeCount: number }
export interface GdtCaptcha { success: boolean; key?: string; svgContent?: string; message?: string }
export interface GdtLogin { success: boolean; token?: string; message?: string }
export interface FdiSyncRequest {
  token: string;
  invoiceType: 'ALL' | FdiInvoiceType;
  dateFrom: string;
  dateTo: string;
  includeLineDetails: boolean;
  downloadXml: boolean;
  windowDays: 5 | 7 | 10;
  forceRefresh: boolean;
}
export interface FdiSyncStep {
  id: string; invoiceType: FdiInvoiceType; dateFrom: string; dateTo: string;
  status: 'PENDING' | 'RUNNING' | 'COMPLETED' | 'FAILED' | 'SKIPPED';
  totalFetched: number; insertedCount: number; updatedCount: number; error?: string;
}
export interface FdiSyncJob {
  id: string; companyId: number; status: 'PENDING' | 'RUNNING' | 'COMPLETED' | 'FAILED';
  dateFrom: string; dateTo: string; windowDays: number; totalSteps: number;
  completedSteps: number; skippedSteps: number; totalFetched: number;
  insertedCount: number; updatedCount: number; error?: string; steps: FdiSyncStep[];
}
