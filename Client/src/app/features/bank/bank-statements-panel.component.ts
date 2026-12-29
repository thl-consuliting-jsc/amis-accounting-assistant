import { MonthTarget, MonthTargetStore, monthUnknown, periodSuffix } from '../../core/work/month-target';
import { ScreenHistory } from '../../core/work/screen-history';
import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../../core/api-base-url';
import { DraftStore } from '../../core/work/draft-store';
import { DrivePgliteSnapshotMeta, PgliteVaultService } from '../../core/storage/pglite-vault.service';
import { DriveUploadManagerService } from '../../core/storage/drive-upload-manager.service';
import { ActionColumn, DataGridComponent, DateColumn, LocalGrid, NumberColumn, PillColumn, TextColumn } from '../../shared/data-grid';
import { DocumentPreviewModalComponent, PreviewTarget } from '../drive/document-preview-modal.component';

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
  imports: [CommonModule, FormsModule, DataGridComponent, DocumentPreviewModalComponent],
  styles: [`
    :host { display: block; color: var(--ui-ink); font-family: 'Segoe UI', system-ui, -apple-system, sans-serif; padding-bottom: 88px; }
    .subtab-strip { display: flex; align-items: center; justify-content: space-between; flex-wrap: wrap; gap: 10px; padding: 14px 20px 8px; }
    .subtab-left { display: flex; align-items: center; flex-wrap: wrap; gap: 4px; background: #fff; border: 1px solid var(--ui-border); border-radius: 8px; padding: 3px; }
    .subtab-left button { height: 30px; padding: 0 13px; border-radius: 8px; border: 0; background: transparent; color: var(--ui-sub); font-size: 13px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; gap: 6px; transition: all .14s; }
    .subtab-left button:hover { color: var(--ui-ink); background: var(--ui-surface-2); }
    .subtab-left button.active { background: var(--ui-soft); color: var(--ui-primary); font-weight: 700; }
    .tab-count { background: var(--ui-surface-2); color: var(--ui-sub); padding: 1px 6px; border-radius: 999px; font-size: 12px; font-weight: 700; }
    .subtab-left button.active .tab-count { background: var(--ui-soft); color: var(--ui-primary); }
    .subtab-right { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; }
    .thl-btn { height: 34px; padding: 0 13px; border-radius: 8px; border: 1px solid var(--ui-border-strong); background: #fff; color: var(--ui-ink); font: inherit; font-size: 13px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; justify-content: center; gap: 6px; white-space: nowrap; transition: all .14s; }
    .thl-btn:hover:not(:disabled) { background: var(--ui-surface-2); border-color: #94a3b8; }
    .thl-btn:disabled { opacity: .55; cursor: not-allowed; }
    .thl-btn.primary { background: var(--ui-primary); border-color: var(--ui-primary); color: #fff; }
    .thl-btn.primary:hover:not(:disabled) { background: var(--ui-primary-dark); border-color: var(--ui-primary-dark); }
    .thl-btn.danger { background: var(--ui-danger-soft); border-color: var(--ui-danger-line); color: var(--ui-danger); }
    .thl-btn.danger:hover:not(:disabled) { background: var(--ui-danger-chip); }
    .thl-btn.sm { height: 29px; padding: 0 10px; font-size: 12px; border-radius: 8px; }
    .icon-action-btn { width: 30px; height: 30px; padding: 0; border-radius: 8px; border: 1px solid var(--ui-border-strong); background: #fff; color: var(--ui-sub); cursor: pointer; display: inline-flex; align-items: center; justify-content: center; transition: all .14s; }
    .icon-action-btn:hover { background: var(--ui-softer); border-color: var(--ui-line); color: var(--ui-primary); }

    .kpi-strip { display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 14px; padding: 8px 20px 14px; }
    .kpi-card { background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; padding: 14px 16px; display: flex; align-items: center; gap: 14px; box-shadow: 0 1px 2px rgba(15, 23, 42, .03); }
    .kpi-icon { width: 44px; height: 44px; border-radius: 12px; display: inline-grid; place-items: center; font-size: 18px; flex: 0 0 44px; }
    .kpi-icon.teal { background: var(--ui-soft); color: var(--ui-primary); }
    .kpi-icon.green { background: var(--ui-ok-chip); color: #16a34a; }
    .kpi-icon.amber { background: var(--ui-warn-chip); color: #d97706; }
    .kpi-icon.blue { background: var(--ui-info-soft); color: var(--ui-info); }
    .kpi-text { display: flex; flex-direction: column; gap: 2px; min-width: 0; }
    .kpi-text small { font-size: 12px; color: var(--ui-muted); font-weight: 500; }
    .kpi-text strong { font-size: 18px; font-weight: 800; color: var(--ui-ink); font-variant-numeric: tabular-nums; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }

    .panel-wrap { padding: 0 20px 14px; display: flex; flex-direction: column; gap: 14px; }
    .thl-alert { padding: 10px 14px; border-radius: 8px; font-size: 13px; font-weight: 600; border: 1px solid var(--ui-line); background: var(--ui-softer); color: var(--ui-primary); display: flex; align-items: center; justify-content: space-between; gap: 10px; }
    .thl-alert.err { border-color: var(--ui-danger-line); background: var(--ui-danger-soft); color: var(--ui-danger); }

    .acc-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 320px), 1fr)); gap: 14px; }
    .acc-card { background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; padding: 14px 16px; box-shadow: 0 1px 2px rgba(15, 23, 42, .03); }
    .acc-head { display: flex; align-items: flex-start; justify-content: space-between; gap: 10px; padding-bottom: 10px; margin-bottom: 10px; border-bottom: 1px solid var(--ui-surface-2); }
    .acc-title { font-size: 14px; font-weight: 700; color: var(--ui-ink); }
    .acc-sub { font-size: 12px; color: var(--ui-muted); margin-top: 2px; font-family: ui-monospace, Consolas, monospace; }
    .acc-rows { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 6px 18px; font-size: 13px; }
    .acc-metric { display: flex; justify-content: space-between; gap: 8px; color: var(--ui-sub); padding: 2px 0; }
    .acc-metric strong { color: var(--ui-ink); font-variant-numeric: tabular-nums; }
    .acc-metric.in strong { color: var(--ui-ok); }
    .acc-metric.out strong { color: var(--ui-danger); }
    .acc-metric.calc strong { color: var(--ui-info); }
    .pill { display: inline-flex; align-items: center; padding: 3px 9px; border-radius: 999px; font-size: 12px; font-weight: 700; background: var(--ui-surface-2); color: var(--ui-body); white-space: nowrap; }
    .pill.ok { background: var(--ui-ok-chip); color: var(--ui-ok); }
    .pill.warn { background: var(--ui-warn-chip); color: var(--ui-warn); }
    .pill.err { background: var(--ui-danger-chip); color: var(--ui-danger); }
    .pill.info { background: var(--ui-info-soft); color: var(--ui-info); }

    .surface-card { background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; overflow: hidden; box-shadow: 0 1px 2px rgba(15, 23, 42, .03); }
    .filter-bar { display: flex; align-items: flex-end; flex-wrap: wrap; gap: 10px; padding: 14px 16px; border-bottom: 1px solid var(--ui-border); background: #fff; }
    .filter-field { display: flex; flex-direction: column; gap: 4px; min-width: 140px; }
    .filter-field.grow { flex: 1 1 220px; }
    .filter-field label { font-size: 12px; font-weight: 600; color: var(--ui-sub); }
    .thl-input, .thl-select { height: 34px; padding: 0 10px; border-radius: 8px; border: 1px solid var(--ui-border-strong); background: #fff; color: var(--ui-ink); font: inherit; font-size: 13px; outline: none; box-sizing: border-box; }
    .thl-input:focus, .thl-select:focus { border-color: var(--ui-primary); box-shadow: 0 0 0 2px color-mix(in srgb, var(--ui-primary) 12%, transparent); }

    .dropzone { margin: 16px; border: 1.5px dashed var(--ui-border-strong); border-radius: 12px; padding: 26px 18px; text-align: center; background: var(--ui-surface); transition: all .15s; cursor: pointer; display: flex; flex-direction: column; align-items: center; gap: 10px; }
    .dropzone:hover, .dropzone.dragging { border-color: var(--ui-primary); background: var(--ui-softer); }
    .dropzone-icon { width: 44px; height: 44px; border-radius: 12px; background: var(--ui-soft); color: var(--ui-primary); display: inline-grid; place-items: center; font-size: 18px; }
    .dropzone-title { font-size: 14px; font-weight: 700; color: var(--ui-ink); }
    .dropzone-sub { font-size: 13px; color: var(--ui-muted); }

    .table-head-bar { display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; padding: 12px 16px; border-bottom: 1px solid var(--ui-border); background: #fff; }
    .table-head-bar strong { font-size: 14px; color: var(--ui-ink); }
    .table-wrap { overflow-x: auto; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    th, td { padding: 10px 12px; border-bottom: 1px solid var(--ui-surface-2); text-align: left; vertical-align: middle; }
    th { background: var(--ui-surface); color: var(--ui-sub); font-weight: 600; white-space: nowrap; font-size: 12px; }
    tbody tr:hover td { background: var(--ui-surface); }
    tbody tr:last-child td { border-bottom: 0; }
    .mono { font-family: ui-monospace, Consolas, monospace; font-size: 12px; }
    .path-text { font-family: ui-monospace, Consolas, monospace; font-size: 12px; color: var(--ui-primary); word-break: break-all; }
    .muted { font-size: 12px; color: var(--ui-muted); }
    .warn-list { margin: 4px 0 0; padding-left: 16px; color: var(--ui-warn); font-size: 12px; }
    .warn-list li.mismatch { color: var(--ui-danger); font-weight: 700; }
    .row-actions { display: inline-flex; align-items: center; gap: 6px; justify-content: flex-end; }
    .empty-state { padding: 32px 20px; text-align: center; color: var(--ui-muted); font-size: 13px; }


    @media (max-width: 1100px) { .kpi-strip { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
    @media (max-width: 640px) {
      .kpi-strip { gap: 8px; padding-left: 12px; padding-right: 12px; }
      .kpi-icon { display: none; }
      .kpi-text strong { font-size: 16px; white-space: normal; overflow-wrap: anywhere; }
      .panel-wrap, .subtab-strip { padding-left: 12px; padding-right: 12px; }
      .acc-rows { grid-template-columns: 1fr; }
    }
  `],
  template: `
    <!-- Thanh tab con + hành động đồng bộ (cùng form với Hóa đơn / Tờ khai) -->
    <div class="subtab-strip">
      <div class="subtab-left">
        <button type="button" [class.active]="activeTab() === 'FILES'" (click)="activeTab.set('FILES')">
          Tệp đã lưu <span class="tab-count">{{ records().length }}</span>
        </button>
        <button type="button" [class.active]="activeTab() === 'LEDGER'" (click)="openLedgerTab()">
          Sổ chi tiết giao dịch <span class="tab-count">{{ overview()?.transactionCount || 0 }}</span>
        </button>
        <button type="button" [class.active]="activeTab() === 'IMPORT'" (click)="activeTab.set('IMPORT')">
          Tải sao kê lên @if (staged().length > 0) { <span class="tab-count">{{ staged().length }}</span> }
        </button>
      </div>
      <div class="subtab-right">
        <button type="button" class="thl-btn" [disabled]="syncingDrive()" (click)="syncFromDrive(true)">
          <i class="fa-solid fa-cloud-arrow-down" aria-hidden="true"></i>
          {{ syncingDrive() ? 'Đang đồng bộ…' : 'Đồng bộ từ Drive' }}
        </button>
        @if (canWrite()) {
          <button type="button" class="thl-btn" [disabled]="publishingSnapshot()" (click)="publishSnapshotNow()">
            <i class="fa-solid fa-cloud-arrow-up" aria-hidden="true"></i>
            {{ publishingSnapshot() ? 'Đang đẩy…' : 'Đẩy lên Drive' }}
          </button>
          <button type="button" class="thl-btn primary" (click)="activeTab.set('IMPORT')">
            <i class="fa-solid fa-upload" aria-hidden="true"></i> Nhập sao kê
          </button>
        }
      </div>
    </div>

    <!-- 4 thẻ KPI tổng hợp (đồng bộ form Hóa đơn / Tờ khai) -->
    <div class="kpi-strip">
      <div class="kpi-card">
        <span class="kpi-icon teal"><i class="fa-solid fa-building-columns" aria-hidden="true"></i></span>
        <div class="kpi-text">
          <small>Tài khoản · Kỳ sao kê</small>
          <strong>{{ overview()?.accountCount || 0 }} TK · {{ overview()?.statementCount || records().length }} kỳ</strong>
        </div>
      </div>
      <div class="kpi-card">
        <span class="kpi-icon green"><i class="fa-solid fa-arrow-trend-up" aria-hidden="true"></i></span>
        <div class="kpi-text">
          <small>Tổng thu trong kỳ (Có)</small>
          <strong>+{{ formatMoney(overview()?.totalIn || 0) }} đ</strong>
        </div>
      </div>
      <div class="kpi-card">
        <span class="kpi-icon amber"><i class="fa-solid fa-arrow-trend-down" aria-hidden="true"></i></span>
        <div class="kpi-text">
          <small>Tổng chi trong kỳ (Nợ)</small>
          <strong>-{{ formatMoney(overview()?.totalOut || 0) }} đ</strong>
        </div>
      </div>
      <div class="kpi-card">
        <span class="kpi-icon blue"><i class="fa-solid fa-list-check" aria-hidden="true"></i></span>
        <div class="kpi-text">
          <small>Giao dịch đã bóc tách</small>
          <strong>{{ overview()?.transactionCount || 0 }} GD</strong>
        </div>
      </div>
    </div>

    <div class="panel-wrap">
      @if (syncNotice()) {
        <div role="status" class="thl-alert">
          <span>{{ syncNotice() }}</span>
          <button type="button" class="thl-btn sm" (click)="syncNotice.set('')">Đóng</button>
        </div>
      }
      @if (statusMessage()) {
        <div role="status" class="thl-alert" [class.err]="statusError()">
          <span>{{ statusMessage() }}</span>
          <button type="button" class="thl-btn sm" (click)="statusMessage.set('')">Đóng</button>
        </div>
      }

      <!-- Đối chiếu số dư từng tài khoản ngân hàng -->
      @if (overview()?.accounts?.length) {
        <div class="acc-grid">
          @for (acc of overview()!.accounts; track acc.accountId) {
            <div class="acc-card">
              <div class="acc-head">
                <div>
                  <div class="acc-title">{{ acc.bankName }}</div>
                  <div class="acc-sub">STK: {{ acc.accountNumber }} · TK {{ acc.glAccountCode }} · {{ acc.statementCount }} kỳ ({{ acc.transactionCount }} GD)</div>
                </div>
                <span class="pill" [class.ok]="acc.isMatched" [class.warn]="!acc.isMatched">
                  {{ acc.isMatched ? '✓ Khớp số dư' : 'Lệch ' + formatMoney(acc.difference) }}
                </span>
              </div>
              <div class="acc-rows">
                <div class="acc-metric"><span>Đầu kỳ</span><strong>{{ formatMoney(acc.openingBalance) }} đ</strong></div>
                <div class="acc-metric in"><span>Thu (Có)</span><strong>+{{ formatMoney(acc.totalIn) }} đ</strong></div>
                <div class="acc-metric out"><span>Chi (Nợ)</span><strong>-{{ formatMoney(acc.totalOut) }} đ</strong></div>
                <div class="acc-metric calc"><span>Cuối kỳ thực tế</span><strong>{{ formatMoney(acc.statementClosingBalance) }} đ</strong></div>
              </div>
            </div>
          }
        </div>
      }

      <!-- TAB: TỆP SAO KÊ ĐÃ LƯU -->
      @if (activeTab() === 'FILES') {
        <section class="surface-card">
          <div class="filter-bar">
            <div class="filter-field">
              <label>Năm</label>
              <select aria-label="Năm" class="thl-select" [ngModel]="filterYear()" (ngModelChange)="filterYear.set($event); fileGrid.reset()">
                <option value="ALL">Tất cả năm</option>
                @for (y of availableYears(); track y) {
                  <option [value]="y">Năm {{ y }}</option>
                }
              </select>
            </div>
            <div class="filter-field">
              <label>Ngân hàng</label>
              <select aria-label="Ngân hàng" class="thl-select" [ngModel]="filterBank()" (ngModelChange)="filterBank.set($event); fileGrid.reset()">
                <option value="ALL">Tất cả ngân hàng</option>
                @for (b of availableBanks(); track b) {
                  <option [value]="b">{{ b }}</option>
                }
              </select>
            </div>
            <div class="filter-field grow">
              <label>Tìm kiếm</label>
              <input aria-label="Tìm kiếm" type="text" class="thl-input" placeholder="Tìm tên tệp hoặc số tài khoản..." [ngModel]="searchQuery()" (ngModelChange)="searchQuery.set($event); fileGrid.reset()" />
            </div>
            <button type="button" class="thl-btn" [disabled]="loadingList()" (click)="loadRecords()">
              <i class="fa-solid fa-rotate-right" aria-hidden="true"></i> Làm mới
            </button>
          </div>

          <app-data-grid flat [grid]="fileGrid" [loading]="loadingList()" />
        </section>
      }

      <!-- TAB: SỔ CHI TIẾT GIAO DỊCH -->
      @if (activeTab() === 'LEDGER') {
        <section class="surface-card">
          <div class="filter-bar">
            <div class="filter-field">
              <label>Số tài khoản</label>
              <select aria-label="Số tài khoản" class="thl-select" [ngModel]="txAccount()" (ngModelChange)="txAccount.set($event); ledgerGrid.reset(); loadTransactions()">
                <option value="">Tất cả STK</option>
                @for (acc of overview()?.accounts || []; track acc.accountId) {
                  <option [value]="acc.accountNumber">{{ acc.bankCode }} · {{ acc.accountNumber }}</option>
                }
              </select>
            </div>
            <div class="filter-field">
              <label>Tháng</label>
              <select aria-label="Tháng" class="thl-select" [ngModel]="txMonth()" (ngModelChange)="txMonth.set($event); ledgerGrid.reset(); loadTransactions()">
                <option value="">Tất cả tháng</option>
                @for (m of months; track m) {
                  <option [value]="m">Tháng {{ m < 10 ? '0' + m : m }}</option>
                }
              </select>
            </div>
            <div class="filter-field grow">
              <label>Tìm kiếm</label>
              <input aria-label="Tìm kiếm" type="text" class="thl-input" placeholder="Nội dung giao dịch, đối tác, số bút toán..." [ngModel]="txSearch()" (ngModelChange)="txSearch.set($event)" (keyup.enter)="ledgerGrid.reset(); loadTransactions()" />
            </div>
            <button type="button" class="thl-btn primary" [disabled]="loadingTx()" (click)="ledgerGrid.reset(); loadTransactions()">
              <i class="fa-solid fa-magnifying-glass" aria-hidden="true"></i> Tìm kiếm
            </button>
          </div>

          <app-data-grid flat [grid]="ledgerGrid" [loading]="loadingTx()" />
        </section>
      }

      <!-- TAB: TẢI SAO KÊ LÊN -->
      @if (activeTab() === 'IMPORT') {
        <section class="surface-card">
          @if (wanted(); as w) {
            <div class="thl-alert" role="status"><span>Gửi sao kê tháng {{ w.month }}/{{ w.year }}. Tệp không ghi tháng sẽ được xếp vào tháng này, bạn xem lại trước khi lưu.</span></div>
          }
          @if (canWrite()) {
            <div class="dropzone"
                 [class.dragging]="isDragging()"
                 (dragover)="onDragOver($event)"
                 (dragleave)="isDragging.set(false)"
                 (drop)="onDrop($event)"
                 (click)="fileInput.click()">
              <span class="dropzone-icon"><i class="fa-solid fa-file-arrow-up" aria-hidden="true"></i></span>
              <div class="dropzone-title">Kéo thả hoặc chọn tệp sao kê ngân hàng</div>
              <div class="dropzone-sub">Hỗ trợ .xlsx, .xls, .csv, .pdf — tự nhận diện ngân hàng, số tài khoản, kỳ và đổi tên chuẩn</div>
              <button type="button" class="thl-btn primary" [disabled]="inspecting() || uploading()" (click)="$event.stopPropagation(); fileInput.click()">
                {{ inspecting() ? 'Đang phân tích…' : 'Chọn tệp từ máy tính' }}
              </button>
              <input #fileInput type="file" multiple accept=".xlsx,.xlsm,.xls,.csv,.pdf" hidden (change)="onFilesSelected($event)" />
            </div>
          } @else {
            <div class="empty-state">Tài khoản của bạn chỉ có quyền xem / tải xuống trên MST {{ taxCode() }}.</div>
          }

          @if (staged().length > 0) {
            <div class="table-head-bar">
              <strong>Danh sách chờ tải lên ({{ staged().length }} tệp)</strong>
              <div class="subtab-right">
                <button type="button" class="thl-btn" [disabled]="uploading()" (click)="clearStaged()">Xóa danh sách chờ</button>
                <button type="button" class="thl-btn primary" [disabled]="uploading() || !hasPendingStaged()" (click)="uploadAllStaged()">
                  <i class="fa-solid fa-cloud-arrow-up" aria-hidden="true"></i>
                  {{ uploading() ? 'Đang lưu…' : 'Lưu lên Drive & DB' }}
                </button>
              </div>
            </div>

            <div class="table-wrap">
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
                        <div style="font-weight:600;color:var(--ui-ink);">{{ item.inspect.originalFileName }}</div>
                        <div class="muted">
                          {{ formatBytes(item.inspect.sizeBytes) }}
                          @if (item.inspect.transactionCount > 0) {
                            · <strong>{{ item.inspect.transactionCount }} GD</strong>
                            · Nợ: {{ formatMoney(item.inspect.totalDebit) }}
                            · Có: {{ formatMoney(item.inspect.totalCredit) }}
                          }
                        </div>
                        @if (item.inspect.warnings.length > 0) {
                          <ul class="warn-list">
                            @for (w of item.inspect.warnings; track w) {
                              <li [class.mismatch]="item.inspect.taxCodeMismatch && w.includes('MST')">{{ w }}</li>
                            }
                          </ul>
                        }
                      </td>
                      <td>
                        <div style="display:flex;flex-direction:column;gap:4px;">
                          <select aria-label="Ngân hàng" class="thl-select" [(ngModel)]="item.bankCode" [disabled]="uploading()">
                            @for (b of catalog(); track b.code) {
                              <option [value]="b.code">{{ b.code }} — {{ b.shortName }}</option>
                            }
                          </select>
                          <span class="pill" [class.ok]="item.inspect.confidence === 'HIGH'" [class.warn]="item.inspect.confidence === 'MEDIUM'" [class.err]="item.inspect.confidence === 'LOW'">
                            Tin cậy: {{ confidenceLabel(item.inspect.confidence) }}
                          </span>
                        </div>
                      </td>
                      <td>
                        <input data-no-draft aria-label="Số TK" type="text" class="thl-input" style="width:130px;" placeholder="Số TK..." [(ngModel)]="item.accountNumber" [disabled]="uploading()" />
                      </td>
                      <td style="white-space:nowrap;">
                        <select class="thl-select" [(ngModel)]="item.month" [disabled]="uploading()" aria-label="Tháng">
                          @for (m of months; track m) {
                            <option [ngValue]="m">T{{ m < 10 ? '0' + m : m }}</option>
                          }
                        </select>
                        <input data-no-draft type="number" class="thl-input" style="width:74px;margin-left:4px;" min="2000" max="2100" [(ngModel)]="item.year" [disabled]="uploading()" aria-label="Năm" />
                      </td>
                      <td><div class="path-text">{{ previewDrivePath(item) }}</div></td>
                      <td>
                        <span class="pill" [class.ok]="item.uploadStatus === 'SAVED' || item.uploadStatus === 'UPDATED'" [class.err]="item.uploadStatus === 'ERROR'" [class.info]="item.uploadStatus === 'UPLOADING'">
                          {{ uploadStatusLabel(item) }}
                        </span>
                      </td>
                      <td style="text-align:right;">
                        <button type="button" class="thl-btn sm danger" [disabled]="uploading()" (click)="removeStaged(item.id)">Bỏ</button>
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

    <app-document-preview-modal [target]="previewTarget()" (closed)="previewTarget.set(null)" />
  `
})
export class BankStatementsPanelComponent {
  readonly taxCode = input.required<string>();
  readonly canWrite = input<boolean>(false);

