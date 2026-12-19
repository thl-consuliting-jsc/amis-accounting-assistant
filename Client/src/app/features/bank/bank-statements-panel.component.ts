import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../../core/api-base-url';
import { DrivePgliteSnapshotMeta, PgliteVaultService } from '../../core/storage/pglite-vault.service';

export interface BankCatalogItem {
  code: string;
  name: string;
  shortName: string;
}

export interface BankStatementInspectResult {
  originalFileName: string;
  sizeBytes: number;
  bankCode: string;
  bankName: string;
  accountNumber: string | null;
  year: number;
  month: number;
  periodFrom: string | null;
  periodTo: string | null;
  detectedTaxCode: string | null;
  taxCodeMismatch: boolean;
  currency: string;
  branch: string | null;
  transactionCount: number;
  openingBalance: number | null;
  totalDebit: number;
  totalCredit: number;
  confidence: 'HIGH' | 'MEDIUM' | 'LOW';
  suggestedFileName: string;
  targetDrivePath: string;
  managedKey: string;
  warnings: string[];
}

export interface BankStatementUploadItemResult {
  originalFileName: string;
  success: boolean;
  error: string | null;
  driveFileId: string | null;
  fileName: string | null;
  drivePath: string | null;
  bankCode: string | null;
  bankName: string | null;
  accountNumber: string | null;
  year: number | null;
  month: number | null;
  sizeBytes: number;
  sha256: string | null;
  updatedExisting: boolean;
  webViewLink: string | null;
  warnings: string[];
  transactionsSaved: number;
  openingBalance: number;
  closingBalance: number;
  totalDebit: number;
  totalCredit: number;
  isMatched: boolean;
}

export interface BankStatementBatchUploadResult {
  total: number;
  succeeded: number;
  updated: number;
  failed: number;
  items: BankStatementUploadItemResult[];
  totalTransactionsSaved: number;
  storageBackend: string;
  snapshotPublished: boolean;
  snapshotRevision: string | null;
  snapshotSha256: string | null;
  snapshotWarning: string | null;
}

export interface BankStatementRecord {
  id: string;
  fileName: string;
  bankCode: string;
  bankName: string;
  accountNumber: string | null;
  year: number | null;
  month: number | null;
  drivePath: string;
  bytes: number;
  created: string;
  uploadedBy: string | null;
}

export interface BankAccountSummaryCard {
  accountId: string;
  bankCode: string;
  bankName: string;
  accountNumber: string;
  glAccountCode: string;
  currencyCode: string;
  statementCount: number;
  transactionCount: number;
  openingBalance: number;
  totalIn: number;
  totalOut: number;
  calculatedClosingBalance: number;
  statementClosingBalance: number;
  difference: number;
  isMatched: boolean;
  latestPeriod: string | null;
}

export interface BankOverviewDto {
  companyTaxCode: string;
  storageBackend: string;
  accountCount: number;
  statementCount: number;
  transactionCount: number;
  totalIn: number;
  totalOut: number;
  dataRevision: string;
  accounts: BankAccountSummaryCard[];
}

export interface BankTransactionRow {
  id: string;
  statementId: string;
  companyTaxCode: string;
  accountNumber: string;
  txDate: string;
  valueDate: string | null;
  refNo: string;
  debitAmount: number;
  creditAmount: number;
  runningBalance: number | null;
  currencyCode: string;
  description: string;
  counterpartyName: string;
  matchedStatus: string;
}

interface StagedBankFile {
  id: string;
  file: File;
  inspect: BankStatementInspectResult;
  bankCode: string;
  accountNumber: string;
  year: number;
  month: number;
  uploadStatus: 'PENDING' | 'UPLOADING' | 'SAVED' | 'UPDATED' | 'ERROR';
  uploadMessage?: string;
}

