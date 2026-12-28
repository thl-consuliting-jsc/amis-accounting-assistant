import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { DomSanitizer, SafeResourceUrl } from '@angular/platform-browser';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../../core/api-base-url';
import { DriveUploadManagerService, ManagedBatchContext } from '../../core/storage/drive-upload-manager.service';
import { PgliteVaultService } from '../../core/storage/pglite-vault.service';
import { DraftStore } from '../../core/work/draft-store';
import { ScreenHistory } from '../../core/work/screen-history';
import { PaginationBarComponent } from '../../shared/pagination-bar.component';

interface ProjectRow {
  projectCode: string;
  projectName: string;
  customerTaxCode: string;
  customerName: string;
  siteAddress: string;
  year: number;
  status: string;
  openingWip154: number;
}

interface ContractRow {
  id: string;
  projectCode: string;
  direction: string;
  docType: string;
  contractNo: string;
  contractType: string;
  contractDate: string | null;
  partnerTaxCode: string;
  partnerName: string;
  siteAddress: string;
  preTaxAmount: number;
  vatRate: number;
  vatAmount: number;
  totalAmount: number;
  paymentTerms: string;
  status: string;
  fileName: string;
  engineUsed: string;
  approvedBy: string | null;
}

interface ProjectPnLRow {
  projectCode: string;
  year: number;
  projectName: string;
  contractType: string;
  customerName: string;
  customerTaxCode: string;
  contractNo: string;
  netRevenue: number;
  outputVat: number;
  totalRevenueWithVat: number;
  openingWip154: number;
  material621: number;
  labor622: number;
  overhead627: number;
  subcontract331: number;
  totalWip154Period: number;
  costOfGoodsSold: number;
  endingWip154: number;
  grossProfit: number;
  costToRevenueRatioPct: number;
  status: string;
  contractCount: number;
  milestoneCount: number;
}

interface TrainingStats {
  storageBackend: string;
  totalSamples: number;
  verifiedSamples: number;
  targetForLocalFineTune: number;
  localRuleCount: number;
  localModelCount: number;
  cloudApiCount: number;
  zeroEditAccuracyPct: number;
  cloudApiConfigured: boolean;
  localModelConfigured: boolean;
}

/** Hồ sơ đã gửi lên Drive (từ màn hình tổng quan hoặc bảng trên) mà chưa ai đọc và duyệt. */
interface WaitingDocument { id: string; fileName: string; uploadedAtUtc: string; }

interface ExtractResponse {
  sampleId: string;
  fileSha256: string;
  draft: {
    docType: string;
    direction: string;
    contractNo: string;
    contractType: string;
    contractDate: string | null;
    partnerTaxCode: string;
    partnerName: string;
    partnerBankAccount: string;
    partnerBankName: string;
    siteAddress: string;
    suggestedProjectCode: string;
    preTaxAmount: number;
    vatRate: number;
    vatAmount: number;
    totalAmount: number;
    paymentTerms: string;
    warrantyMonths: number | null;
    stageName: string;
    dueDate: string | null;
    engineUsed: string;
    confidence: string;
    localOcrText: string;
    sources?: Record<string,string>;
    conflictFields?: string[];
    linkedContractId?: string;
    linkedMilestoneId?: string;
    costBucket?: string;
    warnings: string[];
  };
}

