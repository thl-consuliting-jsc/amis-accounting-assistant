import { MonthTarget, MonthTargetStore } from '../../core/work/month-target';
import { ScreenHistory } from '../../core/work/screen-history';
import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, ElementRef, HostListener, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../../core/api-base-url';
import { DriveUploadManagerService } from '../../core/storage/drive-upload-manager.service';
import { httpErrorMessage } from '../../shared/http-error-message';
import { PaginationBarComponent } from '../../shared/pagination-bar.component';

interface Step5EntryDto {
  entryId: string;
  sourceType: string;
  sourceId: string;
  docDate: string;
  docNumber: string;
  description: string;
  partnerTaxCode: string;
  partnerName: string;
  partnerCode: string;
  partnerPendingAmis: boolean;
  projectCode: string;
  projectName: string;
  debitAccount: string;
  creditAccount: string;
  vatAccount: string;
  preTaxAmount: number;
  vatAmount: number;
  totalAmount: number;
  amisVoucherType: string;
  matchedRuleCode: string;
  matchOrigin: string;
  status: 'AUTO_MATCHED' | 'NEEDS_REVIEW' | 'MANUALLY_EDITED' | 'BLOCKED';
  reviewReason: string;
  updatedAtUtc: string;
  invoiceStatusCode: number;
  invoiceStatusText: string;
  declarationYear: string;
  declarationQuarter: string;
  relatedInvoiceRef: string;
  relatedInvoiceDate: string;
  isSharedVat: boolean;
  excludeFromAmis: boolean;
  vatRateText: string;
  costBucket: string;
  customerAnswer?: string;
  answeredBy?: string;
  answeredAtUtc?: string | null;
  confirmedBy?: string;
  currency?: string;
  exchangeRate?: number;
  originalTotal?: number;
}

interface Step5MissingInvoiceAlertDto {
  contractId: string;
  contractNo: string;
  direction: string;
  partnerTaxCode: string;
  partnerName: string;
  projectCode: string;
  stageName: string;
  docDate: string;
  expectedTotal: number;
  reason: string;
}

interface Gate2CheckItemDto {
  index: number;
  code: string;
  title: string;
  criteria: string;
  status: 'PASS' | 'WARNING' | 'BLOCKER';
  affectedCount: number;
  detail: string;
  affectedEntryIds: string[];
}

interface ProjectCostBreakdownDto {
  projectCode: string;
  projectName: string;
  revenue: number;
  material1541: number;
  labor1542: number;
  overhead1543: number;
  totalCost: number;
  costToRevenuePct: number;
}

interface Gate2ReportDto {
  passCount: number;
  warningCount: number;
  blockerCount: number;
  canSubmit: boolean;
  checks: Gate2CheckItemDto[];
  projectBreakdowns: ProjectCostBreakdownDto[];
  evaluatedAtUtc: string;
}

interface PeriodApprovalDto {
  status: 'DRAFT' | 'SUBMITTED' | 'APPROVED' | 'REJECTED';
  submittedBy?: string | null;
  submittedAtUtc?: string | null;
  reviewedBy?: string | null;
  reviewedAtUtc?: string | null;
  reviewNote?: string | null;
}

interface Step5SummaryDto {
  totalEntries: number;
  autoMatchedCount: number;
  needsReviewCount: number;
  manuallyEditedCount: number;
  blockedCount: number;
  missingInvoicesCount: number;
  totalPurchaseAmount: number;
  totalSoldAmount: number;
  totalBankIn: number;
  totalBankOut: number;
  sharedVatPoolAmount: number;
}

interface Step5PeriodSnapshotDto {
  companyTaxCode: string;
  month: number;
  year: number;
  periodKey: string;
  summary: Step5SummaryDto;
  entries: Step5EntryDto[];
  missingInvoices: Step5MissingInvoiceAlertDto[];
  generatedAtUtc?: string | null;
  gate2?: Gate2ReportDto | null;
  approval?: PeriodApprovalDto | null;
  notes?: string[] | null;
}

type PanelTab = 'B5' | 'GATE2' | 'GATE3' | 'STEP6';