@Component({
  standalone: true,
  selector: 'app-bank-statements-panel',
  imports: [CommonModule, FormsModule],
  styles: [`
    :host { display: block; padding: 14px 20px 28px; box-sizing: border-box; color: #0f172a; }
    .bs-shell { max-width: 1360px; margin: 0 auto; display: flex; flex-direction: column; gap: 14px; }
    .bs-sync-bar { display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; background: #fff; border: 1px solid #dbe5ee; border-radius: 12px; padding: 11px 16px; }
    .bs-sync-info { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; font-size: 12.5px; color: #334155; }
    .bs-pill { display: inline-flex; align-items: center; gap: 5px; padding: 3px 9px; border-radius: 999px; font-size: 11.5px; font-weight: 700; background: #e0f2fe; color: #0369a1; }
    .bs-pill.ok { background: #dcfce7; color: #166534; }
    .bs-pill.warn { background: #fef3c7; color: #92400e; }
    .bs-cards-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(320px, 1fr)); gap: 14px; }
    .bs-acc-card { background: #fff; border: 1px solid #dbe5ee; border-radius: 12px; padding: 15px 18px; box-shadow: 0 1px 2px rgba(15,23,42,.04); }
    .bs-acc-head { display: flex; align-items: flex-start; justify-content: space-between; gap: 8px; margin-bottom: 12px; padding-bottom: 10px; border-bottom: 1px solid #f1f5f9; }
    .bs-acc-title { font-size: 14.5px; font-weight: 700; color: #0f172a; }
    .bs-acc-sub { font-size: 12px; color: #64748b; margin-top: 2px; font-family: ui-monospace, monospace; }
    .bs-acc-row { display: flex; justify-content: space-between; align-items: center; padding: 3.5px 0; font-size: 13px; color: #475569; }
    .bs-acc-row strong { color: #0f172a; }
    .bs-acc-row.in strong { color: #15803d; }
    .bs-acc-row.out strong { color: #dc2626; }
    .bs-acc-row.calc { margin-top: 6px; padding-top: 8px; border-top: 1px dashed #e2e8f0; }
    .bs-acc-row.calc strong { color: #1d4ed8; }
    .bs-subtabs { display: flex; gap: 8px; flex-wrap: wrap; }
    .bs-subtab { padding: 8px 14px; border-radius: 9px; border: 1px solid #cbd5e1; background: #fff; color: #334155; font-size: 13px; font-weight: 600; cursor: pointer; }
    .bs-subtab.active { background: #0f766e; border-color: #0f766e; color: #fff; }
    .bs-card { background: #fff; border: 1px solid #dbe5ee; border-radius: 12px; padding: 16px 18px; box-shadow: 0 1px 2px rgba(15,23,42,.04); }
    .bs-head { display: flex; align-items: flex-start; justify-content: space-between; gap: 12px; flex-wrap: wrap; margin-bottom: 12px; }
    .bs-head h3 { margin: 0; font-size: 15.5px; font-weight: 700; color: #0f172a; }
    .bs-sub { margin: 4px 0 0; font-size: 12.5px; color: #64748b; }
    .bs-rule-pill { display: inline-flex; align-items: center; gap: 6px; padding: 5px 10px; border-radius: 8px; background: #f0fdfa; border: 1px solid #99f6e4; color: #0f766e; font-size: 11.5px; font-weight: 600; font-family: ui-monospace, monospace; }
    .bs-dropzone { border: 1.5px dashed #94a3b8; border-radius: 12px; padding: 20px 18px; text-align: center; background: #f8fafc; transition: border-color .15s, background .15s; cursor: pointer; }
    .bs-dropzone.dragging { border-color: #0f766e; background: #f0fdfa; }
    .bs-dropzone-title { font-size: 14px; font-weight: 700; color: #0f172a; margin-bottom: 6px; }
    .bs-dropzone-hint { font-size: 12.5px; color: #64748b; margin-bottom: 12px; }
    .bs-btn { padding: 7px 13px; border-radius: 8px; border: 1px solid #cbd5e1; background: #fff; color: #0f172a; font-size: 12.5px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; gap: 6px; }
    .bs-btn:hover:not(:disabled) { background: #f1f5f9; }
    .bs-btn:disabled { opacity: .55; cursor: not-allowed; }
    .bs-btn-primary { background: #0f766e; border-color: #0f766e; color: #fff; }
    .bs-btn-primary:hover:not(:disabled) { background: #0d5f59; }
    .bs-btn-danger { background: #fef2f2; border-color: #fecaca; color: #b91c1c; }
    .bs-btn-sm { padding: 5px 10px; font-size: 12px; }
    .bs-alert { padding: 10px 14px; border-radius: 9px; font-size: 13px; font-weight: 500; border: 1px solid #99f6e4; background: #f0fdfa; color: #0f766e; }
    .bs-alert.err { border-color: #fecaca; background: #fef2f2; color: #b91c1c; }
    .bs-table-wrap { overflow-x: auto; border: 1px solid #e2e8f0; border-radius: 10px; }
    table { width: 100%; border-collapse: collapse; font-size: 12.5px; }
    th, td { padding: 8px 10px; border-bottom: 1px solid #e2e8f0; text-align: left; vertical-align: middle; }
    th { background: #f8fafc; color: #475569; font-weight: 600; white-space: nowrap; font-size: 11.5px; }
    tr:last-child td { border-bottom: 0; }
    .bs-num { text-align: right; font-variant-numeric: tabular-nums; white-space: nowrap; }
    .bs-num.in { color: #15803d; font-weight: 600; }
    .bs-num.out { color: #dc2626; font-weight: 600; }
    .bs-input, .bs-select { padding: 6px 8px; border-radius: 7px; border: 1px solid #cbd5e1; background: #fff; color: #0f172a; font-size: 12.5px; }
    .bs-bank-badge { display: inline-flex; align-items: center; padding: 2px 8px; border-radius: 6px; font-size: 11.5px; font-weight: 700; background: #e0f2fe; color: #0369a1; white-space: nowrap; }
    .bs-bank-badge.warn { background: #fef3c7; color: #92400e; }
    .bs-conf { display: inline-block; padding: 2px 7px; border-radius: 999px; font-size: 10.5px; font-weight: 700; }
    .bs-conf.HIGH { background: #dcfce7; color: #166534; }
    .bs-conf.MEDIUM { background: #fef3c7; color: #92400e; }
    .bs-conf.LOW { background: #fee2e2; color: #991b1b; }
    .bs-path { font-family: ui-monospace, monospace; font-size: 11px; color: #0f766e; word-break: break-all; }
    .bs-warn-list { margin: 4px 0 0; padding-left: 16px; color: #b45309; font-size: 11px; }
    .bs-warn-list li.mismatch { color: #b91c1c; font-weight: 700; }
    .bs-toolbar { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
    .bs-stat { font-size: 11.5px; color: #64748b; }
    .bs-status-pill { display: inline-block; padding: 2px 8px; border-radius: 999px; font-size: 11px; font-weight: 600; white-space: nowrap; }
    .bs-status-pill.SAVED, .bs-status-pill.UPDATED { background: #dcfce7; color: #166534; }
    .bs-status-pill.ERROR { background: #fee2e2; color: #b91c1c; }
    .bs-status-pill.PENDING { background: #f1f5f9; color: #475569; }
    .bs-status-pill.UPLOADING { background: #e0f2fe; color: #0369a1; }
  `],
  template: `
    <div class="bs-shell">
      <!-- Thanh trạng thái đồng bộ PostgreSQL & Kho Drive đa máy -->
      <div class="bs-sync-bar">
        <div class="bs-sync-info">
          <strong style="color:#0f172a;">Bước 2 · Sao kê ngân hàng (MST {{ taxCode() }})</strong>
          @if (overview(); as ov) {
            <span class="bs-pill ok">DB: {{ ov.storageBackend === 'POSTGRES' ? 'PostgreSQL (bank.*)' : 'Local JSON' }}</span>
            <span>{{ ov.accountCount }} tài khoản · {{ ov.statementCount }} kỳ sao kê · <strong>{{ ov.transactionCount }}</strong> giao dịch</span>
          }
          @if (driveMeta(); as dm) {
            @if (dm.available) {
              <span class="bs-pill" [title]="'SHA-256: ' + (dm.sha256 || '')">
                Drive Sync v{{ (dm.revision || dm.sha256 || '').slice(0, 8) }}
              </span>
            } @else if (dm.driveLinked) {
              <span class="bs-pill warn">Chưa có gói đồng bộ trên Drive</span>
            }
          }
        </div>
        <div class="bs-toolbar">
          <button type="button" class="bs-btn" [disabled]="syncingDrive()" (click)="syncFromDrive(true)">
            <i class="fa-solid fa-cloud-arrow-down" aria-hidden="true"></i>
            {{ syncingDrive() ? 'Đang kiểm tra Drive…' : 'Kiểm tra & Đồng bộ từ Drive' }}
          </button>
          @if (canWrite()) {
            <button type="button" class="bs-btn" [disabled]="publishingSnapshot()" (click)="publishSnapshotNow()">
              <i class="fa-solid fa-cloud-arrow-up" aria-hidden="true"></i>
              {{ publishingSnapshot() ? 'Đang đẩy bản mới…' : 'Đẩy phiên bản lên Drive' }}
            </button>
          }
        </div>
      </div>

      @if (syncNotice()) {
        <div role="status" class="bs-alert">{{ syncNotice() }}</div>
      }

      <!-- Thẻ tổng hợp & đối chiếu số dư từng tài khoản ngân hàng (giống web cũ) -->
      @if (overview()?.accounts?.length) {
        <div class="bs-cards-grid">
          @for (acc of overview()!.accounts; track acc.accountId) {
            <div class="bs-acc-card">
              <div class="bs-acc-head">
                <div>
                  <div class="bs-acc-title">{{ acc.bankName }}</div>
                  <div class="bs-acc-sub">STK: {{ acc.accountNumber }} · TK {{ acc.glAccountCode }} · {{ acc.statementCount }} kỳ ({{ acc.transactionCount }} GD)</div>
                </div>
                <span class="bs-pill" [class.ok]="acc.isMatched" [class.warn]="!acc.isMatched">
                  {{ acc.isMatched ? '✓ KHỚP' : '! LỆCH ' + formatMoney(acc.difference) }}
                </span>
              </div>
              <div class="bs-acc-row">
                <span>Đầu kỳ:</span>
                <strong>{{ formatMoney(acc.openingBalance) }} đ</strong>
              </div>
              <div class="bs-acc-row in">
                <span>+ Thu trong kỳ (Có):</span>
                <strong>+{{ formatMoney(acc.totalIn) }} đ</strong>
              </div>
              <div class="bs-acc-row out">
                <span>- Chi trong kỳ (Nợ):</span>
                <strong>-{{ formatMoney(acc.totalOut) }} đ</strong>
              </div>
              <div class="bs-acc-row calc">
                <span>Cuối kỳ tính ra:</span>
                <strong>{{ formatMoney(acc.calculatedClosingBalance) }} đ</strong>
              </div>
              <div class="bs-acc-row">
                <span>Sao kê thực tế:</span>
                <strong>{{ formatMoney(acc.statementClosingBalance) }} đ</strong>
              </div>
            </div>
          }
        </div>
      }

      <!-- 3 Tab con của Bước 2 -->
      <div class="bs-subtabs">
        <button type="button" class="bs-subtab" [class.active]="activeTab() === 'IMPORT'" (click)="activeTab.set('IMPORT')">
          1. Nhập sao kê (Excel → PostgreSQL &amp; Drive)
        </button>
        <button type="button" class="bs-subtab" [class.active]="activeTab() === 'LEDGER'" (click)="openLedgerTab()">
          2. Sổ chi tiết giao dịch ngân hàng ({{ overview()?.transactionCount || 0 }})
        </button>
        <button type="button" class="bs-subtab" [class.active]="activeTab() === 'FILES'" (click)="activeTab.set('FILES')">
          3. Tệp sao kê gốc trên Kho Drive ({{ records().length }})
        </button>
      </div>

      <!-- TAB 1: IMPORT EXCEL -> POSTGRESQL + DRIVE FILE + DRIVE SNAPSHOT -->
      @if (activeTab() === 'IMPORT') {
        <section class="bs-card">
          <div class="bs-head">
            <div>
              <h3>Tải sao kê ngân hàng → Bóc tách vào PostgreSQL → Đẩy phiên bản mới lên Drive</h3>
              <p class="bs-sub">
                Tự động nhận diện ngân hàng, bóc tách từng dòng giao dịch (Nợ/Có/Số dư/Phí/VAT), lưu vào DB <code>bank.*</code>, lưu tệp chuẩn vào Kho Drive và cập nhật gói đồng bộ để các máy khác tự nhận bản mới.
              </p>
            </div>
            <span class="bs-rule-pill">
              Bước 2 - Tải sao kê ngân hàng / Năm YYYY / &lt;MM&gt;_&lt;MST&gt;_SaoKe_&lt;NH&gt;_&lt;STK&gt;_&lt;YYYYMM&gt;.xlsx
            </span>
          </div>

          @if (canWrite()) {
            <div class="bs-dropzone"
                 [class.dragging]="isDragging()"
                 (dragover)="onDragOver($event)"
                 (dragleave)="isDragging.set(false)"
                 (drop)="onDrop($event)"
                 (click)="fileInput.click()">
              <div class="bs-dropzone-title">
                Kéo &amp; thả 1 hoặc nhiều tệp sao kê ngân hàng vào đây (Excel .xlsx, .xls, .csv, .pdf)
              </div>
              <div class="bs-dropzone-hint">
                Chọn cùng lúc nhiều tháng (VD: T01..T10.2026) để hệ thống tự nhận diện ngân hàng, nạp chi tiết giao dịch vào PostgreSQL và đẩy phiên bản mới lên Drive.
              </div>
              <button type="button" class="bs-btn bs-btn-primary" [disabled]="inspecting() || uploading()" (click)="$event.stopPropagation(); fileInput.click()">
                <i class="fa-solid fa-file-arrow-up" aria-hidden="true"></i>
                {{ inspecting() ? 'Đang phân tích tệp sao kê…' : 'Chọn tệp sao kê ngân hàng' }}
              </button>
              <input #fileInput type="file" multiple accept=".xlsx,.xlsm,.xls,.csv,.pdf" hidden (change)="onFilesSelected($event)" />
            </div>
          } @else {
            <div class="bs-alert">
              Tài khoản của bạn đang có quyền <strong>Chỉ xem / đồng bộ</strong> sao kê ngân hàng trên MST {{ taxCode() }}.
            </div>
          }

          @if (statusMessage()) {
            <div role="status" class="bs-alert" [class.err]="statusError()" style="margin-top:12px;">
              {{ statusMessage() }}
            </div>
          }

          @if (staged().length > 0) {
            <div style="margin-top:16px;">
              <div class="bs-head" style="margin-bottom:10px;">
                <div>
                  <strong style="font-size:14px;">Xem trước &amp; xác nhận phân loại ({{ staged().length }} tệp)</strong>
                  <div class="bs-stat">Chỉnh Ngân hàng, Số TK hoặc Kỳ nếu cần; bấm Lưu để vừa ghi DB PostgreSQL, vừa lưu tệp chuẩn &amp; đẩy bản đồng bộ lên Drive.</div>
                </div>
                <div class="bs-toolbar">
                  <button type="button" class="bs-btn" [disabled]="uploading()" (click)="clearStaged()">Xóa danh sách chờ</button>
                  <button type="button" class="bs-btn bs-btn-primary" [disabled]="uploading() || !hasPendingStaged()" (click)="uploadAllStaged()">
                    <i class="fa-solid fa-cloud-arrow-up" aria-hidden="true"></i>
                    {{ uploading() ? 'Đang xử lý & lưu PostgreSQL + Drive…' : 'Lưu vào PostgreSQL & Đẩy lên Drive' }}
                  </button>
                </div>
              </div>

              <div class="bs-table-wrap">
                <table>
                  <thead>
                    <tr>
                      <th>Tệp gốc &amp; Thống kê bóc tách</th>
                      <th>Ngân hàng</th>
                      <th>Số tài khoản</th>
                      <th>Kỳ sao kê</th>
                      <th>Đường dẫn chuẩn trên Drive</th>
                      <th>Trạng thái</th>
                      <th></th>
                    </tr>
                  </thead>
                  <tbody>
                    @for (item of staged(); track item.id) {
                      <tr>
                        <td>
                          <div style="font-weight:600;color:#0f172a;">{{ item.inspect.originalFileName }}</div>
                          <div class="bs-stat">
                            {{ formatBytes(item.inspect.sizeBytes) }}
                            @if (item.inspect.transactionCount > 0) {
                              · <strong>{{ item.inspect.transactionCount }} GD</strong>
                              · Nợ: {{ formatMoney(item.inspect.totalDebit) }}
                              · Có: {{ formatMoney(item.inspect.totalCredit) }}
                            }
                          </div>
                          @if (item.inspect.warnings.length > 0) {
                            <ul class="bs-warn-list">
                              @for (w of item.inspect.warnings; track w) {
                                <li [class.mismatch]="item.inspect.taxCodeMismatch && w.includes('MST')">{{ w }}</li>
                              }
                            </ul>
                          }
                        </td>
                        <td>
                          <div style="display:flex;flex-direction:column;gap:4px;">
                            <select class="bs-select" [(ngModel)]="item.bankCode" [disabled]="uploading()">
                              @for (b of catalog(); track b.code) {
                                <option [value]="b.code">{{ b.code }} — {{ b.shortName }}</option>
                              }
                            </select>
                            <span class="bs-conf" [ngClass]="item.inspect.confidence">
                              Độ tin cậy: {{ confidenceLabel(item.inspect.confidence) }}
                            </span>
                          </div>
                        </td>
                        <td>
                          <input type="text" class="bs-input" style="width:125px;" placeholder="Số TK..." [(ngModel)]="item.accountNumber" [disabled]="uploading()" />
                        </td>
                        <td style="white-space:nowrap;">
                          <select class="bs-select" [(ngModel)]="item.month" [disabled]="uploading()" aria-label="Tháng">
                            @for (m of months; track m) {
                              <option [ngValue]="m">T{{ m < 10 ? '0' + m : m }}</option>
                            }
                          </select>
                          <input type="number" class="bs-input" style="width:72px;margin-left:4px;" min="2000" max="2100" [(ngModel)]="item.year" [disabled]="uploading()" aria-label="Năm" />
                        </td>
                        <td>
                          <div class="bs-path">{{ previewDrivePath(item) }}</div>
                        </td>
                        <td>
                          <span class="bs-status-pill" [ngClass]="item.uploadStatus">
                            {{ uploadStatusLabel(item) }}
                          </span>
                        </td>
                        <td style="text-align:right;">
                          <button type="button" class="bs-btn bs-btn-sm bs-btn-danger" [disabled]="uploading()" (click)="removeStaged(item.id)">Bỏ</button>
                        </td>
                      </tr>
                    }
                  </tbody>
                </table>
              </div>
            </div>
          }
        </section>
      }

      <!-- TAB 2: SỔ CHI TIẾT GIAO DỊCH NGÂN HÀNG TRONG POSTGRESQL -->
      @if (activeTab() === 'LEDGER') {
        <section class="bs-card">
          <div class="bs-head">
            <div>
              <h3>Sổ chi tiết giao dịch sao kê ({{ transactions().length }} dòng)</h3>
              <p class="bs-sub">Dữ liệu đã chuẩn hóa trong bảng <code>bank.bank_transactions</code> (PostgreSQL &amp; đồng bộ PGlite qua Drive)</p>
            </div>
            <div class="bs-toolbar">
              <select class="bs-select" [ngModel]="txAccount()" (ngModelChange)="txAccount.set($event); loadTransactions()">
                <option value="">Tất cả STK</option>
                @for (acc of overview()?.accounts || []; track acc.accountId) {
                  <option [value]="acc.accountNumber">{{ acc.bankCode }} · {{ acc.accountNumber }}</option>
                }
              </select>
              <select class="bs-select" [ngModel]="txMonth()" (ngModelChange)="txMonth.set($event); loadTransactions()">
                <option value="">Tất cả tháng</option>
                @for (m of months; track m) {
                  <option [value]="m">Tháng {{ m < 10 ? '0' + m : m }}</option>
                }
              </select>
              <input type="text" class="bs-input" placeholder="Tìm nội dung, đối tác, bút toán..." [ngModel]="txSearch()" (ngModelChange)="txSearch.set($event)" (keyup.enter)="loadTransactions()" />
              <button type="button" class="bs-btn bs-btn-primary" [disabled]="loadingTx()" (click)="loadTransactions()">Lọc</button>
            </div>
          </div>

          @if (loadingTx()) {
            <div style="padding:20px;text-align:center;color:#64748b;">Đang tải chi tiết giao dịch…</div>
          } @else if (transactions().length === 0) {
            <div style="padding:22px;text-align:center;color:#64748b;background:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;">
              Chưa có dòng giao dịch nào trong DB cho MST {{ taxCode() }}. Hãy nhập sao kê Excel ở tab 1 hoặc bấm "Kiểm tra &amp; Đồng bộ từ Drive".
            </div>
          } @else {
            <div class="bs-table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>Ngày GD</th>
                    <th>STK</th>
                    <th>Số bút toán</th>
                    <th class="bs-num">Phát sinh Nợ (Chi)</th>
                    <th class="bs-num">Phát sinh Có (Thu)</th>
                    <th class="bs-num">Số dư</th>
                    <th>Đối tác</th>
                    <th>Nội dung giao dịch</th>
                  </tr>
                </thead>
                <tbody>
                  @for (t of transactions(); track t.id) {
                    <tr>
                      <td style="white-space:nowrap;">{{ t.txDate | date:'dd/MM/yyyy HH:mm' }}</td>
                      <td style="font-family:ui-monospace,monospace;">{{ t.accountNumber }}</td>
                      <td style="font-family:ui-monospace,monospace;color:#475569;">{{ t.refNo || '—' }}</td>
                      <td class="bs-num out">{{ t.debitAmount > 0 ? formatMoney(t.debitAmount) : '' }}</td>
                      <td class="bs-num in">{{ t.creditAmount > 0 ? formatMoney(t.creditAmount) : '' }}</td>
                      <td class="bs-num">{{ t.runningBalance != null ? formatMoney(t.runningBalance) : '—' }}</td>
                      <td style="max-width:200px;">{{ t.counterpartyName || '—' }}</td>
                      <td style="max-width:360px;word-break:break-word;">{{ t.description }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        </section>
      }

      <!-- TAB 3: DANH SÁCH TỆP SAO KÊ CHUẨN TRÊN GOOGLE DRIVE -->
      @if (activeTab() === 'FILES') {
        <section class="bs-card">
          <div class="bs-head">
            <div>
              <h3>Danh sách tệp sao kê đã lưu trên Google Drive ({{ filteredRecords().length }})</h3>
              <p class="bs-sub">Tự động phân loại theo Ngân hàng, Số tài khoản và thư mục Năm YYYY</p>
            </div>
            <div class="bs-toolbar">
              <select class="bs-select" [ngModel]="filterYear()" (ngModelChange)="filterYear.set($event)">
                <option value="ALL">Tất cả năm</option>
                @for (y of availableYears(); track y) {
                  <option [value]="y">Năm {{ y }}</option>
                }
              </select>
              <select class="bs-select" [ngModel]="filterBank()" (ngModelChange)="filterBank.set($event)">
                <option value="ALL">Tất cả ngân hàng</option>
                @for (b of availableBanks(); track b) {
                  <option [value]="b">{{ b }}</option>
                }
              </select>
              <input type="text" class="bs-input" placeholder="Tìm tên file, số TK..." [ngModel]="searchQuery()" (ngModelChange)="searchQuery.set($event)" />
              <button type="button" class="bs-btn" [disabled]="loadingList()" (click)="loadRecords()">Làm mới</button>
            </div>
          </div>

          @if (loadingList()) {
            <div style="padding:20px;text-align:center;color:#64748b;">Đang tải danh sách tệp…</div>
          } @else if (filteredRecords().length === 0) {
            <div style="padding:22px;text-align:center;color:#64748b;background:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;">
              Chưa có tệp sao kê ngân hàng nào trên Kho Drive cho MST {{ taxCode() }}.
            </div>
          } @else {
            <div class="bs-table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>Kỳ</th>
                    <th>Ngân hàng</th>
                    <th>Số TK</th>
                    <th>Tên tệp chuẩn trên Drive</th>
                    <th>Thư mục Drive</th>
                    <th>Dung lượng</th>
                    <th>Người tải</th>
                    <th>Thời gian</th>
                    <th style="text-align:right;">Thao tác</th>
                  </tr>
                </thead>
                <tbody>
                  @for (rec of filteredRecords(); track rec.id) {
                    <tr>
                      <td style="font-weight:700;white-space:nowrap;">
                        {{ rec.month && rec.year ? ('T' + (rec.month < 10 ? '0' + rec.month : rec.month) + '/' + rec.year) : '—' }}
                      </td>
                      <td>
                        <span class="bs-bank-badge" [class.warn]="rec.bankCode === 'KHAC'">
                          {{ rec.bankCode }} · {{ rec.bankName }}
                        </span>
                      </td>
                      <td style="font-family:ui-monospace,monospace;">{{ rec.accountNumber || '—' }}</td>
                      <td style="font-weight:600;word-break:break-all;">{{ rec.fileName }}</td>
                      <td class="bs-stat">{{ rec.year ? ('Bước 2 - Tải sao kê ngân hàng / Năm ' + rec.year) : 'Bước 2 - Tải sao kê ngân hàng' }}</td>
                      <td style="white-space:nowrap;color:#475569;">{{ formatBytes(rec.bytes) }}</td>
                      <td style="color:#64748b;">{{ rec.uploadedBy || '—' }}</td>
                      <td style="white-space:nowrap;color:#64748b;">{{ rec.created | date:'dd/MM/yyyy HH:mm' }}</td>
                      <td style="text-align:right;white-space:nowrap;">
                        <button type="button" class="bs-btn bs-btn-sm" (click)="download(rec)">Tải xuống</button>
                      </td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        </section>
      }
    </div>
  `
})
export class BankStatementsPanelComponent {
  readonly taxCode = input.required<string>();
  readonly canWrite = input<boolean>(false);

