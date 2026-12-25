import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../../core/api-base-url';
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
  status: 'AUTO_MATCHED' | 'NEEDS_REVIEW' | 'MANUALLY_EDITED';
  reviewReason: string;
  updatedAtUtc: string;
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

interface Step5SummaryDto {
  totalEntries: number;
  autoMatchedCount: number;
  needsReviewCount: number;
  manuallyEditedCount: number;
  missingInvoicesCount: number;
  totalPurchaseAmount: number;
  totalSoldAmount: number;
  totalBankIn: number;
  totalBankOut: number;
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
}

@Component({
  standalone: true,
  selector: 'app-step5-panel',
  imports: [CommonModule, FormsModule, PaginationBarComponent],
  styles: [`
    :host { display: block; width: 100%; padding-bottom: 88px; }
    .s5-card { background: #fff; border: 1px solid #dbe5ee; border-radius: 12px; padding: 16px 18px; margin-bottom: 14px; box-shadow: 0 1px 2px rgba(15,23,42,.04); }
    .s5-head { display: flex; align-items: flex-start; justify-content: space-between; gap: 12px; flex-wrap: wrap; }
    .s5-head h3 { margin: 0; font-size: 16px; font-weight: 700; color: #0f172a; }
    .s5-sub { margin: 4px 0 0; font-size: 13px; color: #64748b; }
    .s5-actions { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
    .s5-btn { padding: 8px 13px; border-radius: 8px; border: 1px solid #cbd5e1; background: #fff; color: #0f172a; font-size: 13px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; gap: 6px; }
    .s5-btn:hover:not(:disabled) { background: #f1f5f9; }
    .s5-btn:disabled { opacity: .55; cursor: not-allowed; }
    .s5-btn-primary { background: #0f766e; border-color: #0f766e; color: #fff; }
    .s5-btn-primary:hover:not(:disabled) { background: #0d5f59; }
    .s5-btn-sm { padding: 5px 10px; font-size: 12px; }
    .s5-input, .s5-select { padding: 7px 10px; border-radius: 8px; border: 1px solid #cbd5e1; background: #fff; color: #0f172a; font-size: 13px; }
    .s5-kpis { display: grid; grid-template-columns: repeat(auto-fit, minmax(175px, 1fr)); gap: 10px; margin-top: 14px; }
    .s5-kpi { padding: 11px 14px; border-radius: 10px; background: #f8fafc; border: 1px solid #e2e8f0; }
    .s5-kpi small { display: block; color: #64748b; font-size: 12px; }
    .s5-kpi strong { display: block; margin-top: 3px; font-size: 18px; color: #0f172a; }
    .s5-kpi.warn { background: #fffbeb; border-color: #fde68a; }
    .s5-kpi.warn strong { color: #b45309; }
    .s5-kpi.ok { background: #ecfdf5; border-color: #a7f3d0; }
    .s5-kpi.ok strong { color: #047857; }
    .s5-banner { margin-top: 12px; padding: 10px 14px; border-radius: 10px; font-size: 13px; }
    .s5-banner.ok { background: #ecfdf5; border: 1px solid #a7f3d0; color: #065f46; }
    .s5-banner.err { background: #fef2f2; border: 1px solid #fecaca; color: #991b1b; }
    .s5-banner.warn { background: #fffbeb; border: 1px solid #fde68a; color: #92400e; }
    .s5-toolbar { display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; margin-bottom: 10px; }
    .s5-table-wrap { overflow-x: auto; border: 1px solid #e2e8f0; border-radius: 10px; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    th, td { padding: 9px 10px; border-bottom: 1px solid #e2e8f0; text-align: left; vertical-align: top; }
    th { background: #f8fafc; color: #64748b; font-weight: 600; white-space: nowrap; }
    tr:last-child td { border-bottom: 0; }
    .mono { font-family: ui-monospace, SFMono-Regular, Menlo, monospace; font-weight: 600; }
    .num { text-align: right; white-space: nowrap; font-variant-numeric: tabular-nums; }
    .pill { display: inline-block; padding: 2px 8px; border-radius: 999px; font-size: 11.5px; font-weight: 600; white-space: nowrap; }
    .pill.auto { background: #dcfce7; color: #166534; }
    .pill.review { background: #fef3c7; color: #92400e; }
    .pill.manual { background: #e0f2fe; color: #075985; }
    .pill.src { background: #f1f5f9; color: #334155; }
    .s5-edit-box { margin-bottom: 14px; padding: 14px; border-radius: 10px; background: #f8fafc; border: 1px solid #cbd5e1; }
    .s5-edit-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(170px, 1fr)); gap: 10px; margin-top: 10px; }
    .s5-edit-grid label { font-size: 12px; font-weight: 600; color: #334155; display: flex; flex-direction: column; gap: 4px; }
    .s5-empty { text-align: center; color: #64748b; padding: 24px 12px; font-size: 13px; }
  `],
  template: `
    <div class="s5-card">
      <div class="s5-head">
        <div>
          <h3>Bước 5 · Phân loại &amp; Hạch toán chứng từ · MST {{ taxCode() }}</h3>
          <p class="s5-sub">
            Tổng hợp Hóa đơn (Bước 1), Sao kê ngân hàng (Bước 2), Hợp đồng/Công trình CFlow (Bước 4) &amp; Quy tắc A5 để định khoản trước khi sang Bước 6 lập file AMIS.
          </p>
        </div>
        <div class="s5-actions">
          <select class="s5-select" [ngModel]="month()" (ngModelChange)="changePeriod($event, year())" [disabled]="busy()">
            @for (m of months; track m) {
              <option [value]="m">Tháng {{ m }}</option>
            }
          </select>
          <select class="s5-select" [ngModel]="year()" (ngModelChange)="changePeriod(month(), $event)" [disabled]="busy()">
            @for (y of years; track y) {
              <option [value]="y">Năm {{ y }}</option>
            }
          </select>
          @if (canWrite()) {
            <button type="button" class="s5-btn s5-btn-primary" [disabled]="busy()" (click)="runClassification()">
              <i class="fa-solid fa-wand-magic-sparkles" aria-hidden="true"></i>
              Chạy phân loại &amp; hạch toán
            </button>
          }
          <button type="button" class="s5-btn" [disabled]="busy()" (click)="load()">
            <i class="fa-solid fa-rotate-right" aria-hidden="true"></i> Làm mới
          </button>
        </div>
      </div>

      @if (notice()) { <div class="s5-banner ok">{{ notice() }}</div> }
      @if (error()) { <div class="s5-banner err">{{ error() }}</div> }

      @if (snapshot(); as snap) {
        <div class="s5-kpis">
          <div class="s5-kpi">
            <small>Tổng chứng từ kỳ {{ snap.periodKey }}</small>
            <strong>{{ snap.summary.totalEntries }}</strong>
          </div>
          <div class="s5-kpi ok">
            <small>Tự động đạt</small>
            <strong>{{ snap.summary.autoMatchedCount + snap.summary.manuallyEditedCount }}</strong>
          </div>
          <div class="s5-kpi" [class.warn]="snap.summary.needsReviewCount > 0">
            <small>Cần rà soát</small>
            <strong>{{ snap.summary.needsReviewCount }}</strong>
          </div>
          <div class="s5-kpi" [class.warn]="snap.summary.missingInvoicesCount > 0">
            <small>HĐ còn thiếu (theo CFlow)</small>
            <strong>{{ snap.summary.missingInvoicesCount }}</strong>
          </div>
          <div class="s5-kpi">
            <small>HĐ Mua vào / Bán ra</small>
            <strong style="font-size:14px;">{{ formatMoney(snap.summary.totalPurchaseAmount) }} / {{ formatMoney(snap.summary.totalSoldAmount) }} đ</strong>
          </div>
        </div>

        @if (snap.missingInvoices.length > 0) {
          <div class="s5-banner warn">
            <strong>Cảnh báo thiếu hóa đơn so với BBNT / ĐNTT (Bước 4):</strong>
            <ul style="margin:6px 0 0 18px;padding:0;">
              @for (al of snap.missingInvoices; track al.contractId + al.stageName) {
                <li>
                  HĐ <strong>{{ al.contractNo }}</strong> ({{ al.partnerName }}) · Công trình <span class="mono">{{ al.projectCode || '—' }}</span> ·
                  {{ al.stageName }} ({{ al.docDate }}) · {{ formatMoney(al.expectedTotal) }} đ — {{ al.reason }}
                </li>
              }
            </ul>
          </div>
        }
      }
    </div>

    <div class="s5-card">
      <div class="s5-toolbar">
        <div class="s5-actions">
          <input type="text" class="s5-input" style="min-width:230px;" placeholder="Tìm số CT, đối tác, công trình, TK..."
                 [ngModel]="query()" (ngModelChange)="query.set($event); page.set(1)" />
          <select class="s5-select" [ngModel]="sourceFilter()" (ngModelChange)="sourceFilter.set($event); page.set(1)">
            <option value="ALL">Tất cả nguồn chứng từ</option>
            <option value="INVOICE_PURCHASE">HĐ Mua vào</option>
            <option value="INVOICE_SOLD">HĐ Bán ra</option>
            <option value="BANK_OUT">Ngân hàng · Chi tiền</option>
            <option value="BANK_IN">Ngân hàng · Thu tiền</option>
          </select>
          <select class="s5-select" [ngModel]="statusFilter()" (ngModelChange)="statusFilter.set($event); page.set(1)">
            <option value="ALL">Mọi trạng thái</option>
            <option value="NEEDS_REVIEW">Chỉ xem dòng cần rà</option>
            <option value="AUTO_MATCHED">Tự động đạt</option>
            <option value="MANUALLY_EDITED">Đã sửa tay</option>
          </select>
        </div>
        @if (snapshot()?.generatedAtUtc) {
          <small style="color:#64748b;">Chạy lần cuối: {{ snapshot()!.generatedAtUtc | date:'dd/MM/yyyy HH:mm' }}</small>
        }
      </div>

      @if (editingEntry(); as ed) {
        <div class="s5-edit-box">
          <div class="s5-head">
            <div>
              <strong>Sửa định khoản · {{ ed.docNumber }} ({{ ed.docDate }})</strong>
              <div style="font-size:12.5px;color:#475569;">{{ ed.partnerName }} — {{ formatMoney(ed.totalAmount) }} đ</div>
            </div>
            <button type="button" class="s5-btn s5-btn-sm" (click)="editingEntry.set(null)">Đóng</button>
          </div>
          <div class="s5-edit-grid">
            <label>TK Nợ <input class="s5-input" [(ngModel)]="editForm.debitAccount" /></label>
            <label>TK Có <input class="s5-input" [(ngModel)]="editForm.creditAccount" /></label>
            <label>TK Thuế GTGT <input class="s5-input" [(ngModel)]="editForm.vatAccount" placeholder="1331 / 33311" /></label>
            <label>Mã đối tượng A2 <input class="s5-input" [(ngModel)]="editForm.partnerCode" /></label>
            <label>Mã công trình A3 <input class="s5-input" [(ngModel)]="editForm.projectCode" /></label>
            <label>Loại CT AMIS <input class="s5-input" [(ngModel)]="editForm.amisVoucherType" /></label>
          </div>
          <div style="margin-top:10px;display:flex;align-items:center;justify-content:space-between;gap:10px;flex-wrap:wrap;">
            <label style="display:flex;align-items:center;gap:6px;font-size:13px;color:#0f766e;font-weight:600;">
              <input type="checkbox" [(ngModel)]="editForm.saveAsRule" />
              Lưu thành quy tắc A5 để tự động định khoản cho kỳ sau
            </label>
            <button type="button" class="s5-btn s5-btn-primary" [disabled]="busy()" (click)="saveEdit()">Lưu định khoản</button>
          </div>
        </div>
      }

      <div class="s5-table-wrap">
        <table>
          <thead>
            <tr>
              <th>Ngày</th>
              <th>Nguồn</th>
              <th>Số CT</th>
              <th>Đối tượng (A2)</th>
              <th>Công trình (A3)</th>
              <th>Nợ / Có</th>
              <th class="num">Tổng tiền</th>
              <th>Trạng thái</th>
              @if (canWrite()) { <th>Thao tác</th> }
            </tr>
          </thead>
          <tbody>
            @for (e of pagedEntries(); track e.entryId) {
              <tr>
                <td style="white-space:nowrap;">{{ e.docDate }}</td>
                <td><span class="pill src">{{ sourceLabel(e.sourceType) }}</span></td>
                <td>
                  <div class="mono">{{ e.docNumber }}</div>
                  <div style="font-size:12px;color:#64748b;max-width:220px;">{{ e.description }}</div>
                </td>
                <td>
                  <div><strong>{{ e.partnerName || '—' }}</strong></div>
                  <div class="mono" style="font-size:12px;color:#475569;">
                    {{ e.partnerCode || 'Chưa có mã' }}
                    @if (e.partnerPendingAmis) { <span style="color:#b45309;">(Mới · Delta)</span> }
                  </div>
                </td>
                <td>
                  <span class="mono">{{ e.projectCode || '—' }}</span>
                </td>
                <td>
                  <div class="mono">{{ e.debitAccount }} / {{ e.creditAccount }}</div>
                  @if (e.vatAccount) { <div class="mono" style="font-size:11.5px;color:#64748b;">VAT: {{ e.vatAccount }}</div> }
                </td>
                <td class="num"><strong>{{ formatMoney(e.totalAmount) }}</strong></td>
                <td>
                  <span class="pill" [class.auto]="e.status === 'AUTO_MATCHED'" [class.review]="e.status === 'NEEDS_REVIEW'" [class.manual]="e.status === 'MANUALLY_EDITED'">
                    {{ statusLabel(e.status) }}
                  </span>
                  @if (e.reviewReason) {
                    <div style="font-size:11.5px;color:#b45309;margin-top:3px;max-width:190px;">{{ e.reviewReason }}</div>
                  }
                </td>
                @if (canWrite()) {
                  <td>
                    <button type="button" class="s5-btn s5-btn-sm" (click)="openEdit(e)">Sửa</button>
                  </td>
                }
              </tr>
            } @empty {
              <tr>
                <td [attr.colspan]="canWrite() ? 9 : 8" class="s5-empty">
                  Chưa có dữ liệu phân loại cho kỳ {{ month() }}/{{ year() }}. Bấm <strong>Chạy phân loại &amp; hạch toán</strong> ở góc trên bên phải để tổng hợp từ Bước 1–4.
                </td>
              </tr>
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
    </div>
  `
})
export class Step5PanelComponent {
  readonly taxCode = input.required<string>();
  readonly canWrite = input<boolean>(false);