@Component({
  standalone: true,
  selector: 'app-step5-panel',
  imports: [CommonModule, FormsModule, PaginationBarComponent],
  styles: [`
    :host { display: block; width: 100%; padding-bottom: 88px; }
    .s5-card { background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; padding: 16px 18px; margin-bottom: 14px; box-shadow: 0 1px 2px rgba(15,23,42,.04); }
    .s5-input, .s5-select { max-width: 100%; box-sizing: border-box; }
    @media (max-width: 640px) { .s5-card { padding: 12px 10px; } }
    .s5-head { display: flex; align-items: flex-start; justify-content: space-between; gap: 12px; flex-wrap: wrap; }
    .s5-head h3 { margin: 0; font-size: 16px; font-weight: 700; color: var(--ui-ink); }
    .s5-sub { margin: 4px 0 0; font-size: 13px; color: var(--ui-muted); }
    .s5-actions { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
    .s5-btn { padding: 8px 13px; border-radius: 8px; border: 1px solid var(--ui-border-strong); background: #fff; color: var(--ui-ink); font-size: 13px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; gap: 6px; transition: background .14s ease, border-color .14s ease, box-shadow .14s ease; }
    .s5-btn:hover:not(:disabled) { background: var(--ui-surface-2); border-color: #94a3b8; }
    .s5-btn:focus-visible { outline: none; border-color: var(--ui-primary); box-shadow: 0 0 0 2px color-mix(in srgb, var(--ui-primary) 18%, transparent); }
    .s5-btn.open { border-color: var(--ui-primary); background: var(--ui-softer); color: var(--ui-primary); box-shadow: 0 0 0 2px color-mix(in srgb, var(--ui-primary) 14%, transparent); }
    .s5-btn:disabled { opacity: .55; cursor: not-allowed; }
    .s5-btn-primary { background: var(--ui-primary); border-color: var(--ui-primary); color: #fff; }
    .s5-btn-primary:hover:not(:disabled) { background: var(--ui-primary-dark); }
    .s5-btn-danger { background: var(--ui-danger-soft); border-color: var(--ui-danger-line); color: var(--ui-danger); }
    .s5-btn-ok { background: var(--ui-soft); border-color: var(--ui-line); color: var(--ui-primary-dark); }
    .s5-btn-ok:hover:not(:disabled) { background: var(--ui-line); border-color: var(--ui-primary); }
    .s5-btn-sm { padding: 5px 10px; font-size: 12px; }
    .s5-input, .s5-select, .s5-textarea { padding: 7px 10px; border-radius: 8px; border: 1px solid var(--ui-border-strong); background: #fff; color: var(--ui-ink); font-size: 13px; }
    .s5-textarea { width: 100%; min-height: 70px; resize: vertical; }
    .s5-tabs { display: flex; gap: 6px; flex-wrap: wrap; margin-bottom: 12px; }
    .s5-tab { padding: 8px 13px; border-radius: 8px; border: 1px solid var(--ui-border); background: var(--ui-surface); color: var(--ui-sub); font-size: 13px; font-weight: 600; cursor: pointer; }
    .s5-tab.active { background: var(--ui-primary); border-color: var(--ui-primary); color: #fff; }
    .s5-kpis { display: grid; grid-template-columns: repeat(auto-fit, minmax(165px, 1fr)); gap: 10px; margin-top: 14px; }
    @media (max-width: 640px) { .s5-kpis { grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 8px; } }
    .s5-kpi { padding: 11px 14px; border-radius: 12px; background: var(--ui-surface); border: 1px solid var(--ui-border); }
    .s5-kpi small { display: block; color: var(--ui-muted); font-size: 12px; }
    .s5-kpi strong { display: block; margin-top: 3px; font-size: 18px; color: var(--ui-ink); }
    .s5-kpi.warn { background: var(--ui-warn-soft); border-color: var(--ui-warn-line); }
    .s5-kpi.warn strong { color: var(--ui-warn); }
    .s5-kpi.err { background: var(--ui-danger-soft); border-color: var(--ui-danger-line); }
    .s5-kpi.err strong { color: var(--ui-danger); }
    .s5-kpi.ok { background: var(--ui-ok-soft); border-color: var(--ui-ok-line); }
    .s5-kpi.ok strong { color: var(--ui-ok); }
    .s5-banner { margin-top: 12px; padding: 10px 14px; border-radius: 12px; font-size: 13px; }
    .s5-banner.ok { background: var(--ui-ok-soft); border: 1px solid var(--ui-ok-line); color: var(--ui-ok); }
    .s5-banner.err { background: var(--ui-danger-soft); border: 1px solid var(--ui-danger-line); color: var(--ui-danger); }
    .s5-banner.warn { background: var(--ui-warn-soft); border: 1px solid var(--ui-warn-line); color: var(--ui-warn); }
    .s5-toolbar { display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; margin-bottom: 10px; }
    .s5-table-wrap { overflow-x: auto; border: 1px solid var(--ui-border); border-radius: 12px; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    th, td { padding: 7px 8px; border-bottom: 1px solid var(--ui-border); text-align: left; vertical-align: top; }
    th { background: var(--ui-surface); color: var(--ui-muted); font-weight: 600; white-space: nowrap; }
    tr:last-child td { border-bottom: 0; }
    /* Màn hẹp: bảng cuộn ngang, cột nút bấm luôn nằm trong tầm nhìn. */
    @media (max-width: 1100px) { .s5-table-wrap > table { min-width: 940px; } }
    @media (max-width: 1500px) {
      .s5-table-wrap th:last-child, .s5-table-wrap td:last-child:not([colspan]) { position: sticky; right: 0; box-shadow: -1px 0 0 var(--ui-border); }
      .s5-table-wrap td:last-child:not([colspan]) { background: #fff; }
    }
    .mono { font-family: ui-monospace, SFMono-Regular, Menlo, monospace; font-weight: 600; }
    .num { text-align: right; white-space: nowrap; font-variant-numeric: tabular-nums; }
    .pill { display: inline-block; padding: 2px 8px; border-radius: 999px; font-size: 12px; font-weight: 600; white-space: nowrap; }
    .pill.auto { background: var(--ui-ok-chip); color: var(--ui-ok); }
    .pill.review { background: var(--ui-warn-chip); color: var(--ui-warn); }
    .pill.blocked { background: var(--ui-danger-chip); color: var(--ui-danger); }
    .pill.manual { background: var(--ui-info-soft); color: var(--ui-info); }
    .pill.src { background: var(--ui-surface-2); color: var(--ui-body); }
    .pill.dc { background: #ede9fe; color: #6d28d9; margin-left: 4px; }
    .s5-edit-box { margin-bottom: 14px; padding: 14px; border-radius: 12px; background: var(--ui-surface); border: 1px solid var(--ui-border-strong); }
    .s5-edit-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(165px, 1fr)); gap: 10px; margin-top: 10px; }
    .s5-edit-grid label { font-size: 12px; font-weight: 600; color: var(--ui-body); display: flex; flex-direction: column; gap: 4px; }
    .s5-export-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(260px, 1fr)); gap: 12px; margin-top: 12px; }
    .s5-export-card { border: 1px solid var(--ui-border); border-radius: 12px; padding: 14px; background: var(--ui-surface); display: flex; flex-direction: column; justify-content: space-between; gap: 10px; }
    .s5-empty { text-align: center; color: var(--ui-muted); padding: 24px 12px; font-size: 13px; }
    .s5-multi-wrap { position: relative; display: inline-block; }
    .s5-multi-pop { position: absolute; right: 0; top: calc(100% + 6px); z-index: 40; width: 300px; background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; padding: 12px; box-shadow: 0 14px 32px -8px rgba(15,23,42,.18), 0 4px 12px rgba(15,23,42,.06); }
    .s5-multi-hint { margin: 2px 0 8px; font-size: 12px; color: var(--ui-muted); line-height: 1.4; }
    .s5-multi-grid { display: grid; grid-template-columns: repeat(4, 1fr); gap: 6px; margin: 0 0 10px; }
    .s5-multi-chk { display: flex; align-items: center; gap: 5px; font-size: 13px; font-weight: 600; color: var(--ui-body); padding: 5px 7px; border: 1px solid var(--ui-border); border-radius: 8px; background: var(--ui-surface); cursor: pointer; user-select: none; transition: background .12s ease, border-color .12s ease, color .12s ease; }
    .s5-multi-chk:hover { border-color: #94a3b8; background: var(--ui-surface-2); }
    .s5-multi-chk.checked { background: var(--ui-ok-soft); border-color: var(--ui-ok-line); color: var(--ui-ok); }
    .s5-multi-chk.viewing:not(.checked) { border-color: var(--ui-primary); background: var(--ui-softer); color: var(--ui-primary); }
    .s5-multi-chk input { margin: 0; cursor: pointer; accent-color: var(--ui-primary); }
    .s5-multi-quick { display: flex; gap: 4px; flex-wrap: wrap; padding-top: 8px; border-top: 1px solid var(--ui-border); }
    .s5-multi-quick button { padding: 4px 8px; font-size: 12px; border-radius: 8px; border: 1px solid var(--ui-border-strong); background: #fff; color: var(--ui-body); font-weight: 600; cursor: pointer; transition: background .12s ease, border-color .12s ease; }
    .s5-multi-quick button:hover { background: var(--ui-surface-2); border-color: #94a3b8; }
  `],
  template: `
    <div class="s5-card">
      <div class="s5-head">
        <div>
          <h3>Phân loại, Hạch toán &amp; Xuất dữ liệu AMIS · MST {{ taxCode() }}</h3>
        </div>
        <div class="s5-actions">
          <div class="s5-multi-wrap">
            <button type="button" class="s5-btn" [class.open]="showMultiMonth()" [disabled]="busy()" (click)="toggleMultiMonth()">
              <i class="fa-regular fa-calendar-check" aria-hidden="true"></i>
              <span>{{ monthPickerLabel() }}{{ selectedMonths().length > 1 ? ' · đang xem T' + month() : '' }}</span>
              <i class="fa-solid fa-chevron-down" style="font-size:12px;color:var(--ui-muted);" aria-hidden="true"></i>
            </button>
            @if (showMultiMonth()) {
              <div class="s5-multi-pop">
                <div style="display:flex;align-items:center;justify-content:space-between;gap:6px;">
                  <strong style="font-size:13px;color:var(--ui-ink);">Chọn tháng (Năm {{ year() }})</strong>
                  <button type="button" class="s5-btn s5-btn-sm" style="padding:2px 7px;" (click)="showMultiMonth.set(false)">×</button>
                </div>
                <p class="s5-multi-hint">Tích nhiều tháng để chạy phân loại hàng loạt. Duyệt và xuất file áp dụng cho tháng đang xem (T{{ month() }}).</p>
                <div class="s5-multi-grid">
                  @for (m of months; track m) {
                    <label class="s5-multi-chk" [class.checked]="isMonthSelected(m)" [class.viewing]="month() === m">
                      <input type="checkbox" [checked]="isMonthSelected(m)" (change)="toggleMonthOption(m)" />
                      T{{ m }}
                    </label>
                  }
                </div>
                <div class="s5-multi-quick">
                  <button type="button" (click)="selectQuarter(1)">Q1</button>
                  <button type="button" (click)="selectQuarter(2)">Q2</button>
                  <button type="button" (click)="selectQuarter(3)">Q3</button>
                  <button type="button" (click)="selectQuarter(4)">Q4</button>
                  <button type="button" (click)="selectAllMonths()">Cả năm</button>
                  <button type="button" (click)="clearSelectedMonths()">Bỏ chọn</button>
                </div>
              </div>
            }
          </div>
          <select aria-label="Năm" class="s5-select" [ngModel]="year()" (ngModelChange)="changePeriod(month(), $event)" [disabled]="busy()">
            @for (y of years; track y) { <option [value]="y">Năm {{ y }}</option> }
          </select>
          @if (canWrite()) {
            <button type="button" class="s5-btn s5-btn-primary" [disabled]="busy()" (click)="runClassification()">
              <i class="fa-solid fa-wand-magic-sparkles" aria-hidden="true"></i>
              {{ selectedMonths().length > 1 ? 'Chạy phân loại (' + selectedMonths().length + ' tháng)' : selectedMonths().length === 1 ? 'Chạy phân loại (T' + selectedMonths()[0] + ')' : 'Chạy phân loại (T' + month() + ')' }}
            </button>
          }
          <button type="button" class="s5-btn" [disabled]="busy()" (click)="load()">
            <i class="fa-solid fa-rotate-right" aria-hidden="true"></i> Làm mới
          </button>
        </div>
      </div>

      @if (error()) {
        <div class="s5-banner err">{{ error() }}</div>
      }
      @if (notice()) {
        <div class="s5-banner ok">{{ notice() }}</div>
      }

      @if (snapshot(); as snap) {
        <div class="s5-kpis">
          <div class="s5-kpi">
            <small>Tổng chứng từ {{ snap.periodKey }}</small>
            <strong>{{ snap.summary.totalEntries }}</strong>
          </div>
          <div class="s5-kpi ok">
            <small>Tự động / Đã sửa</small>
            <strong>{{ snap.summary.autoMatchedCount + snap.summary.manuallyEditedCount }}</strong>
          </div>
          <div class="s5-kpi" [class.warn]="snap.summary.needsReviewCount > 0">
            <small>Cần rà soát</small>
            <strong>{{ snap.summary.needsReviewCount }}</strong>
          </div>
          <div class="s5-kpi" [class.err]="(snap.gate2?.blockerCount ?? 0) > 0">
            <small>Lỗi chặn</small>
            <strong>{{ snap.gate2?.blockerCount ?? 0 }}</strong>
          </div>
          <div class="s5-kpi">
            <small>Trạng thái duyệt</small>
            <strong style="font-size:16px;">{{ approvalLabel(snap.approval?.status) }}</strong>
          </div>
        </div>
        @if (snap.notes?.length) {
          <div class="s5-banner warn" role="status">
            <strong>Việc web cần kế toán xem:</strong>
            <ul style="margin:4px 0 0;padding-left:18px;">
              @for (n of snap.notes; track n) { <li>{{ n }}</li> }
            </ul>
          </div>
        }
      }
    </div>

    <div class="s5-card">
      <div class="s5-tabs">
        <button type="button" class="s5-tab" [class.active]="activeTab() === 'B5'" (click)="activeTab.set('B5')">
          Phân loại &amp; Hạch toán ({{ snapshot()?.summary?.totalEntries ?? 0 }})
        </button>
        <button type="button" class="s5-tab" [class.active]="activeTab() === 'GATE2'" (click)="openGate2()">
          Kiểm tra đối chiếu
          @if ((snapshot()?.gate2?.blockerCount ?? 0) > 0) {
            <span class="pill blocked" style="margin-left:4px;">{{ snapshot()!.gate2!.blockerCount }} chặn</span>
          }
        </button>
        <button type="button" class="s5-tab" [class.active]="activeTab() === 'GATE3'" (click)="activeTab.set('GATE3')">
          Phê duyệt KTT
        </button>
        <button type="button" class="s5-tab" [class.active]="activeTab() === 'STEP6'" (click)="activeTab.set('STEP6')">
          Xuất AMIS &amp; Bảng kê thuế
        </button>
      </div>

      @if (activeTab() === 'B5') {
        <div class="s5-toolbar">
          <div class="s5-actions">
            <input aria-label="Tìm số CT, đối tác, công trình, TK" type="text" class="s5-input" style="min-width:220px;" placeholder="Tìm số CT, đối tác, công trình, TK..."
                   [ngModel]="query()" (ngModelChange)="query.set($event); page.set(1)" />
            <select aria-label="Lọc theo nguồn" class="s5-select" [ngModel]="sourceFilter()" (ngModelChange)="sourceFilter.set($event); page.set(1)">
              <option value="ALL">Tất cả nguồn</option>
              <option value="INVOICE_PURCHASE">HĐ Mua vào</option>
              <option value="INVOICE_SOLD">HĐ Bán ra</option>
              <option value="BANK_OUT">NH · Chi tiền</option>
              <option value="BANK_IN">NH · Thu tiền</option>
              <option value="PAYROLL">Lương, BHXH</option>
            </select>
            <select aria-label="Lọc theo trạng thái" class="s5-select" [ngModel]="statusFilter()" (ngModelChange)="statusFilter.set($event); page.set(1); filteredIds.set(null)">
              <option value="ALL">Mọi trạng thái</option>
              <option value="BLOCKED">Chỉ xem lỗi chặn</option>
              <option value="NEEDS_REVIEW">Chỉ xem cần rà soát</option>
              <option value="ANSWERED">Khách đã trả lời, chờ xử lý</option>
              <option value="AUTO_MATCHED">Tự động đạt</option>
              <option value="MANUALLY_EDITED">Đã sửa tay</option>
            </select>
            @if (filteredIds()) {
              <button type="button" class="s5-btn s5-btn-sm" (click)="filteredIds.set(null)">Bỏ lọc kiểm tra</button>
            }
          </div>
        </div>

        @if (editingEntry(); as ed) {
          <div class="s5-edit-box">
            <div class="s5-head">
              <div>
                <strong>Sửa định khoản · {{ ed.docNumber }} ({{ ed.docDate }})</strong>
                <div style="font-size:13px;color:var(--ui-sub);">{{ ed.partnerName }} — {{ entryMoney(ed) }}</div>
              </div>
              <button type="button" class="s5-btn s5-btn-sm" (click)="editingEntry.set(null)">Đóng</button>
            </div>
            <div class="s5-edit-grid">
              <label>TK Nợ <input class="s5-input" [(ngModel)]="editForm.debitAccount" placeholder="1541 / 1542 / 1543 / 6422 / KHT" /></label>
              <label>TK Có <input class="s5-input" [(ngModel)]="editForm.creditAccount" placeholder="331 / 5113 / 1121 / KHT" /></label>
              <label>TK Thuế <input class="s5-input" [(ngModel)]="editForm.vatAccount" placeholder="1331 / 33311" /></label>
              <label>Mã đối tượng <input class="s5-input" [(ngModel)]="editForm.partnerCode" /></label>
              <label>Mã công trình <input class="s5-input" [(ngModel)]="editForm.projectCode" /></label>
              <label>Quý kê khai VAT <input class="s5-input" [(ngModel)]="editForm.declarationQuarter" placeholder="1..4 hoặc KKK" /></label>
              <label>HĐ liên quan (TT/ĐC) <input class="s5-input" [(ngModel)]="editForm.relatedInvoiceRef" /></label>
              @if (isForeignBank(ed)) {
                <label>Tỷ giá {{ ed.currency }} sang VNĐ <input class="s5-input" type="number" min="1" step="any" [(ngModel)]="editForm.exchangeRate" placeholder="25400" /></label>
              }
            </div>
            @if (isClosed()) {
              <p style="margin:10px 0 0;font-size:13px;color:var(--ui-warn);">Kỳ này đã trình hoặc đã duyệt. Lưu thay đổi thì kỳ quay về Bản nháp và cần duyệt lại.</p>
            }
            <div style="margin-top:10px;display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap;">
              <div style="display:flex;gap:16px;flex-wrap:wrap;">
                <label style="display:flex;align-items:center;gap:6px;font-size:13px;color:#6d28d9;font-weight:600;">
                  <input type="checkbox" [(ngModel)]="editForm.isSharedVat" /> Hóa đơn dùng chung (Phân bổ VAT)
                </label>
                <label style="display:flex;align-items:center;gap:6px;font-size:13px;color:var(--ui-primary);font-weight:600;">
                  <input type="checkbox" [(ngModel)]="editForm.saveAsRule" /> Lưu thành quy tắc cho kỳ sau
                </label>
              </div>
              <button type="button" class="s5-btn s5-btn-primary" [disabled]="busy()" (click)="saveEdit()">Lưu định khoản</button>
            </div>
          </div>
        }

        <div class="s5-table-wrap">
          <table>
            <thead>
              <tr>
                <th>Ngày</th>
                <th>Nguồn / KK</th>
                <th>Số CT &amp; Trạng thái HĐ</th>
                <th>Đối tượng</th>
                <th>Công trình</th>
                <th>Nợ / Có</th>
                <th class="num">Tổng tiền</th>
                <th>Trạng thái</th>
                @if (canWrite()) { <th>Thao tác</th> }
              </tr>
            </thead>
            <tbody>
              @for (e of pagedEntries(); track e.entryId) {
                <tr>
                  <td style="white-space:nowrap;">{{ e.docDate | date:'dd/MM/yyyy' }}</td>
                  <td>
                    <span class="pill src">{{ sourceLabel(e.sourceType) }}</span>
                    @if (e.declarationQuarter) {
                      <div style="margin-top:4px;font-size:12px;font-weight:600;white-space:nowrap;" [style.color]="e.declarationQuarter === 'KKK' ? 'var(--ui-danger)' : 'var(--ui-sub)'">
                        KK: {{ e.declarationQuarter === 'KKK' ? 'KKK' : 'Q' + e.declarationQuarter + (e.declarationYear ? '/' + e.declarationYear : '') }}
                        @if (e.isSharedVat) { <span class="pill dc">DC</span> }
                      </div>
                    }
                  </td>
                  <td>
                    <div class="mono">{{ e.docNumber }}</div>
                    <div style="font-size:12px;color:var(--ui-muted);max-width:210px;">{{ e.invoiceStatusText || e.description }}</div>
                    @if (e.relatedInvoiceRef) {
                      <div style="font-size:12px;color:var(--ui-info);">Gốc: {{ e.relatedInvoiceRef }}</div>
                    }
                  </td>
                  <td>
                    <div style="min-width:150px;"><strong>{{ e.partnerName || '—' }}</strong></div>
                    <div class="mono" style="font-size:12px;color:var(--ui-sub);">
                      {{ e.partnerCode || '—' }}
                      @if (e.partnerPendingAmis) { <span style="color:var(--ui-warn);">(Mới)</span> }
                    </div>
                  </td>
                  <td class="mono">{{ e.projectCode || '—' }}</td>
                  <td>
                    <div class="mono" style="white-space:nowrap;">{{ e.debitAccount }} / {{ e.creditAccount }}</div>
                    @if (e.vatAccount) { <div class="mono" style="font-size:12px;color:var(--ui-muted);">VAT: {{ e.vatAccount }}</div> }
                  </td>
                  <td class="num"><strong>{{ isForeignBank(e) ? entryMoney(e) : formatMoney(e.totalAmount) }}</strong></td>
                  <td>
                    <span class="pill"
                          [class.auto]="e.status === 'AUTO_MATCHED'"
                          [class.review]="e.status === 'NEEDS_REVIEW'"
                          [class.blocked]="e.status === 'BLOCKED'"
                          [class.manual]="e.status === 'MANUALLY_EDITED'">
                      {{ statusLabel(e.status) }}
                    </span>
                    @if (e.reviewReason) {
                      <div style="font-size:12px;margin-top:3px;min-width:120px;max-width:210px;" [style.color]="e.status === 'BLOCKED' ? 'var(--ui-danger)' : 'var(--ui-warn)'">
                        {{ e.reviewReason }}
                      </div>
                    }
                    @if (e.customerAnswer && e.answeredBy) {
                      <div style="font-size:12px;color:var(--ui-sub);max-width:190px;overflow-wrap:anywhere;">{{ e.answeredBy }}, {{ e.answeredAtUtc | date:'dd/MM HH:mm' }}</div>
                    }
                    @if (e.confirmedBy) {
                      <div style="font-size:12px;color:var(--ui-sub);max-width:190px;overflow-wrap:anywhere;">Xác nhận: {{ e.confirmedBy }}</div>
                    }
                  </td>
                  @if (canWrite()) {
                    <td style="white-space:nowrap;">
                      @if (canConfirm(e)) {
                        <button type="button" class="s5-btn s5-btn-sm s5-btn-ok" style="margin-right:6px;" [disabled]="busy()" (click)="confirmEntry(e)"
                                title="Định khoản đang hiện là đúng" [attr.aria-label]="'Xác nhận đúng định khoản ' + e.docNumber">Đúng</button>
                      }
                      <button type="button" class="s5-btn s5-btn-sm" (click)="openEdit(e)">Sửa</button>
                    </td>
                  }
                </tr>
              } @empty {
                <tr><td [attr.colspan]="canWrite() ? 9 : 8" class="s5-empty">
                  @if (busy()) { Đang tải kỳ {{ month() }}/{{ year() }}… }
                  @else if (!snapshot()) { Không tải được kỳ {{ month() }}/{{ year() }}. Bấm <strong>Làm mới</strong> để thử lại. }
                  @else if (snapshot()!.entries.length) { Không có chứng từ nào khớp bộ lọc. }
                  @else { Chưa có chứng từ cho kỳ {{ month() }}/{{ year() }}. Bấm <strong>Chạy phân loại</strong>. }
                </td></tr>
              }
            </tbody>
          </table>
        </div>

        @if (filteredEntries().length > 0) {
          <app-pagination-bar
            [total]="filteredEntries().length"
            [page]="page()"
            [pageSize]="pageSize()"
            unit="chứng từ"
            (pageChange)="page.set($event)"
            (pageSizeChange)="pageSize.set($event); page.set(1)" />
        }
      }

      @if (activeTab() === 'GATE2') {
        @if (snapshot()?.gate2; as g2) {
          <div class="s5-toolbar">
            <div>
              <strong>{{ g2.passCount }} Đạt</strong> ·
              <span style="color:var(--ui-warn);font-weight:600;">{{ g2.warningCount }} Cần kiểm tra</span> ·
              <span style="color:var(--ui-danger);font-weight:700;">{{ g2.blockerCount }} Chặn</span>
            </div>
            <button type="button" class="s5-btn s5-btn-sm" [disabled]="busy()" (click)="refreshGate2()">Chạy lại kiểm tra</button>
          </div>
          <div class="s5-table-wrap" style="margin-bottom:14px;">
            <table>
              <thead><tr><th>#</th><th>Kiểm tra</th><th>Tiêu chí đúng</th><th>Tình trạng</th><th>Chi tiết</th><th>Xem dòng</th></tr></thead>
              <tbody>
                @for (c of g2.checks; track c.code) {
                  <tr>
                    <td class="mono">{{ c.index }}</td>
                    <td><strong>{{ c.title }}</strong></td>
                    <td style="font-size:12px;color:var(--ui-sub);max-width:240px;">{{ c.criteria }}</td>
                    <td>
                      <span class="pill" [class.auto]="c.status === 'PASS'" [class.review]="c.status === 'WARNING'" [class.blocked]="c.status === 'BLOCKER'">
                        {{ c.status === 'PASS' ? 'Đạt' : c.status === 'BLOCKER' ? 'Chặn' : 'Cần kiểm tra' }}
                      </span>
                    </td>
                    <td style="font-size:13px;">{{ c.detail }}</td>
                    <td>
                      @if (c.affectedEntryIds.length > 0) {
                        <button type="button" class="s5-btn s5-btn-sm" (click)="jumpToAffected(c.affectedEntryIds)">Lọc ({{ c.affectedEntryIds.length }})</button>
                      }
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>

          @if (g2.projectBreakdowns.length > 0) {
            <h4 style="margin:6px 0 8px;font-size:14px;color:var(--ui-body);">Cơ cấu giá vốn theo công trình (tham chiếu ~95% DT; NVL ~70%, NC ~20%, CPC ~10%)</h4>
            <div class="s5-table-wrap">
              <table>
                <thead><tr><th>Mã CT</th><th>Tên công trình</th><th class="num">Doanh thu</th><th class="num">NVL (1541)</th><th class="num">NC (1542)</th><th class="num">CPC (1543)</th><th class="num">Tổng GV</th><th class="num">% GV/DT</th></tr></thead>
                <tbody>
                  @for (b of g2.projectBreakdowns; track b.projectCode) {
                    <tr>
                      <td class="mono">{{ b.projectCode }}</td>
                      <td>{{ b.projectName }}</td>
                      <td class="num">{{ formatMoney(b.revenue) }}</td>
                      <td class="num">{{ formatMoney(b.material1541) }}</td>
                      <td class="num">{{ formatMoney(b.labor1542) }}</td>
                      <td class="num">{{ formatMoney(b.overhead1543) }}</td>
                      <td class="num"><strong>{{ formatMoney(b.totalCost) }}</strong></td>
                      <td class="num" [style.color]="b.revenue > 0 && b.costToRevenuePct < 70 ? 'var(--ui-warn)' : 'var(--ui-ok)'"><strong>{{ b.costToRevenuePct }}%</strong></td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        } @else {
          <div class="s5-empty">Chạy phân loại trước để hệ thống đánh giá các chỉ tiêu kiểm tra đối chiếu.</div>
        }
      }

      @if (activeTab() === 'GATE3') {
        @if (snapshot(); as snap) {
          <div class="s5-edit-box">
            <div class="s5-head">
              <div>
                <strong>Trạng thái hiện tại: {{ approvalLabel(snap.approval?.status) }}</strong>
                @if (snap.approval?.submittedBy) {
                  <div style="font-size:13px;color:var(--ui-sub);margin-top:4px;">
                    Người trình: {{ snap.approval!.submittedBy }} ({{ snap.approval!.submittedAtUtc | date:'dd/MM/yyyy HH:mm' }})
                  </div>
                }
                @if (snap.approval?.reviewNote && !snap.approval?.reviewedBy) {
                  <div style="font-size:13px;color:var(--ui-warn);margin-top:4px;">{{ snap.approval!.reviewNote }}</div>
                }
                @if (snap.approval?.reviewedBy) {
                  <div style="font-size:13px;color:var(--ui-sub);margin-top:2px;">
                    KTT soát xét: {{ snap.approval!.reviewedBy }} ({{ snap.approval!.reviewedAtUtc | date:'dd/MM/yyyy HH:mm' }})
                    @if (snap.approval!.reviewNote) { — <em>"{{ snap.approval!.reviewNote }}"</em> }
                  </div>
                }
              </div>
              <span class="pill" [class.auto]="snap.approval?.status === 'APPROVED'" [class.review]="snap.approval?.status === 'SUBMITTED'" [class.blocked]="snap.approval?.status === 'REJECTED'">
                {{ approvalLabel(snap.approval?.status) }}
              </span>
            </div>

            @if (!(snap.gate2?.canSubmit)) {
              <div class="s5-banner err">Chưa đạt kiểm tra đối chiếu (còn {{ snap.gate2?.blockerCount ?? 0 }} lỗi chặn). Phải xử lý hết lỗi chặn trước khi trình/duyệt.</div>
            }

            <div style="margin-top:12px;">
              @if (canWrite() && snap.approval?.status !== 'APPROVED') {
                <button type="button" class="s5-btn s5-btn-primary" [disabled]="busy() || !(snap.gate2?.canSubmit)" (click)="submitGate3()">
                  Trình Kế toán trưởng duyệt
                </button>
              }
            </div>

            @if (canApprove()) {
              <div style="margin-top:14px;padding-top:12px;border-top:1px dashed var(--ui-border-strong);">
                <label style="font-size:13px;font-weight:600;color:var(--ui-body);">Ghi chú của Kế toán trưởng:</label>
                <textarea aria-label="Ghi chú của Kế toán trưởng" class="s5-textarea" style="margin-top:6px;" [(ngModel)]="gate3Note" placeholder="Nhập ghi chú phê duyệt hoặc lý do trả lại..."></textarea>
                <div class="s5-actions" style="margin-top:10px;">
                  @if (snap.approval?.status !== 'APPROVED') {
                    <button type="button" class="s5-btn s5-btn-primary" [disabled]="busy() || !(snap.gate2?.canSubmit)" (click)="approveGate3()">
                      <i class="fa-solid fa-check-double" aria-hidden="true"></i> Phê duyệt kỳ {{ snap.periodKey }}
                    </button>
                  }
                  <button type="button" class="s5-btn s5-btn-danger" [disabled]="busy()" (click)="rejectGate3()">
                    Trả lại nhân viên
                  </button>
                </div>
              </div>
            }
          </div>
        }
      }

      @if (activeTab() === 'STEP6') {
        <div class="s5-export-grid">
          <div class="s5-export-card">
            <div>
              <h4 style="margin:0 0 6px;">Bảng kê &amp; Tổng hợp thuế GTGT {{ vatPeriodDisplay() }}</h4>
              <p style="margin:0;font-size:13px;color:var(--ui-sub);">
                <code>{{ vatExportFileName() }}</code> lọc theo kỳ đang chọn (tích nhiều tháng để gộp quý hoặc chọn <strong>Cả năm</strong> để lũy kế 12 tháng), gồm 4 tab liên kết công thức: <strong>THUẾ GTGT</strong>, <strong>PB VAT</strong>, <strong>Đầu vào</strong> và <strong>Đầu ra</strong>.
              </p>
            </div>
            <button type="button" class="s5-btn s5-btn-primary" [disabled]="busy()" (click)="downloadVatWorkbook()">
              <i class="fa-solid fa-file-excel" aria-hidden="true"></i> Tải bảng kê thuế {{ vatPeriodDisplay() }}
            </button>
          </div>

          <div class="s5-export-card">
            <div>
              <h4 style="margin:0 0 6px;">Trọn bộ file nhập MISA AMIS (ZIP) — {{ vatPeriodDisplay() }}</h4>
              <p style="margin:0;font-size:13px;color:var(--ui-sub);">
                <code>{{ amisZipFileName() }}</code> gồm file đối chiếu kiểm tra, Phiếu thu/chi NH, Mua/Bán DV (kèm mã công trình), Chứng từ NVK, danh mục bổ sung AMIS (nếu có) và bảng kê thuế GTGT theo kỳ đang chọn.
              </p>
            </div>
            <button type="button" class="s5-btn s5-btn-primary" [disabled]="busy() || !(effectiveVatMonths().length)" (click)="downloadAmisZip()">
              <i class="fa-solid fa-file-zipper" aria-hidden="true"></i> Tải trọn bộ ZIP AMIS ({{ vatPeriodDisplay() }})
            </button>
          </div>

          <div class="s5-export-card">
            <div>
              <h4 style="margin:0 0 6px;">Lưu lên Google Drive</h4>
              <p style="margin:0;font-size:13px;color:var(--ui-sub);">
                Kế toán trưởng duyệt xong thì web tự đẩy. Bấm nút này khi muốn đẩy lại bộ file nhập AMIS &amp; bảng kê thuế kỳ <code>Năm {{ year() }}/Tháng {{ month() }}</code> lên kho Google Drive của MST.
              </p>
            </div>
            <button type="button" class="s5-btn" [disabled]="busy() || !canWrite() || !(snapshot()?.entries?.length)" (click)="publishDrive()">
              <i class="fa-brands fa-google-drive" aria-hidden="true"></i> Đẩy lên Google Drive
            </button>
          </div>
        </div>
      }
    </div>
  `
})
export class Step5PanelComponent {
  readonly taxCode = input.required<string>();
  readonly canWrite = input<boolean>(false);
  readonly canApprove = input<boolean>(false);