@Component({
  standalone: true,
  selector: 'app-cflow-contracts-panel',
  imports: [CommonModule, FormsModule, PaginationBarComponent],
  styles: [`
    :host { display: block; margin-top: 14px; }
    .cf-shell { max-width: 1320px; margin: 0 auto; display: flex; flex-direction: column; gap: 14px; }
    .cf-tabs { display: flex; gap: 8px; flex-wrap: wrap; align-items: center; }
    .cf-tab { padding: 8px 14px; border-radius: 8px; border: 1px solid var(--ui-border-strong); background: #fff; color: var(--ui-body); font-size: 13px; font-weight: 600; cursor: pointer; }
    .cf-tab.active { background: var(--ui-primary); border-color: var(--ui-primary); color: #fff; }
    .cf-card { background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; padding: 16px 18px; box-shadow: 0 1px 2px rgba(15,23,42,.04); }
    .cf-head { display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; margin-bottom: 12px; }
    .cf-head h3 { margin: 0; font-size: 16px; font-weight: 700; color: var(--ui-ink); }
    .cf-btn { padding: 7px 13px; border-radius: 8px; border: 1px solid var(--ui-border-strong); background: #fff; color: var(--ui-ink); font-size: 13px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; gap: 6px; }
    .cf-btn { max-width: 100%; overflow-wrap: anywhere; text-align: left; }
    .cf-btn:hover:not(:disabled) { background: var(--ui-surface-2); }
    .cf-btn:disabled { opacity: .55; cursor: not-allowed; }
    .cf-btn-primary { background: var(--ui-primary); border-color: var(--ui-primary); color: #fff; }
    .cf-btn-primary:hover:not(:disabled) { background: var(--ui-primary-dark); }
    .cf-split { display: grid; grid-template-columns: 1fr 1.15fr; gap: 14px; align-items: start; }
    .cf-pdf-box { border: 1px solid var(--ui-border); border-radius: 12px; overflow: hidden; background: var(--ui-surface); height: 560px; display: flex; flex-direction: column; }
    .cf-pdf-box iframe { width: 100%; flex: 1; border: 0; }
    .cf-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
    .cf-field { display: flex; flex-direction: column; gap: 4px; font-size: 12px; font-weight: 600; color: var(--ui-body); }
    .origin { float:right; font-size:12px; padding:1px 6px; border-radius:8px; color:var(--ui-sub); background:var(--ui-surface-2) }
    .origin.pdf { background:var(--ui-soft);color:var(--ui-ok) }
    .origin.contract { background:var(--ui-info-chip);color:var(--ui-info) }
    .origin.acceptance { background:#ede9fe;color:#5b21b6 }
    .origin.rule { background:var(--ui-warn-chip);color:var(--ui-warn) }
    .origin.conflict { background:var(--ui-danger-chip);color:var(--ui-danger) }
    .cf-field.full { grid-column: 1 / -1; }
    .cf-input, .cf-select { padding: 7px 9px; border-radius: 8px; border: 1px solid var(--ui-border-strong); background: #fff; color: var(--ui-ink); font-size: 13px; width: 100%; box-sizing: border-box; }
    .cf-alert { padding: 10px 14px; border-radius: 8px; font-size: 13px; font-weight: 500; border: 1px solid var(--ui-line); background: var(--ui-softer); color: var(--ui-primary); margin-bottom: 10px; }
    .cf-alert.warn { border-color: var(--ui-warn-line); background: var(--ui-warn-soft); color: var(--ui-warn); }
    .cf-alert.err { border-color: var(--ui-danger-line); background: var(--ui-danger-soft); color: var(--ui-danger); }
    .cf-table-wrap { overflow-x: auto; border: 1px solid var(--ui-border); border-radius: 12px; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    th, td { padding: 8px 10px; border-bottom: 1px solid var(--ui-border); text-align: left; vertical-align: middle; }
    th { background: var(--ui-surface); color: var(--ui-sub); font-weight: 600; white-space: nowrap; font-size: 12px; }
    tr:last-child td { border-bottom: 0; }
    @media (max-width: 1100px) { .cf-table-wrap > table { min-width: 1040px; } }
    .cf-num { text-align: right; font-variant-numeric: tabular-nums; white-space: nowrap; }
    .cf-pill { display: inline-flex; align-items: center; padding: 2px 8px; border-radius: 999px; font-size: 12px; font-weight: 700; background: var(--ui-info-soft); color: var(--ui-info); }
    .cf-pill.ok { background: var(--ui-ok-chip); color: var(--ui-ok); }
    .cf-pill.warn { background: var(--ui-warn-chip); color: var(--ui-warn); }
    .cf-kpi-row { display: grid; grid-template-columns: repeat(auto-fit, minmax(170px, 1fr)); gap: 10px; margin-bottom: 12px; }
    .cf-kpi { border: 1px solid var(--ui-border); border-radius: 12px; padding: 10px 12px; background: var(--ui-surface); }
    .cf-kpi small { display: block; font-size: 12px; color: var(--ui-muted); }
    .cf-kpi strong { font-size: 18px; color: var(--ui-ink); }
    @media (max-width: 960px) { .cf-split { grid-template-columns: minmax(0, 1fr); } }
    @media (max-width: 640px) { .cf-card { padding: 12px 10px; } .cf-grid { grid-template-columns: minmax(0, 1fr); } .cf-pdf-box { height: 60dvh; } }
  `],
  template: `
    <div class="cf-shell">
      <div class="cf-tabs">
        <button type="button" class="cf-tab" [class.active]="tab() === 'EXTRACT'" (click)="tab.set('EXTRACT')">
          Đọc &amp; duyệt hồ sơ
        </button>
        <button type="button" class="cf-tab" [class.active]="tab() === 'CONTRACTS'" (click)="tab.set('CONTRACTS'); loadContracts()">
          Hợp đồng ({{ contracts().length }})
        </button>
        <button type="button" class="cf-tab" [class.active]="tab() === 'PNL'" (click)="tab.set('PNL'); loadPnl()">
          Doanh thu - Giá vốn ({{ pnlRows().length }})
        </button>
        <button type="button" class="cf-tab" [class.active]="tab() === 'AI_DATA'" (click)="tab.set('AI_DATA'); loadStats()">
          Dữ liệu AI ({{ stats()?.verifiedSamples || 0 }}/{{ stats()?.targetForLocalFineTune || 500 }})
        </button>
      </div>

      @if (notice()) {
        <div role="status" class="cf-alert" [class.err]="noticeErr()">{{ notice() }}</div>
      }

      <!-- TAB 1: SPLIT-VIEW ĐỌC PDF & DUYỆT NHANH -->
      @if (tab() === 'EXTRACT') {
        <section class="cf-card">
          <div class="cf-head">
            <h3>Đọc &amp; duyệt hồ sơ hợp đồng</h3>
            <div style="display:flex;gap:8px;align-items:center;flex-wrap:wrap;">
              @if (canWrite()) {
                <button type="button" class="cf-btn cf-btn-primary" [disabled]="extracting() || saving()" (click)="pdfPick.click()">
                  <i class="fa-solid fa-wand-magic-sparkles" aria-hidden="true"></i>
                  {{ extracting() ? 'Đang đọc PDF…' : 'Chọn một hoặc nhiều PDF' }}
                </button>
                <input #pdfPick type="file" multiple accept=".pdf,.png,.jpg,.jpeg,.webp" hidden (change)="onPickPdf($event)" />
              }
            </div>
          </div>

          @if (canWrite() && waiting().length && !extracting() && !selectedFileName()) {
            <div class="cf-alert warn">
              <strong>{{ waiting().length }} hồ sơ đã gửi nhưng chưa đọc và duyệt</strong>
              <div style="display:flex;gap:6px;flex-wrap:wrap;margin-top:8px">
                @for (w of waitingShown(); track w.id) {
                  <button type="button" class="cf-btn" [disabled]="saving()" (click)="readStored([w])">Đọc {{ w.fileName }}</button>
                }
                @if (waiting().length > 1) {
                  <button type="button" class="cf-btn cf-btn-primary" [disabled]="saving()" (click)="readStored(waitingShown())">Đọc chung {{ waitingShown().length }} hồ sơ</button>
                }
              </div>
              @if (waiting().length > waitingShown().length) { <div style="margin-top:8px">Đang hiện {{ waitingShown().length }} hồ sơ mới nhất. Duyệt xong sẽ hiện tiếp.</div> }
            </div>
          }
          @if (progress()) { <div class="cf-alert" role="status">{{ progress() }}</div> }
          @if (batch.length > 1) {
            <div class="cf-alert">
              <strong>{{ batch.length }} hồ sơ · Chọn từng tệp để kiểm tra trước khi duyệt chung</strong>
              <div style="display:flex;gap:6px;flex-wrap:wrap;margin-top:8px">
                @for (row of batch; track row.form.fileSha256; let i=$index) {
                  <button type="button" class="cf-btn" [class.cf-btn-primary]="active===i" [disabled]="saving()" (click)="openRow(i)">
                    {{ i+1 }}. {{ row.form.docType }} · {{ row.form.contractNo || 'Thiếu số' }} · {{ row.file.name }}
                    @if(row.draft.warnings.length){ ⚠ {{ row.draft.warnings.length }} }
                  </button>
                }
              </div>
            </div>
          }
          @if (isChild() && selectedFileName() && !extracting()) {
            <div class="cf-alert">{{ linkedContractId ? 'Đã liên kết hợp đồng ' + initial['contractNo'] : 'Chưa liên kết hợp đồng gốc' }}
              {{ linkedMilestoneId ? ' · Đã khớp biên bản nghiệm thu' : '' }}</div>
          }
          @if (warnings().length > 0) {
            <div class="cf-alert warn">
              @for (w of warnings(); track w) {
                <div>• {{ w }}</div>
              }
            </div>
          }

          @if (reviewErrors().length) {
            <div class="cf-alert warn" role="alert">
              @for (err of reviewErrors(); track err) { <div>{{ err }}</div> }
            </div>
          }
          @if (selectedFileName() && !extracting()) {
            <div class="cf-split">
              <div class="cf-pdf-box">
                <div style="padding:8px 12px;border-bottom:1px solid var(--ui-border);font-size:12px;font-weight:600;display:flex;justify-content:space-between;gap:8px;">
                  <span style="min-width:0;overflow-wrap:anywhere;">{{ selectedFileName() }}</span>
                  <span class="cf-pill">{{ form.engineUsed }}</span>
                </div>
                @if (previewUrl()) {
                  <iframe [src]="previewUrl()" title="Xem trước hồ sơ"></iframe>
                } @else {
                  <div style="padding:24px;text-align:center;color:var(--ui-muted);">Không có bản xem trước.</div>
                }
              </div>

              <div>
                <div class="cf-grid">
                  <label class="cf-field"><span>Loại hồ sơ <small class="origin" [class]="'origin ' + origin('docType')">{{ originLabel[origin('docType')] }}</small></span>
                    <select class="cf-select" [disabled]="batch.length > 1 || !!linkedContractId" [(ngModel)]="form.docType">
                      <option value="HDKT">Hợp đồng kinh tế</option>
                      <option value="PLHD">Phụ lục hợp đồng</option>
                      <option value="BBNT">Biên bản nghiệm thu</option>
                      <option value="DNTT">Đề nghị thanh toán</option>
                      <option value="QT">Quyết toán</option>
                    </select>
                  </label>
                  <label class="cf-field"><span>Chiều giao dịch <small class="origin" [class]="'origin ' + origin('direction')">{{ originLabel[origin('direction')] }}</small></span>
                    <select class="cf-select" [(ngModel)]="form.direction" (ngModelChange)="onDirectionChange()">
                      <option value="PURCHASE">Đầu vào</option>
                      <option value="SALE">Đầu ra</option>
                    </select>
                  </label>
                  <label class="cf-field"><span>Số hợp đồng <small class="origin" [class]="'origin ' + origin('contractNo')">{{ originLabel[origin('contractNo')] }}</small></span>
                    <input class="cf-input" [readonly]="batch.length > 1" [(ngModel)]="form.contractNo" />
                  </label>
                  <label class="cf-field"><span>Ngày chứng từ <small class="origin" [class]="'origin ' + origin('contractDate')">{{ originLabel[origin('contractDate')] }}</small></span>
                    <input type="date" class="cf-input" [(ngModel)]="form.contractDate" />
                  </label>
                  <label class="cf-field"><span>MST đối tác <small class="origin" [class]="'origin ' + origin('partnerTaxCode')">{{ originLabel[origin('partnerTaxCode')] }}</small></span>
                    <input class="cf-input" [(ngModel)]="form.partnerTaxCode" />
                  </label>
                  <label class="cf-field"><span>Tên NCC / Khách hàng <small class="origin" [class]="'origin ' + origin('partnerName')">{{ originLabel[origin('partnerName')] }}</small></span>
                    <input class="cf-input" [(ngModel)]="form.partnerName" />
                  </label>
                  <label class="cf-field"><span>Mã vụ việc <small class="origin" [class]="'origin ' + origin('projectCode')">{{ originLabel[origin('projectCode')] }}</small></span>
                    <input class="cf-input" list="cflow-projects-list" [readonly]="batch.length > 1 && isChild()" [(ngModel)]="form.projectCode" />
                    <datalist id="cflow-projects-list">
                      @for (p of projects(); track p.projectCode) {
                        <option [value]="p.projectCode">{{ p.projectName }}</option>
                      }
                    </datalist>
                  </label>
                  @if (isNewProject() && !(batch.length > 1 && isChild())) {
                    <label class="cf-field">Tên công trình mới
                      <input class="cf-input" [(ngModel)]="newProjectName" />
                    </label>
                  }
                  <label class="cf-field"><span>Tài khoản hạch toán <small class="origin" [class]="'origin ' + origin('costBucket')">{{ originLabel[origin('costBucket')] }}</small></span>
                    <select class="cf-select" [(ngModel)]="form.costBucket">
                      <option value="REV_511">Doanh thu (511)</option>
                      <option value="MAT_621">Vật liệu (621)</option>
                      <option value="LABOR_622">Nhân công (622)</option>
                      <option value="CPC_627">Chi phí chung (627)</option>
                      <option value="SUB_331">Thuê ngoài (331)</option>
                    </select>
                  </label>
                  <label class="cf-field full"><span>Địa chỉ thi công <small class="origin" [class]="'origin ' + origin('siteAddress')">{{ originLabel[origin('siteAddress')] }}</small></span>
                    <input class="cf-input" [(ngModel)]="form.siteAddress" />
                  </label>
                  <label class="cf-field"><span>Thuế suất GTGT (%) <small class="origin" [class]="'origin ' + origin('vatRate')">{{ originLabel[origin('vatRate')] }}</small></span>
                    <input type="number" class="cf-input" [(ngModel)]="form.vatRate" />
                  </label>
                  <label class="cf-field"><span>Bảo hành (tháng) <small class="origin" [class]="'origin ' + origin('warrantyMonths')">{{ originLabel[origin('warrantyMonths')] }}</small></span>
                    <input type="number" class="cf-input" [(ngModel)]="form.warrantyMonths" />
                  </label>
                  <label class="cf-field"><span>Số tài khoản đối tác <small class="origin" [class]="'origin ' + origin('partnerBankAccount')">{{ originLabel[origin('partnerBankAccount')] }}</small></span>
                    <input class="cf-input" [(ngModel)]="form.partnerBankAccount" />
                  </label>
                  <label class="cf-field"><span>Ngân hàng đối tác <small class="origin" [class]="'origin ' + origin('partnerBankName')">{{ originLabel[origin('partnerBankName')] }}</small></span>
                    <input class="cf-input" [(ngModel)]="form.partnerBankName" />
                  </label>
                  <label class="cf-field"><span>Trước thuế (đ) <small class="origin" [class]="'origin ' + origin('preTaxAmount')">{{ originLabel[origin('preTaxAmount')] }}</small></span>
                    <input type="number" class="cf-input" [(ngModel)]="form.preTaxAmount" (ngModelChange)="recalcTotal()" />
                  </label>
                  <label class="cf-field"><span>Thuế GTGT (đ) <small class="origin" [class]="'origin ' + origin('vatAmount')">{{ originLabel[origin('vatAmount')] }}</small></span>
                    <input type="number" class="cf-input" [(ngModel)]="form.vatAmount" (ngModelChange)="recalcTotal()" />
                  </label>
                  <label class="cf-field"><span>Tổng thanh toán (đ) <small class="origin" [class]="'origin ' + origin('totalAmount')">{{ originLabel[origin('totalAmount')] }}</small></span>
                    <input type="number" class="cf-input" [(ngModel)]="form.totalAmount" />
                  </label>
                  <label class="cf-field"><span>Giai đoạn / Đợt <small class="origin" [class]="'origin ' + origin('stageName')">{{ originLabel[origin('stageName')] }}</small></span>
                    <input class="cf-input" [(ngModel)]="form.stageName" />
                  </label>
                  <label class="cf-field full"><span>Thời gian thanh toán <small class="origin" [class]="'origin ' + origin('paymentTerms')">{{ originLabel[origin('paymentTerms')] }}</small></span>
                    <input class="cf-input" [(ngModel)]="form.paymentTerms" />
                  </label>
                </div>

                <div style="display:flex;justify-content:space-between;align-items:center;margin-top:14px;gap:10px;flex-wrap:wrap;">
                  <label style="font-size:13px;color:var(--ui-body);display:inline-flex;align-items:center;gap:6px;">
                    @if (isChild() && batch.length > 1) { Xác nhận chung khi duyệt bộ hồ sơ } @else if (isChild()) {
                      <input type="checkbox" [(ngModel)]="reviewedWarnings" /> Đã đối chiếu bản gốc và các cảnh báo
                    } @else {
                    <input type="checkbox" [(ngModel)]="form.learnAlias" />
                    Nhớ địa chỉ cho mã vụ việc }
                  </label>
                  <button type="button" class="cf-btn cf-btn-primary" [disabled]="saving() || extracting() || (batch.length < 2 && isChild() && !reviewedWarnings) || reviewErrors().length > 0 || !canWrite()" (click)="approveAndSave()">
                    <i class="fa-solid fa-check" aria-hidden="true"></i>
                    {{ saving() ? 'Đang lưu…' : batch.length > 1 ? 'Duyệt cả bộ (' + batch.length + ')' : 'Duyệt & Lưu' }}
                  </button>
                </div>
              </div>
            </div>
          } @else {
            <div style="padding:22px;text-align:center;color:var(--ui-muted);background:var(--ui-surface);border:1px solid var(--ui-border);border-radius:12px;">
              Chưa chọn tệp PDF.
            </div>
          }
        </section>
      }

      <!-- TAB 2: DANH SÁCH HỢP ĐỒNG ĐÃ DUYỆT -->
      @if (tab() === 'CONTRACTS') {
        <section class="cf-card">
          <div class="cf-head">
            <h3>Hợp đồng đã duyệt ({{ contracts().length }})</h3>
            <button type="button" class="cf-btn" (click)="loadContracts()">Làm mới</button>
          </div>
          @if (contracts().length === 0) {
            <div style="padding:20px;text-align:center;color:var(--ui-muted);background:var(--ui-surface);border:1px solid var(--ui-border);border-radius:12px;">
              Chưa có hợp đồng nào được duyệt.
            </div>
          } @else {
            <div class="cf-table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>Mã vụ việc</th>
                    <th>Số HĐ</th>
                    <th>Chiều</th>
                    <th>MST Đối tác</th>
                    <th>Đối tác</th>
                    <th class="cf-num">Trước thuế</th>
                    <th class="cf-num">VAT</th>
                    <th class="cf-num">Tổng TT</th>
                    <th>Nguồn đọc</th>
                  </tr>
                </thead>
                <tbody>
                  @for (c of pagedContracts(); track c.id) {
                    <tr>
                      <td><strong>{{ c.projectCode || '—' }}</strong></td>
                      <td>{{ c.contractNo || '—' }}</td>
                      <td><span class="cf-pill" [class.ok]="c.direction === 'SALE'">{{ c.direction === 'SALE' ? 'Đầu ra' : 'Đầu vào' }}</span></td>
                      <td style="font-family:ui-monospace,monospace;">{{ c.partnerTaxCode || '—' }}</td>
                      <td>{{ c.partnerName || '—' }}</td>
                      <td class="cf-num">{{ fmt(c.preTaxAmount) }}</td>
                      <td class="cf-num">{{ fmt(c.vatAmount) }}</td>
                      <td class="cf-num"><strong>{{ fmt(c.totalAmount) }}</strong></td>
                      <td><span class="cf-pill">{{ c.engineUsed }}</span></td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
            <app-pagination-bar
              [total]="contracts().length"
              [page]="cPage()"
              [pageSize]="cPageSize()"
              unit="hợp đồng"
              (pageChange)="cPage.set($event)"
              (pageSizeChange)="cPageSize.set($event); cPage.set(1)" />
          }
        </section>
      }

      <!-- TAB 3: BẢNG DOANH THU - GIÁ VỐN CÔNG TRÌNH -->
      @if (tab() === 'PNL') {
        <section class="cf-card">
          <div class="cf-head">
            <h3>Bảng theo dõi Doanh thu - Giá vốn công trình</h3>
            <button type="button" class="cf-btn" (click)="loadPnl()">Làm mới</button>
          </div>
          @if (pnlRows().length === 0) {
            <div style="padding:20px;text-align:center;color:var(--ui-muted);background:var(--ui-surface);border:1px solid var(--ui-border);border-radius:12px;">
              Chưa có công trình nào.
            </div>
          } @else {
            <div class="cf-table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>Năm</th>
                    <th>Mã vụ việc</th>
                    <th>Tên công trình</th>
                    <th>Khách hàng</th>
                    <th class="cf-num">Doanh thu thuần</th>
                    <th class="cf-num">VAT ra</th>
                    <th class="cf-num">VL (621)</th>
                    <th class="cf-num">NC (622)</th>
                    <th class="cf-num">CPC (627)</th>
                    <th class="cf-num">Thuê ngoài (331)</th>
                    <th class="cf-num">Tổng 154 P/S</th>
                    <th class="cf-num">Giá vốn</th>
                    <th class="cf-num">Dư 154 CK</th>
                    <th class="cf-num">Lợi nhuận</th>
                    <th>Trạng thái</th>
                  </tr>
                </thead>
                <tbody>
                  @for (r of pagedPnl(); track r.projectCode) {
                    <tr>
                      <td>{{ r.year }}</td>
                      <td><strong>{{ r.projectCode }}</strong></td>
                      <td>{{ r.projectName }}</td>
                      <td>{{ r.customerName || '—' }}</td>
                      <td class="cf-num">{{ fmt(r.netRevenue) }}</td>
                      <td class="cf-num">{{ fmt(r.outputVat) }}</td>
                      <td class="cf-num">{{ fmt(r.material621) }}</td>
                      <td class="cf-num">{{ fmt(r.labor622) }}</td>
                      <td class="cf-num">{{ fmt(r.overhead627) }}</td>
                      <td class="cf-num">{{ fmt(r.subcontract331) }}</td>
                      <td class="cf-num"><strong>{{ fmt(r.totalWip154Period) }}</strong></td>
                      <td class="cf-num">{{ fmt(r.costOfGoodsSold) }}</td>
                      <td class="cf-num">{{ fmt(r.endingWip154) }}</td>
                      <td class="cf-num"><strong>{{ fmt(r.grossProfit) }}</strong></td>
                      <td><span class="cf-pill" [class.ok]="r.status === 'da xong'">{{ r.status }}</span></td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
            <app-pagination-bar
              [total]="pnlRows().length"
              [page]="pPage()"
              [pageSize]="pPageSize()"
              unit="công trình"
              (pageChange)="pPage.set($event)"
              (pageSizeChange)="pPageSize.set($event); pPage.set(1)" />
          }
        </section>
      }

      <!-- TAB 4: KHO DATASET TỰ HỌC AI -->
      @if (tab() === 'AI_DATA') {
        <section class="cf-card">
          <div class="cf-head">
            <h3>Dữ liệu đào tạo AI</h3>
            <div style="display:flex;gap:8px;flex-wrap:wrap;">
              <button type="button" class="cf-btn" (click)="loadStats()">Làm mới</button>
              <button type="button" class="cf-btn cf-btn-primary" (click)="exportJsonl()">
                <i class="fa-solid fa-download" aria-hidden="true"></i>
                Xuất JSONL
              </button>
            </div>
          </div>

          @if (stats(); as st) {
            <div class="cf-kpi-row">
              <div class="cf-kpi"><small>Mẫu đã duyệt</small><strong>{{ st.verifiedSamples }} / {{ st.targetForLocalFineTune }}</strong></div>
              <div class="cf-kpi"><small>Tỷ lệ đúng sẵn</small><strong>{{ st.zeroEditAccuracyPct }}%</strong></div>
              <div class="cf-kpi"><small>Local Rule</small><strong>{{ st.localRuleCount }}</strong></div>
              <div class="cf-kpi"><small>Local AI</small><strong>{{ st.localModelCount }}</strong></div>
              <div class="cf-kpi"><small>Gemini Vision</small><strong>{{ st.cloudApiCount }}</strong></div>
            </div>
            <div style="display:flex;gap:10px;flex-wrap:wrap;font-size:13px;">
              <span class="cf-pill" [class.ok]="st.cloudApiConfigured" [class.warn]="!st.cloudApiConfigured">
                Gemini: {{ st.cloudApiConfigured ? 'Đã kết nối' : 'Chưa kết nối' }}
              </span>
              <span class="cf-pill" [class.ok]="st.localModelConfigured">
                Local AI: {{ st.localModelConfigured ? 'Đã kết nối' : 'Chưa bật' }}
              </span>
            </div>
          }
        </section>
      }
    </div>
  `
})
export class CFlowContractsPanelComponent {
  readonly taxCode = input.required<string>();
  readonly canWrite = input<boolean>(false);