  private readonly http = inject(HttpClient);
  private readonly uploadManager = inject(DriveUploadManagerService);
  private readonly pgliteVault = inject(PgliteVaultService);

  private readonly monthTargets = inject(MonthTargetStore);
  private readonly screens = inject(ScreenHistory);
  /** Tháng người dùng đang cần gửi, khi mở từ Màn hình tổng quan. */
  readonly wanted = signal<MonthTarget | null>(null);
  readonly months = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
  readonly activeTab = signal<'IMPORT' | 'LEDGER' | 'FILES'>('FILES');
  readonly catalog = signal<BankCatalogItem[]>([]);
  /** Tệp đã chọn nhưng chưa lưu, còn nguyên khi chuyển tab rồi quay lại. */
  private readonly drafts = inject(DraftStore);
  private readonly draft = computed(() => this.drafts.get(`BANK|${this.taxCode()}`, () => ({
    staged: signal<StagedBankFile[]>([]), inspecting: signal(false), uploading: signal(false),
    statusMessage: signal(''), statusError: signal(false)
  })));
  get staged() { return this.draft().staged; }
  get inspecting() { return this.draft().inspecting; }
  get uploading() { return this.draft().uploading; }
  get statusMessage() { return this.draft().statusMessage; }
  get statusError() { return this.draft().statusError; }
  readonly records = signal<BankStatementRecord[]>([]);
  readonly overview = signal<BankOverviewDto | null>(null);
  readonly transactions = signal<BankTransactionRow[]>([]);
  readonly driveMeta = signal<DrivePgliteSnapshotMeta | null>(null);

