import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { DomSanitizer, SafeResourceUrl } from '@angular/platform-browser';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../../core/api-base-url';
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
    .cf-tab { padding: 8px 14px; border-radius: 9px; border: 1px solid #cbd5e1; background: #fff; color: #334155; font-size: 13px; font-weight: 600; cursor: pointer; }
    .cf-tab.active { background: #0f766e; border-color: #0f766e; color: #fff; }
    .cf-card { background: #fff; border: 1px solid #dbe5ee; border-radius: 12px; padding: 16px 18px; box-shadow: 0 1px 2px rgba(15,23,42,.04); }
    .cf-head { display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; margin-bottom: 12px; }
    .cf-head h3 { margin: 0; font-size: 15px; font-weight: 700; color: #0f172a; }
    .cf-btn { padding: 7px 13px; border-radius: 8px; border: 1px solid #cbd5e1; background: #fff; color: #0f172a; font-size: 12.5px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; gap: 6px; }
    .cf-btn:hover:not(:disabled) { background: #f1f5f9; }
    .cf-btn:disabled { opacity: .55; cursor: not-allowed; }
    .cf-btn-primary { background: #0f766e; border-color: #0f766e; color: #fff; }
    .cf-btn-primary:hover:not(:disabled) { background: #0d5f59; }
    .cf-split { display: grid; grid-template-columns: 1fr 1.15fr; gap: 14px; align-items: start; }
    .cf-pdf-box { border: 1px solid #dbe5ee; border-radius: 10px; overflow: hidden; background: #f8fafc; height: 560px; display: flex; flex-direction: column; }
    .cf-pdf-box iframe { width: 100%; flex: 1; border: 0; }
    .cf-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
    .cf-field { display: flex; flex-direction: column; gap: 4px; font-size: 12px; font-weight: 600; color: #334155; }
    .origin { float:right; font-size:11px; padding:1px 6px; border-radius:6px; color:#475569; background:#eef2f6 }
    .origin.pdf { background:#ccfbef;color:#065f46 }
    .origin.contract { background:#dbeafe;color:#1e40af }
    .origin.acceptance { background:#ede9fe;color:#5b21b6 }
    .origin.rule { background:#fef3c7;color:#92400e }
    .origin.conflict { background:#fee2e2;color:#991b1b }
    .cf-field.full { grid-column: 1 / -1; }
    .cf-input, .cf-select { padding: 7px 9px; border-radius: 7px; border: 1px solid #cbd5e1; background: #fff; color: #0f172a; font-size: 13px; width: 100%; box-sizing: border-box; }
    .cf-alert { padding: 10px 14px; border-radius: 9px; font-size: 12.5px; font-weight: 500; border: 1px solid #99f6e4; background: #f0fdfa; color: #0f766e; margin-bottom: 10px; }
    .cf-alert.warn { border-color: #fde68a; background: #fffbeb; color: #92400e; }
    .cf-alert.err { border-color: #fecaca; background: #fef2f2; color: #b91c1c; }
    .cf-table-wrap { overflow-x: auto; border: 1px solid #e2e8f0; border-radius: 10px; }
    table { width: 100%; border-collapse: collapse; font-size: 12.5px; }
    th, td { padding: 8px 10px; border-bottom: 1px solid #e2e8f0; text-align: left; vertical-align: middle; }
    th { background: #f8fafc; color: #475569; font-weight: 600; white-space: nowrap; font-size: 11.5px; }
    tr:last-child td { border-bottom: 0; }
    .cf-num { text-align: right; font-variant-numeric: tabular-nums; white-space: nowrap; }
    .cf-pill { display: inline-flex; align-items: center; padding: 2px 8px; border-radius: 999px; font-size: 11px; font-weight: 700; background: #e0f2fe; color: #0369a1; }
    .cf-pill.ok { background: #dcfce7; color: #166534; }
    .cf-pill.warn { background: #fef3c7; color: #92400e; }
    .cf-kpi-row { display: grid; grid-template-columns: repeat(auto-fit, minmax(170px, 1fr)); gap: 10px; margin-bottom: 12px; }
    .cf-kpi { border: 1px solid #e2e8f0; border-radius: 10px; padding: 10px 12px; background: #f8fafc; }
    .cf-kpi small { display: block; font-size: 11.5px; color: #64748b; }
    .cf-kpi strong { font-size: 18px; color: #0f172a; }
    @media (max-width: 960px) { .cf-split { grid-template-columns: 1fr; } .cf-grid { grid-template-columns: 1fr; } }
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
                <button type="button" class="cf-btn cf-btn-primary" [disabled]="extracting()" (click)="pdfPick.click()">
                  <i class="fa-solid fa-wand-magic-sparkles" aria-hidden="true"></i>
                  {{ extracting() ? 'Đang đọc PDF…' : 'Chọn PDF đọc tự động' }}
                </button>
                <input #pdfPick type="file" accept=".pdf,.png,.jpg,.jpeg,.webp" hidden (change)="onPickPdf($event)" />
              }
            </div>
          </div>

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
                <div style="padding:8px 12px;border-bottom:1px solid #dbe5ee;font-size:12px;font-weight:600;display:flex;justify-content:space-between;">
                  <span>{{ selectedFileName() }}</span>
                  <span class="cf-pill">{{ form.engineUsed }}</span>
                </div>
                @if (previewUrl()) {
                  <iframe [src]="previewUrl()" title="Xem trước hồ sơ"></iframe>
                } @else {
                  <div style="padding:24px;text-align:center;color:#64748b;">Không có bản xem trước.</div>
                }
              </div>

              <div>
                <div class="cf-grid">
                  <label class="cf-field"><span>Loại hồ sơ <small class="origin" [class]="'origin ' + origin('docType')">{{ originLabel[origin('docType')] }}</small></span>
                    <select class="cf-select" [disabled]="!!linkedContractId" [(ngModel)]="form.docType">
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
                    <input class="cf-input" [(ngModel)]="form.contractNo" />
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
                    <input class="cf-input" list="cflow-projects-list" [(ngModel)]="form.projectCode" />
                    <datalist id="cflow-projects-list">
                      @for (p of projects(); track p.projectCode) {
                        <option [value]="p.projectCode">{{ p.projectName }}</option>
                      }
                    </datalist>
                  </label>
                  @if (isNewProject()) {
                    <label class="cf-field">Tên công trình mới (tạo A3 khi duyệt)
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
                  <label style="font-size:12.5px;color:#334155;display:inline-flex;align-items:center;gap:6px;">
                    @if (isChild()) {
                      <input type="checkbox" [(ngModel)]="reviewedWarnings" /> Đã đối chiếu bản gốc và các cảnh báo
                    } @else {
                    <input type="checkbox" [(ngModel)]="form.learnAlias" />
                    Nhớ địa chỉ cho mã vụ việc }
                  </label>
                  <button type="button" class="cf-btn cf-btn-primary" [disabled]="saving() || extracting() || (isChild() && !reviewedWarnings) || reviewErrors().length > 0 || !canWrite()" (click)="approveAndSave()">
                    <i class="fa-solid fa-check" aria-hidden="true"></i>
                    {{ saving() ? 'Đang lưu…' : 'Duyệt & Lưu' }}
                  </button>
                </div>
              </div>
            </div>
          } @else {
            <div style="padding:22px;text-align:center;color:#64748b;background:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;">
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
            <div style="padding:20px;text-align:center;color:#64748b;background:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;">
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
            <div style="padding:20px;text-align:center;color:#64748b;background:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;">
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
            <div style="display:flex;gap:10px;flex-wrap:wrap;font-size:12.5px;">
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

  readonly extracting = signal(false);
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
      if (code && code !== this.lastCode) {
        this.lastCode = code;
        this.draftCompany = '';
        this.selectedFileName.set('');
        this.projects.set([]);
        this.warnings.set([]);
        untracked(() => {
          void this.loadProjects();
          void this.loadContracts();
          void this.loadPnl();
          void this.loadStats();
        });
      }
    });
  }

  private base(): string {
    return `${apiBaseUrl()}/cflow/${encodeURIComponent(this.taxCode())}`;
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

  async onPickPdf(ev: Event): Promise<void> {
    const inputEl = ev.target as HTMLInputElement | null;
    const file = inputEl?.files?.[0];
    if (inputEl) inputEl.value = '';
    if (!file) return;

    if (this.rawObjectUrl) URL.revokeObjectURL(this.rawObjectUrl);
    this.rawObjectUrl = URL.createObjectURL(file);
    this.previewUrl.set(this.sanitizer.bypassSecurityTrustResourceUrl(this.rawObjectUrl));
    const company = this.taxCode();
    this.draftCompany = '';
    this.newProjectName = '';
    this.selectedFileName.set(file.name);
    this.extracting.set(true);
    this.notice.set('');
    this.noticeErr.set(false);
    this.warnings.set([]);

    try {
      const fd = new FormData();
      fd.append('file', file, file.name);
      const res = await firstValueFrom(this.http.post<ExtractResponse>(`${this.base()}/contracts/extract`, fd));
      if (company !== this.taxCode()) return;
      this.draftCompany = company;
      const d = res.draft;
      this.sources = d.sources ?? {};
      this.conflicts = d.conflictFields ?? [];
      this.linkedContractId = d.linkedContractId;
      this.linkedMilestoneId = d.linkedMilestoneId;
      this.reviewedWarnings = false;
      this.form = {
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
      this.initial = {...this.form};
      this.warnings.set(d.engineUsed === 'OCR_FAILED' ? ['Không đọc được bản scan. Chọn PDF tối đa 12 trang hoặc kiểm tra và nhập tay.'] : d.docType === 'HDKT' ? [] : d.warnings || []);
    } catch (e: any) {
      this.noticeErr.set(true);
      this.notice.set(e?.error?.message || 'Không trích xuất được thông tin hồ sơ.');
    } finally {
      this.extracting.set(false);
    }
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
    if (this.isNewProject() && !window.confirm('Tạo mã A3 ' + this.form.projectCode + ' cho ' + this.newProjectName + '?')) return;
    this.saving.set(true);
    this.notice.set('');
    this.noticeErr.set(false);
    try {
      await firstValueFrom(this.http.post(`${this.base()}/contracts/approve`, {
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
      }));
      this.notice.set('Đã duyệt và lưu hồ sơ.');
      await Promise.all([this.loadProjects(), this.loadContracts(), this.loadPnl(), this.loadStats()]);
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