  private readonly http = inject(HttpClient);
  private readonly sanitizer = inject(DomSanitizer);

  readonly tab = signal<'EXTRACT' | 'CONTRACTS' | 'PNL' | 'AI_DATA'>('EXTRACT');
  readonly projects = signal<ProjectRow[]>([]);
  readonly contracts = signal<ContractRow[]>([]);
  readonly pnlRows = signal<ProjectPnLRow[]>([]);
  readonly stats = signal<TrainingStats | null>(null);

  private readonly uploads = inject(DriveUploadManagerService);
  private readonly vault = inject(PgliteVaultService);
  readonly waiting = signal<WaitingDocument[]>([]);
  readonly waitingShown = computed(() => this.waiting().slice(0, 10));
  private readonly drafts = inject(DraftStore);
  /** Lượt đọc PDF của công ty này. Đọc chạy ở tác vụ chung nên chuyển tab không mất kết quả. */
  private readonly reading = computed(() => this.drafts.get(`CONTRACT|${this.taxCode()}`, () => ({
    extracting: signal(false), progress: signal(''), error: signal(''),
    ready: signal<{ file: File; res: ExtractResponse }[]>([])
  })));
  get extracting() { return this.reading().extracting; }
  get progress() { return this.reading().progress; }
  readonly saving = signal(false);
  readonly notice = signal('');
  readonly noticeErr = signal(false);
  readonly warnings = signal<string[]>([]);
  readonly selectedFileName = signal('');
  readonly previewUrl = signal<SafeResourceUrl | null>(null);
  private rawObjectUrl: string | null = null;