  private readonly http = inject(HttpClient);
  private readonly hostEl = inject(ElementRef<HTMLElement>);
  private readonly uploadManager = inject(DriveUploadManagerService);
  readonly months = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
  readonly years = [2024, 2025, 2026, 2027];

  readonly activeTab = signal<PanelTab>('B5');
  readonly month = signal(new Date().getMonth() + 1);
  readonly year = signal(new Date().getFullYear());
  readonly showMultiMonth = signal(false);
  readonly selectedMonths = signal<number[]>([new Date().getMonth() + 1]);

  readonly monthPickerLabel = computed(() => {
    const sel = this.selectedMonths();
    if (sel.length === 0) return `Tháng ${this.month()}`;
    if (sel.length === 1) return `Tháng ${sel[0]}`;
    if (sel.length === 12) return 'Cả năm (12T)';
    if (sel.length === 3 && sel[1] === sel[0] + 1 && sel[2] === sel[0] + 2 && (sel[0] - 1) % 3 === 0) {
      const q = Math.floor((sel[0] - 1) / 3) + 1;
      return `Quý ${q} (T${sel[0]}–T${sel[2]})`;
    }
    if (sel.length <= 3) return sel.map(m => `T${m}`).join(', ');
    return `Đã chọn ${sel.length} tháng`;
  });
  readonly snapshot = signal<Step5PeriodSnapshotDto | null>(null);
  readonly query = signal('');
  readonly sourceFilter = signal('ALL');
  readonly statusFilter = signal('ALL');
  readonly filteredIds = signal<string[] | null>(null);
  readonly page = signal(1);
  readonly pageSize = signal(20);
  readonly busy = signal(false);
  readonly notice = signal<string | null>(null);
  readonly error = signal<string | null>(null);
  readonly editingEntry = signal<Step5EntryDto | null>(null);