  readonly loadingList = signal(false);
  readonly loadingTx = signal(false);
  readonly syncingDrive = signal(false);
  readonly publishingSnapshot = signal(false);
  readonly isDragging = signal(false);

  readonly syncNotice = signal('');

  readonly filterYear = signal<string>('ALL');
  readonly filterBank = signal<string>('ALL');
  readonly searchQuery = signal<string>('');
  readonly previewTarget = signal<PreviewTarget | null>(null);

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

  readonly fileGrid = new LocalGrid<BankStatementRecord>({
    unit: 'tệp sao kê', empty: 'Chưa có tệp sao kê nào cho bộ lọc hiện tại.', id: x => x.id, rows: () => this.filteredRecords(),
    columns: [
      new TextColumn({ key: 'period', label: 'Kỳ', look: 'strong', value: x => x.month && x.year ? x.year * 100 + x.month : null,
        text: x => x.month && x.year ? `T${String(x.month).padStart(2, '0')}/${x.year}` : '—' }),
      new PillColumn({ key: 'bank', label: 'Ngân hàng', pill: x => ({ text: `${x.bankCode} · ${x.bankName}`, tone: x.bankCode === 'KHAC' ? 'warn' : 'info' }) }),
      new TextColumn({ key: 'account', label: 'Số TK', look: 'mono', value: x => x.accountNumber }),
      new TextColumn({ key: 'fileName', label: 'Tên tệp chuẩn trên Drive', look: 'strong', wrap: true, value: x => x.fileName }),
      new TextColumn({ key: 'folder', label: 'Thư mục Drive', look: 'muted', value: x => x.year ? 'Năm ' + x.year : null }),
      new NumberColumn({ key: 'bytes', label: 'Dung lượng', value: x => x.bytes, text: x => this.formatBytes(x.bytes) }),
      new TextColumn({ key: 'uploadedBy', label: 'Người tải', look: 'muted', maxWidth: 220, value: x => x.uploadedBy }),
      new DateColumn({ key: 'created', label: 'Thời gian', look: 'muted', time: true, value: x => x.created }),
      new ActionColumn({ key: 'open', label: 'Xem / Tải', align: 'right', actions: [
        { icon: 'fa-regular fa-eye', title: 'Xem trực tiếp', run: x => this.preview(x) },
        { icon: 'fa-solid fa-download', title: 'Tải xuống', run: x => this.download(x) }
      ] })
    ]
  });