  readonly cPage = signal(1);
  readonly cPageSize = signal(20);
  readonly pPage = signal(1);
  readonly pPageSize = signal(20);
  readonly pagedContracts = computed(() => this.contracts().slice((this.cPage() - 1) * this.cPageSize(), this.cPage() * this.cPageSize()));
  readonly pagedPnl = computed(() => this.pnlRows().slice((this.pPage() - 1) * this.pPageSize(), this.pPage() * this.pPageSize()));

  private draftCompany = '';
  newProjectName = '';
  isNewProject(): boolean {
    const code = this.form.projectCode.trim().toUpperCase();
    return !!code && !this.projects().some(p => p.projectCode.toUpperCase() === code);
  }

  linkedContractId?: string;
  linkedMilestoneId?: string;
  reviewedWarnings = false;
  initial: Record<string,unknown> = {};
  sources: Record<string,string> = {};
  conflicts: string[] = [];
  originLabel: Record<string,string> = {pdf:'PDF / OCR', contract:'Hợp đồng', acceptance:'Nghiệm thu', rule:'Suy luận', a3:'A3', conflict:'Cần kiểm tra', manual:'Đã sửa', missing:'Chưa có'};
  origin(key:string): string {
    const value = (this.form as Record<string,unknown>)[key];
    if (this.initial[key] !== value) return 'manual';
    if (this.conflicts.includes(key)) return 'conflict';
    if (value == null || value === '' || value === 0) return 'missing';
    return this.sources[key] || 'pdf';
  }
  isChild() { return ['BBNT','DNTT','QT'].includes(this.form.docType); }