  gate3Note = '';
  editForm = {
    debitAccount: '',
    creditAccount: '',
    vatAccount: '',
    partnerCode: '',
    partnerName: '',
    projectCode: '',
    amisVoucherType: '',
    description: '',
    declarationQuarter: '',
    relatedInvoiceRef: '',
    isSharedVat: false,
    exchangeRate: null as number | null,
    saveAsRule: false
  };

  readonly isClosed = computed(() => ['SUBMITTED', 'APPROVED'].includes(this.snapshot()?.approval?.status ?? ''));

  readonly filteredEntries = computed(() => {
    const q = this.query().trim().toLowerCase();
    const sf = this.sourceFilter();
    const st = this.statusFilter();
    const ids = this.filteredIds();
    return (this.snapshot()?.entries ?? []).filter(e => {
      if (ids && !ids.includes(e.entryId)) return false;
      if (sf !== 'ALL' && e.sourceType !== sf) return false;
      if (st === 'ANSWERED' ? !e.customerAnswer || e.status !== 'NEEDS_REVIEW' : st !== 'ALL' && e.status !== st) return false;
      if (!q) return true;
      return (
        e.docNumber.toLowerCase().includes(q) ||
        e.description.toLowerCase().includes(q) ||
        e.partnerName.toLowerCase().includes(q) ||
        e.partnerCode.toLowerCase().includes(q) ||
        e.projectCode.toLowerCase().includes(q) ||
        e.debitAccount.toLowerCase().includes(q) ||
        e.creditAccount.toLowerCase().includes(q)
      );
    });
  });