  private readonly http = inject(HttpClient);
  private readonly pgliteVault = inject(PgliteVaultService);

  readonly months = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
  readonly activeTab = signal<'IMPORT' | 'LEDGER' | 'FILES'>('IMPORT');
  readonly catalog = signal<BankCatalogItem[]>([]);
  readonly staged = signal<StagedBankFile[]>([]);
  readonly records = signal<BankStatementRecord[]>([]);
  readonly overview = signal<BankOverviewDto | null>(null);
  readonly transactions = signal<BankTransactionRow[]>([]);
  readonly driveMeta = signal<DrivePgliteSnapshotMeta | null>(null);

  readonly inspecting = signal(false);
  readonly uploading = signal(false);
  readonly loadingList = signal(false);
  readonly loadingTx = signal(false);
  readonly syncingDrive = signal(false);
  readonly publishingSnapshot = signal(false);
  readonly isDragging = signal(false);

  readonly statusMessage = signal('');
  readonly statusError = signal(false);
  readonly syncNotice = signal('');

  readonly filterYear = signal<string>('ALL');
  readonly filterBank = signal<string>('ALL');
  readonly searchQuery = signal<string>('');

  readonly txAccount = signal<string>('');
  readonly txMonth = signal<string>('');
  readonly txSearch = signal<string>('');