  readonly ledgerGrid = new LocalGrid<BankTransactionRow>({
    unit: 'giao dịch', empty: 'Chưa có giao dịch nào phù hợp.', id: x => x.id, pageSize: 50, rows: () => this.transactions(),
    columns: [
      new DateColumn({ key: 'txDate', label: 'Ngày GD', time: true, value: x => x.txDate }),
      new TextColumn({ key: 'account', label: 'STK', look: 'mono', value: x => x.accountNumber }),
      new TextColumn({ key: 'refNo', label: 'Số bút toán', look: 'mono muted', value: x => x.refNo }),
      new NumberColumn({ key: 'debit', label: 'Phát sinh Nợ (Chi)', look: 'out', value: x => x.debitAmount || null, text: x => x.debitAmount > 0 ? this.formatMoney(x.debitAmount) : '' }),
      new NumberColumn({ key: 'credit', label: 'Phát sinh Có (Thu)', look: 'in', value: x => x.creditAmount || null, text: x => x.creditAmount > 0 ? this.formatMoney(x.creditAmount) : '' }),
      new NumberColumn({ key: 'balance', label: 'Số dư', value: x => x.runningBalance, text: x => x.runningBalance != null ? this.formatMoney(x.runningBalance) : '—' }),
      new TextColumn({ key: 'partner', label: 'Đối tác', wrap: true, maxWidth: 200, value: x => x.counterpartyName }),
      new TextColumn({ key: 'description', label: 'Nội dung giao dịch', wrap: true, maxWidth: 360, value: x => x.description })
    ]
  });