  reviewErrors(): string[] {
    const f = this.form;
    if (this.extracting() || !this.selectedFileName()) return [];
    if (this.draftCompany !== this.taxCode()) return ['Hãy chọn lại PDF cho MST hiện tại.'];
    if (this.isChild()) {
      if (!this.linkedContractId || this.initial['contractNo'] !== f.contractNo) return ['Duyệt hợp đồng gốc rồi đọc lại PDF để liên kết.'];
      if (!f.contractDate || !f.projectCode || !f.partnerTaxCode || !f.partnerName) return ['Thiếu ngày, vụ việc hoặc đối tác.'];
      if (!(f.preTaxAmount > 0) || f.totalAmount !== f.preTaxAmount + f.vatAmount ||
          Math.round(f.preTaxAmount * f.vatRate / 100) !== f.vatAmount) return ['Kiểm tra tiền trước thuế, thuế và tổng thanh toán.'];
      return [];
    }
    if (f.docType !== 'HDKT') return [];
    const errors: string[] = [];
    if (!f.contractNo.trim() || !f.contractDate) errors.push('Bổ sung số hợp đồng và ngày ký.');
    if (!f.partnerName.trim() || !/^\d{10}(?:-?\d{3})?$/.test(f.partnerTaxCode.trim()) ||
        f.partnerTaxCode.trim().replace('-', '') === this.taxCode().replace('-', ''))
      errors.push('Kiểm tra tên và MST đối tác. Không dùng MST của công ty đang mở.');
    if (!f.siteAddress.trim() || !f.projectCode.trim() || (this.isNewProject() && !this.newProjectName.trim()))
      errors.push('Điền địa chỉ, chọn mã A3 hoặc nhập mã và tên công trình mới.');
    if (!(f.preTaxAmount > 0) || f.vatRate == null || f.vatRate < 0 || f.vatRate > 100 ||
        Math.round(f.preTaxAmount * f.vatRate / 100) !== f.vatAmount)
      errors.push('Thuế GTGT phải bằng tiền trước thuế nhân thuế suất, làm tròn đến đồng.');
    if (f.preTaxAmount + f.vatAmount !== f.totalAmount)
      errors.push('Tổng thanh toán phải bằng tiền trước thuế cộng thuế GTGT.');
    if (!f.paymentTerms.trim()) errors.push('Bổ sung điều khoản thanh toán.');
    if ((f.warrantyMonths ?? 0) < 0) errors.push('Thời gian bảo hành không hợp lệ.');
    return errors;
  }