  readonly pagedEntries = computed(() => {
    const start = (this.page() - 1) * this.pageSize();
    return this.filteredEntries().slice(start, start + this.pageSize());
  });

  private readonly monthTargets = inject(MonthTargetStore);
  private readonly screens = inject(ScreenHistory);

  constructor() {
    effect(() => {
      const code = this.taxCode();
      untracked(() => {
        if (!code) return;
        const target = this.monthTargets.take(code, 'STEP5');
        if (target) void this.openTarget(target);
        else {
          const v = this.screens.initial('STEP5');
          this.setView(v);
          this.selectedMonths.set([this.month()]);
          void this.load().then(() => { if (this.activeTab() === 'GATE2') this.openGate2(); });
        }
      });
    });
    this.screens.bind(s => s === 'STEP5',
      () => ({ tab: this.activeTab() === 'B5' ? '' : this.activeTab(), thang: this.month(), nam: this.year() }),
      v => {
        const month = this.month(), year = this.year();
        this.setView(v);
        this.editingEntry.set(null);
        if (month !== this.month() || year !== this.year()) {
          this.selectedMonths.set([this.month()]);
          this.changePeriod(this.month(), this.year());
        }
        if (this.activeTab() === 'GATE2') this.openGate2();
      });
  }

  private setView(v: Record<string, string>): void {
    const tab = v['tab'] as PanelTab, month = Number(v['thang']), year = Number(v['nam']);
    this.activeTab.set((['GATE2', 'GATE3', 'STEP6'] as PanelTab[]).includes(tab) ? tab : 'B5');
    if (month >= 1 && month <= 12) this.month.set(month);
    if (year >= 2000 && year <= 2100) this.year.set(year);
  }