  private lastTaxCode = '';
  private lastReloadTick = 0;

  constructor() {
    void this.loadCatalog();
    effect(() => {
      const code = this.taxCode();
      if (code && code !== this.lastTaxCode) {
        this.lastTaxCode = code;
        untracked(() => {
          if (!this.inspecting() && !this.uploading()) {
            this.staged.update(list => list.filter(x => x.uploadStatus === 'PENDING' || x.uploadStatus === 'ERROR'));
            this.statusMessage.set('');
            this.statusError.set(false);
          }
          if (this.staged().length || this.inspecting()) this.activeTab.set('IMPORT');
          const target = this.monthTargets.take(code, 'BANK');
          const saved = this.screens.initial('BANK');
          if (!target && Object.keys(saved).length) this.setView(saved);
          this.wanted.set(target?.action === 'UPLOAD' ? target : null);
          if (target?.action === 'UPLOAD') this.activeTab.set('IMPORT');
          else if (target) {
            this.activeTab.set('FILES');
            this.searchQuery.set(periodSuffix(target));
          }
          this.syncNotice.set('');
          this.fileGrid.reset();
          this.ledgerGrid.reset();
          void this.loadOverview();
          void this.loadRecords();
          void this.syncFromDrive(false);
        });
      }
    });
    effect(() => {
      const done = this.uploadManager.lastCompleted();
      if (!done || done.tick === this.lastReloadTick) return;
      if (done.scope === 'BANK' && done.taxCode === this.taxCode()) {
        this.lastReloadTick = done.tick;
        untracked(() => {
          void Promise.all([this.loadOverview(), this.loadRecords()]);
          if (this.activeTab() === 'LEDGER') void this.loadTransactions();
        });
      }
    });
    this.screens.bind(s => s === 'BANK',
      () => ({
        tab: this.activeTab() === 'FILES' ? '' : this.activeTab(),
        nam: this.filterYear() === 'ALL' ? '' : this.filterYear(),
        thang: this.txMonth()
      }),
      v => this.setView(v));
  }