  form = {
    sampleId: '',
    fileSha256: '',
    docType: 'HDKT',
    direction: 'PURCHASE',
    contractNo: '',
    contractType: 'Thi công',
    contractDate: '',
    partnerTaxCode: '',
    partnerName: '',
    partnerBankAccount: '',
    partnerBankName: '',
    siteAddress: '',
    projectCode: '',
    preTaxAmount: 0,
    vatRate: 8,
    vatAmount: 0,
    totalAmount: 0,
    paymentTerms: '',
    warrantyMonths: null as number | null,
    stageName: 'Hợp đồng gốc',
    dueDate: '',
    costBucket: 'MAT_621',
    engineUsed: 'LOCAL_RULE',
    localOcrText: '',
    teacherOutputJson: '',
    learnAlias: true
  };

  private lastCode = '';

  constructor() {
    effect(() => {
      const code = this.taxCode();
      if (code !== this.lastCode) {
        this.lastCode = code;
        this.resetBatch();
        this.draftCompany = '';
        this.selectedFileName.set('');
        this.projects.set([]);
        this.warnings.set([]);
        this.waiting.set([]);
        untracked(() => {
          void this.loadWaiting();
          void this.loadProjects();
          void this.loadContracts();
          void this.loadPnl();
          void this.loadStats();
        });
      }
    });
    const screens = inject(ScreenHistory);
    const tabs = ['EXTRACT', 'CONTRACTS', 'PNL', 'AI_DATA'] as const;
    const setTab = (v: Record<string, string>) => this.tab.set(tabs.find(t => t === v['hd']) ?? 'EXTRACT');
    setTab(screens.initial('STEP4'));
    screens.bind(s => s === 'STEP4', () => ({ hd: this.tab() === 'EXTRACT' ? '' : this.tab() }), setTab);
    // Vừa gửi thêm hoặc xóa hồ sơ ở bảng phía trên thì cập nhật danh sách chờ đọc.
    let seen = this.uploads.lastCompleted()?.tick ?? 0;
    effect(() => {
      const done = this.uploads.lastCompleted();
      if (!done || done.tick === seen || done.taxCode !== this.taxCode()) return;
      seen = done.tick;
      untracked(() => void this.loadWaiting());
    });
    effect(() => {
      const { ready, error } = this.reading();
      const rows = ready(), message = error();
      untracked(() => {
        if (message) {
          this.noticeErr.set(true);
          this.notice.set(message);
          error.set('');
        } else if (rows.length) {
          this.resetBatch();
          this.batch = rows.map(({ file, res }) => {
            const form = this.makeForm(res);
            return { file, draft: res.draft, form, initial: { ...form }, name: '' };
          });
          this.draftCompany = this.taxCode();
          this.openRow(0, false);
        }
      });
    });
  }

  private base(): string {
    return `${apiBaseUrl()}/cflow/${encodeURIComponent(this.taxCode())}`;
  }

  async loadWaiting(): Promise<void> {
    const code = this.taxCode();
    const rows = await firstValueFrom(this.http.get<WaitingDocument[]>(`${this.base()}/contracts/waiting`)).catch(() => []);
    if (code === this.taxCode()) this.waiting.set(rows);
  }

  async loadProjects(): Promise<void> {
    try { this.projects.set(await firstValueFrom(this.http.get<ProjectRow[]>(`${this.base()}/projects`))); }
    catch { this.projects.set([]); }
  }

  async loadContracts(): Promise<void> {
    try { this.contracts.set(await firstValueFrom(this.http.get<ContractRow[]>(`${this.base()}/contracts`))); }
    catch { this.contracts.set([]); }
  }

  async loadPnl(): Promise<void> {
    try { this.pnlRows.set(await firstValueFrom(this.http.get<ProjectPnLRow[]>(`${this.base()}/projects/pnl`))); }
    catch { this.pnlRows.set([]); }
  }

  async loadStats(): Promise<void> {
    try { this.stats.set(await firstValueFrom(this.http.get<TrainingStats>(`${this.base()}/training/stats`))); }
    catch { this.stats.set(null); }
  }

  private makeForm(res:ExtractResponse) {
      const d=res.draft;
      return {
        sampleId: res.sampleId,
        fileSha256: res.fileSha256,
        docType: d.docType || 'HDKT',
        direction: d.direction || 'PURCHASE',
        contractNo: d.contractNo || '',
        contractType: d.contractType || 'Thi công',
        contractDate: d.contractDate || '',
        partnerTaxCode: d.partnerTaxCode || '',
        partnerName: d.partnerName || '',
        partnerBankAccount: d.partnerBankAccount || '',
        partnerBankName: d.partnerBankName || '',
        siteAddress: d.siteAddress || '',
        projectCode: d.suggestedProjectCode || '',
        preTaxAmount: d.preTaxAmount || 0,
        vatRate: d.vatRate ?? 0,
        vatAmount: d.vatAmount || 0,
        totalAmount: d.totalAmount || 0,
        paymentTerms: d.paymentTerms || '',
        warrantyMonths: d.warrantyMonths,
        stageName: d.stageName || 'Hợp đồng gốc',
        dueDate: d.dueDate || '',
        costBucket: d.costBucket || (d.direction === 'SALE' ? 'REV_511' : 'MAT_621'),
        engineUsed: d.engineUsed || 'LOCAL_RULE',
        localOcrText: d.localOcrText || '',
        teacherOutputJson: JSON.stringify(d),
        learnAlias: true
      };
  }

  batch: Array<{file:File; draft:ExtractResponse['draft']; form:CFlowContractsPanelComponent['form']; initial:Record<string,unknown>; name:string}> = [];
  active = 0;
  private pickId = 0;
  private resetBatch() {
    this.pickId++;
    this.batch=[];
    this.selectedFileName.set('');
    this.previewUrl.set(null);
    if(this.rawObjectUrl) URL.revokeObjectURL(this.rawObjectUrl);
    this.rawObjectUrl='';
    this.reviewedWarnings=false;
  }
  ngOnDestroy() { this.resetBatch(); }