  readonly availableYears = computed(() => {
    const years = new Set<string>();
    for (const r of this.records()) {
      if (r.year) years.add(String(r.year));
    }
    return Array.from(years).sort((a, b) => Number(b) - Number(a));
  });

  readonly availableBanks = computed(() => {
    const banks = new Set<string>();
    for (const r of this.records()) {
      if (r.bankCode) banks.add(r.bankCode);
    }
    return Array.from(banks).sort();
  });

  readonly filteredRecords = computed(() => {
    const fy = this.filterYear();
    const fb = this.filterBank();
    const q = this.searchQuery().trim().toLowerCase();
    return this.records().filter(r => {
      if (fy !== 'ALL' && String(r.year ?? '') !== fy) return false;
      if (fb !== 'ALL' && r.bankCode !== fb) return false;
      if (q && !r.fileName.toLowerCase().includes(q) && !(r.accountNumber ?? '').toLowerCase().includes(q)) return false;
      return true;
    });
  });

  constructor() {
    void this.loadCatalog();
    effect(() => {
      const code = this.taxCode();
      if (code) {
        this.staged.set([]);
        this.statusMessage.set('');
        this.statusError.set(false);
        this.syncNotice.set('');
        void this.loadOverview();
        void this.loadRecords();
        void this.syncFromDrive(false);
      }
    });
  }