  /** Mở từ một ô ở Màn hình tổng quan: đúng tháng, đúng bước, và tự chạy nếu tháng đó cần phân loại. */
  private async openTarget(target: MonthTarget): Promise<void> {
    const code = this.taxCode();
    this.month.set(target.month);
    this.year.set(target.year);
    this.selectedMonths.set([target.month]);
    this.activeTab.set(target.action === 'EXPORT' ? 'STEP6' : target.action === 'APPROVE' ? 'GATE3' : 'B5');
    await this.load();
    // Người dùng có thể đã đổi kỳ trong lúc tải.
    if (this.error() || code !== this.taxCode() || this.month() !== target.month || this.year() !== target.year) return;
    if (target.action === 'REVIEW' && this.snapshot()?.entries?.some(e => e.status === 'NEEDS_REVIEW')) this.statusFilter.set('NEEDS_REVIEW');
    if (target.action === 'RUN' && this.canWrite() && !this.isClosed()) await this.runClassification();
  }

  private endpoint(suffix = ''): string {
    return `${apiBaseUrl()}/accounting-flow/${encodeURIComponent(this.taxCode())}/step5${suffix}`;
  }

  changePeriod(m: number, y: number): void {
    this.month.set(Number(m));
    this.year.set(Number(y));
    this.page.set(1);
    this.editingEntry.set(null);
    this.filteredIds.set(null);
    void this.load();
  }

  openGate2(): void {
    this.activeTab.set('GATE2');
    if (this.snapshot()?.entries?.length && !this.snapshot()?.gate2) {
      void this.refreshGate2();
    }
  }

  jumpToAffected(ids: string[]): void {
    this.filteredIds.set(ids);
    this.statusFilter.set('ALL');
    this.sourceFilter.set('ALL');
    this.page.set(1);
    this.activeTab.set('B5');
  }

  async load(): Promise<void> {
    if (!this.taxCode()) return;
    const code = this.taxCode(), month = this.month(), year = this.year();
    // Months can be ticked while loading, so ignore a reply for a period no longer viewed.
    const current = () => code === this.taxCode() && month === this.month() && year === this.year();
    this.busy.set(true);
    this.error.set(null);
    // Không để số liệu kỳ cũ dưới tên kỳ mới trong lúc tải hoặc khi tải lỗi.
    const shown = this.snapshot();
    if (shown && (shown.month !== month || shown.year !== year)) this.snapshot.set(null);
    try {
      const snap = await firstValueFrom(
        this.http.get<Step5PeriodSnapshotDto>(this.endpoint(), { params: { month, year } })
      );
      if (current()) this.snapshot.set(snap);
    } catch (e: any) {
      if (current()) this.error.set(e?.error?.message || 'Không tải được dữ liệu phân loại.');
    } finally {
      if (current()) this.busy.set(false);
    }
  }

  @HostListener('document:click', ['$event'])
  onDocumentClick(event: MouseEvent): void {
    if (!this.showMultiMonth()) return;
    const wrap = this.hostEl.nativeElement.querySelector('.s5-multi-wrap');
    if (wrap && !wrap.contains(event.target as Node)) {
      this.showMultiMonth.set(false);
    }
  }

  toggleMultiMonth(): void {
    this.showMultiMonth.update(v => !v);
  }

  isMonthSelected(m: number): boolean {
    return this.selectedMonths().includes(m);
  }