  onPickPdf(ev: Event): void {
    const input = ev.target as HTMLInputElement;
    const files = Array.from(input.files ?? []);
    input.value = '';
    this.read(files.map(file => ({ name: file.name, open: async () => file })));
  }

  readStored(docs: WaitingDocument[]): void {
    const url = `${apiBaseUrl()}/identity/drive/${encodeURIComponent(this.taxCode())}/files/`;
    this.read(docs.map(d => ({
      name: d.fileName,
      open: async ctx => {
        const blob = await ctx.run(this.http.get(url + d.id, { responseType: 'blob' }));
        const type = /\.pdf$/i.test(d.fileName) ? 'application/pdf' : `image/${d.fileName.split('.').pop()!.toLowerCase().replace('jpg', 'jpeg')}`;
        return new File([blob], d.fileName, { type });
      }
    })));
  }

  private read(files: { name: string; open: (ctx: ManagedBatchContext) => Promise<File> }[]): void {
    if (!files.length || this.saving() || this.extracting()) return;
    this.resetBatch();
    this.notice.set('');
    this.noticeErr.set(false);
    this.warnings.set([]);
    const reading = this.reading(), base = this.base();
    reading.ready.set([]);
    reading.error.set('');
    reading.extracting.set(true);
    this.uploads.runManagedBatch('STEP4', this.taxCode(), `Đọc hồ sơ hợp đồng (${files.length} PDF)`, files.length, async ctx => {
      const say = (text: string) => { reading.progress.set(text); ctx.updateMessage(text); };
      const records = new Map<string, { file: File; res: ExtractResponse }>();
      try {
        for (const source of files) {
          say(`Đang đọc ${records.size + 1}/${files.length}: ${source.name}`);
          const file = await source.open(ctx);
          const fd = new FormData();
          fd.append('file', file, file.name);
          if (files.length > 1) fd.append('previewOnly', 'true');
          const res = await ctx.run(this.http.post<ExtractResponse>(base + '/contracts/extract', fd));
          if (records.has(res.fileSha256)) throw new Error('Tệp trùng nội dung: ' + file.name);
          records.set(res.fileSha256, { file, res });
        }
        const rows = Array.from(records.values(), v => v.res);
        say('Đang liên kết hồ sơ…');
        const sorted = files.length === 1 ? rows : await ctx.run(this.http.post<ExtractResponse[]>(base + '/contracts/batch-preview', rows));
        reading.ready.set(sorted.map(({ fileSha256, draft }) => {
          const { file, res } = records.get(fileSha256)!;
          return { file, res: { ...res, draft } };
        }));
        return { status: 'SUCCESS', message: `Đã đọc ${files.length} PDF. Mở mục Hợp đồng, NT, QT để duyệt.` };
      } catch (e: any) {
        const message = e?.error?.message || e?.message || 'Không đọc được hồ sơ.';
        reading.error.set(message);
        return { status: 'ERROR', message };
      } finally {
        reading.extracting.set(false);
        reading.progress.set('');
      }
    });
  }

  private syncBatch() {
    this.batch[this.active].name=this.newProjectName;
    const key=(n:string)=>n.toUpperCase().replace(/Đ/g,'D').replace(/\s/g,'');
    for(const row of this.batch) {
      if(row.form.docType==='HDKT') continue;
      const parent=this.batch.find(x=>x.form.docType==='HDKT' && key(x.form.contractNo)===key(row.form.contractNo));
      if(!parent) continue;
      row.form.projectCode=parent.form.projectCode;
      row.initial['projectCode']=parent.form.projectCode;
      row.form.direction=parent.form.direction;
      row.form.costBucket=parent.form.costBucket;
      for(const k of ['partnerTaxCode','partnerName','partnerBankName','partnerBankAccount','siteAddress','paymentTerms','warrantyMonths'] as const) {
        if(row.draft.sources?.[k]==='contract' && row.form[k]===row.initial[k]){
          Object.assign(row.form,{[k]:parent.form[k]});
          row.initial[k]=parent.form[k];
        }
      }
    }
  }

  openRow(index:number,remember=true) {
    if(remember) this.syncBatch();
    this.active=index;
    const row=this.batch[index],d=row.draft;
    this.form=row.form;
    this.initial=row.initial;
    this.newProjectName=row.name;
    this.sources=d.sources ?? {};
    this.conflicts=d.conflictFields ?? [];
    this.linkedContractId=d.linkedContractId;
    this.linkedMilestoneId=d.linkedMilestoneId;
    this.selectedFileName.set(row.file.name);
    if(this.rawObjectUrl) URL.revokeObjectURL(this.rawObjectUrl);
    this.rawObjectUrl=URL.createObjectURL(row.file);
    this.previewUrl.set(this.sanitizer.bypassSecurityTrustResourceUrl(this.rawObjectUrl));
    this.warnings.set(d.engineUsed==='OCR_FAILED' ? ['Không đọc được bản scan. Kiểm tra và nhập tay.'] : d.docType==='HDKT'?[]:d.warnings || []);
  }

  /** Chạy qua thanh tiến trình chung; đang ghi hồ sơ nên chỉ cho chạy nền, không cho dừng giữa chừng. */
  private runSave(count: number, job: (ctx: ManagedBatchContext) => Promise<string>): Promise<void> {
    return new Promise((resolve, reject) => this.uploads.runManagedBatch('STEP4', this.taxCode(), `Duyệt hồ sơ hợp đồng (${count})`, count, async ctx => {
      try {
        const message = await job(ctx);
        resolve();
        return { status: 'SUCCESS', message };
      } catch (e: any) {
        reject(e);
        return { status: 'ERROR', message: e?.error?.message || 'Chưa duyệt được hồ sơ.' };
      }
    }, { cancellable: false }));
  }

  /** Lưu bản gốc lên Drive trước khi duyệt. Trả về mã file Drive theo thứ tự, hoặc null nếu người dùng dừng lại. */
  private async storeOriginals(ctx: ManagedBatchContext, url: string, rows: { file: File; form: CFlowContractsPanelComponent['form'] }[]): Promise<(string | undefined)[] | null> {
    const ids: (string | undefined)[] = [];
    const failed: string[] = [];
    for (const { file, form } of rows) {
      ctx.updateMessage(`Đang lưu bản gốc ${ids.length + 1}/${rows.length}: ${file.name}`);
      const [year, month] = (form.contractDate || new Date().toISOString()).split('-').map(Number);
      const body = new FormData();
      body.append('files', file, file.name);
      body.append('overridesJson', JSON.stringify([{ docType: form.docType, year, month, fromContract: true }]));
      try {
        const item = (await ctx.run(this.http.post<{ items: { success: boolean; error?: string; driveFileId?: string }[] }>(url, body))).items[0];
        if (!item?.success || !item.driveFileId) throw new Error(item?.error || 'Drive chưa nhận file.');
        ids.push(item.driveFileId);
      } catch (e: any) {
        ids.push(undefined);
        failed.push(`${file.name}: ${e?.error?.message || e?.message || 'Drive chưa nhận file.'}`);
      }
    }
    if (failed.length && !window.confirm(`Chưa lưu được bản gốc lên Drive:\n${failed.join('\n')}\n\nVẫn duyệt số liệu mà không có bản gốc trên Drive?`)) return null;
    return ids;
  }