  private baseUrl(): string {
    return `${apiBaseUrl()}/bank/${encodeURIComponent(this.taxCode())}/statements`;
  }

  private async loadCatalog(): Promise<void> {
    try {
      const list = await firstValueFrom(this.http.get<BankCatalogItem[]>(`${apiBaseUrl()}/bank/catalog`));
      this.catalog.set(list);
    } catch {
      this.catalog.set([
        { code: 'MB', name: 'Ngân hàng TMCP Quân Đội (MB)', shortName: 'MB Bank' },
        { code: 'VCB', name: 'Vietcombank', shortName: 'Vietcombank' },
        { code: 'TCB', name: 'Techcombank', shortName: 'Techcombank' },
        { code: 'BIDV', name: 'BIDV', shortName: 'BIDV' },
        { code: 'CTG', name: 'VietinBank', shortName: 'VietinBank' },
        { code: 'ACB', name: 'ACB', shortName: 'ACB' },
        { code: 'VPB', name: 'VPBank', shortName: 'VPBank' },
        { code: 'KHAC', name: 'Ngân hàng khác', shortName: 'Ngân hàng khác' }
      ]);
    }
  }

  async loadOverview(): Promise<void> {
    if (!this.taxCode()) return;
    try {
      const ov = await firstValueFrom(this.http.get<BankOverviewDto>(`${this.baseUrl()}/overview`));
      this.overview.set(ov);
    } catch {
      this.overview.set(null);
    }
  }