  toggleMonthOption(m: number): void {
    const cur = this.selectedMonths();
    const next = cur.includes(m) ? cur.filter(x => x !== m) : [...cur, m].sort((a, b) => a - b);
    this.selectMonths(next);
  }

  /** The viewed month drives approval and export, so it must stay inside the selection. */
  private selectMonths(months: number[]): void {
    this.selectedMonths.set(months);
    if (months.length > 0 && !months.includes(this.month())) {
      this.changePeriod(months[0], this.year());
    }
  }

  selectQuarter(q: number): void {
    const start = (q - 1) * 3 + 1;
    this.selectMonths([start, start + 1, start + 2]);
  }

  selectAllMonths(): void {
    this.selectMonths([...this.months]);
  }

  clearSelectedMonths(): void {
    this.selectedMonths.set([]);
  }

  async runClassification(): Promise<void> {
    const code = this.taxCode();
    const url = this.endpoint('/run');
    const y = this.year();
    const targetMonths = this.selectedMonths().length > 0
      ? [...this.selectedMonths()].sort((a, b) => a - b)
      : [this.month()];
    this.showMultiMonth.set(false);
    this.error.set(null);
    this.notice.set(null);

    const batchTitle = targetMonths.length === 1
      ? `Phân loại & hạch toán (T${String(targetMonths[0]).padStart(2, '0')}.${y})`
      : `Phân loại & hạch toán (${targetMonths.length} tháng năm ${y})`;

    this.uploadManager.runManagedBatch('STEP5', code, batchTitle, targetMonths.length, async ctx => {
      let totalEntries = 0;
      let totalWarnings = 0;
      let totalBlockers = 0;
      let failedMonths: string[] = [];
      let details: string[] = [];
      let lastSnap: Step5PeriodSnapshotDto | null = null;
      const done = new Map<number, Step5PeriodSnapshotDto>();

      for (let i = 0; i < targetMonths.length; i++) {
        if (ctx.isCancelled()) {
          return {
            status: 'PARTIAL',
            message: `Đã hủy tác vụ sau ${i}/${targetMonths.length} tháng.`,
            detail: details.join('\n')
          };
        }
        const m = targetMonths[i];
        const periodLabel = `T${String(m).padStart(2, '0')}.${y}`;
        ctx.updateMessage(`Đang tổng hợp & phân loại ${periodLabel} (${i + 1}/${targetMonths.length})…`);
        try {
          const snap = await ctx.run(
            this.http.post<Step5PeriodSnapshotDto>(url, null, {
              params: { month: m, year: y, preserveManualEdits: true }
            })
          );
          totalEntries += snap.summary.totalEntries;
          totalWarnings += snap.gate2?.warningCount ?? 0;
          totalBlockers += snap.gate2?.blockerCount ?? 0;
          lastSnap = snap;
          done.set(m, snap);
          details.push(`${periodLabel}: ${snap.summary.totalEntries} CT (${snap.gate2?.passCount ?? 0} đạt, ${snap.gate2?.warningCount ?? 0} cần rà, ${snap.gate2?.blockerCount ?? 0} chặn)`);
        } catch (e: any) {
          if (ctx.isCancelled()) continue;
          failedMonths.push(periodLabel);
          details.push(`${periodLabel}: LỖI - ${e?.error?.message || e?.message || 'Không chạy được'}`);
        }
      }

      if (ctx.isCancelled()) return { status: 'PARTIAL', message: 'Đã dừng theo yêu cầu.' };
      // Người dùng có thể đã sang kỳ khác trong lúc chạy, nên chỉ cập nhật đúng kỳ đang xem.
      const displaySnap = y === this.year() && code === this.taxCode() ? done.get(this.month()) : undefined;
      if (displaySnap) {
        this.snapshot.set(displaySnap);
        this.page.set(1);
      }

      const msg = targetMonths.length === 1 && lastSnap
        ? `Đã phân loại ${lastSnap.summary.totalEntries} chứng từ kỳ T${String(lastSnap.month).padStart(2, '0')}.${y} (${lastSnap.gate2?.passCount ?? 0} đạt, ${lastSnap.gate2?.warningCount ?? 0} cần rà, ${lastSnap.gate2?.blockerCount ?? 0} chặn).`
        : `Đã chạy ${targetMonths.length - failedMonths.length}/${targetMonths.length} tháng (${y}): ${totalEntries} chứng từ, ${totalWarnings} cần rà, ${totalBlockers} chặn${failedMonths.length ? `, lỗi: ${failedMonths.join(', ')}` : ''}.`;

      if (failedMonths.length === targetMonths.length) {
        this.error.set(msg);
      } else {
        this.notice.set(msg);
      }

      const status = failedMonths.length === targetMonths.length
        ? 'ERROR'
        : (failedMonths.length > 0 || totalBlockers > 0 ? 'PARTIAL' : 'SUCCESS');

      return {
        status,
        message: msg,
        detail: targetMonths.length === 1 && lastSnap
          ? (lastSnap.gate2?.checks ?? []).map(c => `[${c.status}] #${c.index} ${c.title}: ${c.detail}`).join('\n')
          : details.join('\n')
      };
    });
  }