  private setView(v: Record<string, string>): void {
    this.filterYear.set(/^\d{4}$/.test(v['nam']) ? v['nam'] : 'ALL');
    this.txMonth.set(/^\d{1,2}$/.test(v['thang']) ? v['thang'] : '');
    this.fileGrid.reset();
    this.ledgerGrid.reset();
    if (v['tab'] === 'LEDGER') this.openLedgerTab();
    else this.activeTab.set(v['tab'] === 'IMPORT' ? 'IMPORT' : 'FILES');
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
          `Đã tự động đồng bộ ${res.importedCount} bản ghi mới từ Kho Google Drive về máy này.`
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
          ? 'Gói đồng bộ trên Drive đã là bản mới nhất.'
          : `Đã đẩy bản cập nhật mới lên Kho Drive để các máy khác tự đồng bộ.`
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
    const draft = this.draft();
    const wanted = this.wanted();
    draft.inspecting.set(true);
    draft.statusError.set(false);
    draft.statusMessage.set(`Đang nhận diện ${files.length} tệp sao kê…`);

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
        year: (monthUnknown(res.warnings) && wanted?.year) || res.year,
        month: (monthUnknown(res.warnings) && wanted?.month) || res.month,
        uploadStatus: 'PENDING'
      }));
      draft.staged.update(prev => [...prev, ...newItems]);
      draft.statusMessage.set(`Đã phân tích ${newItems.length} tệp sao kê. Bấm "Lưu lên Drive & DB" để hoàn tất.`);
    } catch (e: any) {
      draft.statusError.set(true);
      draft.statusMessage.set(e?.error?.message || 'Không phân tích được tệp sao kê.');
    } finally {
      draft.inspecting.set(false);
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

    const draft = this.draft();
    draft.uploading.set(true);
    draft.statusError.set(false);
    draft.statusMessage.set(`Đang lưu ${pending.length} tệp sao kê…`);
    draft.staged.update(list =>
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
      const handle = this.uploadManager.enqueuePost<BankStatementBatchUploadResult>(
        'BANK',
        this.taxCode(),
        `Sao kê ngân hàng (${pending.length} tệp)`,
        pending.length,
        `${this.baseUrl()}/upload`,
        form,
        out => {
          const nc = out.succeeded - out.updated;
          return {
            status: out.failed > 0 && out.succeeded === 0 ? 'ERROR' : (out.failed > 0 ? 'PARTIAL' : 'SUCCESS'),
            message: `Đã lưu ${out.succeeded}/${out.total} sao kê (${nc} mới, ${out.updated} cập nhật, ${out.totalTransactionsSaved} GD).`
          };
        }
      );
      const res = await handle.promise;

      draft.staged.update(list =>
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
      draft.statusError.set(res.failed > 0 && res.succeeded === 0);
      draft.statusMessage.set(
        `Đã lưu ${res.succeeded}/${res.total} tệp (${newCount} mới, ${res.updated} cập nhật), ghi ${res.totalTransactionsSaved} giao dịch.`
      );
      await Promise.all([this.loadOverview(), this.loadRecords()]);
      if (res.snapshotPublished) void this.syncFromDrive(false);
    } catch (e: any) {
      draft.statusError.set(true);
      draft.statusMessage.set(e?.error?.message || 'Không lưu được sao kê. Kiểm tra kết nối Kho Google Drive (>= 10 GB).');
      draft.staged.update(list =>
        list.map(x => (x.uploadStatus === 'UPLOADING' ? { ...x, uploadStatus: 'ERROR' as const, uploadMessage: 'Thất bại' } : x))
      );
    } finally {
      draft.uploading.set(false);
    }
  }

  preview(rec: BankStatementRecord): void {
    const base = `${this.baseUrl()}/${rec.id}`;
    this.previewTarget.set({
      fileName: rec.fileName,
      previewUrl: `${base}/preview`,
      inlineUrl: `${base}/download?inline=true`,
      downloadUrl: `${base}/download`
    });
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