  async loadRecords(): Promise<void> {
    if (!this.taxCode()) return;
    this.loadingList.set(true);
    try {
      const list = await firstValueFrom(this.http.get<BankStatementRecord[]>(this.baseUrl()));
      this.records.set(list);
    } catch {
      this.records.set([]);
    } finally {
      this.loadingList.set(false);
    }
  }

  openLedgerTab(): void {
    this.activeTab.set('LEDGER');
    void this.loadTransactions();
  }

  async loadTransactions(): Promise<void> {
    if (!this.taxCode()) return;
    this.loadingTx.set(true);
    try {
      const params: Record<string, string> = { limit: '500' };
      if (this.txAccount()) params['accountNumber'] = this.txAccount();
      if (this.txMonth()) params['month'] = this.txMonth();
      if (this.txSearch().trim()) params['search'] = this.txSearch().trim();
      const rows = await firstValueFrom(
        this.http.get<BankTransactionRow[]>(`${this.baseUrl()}/transactions`, { params })
      );
      this.transactions.set(rows);
    } catch {
      this.transactions.set([]);
    } finally {
      this.loadingTx.set(false);
    }
  }

  async syncFromDrive(forceRefresh: boolean): Promise<void> {
    if (!this.taxCode() || this.syncingDrive()) return;
    this.syncingDrive.set(true);
    try {
      const res = await this.pgliteVault.checkAndSyncBankFromDrive(this.taxCode(), forceRefresh);
      if (res.meta) this.driveMeta.set(res.meta);
      if (res.synced) {
        this.syncNotice.set(
          `Phát hiện phiên bản dữ liệu mới trên Kho Drive — đã tự động đồng bộ ${res.importedCount} bản ghi về PGlite máy này.`
        );
        await this.loadOverview();
        if (this.activeTab() === 'LEDGER') await this.loadTransactions();
      } else if (forceRefresh) {
        this.syncNotice.set('Dữ liệu trên máy này đã khớp phiên bản mới nhất trên Kho Google Drive.');
      }
    } catch {
      if (forceRefresh) {
        this.syncNotice.set('Không kiểm tra được gói đồng bộ trên Kho Drive lúc này.');
      }
    } finally {
      this.syncingDrive.set(false);
    }
  }