  async refreshGate2(): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      await firstValueFrom(
        this.http.get<Gate2ReportDto>(this.endpoint('/checks'), {
          params: { month: this.month(), year: this.year() }
        })
      );
      await this.load();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không chạy lại được kiểm tra đối chiếu.');
    } finally {
      this.busy.set(false);
    }
  }

  openEdit(entry: Step5EntryDto): void {
    this.editingEntry.set(entry);
    this.editForm = {
      debitAccount: entry.debitAccount,
      creditAccount: entry.creditAccount,
      vatAccount: entry.vatAccount,
      partnerCode: entry.partnerCode,
      partnerName: entry.partnerName,
      projectCode: entry.projectCode,
      amisVoucherType: entry.amisVoucherType,
      description: entry.description,
      declarationQuarter: entry.declarationQuarter,
      relatedInvoiceRef: entry.relatedInvoiceRef,
      isSharedVat: entry.isSharedVat,
      exchangeRate: (entry.exchangeRate ?? 1) > 1 ? entry.exchangeRate! : null,
      saveAsRule: false
    };
  }

  canConfirm(e: Step5EntryDto): boolean {
    return e.status === 'NEEDS_REVIEW' && e.sourceType.startsWith('BANK_') && ['DEFAULT', 'BUILTIN'].includes(e.matchOrigin);
  }

  async confirmEntry(e: Step5EntryDto): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      await firstValueFrom(
        this.http.post<Step5EntryDto>(this.endpoint(`/entries/${encodeURIComponent(e.entryId)}/confirm`), null, {
          params: { month: this.month(), year: this.year() }
        })
      );
      this.notice.set(`Đã xác nhận ${e.docNumber}: ${e.debitAccount} / ${e.creditAccount}.`);
      await this.load();
    } catch (err: any) {
      this.error.set(err?.error?.message || 'Không xác nhận được. Hãy thử lại.');
    } finally {
      this.busy.set(false);
    }
  }

  async saveEdit(): Promise<void> {
    const ed = this.editingEntry();
    if (!ed) return;
    this.busy.set(true);
    this.error.set(null);
    try {
      await firstValueFrom(
        this.http.put<Step5EntryDto>(this.endpoint(`/entries/${encodeURIComponent(ed.entryId)}`), this.editForm, {
          params: { month: this.month(), year: this.year() }
        })
      );
      this.notice.set(`Đã cập nhật định khoản ${ed.docNumber} và chạy lại kiểm tra đối chiếu.`);
      this.editingEntry.set(null);
      await this.load();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không lưu được định khoản.');
    } finally {
      this.busy.set(false);
    }
  }

  async submitGate3(): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      const snap = await firstValueFrom(
        this.http.post<Step5PeriodSnapshotDto>(this.endpoint('/submit'), null, {
          params: { month: this.month(), year: this.year() }
        })
      );
      this.snapshot.set(snap);
      this.notice.set(`Đã trình kỳ ${snap.periodKey} lên Kế toán trưởng phê duyệt.`);
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không thể trình duyệt.');
    } finally {
      this.busy.set(false);
    }
  }

  async approveGate3(): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      const snap = await firstValueFrom(
        this.http.post<Step5PeriodSnapshotDto>(this.endpoint('/approve'), { note: this.gate3Note }, {
          params: { month: this.month(), year: this.year() }
        })
      );
      this.snapshot.set(snap);
      this.gate3Note = '';
      const archive = this.canWrite();
      this.notice.set(`Kế toán trưởng đã phê duyệt kỳ ${snap.periodKey}.${archive ? ' Web đang đẩy bộ file AMIS lên Google Drive.' : ''}`);
      // Bản trên Drive luôn là bản đã duyệt. Lỗi thì thanh tiến trình báo, và vẫn còn nút đẩy lại ở tab Xuất AMIS.
      if (archive) void this.publishDrive();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không thể phê duyệt.');
    } finally {
      this.busy.set(false);
    }
  }

  async rejectGate3(): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      const snap = await firstValueFrom(
        this.http.post<Step5PeriodSnapshotDto>(this.endpoint('/reject'), { note: this.gate3Note }, {
          params: { month: this.month(), year: this.year() }
        })
      );
      this.snapshot.set(snap);
      this.gate3Note = '';
      this.notice.set(`Đã trả lại kỳ ${snap.periodKey} cho nhân viên rà soát.`);
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không thể trả lại kỳ này.');
    } finally {
      this.busy.set(false);
    }
  }

  readonly effectiveVatMonths = computed(() => {
    const sel = this.selectedMonths().filter(m => m >= 1 && m <= 12);
    if (sel.length === 0) return [this.month()];
    return [...new Set(sel)].sort((a, b) => a - b);
  });

  readonly vatPeriodDisplay = computed(() => {
    const sel = this.effectiveVatMonths();
    const y = this.year();
    if (sel.length === 12) return `năm ${y}`;
    if (sel.length === 1) return `T${String(sel[0]).padStart(2, '0')}/${y}`;
    if (sel.length === 3 && sel[1] === sel[0] + 1 && sel[2] === sel[0] + 2 && (sel[0] - 1) % 3 === 0) {
      const q = Math.floor((sel[0] - 1) / 3) + 1;
      return `Q${q}/${y}`;
    }
    const isContiguous = sel.every((m, i) => i === 0 || m === sel[i - 1] + 1);
    if (isContiguous) return `T${String(sel[0]).padStart(2, '0')}–T${String(sel[sel.length - 1]).padStart(2, '0')}/${y}`;
    return `${sel.map(m => `T${String(m).padStart(2, '0')}`).join(', ')}/${y}`;
  });

  readonly vatExportFileName = computed(() => `THL-Bang_ke_thue_${this.taxCode()}_${this.periodFileTag()}.xlsx`);

  readonly amisZipFileName = computed(() => `Bo_File_AMIS_${this.taxCode()}_${this.periodFileTag()}.zip`);

  private readonly periodFileTag = computed(() => {
    const sel = this.effectiveVatMonths();
    const y = this.year();
    if (sel.length === 12) return `${y}`;
    if (sel.length === 1) return `T${String(sel[0]).padStart(2, '0')}.${y}`;
    if (sel.length === 3 && sel[1] === sel[0] + 1 && sel[2] === sel[0] + 2 && (sel[0] - 1) % 3 === 0) {
      const q = Math.floor((sel[0] - 1) / 3) + 1;
      return `Q${q}.${y}`;
    }
    const isContiguous = sel.every((m, i) => i === 0 || m === sel[i - 1] + 1);
    const tag = isContiguous
      ? `T${String(sel[0]).padStart(2, '0')}-T${String(sel[sel.length - 1]).padStart(2, '0')}`
      : sel.map(m => `T${String(m).padStart(2, '0')}`).join('_');
    return `${tag}.${y}`;
  });

  async downloadVatWorkbook(): Promise<void> {
    const monthsParam = this.effectiveVatMonths().join(',');
    await this.downloadFile('/export-vat', this.vatExportFileName(), { months: monthsParam });
  }

  async downloadAmisZip(): Promise<void> {
    const monthsParam = this.effectiveVatMonths().join(',');
    await this.downloadFile('/export-amis-zip', this.amisZipFileName(), { months: monthsParam }, true);
  }

  private async downloadFile(path: string, fileName: string, extraParams: Record<string, string | number | boolean> = {}, askWhenBlocked = false): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      const blob = await firstValueFrom(
        this.http.get(this.endpoint(path), {
          params: { month: this.month(), year: this.year(), ...extraParams },
          responseType: 'blob'
        })
      );
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = fileName;
      a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 1000);
    } catch (e: any) {
      const message = await httpErrorMessage(e, 'Không xuất được tệp.');
      if (askWhenBlocked && e?.status === 409) {
        if (confirm(`${message}\n\nVẫn tải file để xem?`)) await this.downloadFile(path, fileName, { ...extraParams, allowBlocked: true });
        return;
      }
      this.error.set(message);
    } finally {
      this.busy.set(false);
    }
  }

  async publishDrive(): Promise<void> {
    const code = this.taxCode();
    const url = this.endpoint('/publish-drive');
    const m = this.month();
    const y = this.year();
    const blockers = this.snapshot()?.gate2?.blockerCount ?? 0;
    if (blockers > 0 && !confirm(`Tháng ${m}/${y} còn ${blockers} lỗi chặn, nhập AMIS có thể sai sổ.\n\nVẫn đẩy bộ file lên Drive?`)) return;
    this.uploadManager.runManagedBatch('STEP5', code, `Đẩy bộ file AMIS lên Drive (T${String(m).padStart(2, '0')}.${y})`, 1, async ctx => {
      ctx.updateMessage(`Đang tạo & tải bộ file AMIS lên Google Drive…`);
      const res = await ctx.run(
        this.http.post<{ message: string; driveArchived: boolean; fileNames?: string[] }>(url, null, {
          params: { month: m, year: y, allowBlocked: blockers > 0 }
        })
      );
      if (ctx.isCancelled()) return { status: 'PARTIAL', message: 'Đã hủy đẩy tệp lên Drive.' };
      return {
        status: res.driveArchived ? 'SUCCESS' : 'ERROR',
        message: res.message,
        detail: res.fileNames?.join('\n') || res.message
      };
    });
  }

  sourceLabel(s: string): string {
    switch (s) {
      case 'INVOICE_PURCHASE': return 'HĐ Mua';
      case 'INVOICE_SOLD': return 'HĐ Bán';
      case 'BANK_OUT': return 'NH · Chi';
      case 'BANK_IN': return 'NH · Thu';
      default: return 'Lương';
    }
  }

  statusLabel(s: string): string {
    switch (s) {
      case 'AUTO_MATCHED': return 'Đạt';
      case 'MANUALLY_EDITED': return 'Đã sửa tay';
      case 'BLOCKED': return 'Chặn';
      default: return 'Cần rà';
    }
  }

  approvalLabel(s?: string | null): string {
    switch (s) {
      case 'SUBMITTED': return 'Chờ KTT duyệt';
      case 'APPROVED': return 'Đã phê duyệt';
      case 'REJECTED': return 'Trả lại sửa';
      default: return 'Bản nháp';
    }
  }

  isForeignBank(e: Step5EntryDto): boolean {
    return e.sourceType.startsWith('BANK_') && !!e.currency && e.currency !== 'VND';
  }

  entryMoney(e: Step5EntryDto): string {
    if (!this.isForeignBank(e)) return `${this.formatMoney(e.totalAmount)} đ`;
    const original = `${(e.originalTotal ?? 0).toLocaleString('vi-VN')} ${e.currency}`;
    return (e.exchangeRate ?? 1) > 1 ? `${this.formatMoney(e.totalAmount)} đ (${original})` : `${original}, chưa có tỷ giá`;
  }

  formatMoney(val: number): string {
    return Math.round(val || 0).toLocaleString('vi-VN');
  }
}