  private originalsUrl(): string {
    return `${apiBaseUrl()}/identity/drive/${encodeURIComponent(this.taxCode())}/step-documents/STEP4/upload`;
  }

  private savedText(count: number, ids: (string | undefined)[]): string {
    const missing = ids.filter(x => !x).length;
    return `Đã duyệt ${count} hồ sơ` + (missing ? `, ${missing} hồ sơ chưa có bản gốc trên Drive.` : ', bản gốc đã lưu trên Drive.');
  }

  async saveBatch() {
    this.syncBatch();
    const id=this.pickId;
    const missing=this.batch.findIndex(row=>row.form.docType!=='HDKT' && !row.draft.linkedContractId);
    if(missing>=0){this.openRow(missing);return;}
    const payload=this.batch.map(row=>({...row.form,fileName:row.file.name,
      contractId:row.draft.linkedContractId,linkedMilestoneId:row.draft.linkedMilestoneId,
      reviewedWarnings:true,newProjectName:row.name.trim() || null}));
    const issues=this.batch.flatMap(row=>(row.draft.warnings||[]).map(w=>row.file.name+' — '+w));
    const summary=this.batch.map(r=>r.form.docType+' · '+r.form.contractNo+' · '+r.form.projectCode+' · '+Number(r.form.totalAmount).toLocaleString('vi-VN')+' đ'+(r.name?' · Tạo A3 '+r.name:'')).join('\n');
    if(!window.confirm('Duyệt '+payload.length+' hồ sơ cho MST '+this.taxCode()+'?\n'+summary+'\n\n'+issues.join('\n')+'\nXác nhận đã đối chiếu toàn bộ bản gốc và cảnh báo.')) return;
    const reading=this.reading();
    this.saving.set(true);
    try {
      const url=this.base()+'/contracts/batch-approve',originals=this.originalsUrl(),rows=this.batch,code=this.taxCode();
      let done='';
      await this.runSave(payload.length,async ctx=>{
        const ids=await this.storeOriginals(ctx,originals,rows);
        if(!ids) return 'Chưa duyệt hồ sơ nào.';
        ctx.updateMessage('Đang duyệt…');
        await ctx.run(this.http.post(url,payload.map((p,i)=>({...p,driveFileId:ids[i] ?? null}))));
        // Xóa trước khi kiểm tra màn hình còn mở không, để quay lại không duyệt trùng.
        reading.ready.set([]);
        return done=this.savedText(payload.length,ids);
      });
      if(!done) return;
      void this.vault.checkAndSyncBankFromDrive(code).catch(()=>undefined);
      if(id!==this.pickId) return;
      this.resetBatch();
      this.noticeErr.set(false);
      this.notice.set(done);
      await Promise.all([this.loadWaiting(),this.loadProjects(),this.loadContracts(),this.loadPnl(),this.loadStats()]);
    }catch(e:any){
      if(id!==this.pickId) return;
      const msg=e?.error?.message || 'Không xác nhận được kết quả. Kiểm tra danh sách hợp đồng trước khi thử lại.';
      const at=this.batch.findIndex(r=>msg.startsWith(r.file.name+' —'));
      if(at>=0) this.openRow(at);
      this.noticeErr.set(true);
      this.notice.set(msg);
    }finally{this.saving.set(false);}
  }

  onDirectionChange(): void {
    this.form.costBucket = this.form.direction === 'SALE' ? 'REV_511' : 'MAT_621';
  }

  recalcTotal(): void {
    if (this.isChild()) return;
    this.form.totalAmount = (Number(this.form.preTaxAmount) || 0) + (Number(this.form.vatAmount) || 0);
  }

  async approveAndSave(): Promise<void> {
    if (this.saving() || this.extracting() || this.draftCompany !== this.taxCode() || this.reviewErrors().length) return;
    if (this.batch.length > 1) return this.saveBatch();
    if (this.isNewProject() && !window.confirm('Tạo mã A3 ' + this.form.projectCode + ' cho ' + this.newProjectName + '?')) return;
    const reading = this.reading();
    this.saving.set(true);
    this.notice.set('');
    this.noticeErr.set(false);
    try {
      const url = `${this.base()}/contracts/approve`, originals = this.originalsUrl(), code = this.taxCode(), id = this.pickId;
      const rows = this.batch.slice(0, 1);
      const body = {
        ...this.form,
        contractId: this.linkedContractId,
        linkedMilestoneId: this.linkedMilestoneId,
        reviewedWarnings: this.reviewedWarnings,
        newProjectName: this.isNewProject() ? this.newProjectName.trim() : null,
        fileName: this.selectedFileName(),
        preTaxAmount: Number(this.form.preTaxAmount) || 0,
        vatRate: Number(this.form.vatRate) || 0,
        vatAmount: Number(this.form.vatAmount) || 0,
        totalAmount: Number(this.form.totalAmount) || 0
      };
      let done = '';
      await this.runSave(1, async ctx => {
        const ids = await this.storeOriginals(ctx, originals, rows);
        if (!ids) return 'Chưa duyệt hồ sơ nào.';
        ctx.updateMessage('Đang duyệt…');
        await ctx.run(this.http.post(url, { ...body, driveFileId: ids[0] ?? null }));
        reading.ready.set([]);
        return done = this.savedText(1, ids);
      });
      if (!done) return;
      void this.vault.checkAndSyncBankFromDrive(code).catch(() => undefined);
      if (id !== this.pickId) return;
      this.resetBatch();
      this.notice.set(done);
      await Promise.all([this.loadWaiting(), this.loadProjects(), this.loadContracts(), this.loadPnl(), this.loadStats()]);
    } catch (e: any) {
      this.noticeErr.set(true);
      this.notice.set(e?.error?.message || 'Không lưu được hồ sơ hợp đồng.');
    } finally {
      this.saving.set(false);
    }
  }

  async exportJsonl(): Promise<void> {
    try {
      const blob = await firstValueFrom(this.http.get(`${this.base()}/training/export.jsonl`, { responseType: 'blob' }));
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = `THL_TrainingDataset_${this.taxCode()}.jsonl`;
      a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 1000);
    } catch {
      this.noticeErr.set(true);
      this.notice.set('Không xuất được tệp JSONL.');
    }
  }

  fmt(n: number): string {
    return new Intl.NumberFormat('vi-VN').format(Math.round(n || 0));
  }
}