  async publishSnapshotNow(): Promise<void> {
    if (!this.taxCode() || this.publishingSnapshot()) return;
    this.publishingSnapshot.set(true);
    try {
      const res = await firstValueFrom(
        this.http.post<{ uploaded: boolean; duplicate: boolean; meta: DrivePgliteSnapshotMeta }>(
          `${this.baseUrl()}/publish-snapshot`,
          {}
        )
      );
      if (res?.meta) this.driveMeta.set(res.meta);
      this.syncNotice.set(
        res.duplicate
          ? 'Gói đồng bộ trên Drive đã là bản mới nhất (SHA-256 trùng khớp).'
          : `Đã đẩy phiên bản dữ liệu mới (v${(res.meta?.revision || '').slice(0, 8)}) lên Kho Drive để các máy khác tự đồng bộ.`
      );
    } catch (e: any) {
      this.statusError.set(true);
      this.statusMessage.set(e?.error?.message || 'Không đẩy được gói đồng bộ lên Drive.');
    } finally {
      this.publishingSnapshot.set(false);
    }
  }

  onDragOver(ev: DragEvent): void {
    ev.preventDefault();
    if (!this.inspecting() && !this.uploading()) this.isDragging.set(true);
  }

  onDrop(ev: DragEvent): void {
    ev.preventDefault();
    this.isDragging.set(false);
    const files = ev.dataTransfer?.files;
    if (files && files.length > 0) void this.inspectFiles(Array.from(files));
  }

  onFilesSelected(ev: Event): void {
    const input = ev.target as HTMLInputElement;
    const files = input.files ? Array.from(input.files) : [];
    input.value = '';
    if (files.length > 0) void this.inspectFiles(files);
  }

  async inspectFiles(files: File[]): Promise<void> {
    if (!files.length || this.inspecting() || this.uploading()) return;
    this.inspecting.set(true);
    this.statusError.set(false);
    this.statusMessage.set(`Đang đọc và nhận diện ngân hàng cho ${files.length} tệp sao kê…`);

    const form = new FormData();
    for (const f of files) form.append('files', f);

    try {
      const results = await firstValueFrom(
        this.http.post<BankStatementInspectResult[]>(`${this.baseUrl()}/inspect`, form)
      );
      const newItems: StagedBankFile[] = results.map((res, idx) => ({
        id: `${Date.now()}_${idx}_${Math.random().toString(36).slice(2, 7)}`,
        file: files[idx],
        inspect: res,
        bankCode: res.bankCode || 'KHAC',
        accountNumber: res.accountNumber || '',
        year: res.year,
        month: res.month,
        uploadStatus: 'PENDING'
      }));
      this.staged.update(prev => [...prev, ...newItems]);
      this.statusMessage.set(
        `Đã nhận diện xong ${newItems.length} tệp sao kê. Bấm "Lưu vào PostgreSQL & Đẩy lên Drive" để hoàn tất.`
      );
    } catch (e: any) {
      this.statusError.set(true);
      this.statusMessage.set(e?.error?.message || 'Không phân tích được tệp sao kê.');
    } finally {
      this.inspecting.set(false);
    }
  }

  hasPendingStaged(): boolean {
    return this.staged().some(x => x.uploadStatus === 'PENDING' || x.uploadStatus === 'ERROR');
  }

  removeStaged(id: string): void {
    this.staged.update(list => list.filter(x => x.id !== id));
  }