  private readonly http = inject(HttpClient);
  readonly months = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
  readonly years = [2024, 2025, 2026, 2027];

  readonly month = signal(new Date().getMonth() + 1);
  readonly year = signal(new Date().getFullYear());
  readonly snapshot = signal<Step5PeriodSnapshotDto | null>(null);
  readonly query = signal('');
  readonly sourceFilter = signal('ALL');
  readonly statusFilter = signal('ALL');
  readonly page = signal(1);
  readonly pageSize = signal(20);
  readonly busy = signal(false);
  readonly notice = signal<string | null>(null);
  readonly error = signal<string | null>(null);
  readonly editingEntry = signal<Step5EntryDto | null>(null);

  editForm = {
    debitAccount: '',
    creditAccount: '',
    vatAccount: '',
    partnerCode: '',
    partnerName: '',
    projectCode: '',
    amisVoucherType: '',
    description: '',
    saveAsRule: true
  };

  readonly filteredEntries = computed(() => {
    const q = this.query().trim().toLowerCase();
    const sf = this.sourceFilter();
    const st = this.statusFilter();
    return (this.snapshot()?.entries ?? []).filter(e => {
      if (sf !== 'ALL' && e.sourceType !== sf) return false;
      if (st !== 'ALL' && e.status !== st) return false;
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

  constructor() {
    effect(() => {
      const code = this.taxCode();
      untracked(() => {
        if (code) void this.load();
      });
    });
  }

  private endpoint(suffix = ''): string {
    return `${apiBaseUrl()}/accounting-flow/${encodeURIComponent(this.taxCode())}/step5${suffix}`;
  }

  changePeriod(m: number, y: number): void {
    this.month.set(Number(m));
    this.year.set(Number(y));
    this.page.set(1);
    this.editingEntry.set(null);
    void this.load();
  }

  async load(): Promise<void> {
    if (!this.taxCode()) return;
    this.busy.set(true);
    this.error.set(null);
    try {
      const snap = await firstValueFrom(
        this.http.get<Step5PeriodSnapshotDto>(this.endpoint(), {
          params: { month: this.month(), year: this.year() }
        })
      );
      this.snapshot.set(snap);
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không tải được dữ liệu Bước 5.');
    } finally {
      this.busy.set(false);
    }
  }

  async runClassification(): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    this.notice.set(null);
    try {
      const snap = await firstValueFrom(
        this.http.post<Step5PeriodSnapshotDto>(this.endpoint('/run'), null, {
          params: { month: this.month(), year: this.year(), preserveManualEdits: true }
        })
      );
      this.snapshot.set(snap);
      this.page.set(1);
      this.notice.set(
        `Đã phân loại ${snap.summary.totalEntries} chứng từ kỳ ${snap.periodKey}: ${snap.summary.autoMatchedCount + snap.summary.manuallyEditedCount} đạt tự động, ${snap.summary.needsReviewCount} cần rà soát.`
      );
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không chạy được phân loại Bước 5.');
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
      saveAsRule: true
    };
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
      this.notice.set(
        this.editForm.saveAsRule
          ? `Đã cập nhật định khoản ${ed.docNumber} và lưu thành quy tắc A5 cho các kỳ sau.`
          : `Đã cập nhật định khoản ${ed.docNumber}.`
      );
      this.editingEntry.set(null);
      await this.load();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không lưu được định khoản.');
    } finally {
      this.busy.set(false);
    }
  }

  sourceLabel(s: string): string {
    switch (s) {
      case 'INVOICE_PURCHASE': return 'HĐ Mua vào';
      case 'INVOICE_SOLD': return 'HĐ Bán ra';
      case 'BANK_OUT': return 'NH · Chi';
      case 'BANK_IN': return 'NH · Thu';
      default: return 'Lương';
    }
  }

  statusLabel(s: string): string {
    switch (s) {
      case 'AUTO_MATCHED': return 'Tự động đạt';
      case 'MANUALLY_EDITED': return 'Đã sửa tay';
      default: return 'Cần rà soát';
    }
  }

  formatMoney(val: number): string {
    return Math.round(val || 0).toLocaleString('vi-VN');
  }
}