  clearStaged(): void {
    this.staged.set([]);
    this.statusMessage.set('');
    this.statusError.set(false);
  }

  previewDrivePath(item: StagedBankFile): string {
    const mst = (this.taxCode() || '').replace(/[^0-9A-Za-z-]/g, '');
    const bank = (item.bankCode || 'KHAC').toUpperCase();
    const acc = (item.accountNumber || '').replace(/[^0-9A-Za-z]/g, '');
    const mm = String(Math.min(12, Math.max(1, Number(item.month) || 1))).padStart(2, '0');
    const yyyy = String(Number(item.year) || new Date().getFullYear()).padStart(4, '0');
    const dotIdx = item.inspect.originalFileName.lastIndexOf('.');
    const ext = dotIdx >= 0 ? item.inspect.originalFileName.slice(dotIdx).toLowerCase() : '.xlsx';
    const stdName = acc
      ? `${mm}_${mst}_SaoKe_${bank}_${acc}_${yyyy}${mm}${ext}`
      : `${mm}_${mst}_SaoKe_${bank}_${yyyy}${mm}${ext}`;
    return `Bước 2 - Tải sao kê ngân hàng / Năm ${yyyy} / ${stdName}`;
  }

  async uploadAllStaged(): Promise<void> {
    const pending = this.staged().filter(x => x.uploadStatus === 'PENDING' || x.uploadStatus === 'ERROR');
    if (!pending.length || this.uploading()) return;

    this.uploading.set(true);
    this.statusError.set(false);
    this.statusMessage.set(`Đang lưu ${pending.length} tệp sao kê vào PostgreSQL & Google Drive…`);
    this.staged.update(list =>
      list.map(x => (pending.some(p => p.id === x.id) ? { ...x, uploadStatus: 'UPLOADING' as const } : x))
    );

    const form = new FormData();
    const overrides = pending.map(p => ({
      originalFileName: p.inspect.originalFileName,
      bankCode: p.bankCode,
      accountNumber: p.accountNumber,
      year: Number(p.year),
      month: Number(p.month)
    }));
    for (const p of pending) form.append('files', p.file);
    form.append('overridesJson', JSON.stringify(overrides));

    try {
      const res = await firstValueFrom(
        this.http.post<BankStatementBatchUploadResult>(`${this.baseUrl()}/upload`, form)
      );

      this.staged.update(list =>
        list.map(item => {
          const idx = pending.findIndex(p => p.id === item.id);
          if (idx < 0 || idx >= res.items.length) return item;
          const out = res.items[idx];
          if (out.success) {
            return {
              ...item,
              uploadStatus: out.updatedExisting ? ('UPDATED' as const) : ('SAVED' as const),
              uploadMessage: `${out.transactionsSaved} GD`
            };
          }
          return {
            ...item,
            uploadStatus: 'ERROR' as const,
            uploadMessage: out.error || 'Lỗi'
          };
        })
      );

      const newCount = res.succeeded - res.updated;
      const snapNote = res.snapshotPublished
        ? ` · Đã cập nhật gói đồng bộ Drive (v${(res.snapshotRevision || '').slice(0, 8)}) để máy khác tự sync.`
        : res.snapshotWarning
          ? ` · ${res.snapshotWarning}`
          : '';
      this.statusError.set(res.failed > 0 && res.succeeded === 0);
      this.statusMessage.set(
        `Hoàn tất: ${res.succeeded}/${res.total} tệp (${newCount} mới, ${res.updated} cập nhật), đã ghi ${res.totalTransactionsSaved} giao dịch vào ${res.storageBackend}${snapNote}`
      );
      await Promise.all([this.loadOverview(), this.loadRecords()]);
      if (res.snapshotPublished) {
        void this.syncFromDrive(false);
      }
    } catch (e: any) {
      this.statusError.set(true);
      this.statusMessage.set(
        e?.error?.message || 'Không lưu được sao kê. Kiểm tra kết nối Kho Google Drive (>= 10 GB) và DB.'
      );
      this.staged.update(list =>
        list.map(x => (x.uploadStatus === 'UPLOADING' ? { ...x, uploadStatus: 'ERROR' as const, uploadMessage: 'Thất bại' } : x))
      );
    } finally {
      this.uploading.set(false);
    }
  }

  async download(rec: BankStatementRecord): Promise<void> {
    try {
      const blob = await firstValueFrom(
        this.http.get(`${this.baseUrl()}/${rec.id}/download`, { responseType: 'blob' })
      );
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = rec.fileName;
      a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 1000);
    } catch {
      this.statusError.set(true);
      this.statusMessage.set(`Không tải xuống được tệp "${rec.fileName}".`);
    }
  }

  confidenceLabel(c: string): string {
    if (c === 'HIGH') return 'Cao';
    if (c === 'MEDIUM') return 'Trung bình';
    return 'Cần kiểm tra';
  }

  uploadStatusLabel(item: StagedBankFile): string {
    if (item.uploadStatus === 'SAVED') return `✓ Đã lưu (${item.uploadMessage || 'OK'})`;
    if (item.uploadStatus === 'UPDATED') return `✓ Cập nhật (${item.uploadMessage || 'OK'})`;
    if (item.uploadStatus === 'UPLOADING') return 'Đang xử lý…';
    if (item.uploadStatus === 'ERROR') return item.uploadMessage || 'Lỗi';
    return 'Chờ lưu';
  }

  formatBytes(bytes: number): string {
    if (bytes < 1024) return `${bytes} B`;
    if (bytes < 1048576) return `${(bytes / 1024).toFixed(1)} KB`;
    return `${(bytes / 1048576).toFixed(2)} MB`;
  }

  formatMoney(val: number): string {
    return new Intl.NumberFormat('vi-VN').format(Math.round(val || 0));
  }
}
