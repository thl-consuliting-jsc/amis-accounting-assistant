import { MonthTarget, MonthTargetStore, monthUnknown, periodSuffix } from '../../core/work/month-target';
import { ScreenHistory } from '../../core/work/screen-history';
import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../../core/api-base-url';
import { DraftStore } from '../../core/work/draft-store';
import { DriveUploadManagerService } from '../../core/storage/drive-upload-manager.service';
import { DocumentPreviewModalComponent, PreviewTarget } from './document-preview-modal.component';

export type StepDocKind = 'STEP3' | 'STEP4';

interface StepDocCatalogItem {
  code: string;
  label: string;
}

interface StepDocInspectResult {
  step: string;
  originalFileName: string;
  sizeBytes: number;
  category: string;
  docType: string;
  partner: string | null;
  year: number;
  month: number;
  suggestedFileName: string;
  targetDrivePath: string;
  managedKey: string;
  warnings: string[];
}

interface StepDocUploadItemResult {
  originalFileName: string;
  success: boolean;
  error: string | null;
  driveFileId: string | null;
  fileName: string | null;
  drivePath: string | null;
  updatedExisting: boolean;
}

interface StepDocBatchUploadResult {
  step: string;
  total: number;
  succeeded: number;
  updated: number;
  failed: number;
  items: StepDocUploadItemResult[];
}

interface StoredStepDoc {
  id: string;
  name: string;
  bytes: number;
  created?: string;
  category?: string;
  uploadedBy?: string | null;
}

interface StagedStepFile {
  id: string;
  file: File;
  inspect: StepDocInspectResult;
  docType: string;
  partner: string;
  year: number;
  month: number;
  uploadStatus: 'PENDING' | 'UPLOADING' | 'SAVED' | 'UPDATED' | 'ERROR';
  uploadMessage?: string;
}

@Component({
  standalone: true,
  selector: 'app-step-documents-panel',
  imports: [CommonModule, FormsModule, DocumentPreviewModalComponent],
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

    .kpi-strip { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 14px; padding: 8px 20px 14px; }
    .kpi-card { background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; padding: 14px 16px; display: flex; align-items: center; gap: 14px; box-shadow: 0 1px 2px rgba(15, 23, 42, .03); }
    .kpi-icon { width: 44px; height: 44px; border-radius: 12px; display: inline-grid; place-items: center; font-size: 18px; flex: 0 0 44px; }
    .kpi-icon.teal { background: var(--ui-soft); color: var(--ui-primary); }
    .kpi-icon.blue { background: var(--ui-info-soft); color: var(--ui-info); }
    .kpi-icon.green { background: var(--ui-ok-chip); color: #16a34a; }
    .kpi-text { display: flex; flex-direction: column; gap: 2px; min-width: 0; }
    .kpi-text small { font-size: 12px; color: var(--ui-muted); font-weight: 500; }
    .kpi-text strong { font-size: 18px; font-weight: 800; color: var(--ui-ink); font-variant-numeric: tabular-nums; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }

    .panel-wrap { padding: 0 20px 14px; display: flex; flex-direction: column; gap: 14px; }
    .thl-alert { padding: 10px 14px; border-radius: 8px; font-size: 13px; font-weight: 600; border: 1px solid var(--ui-line); background: var(--ui-softer); color: var(--ui-primary); display: flex; align-items: center; justify-content: space-between; gap: 10px; }
    .thl-alert.err { border-color: var(--ui-danger-line); background: var(--ui-danger-soft); color: var(--ui-danger); }

    .surface-card { background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; overflow: hidden; box-shadow: 0 1px 2px rgba(15, 23, 42, .03); }
    .filter-bar { display: flex; align-items: flex-end; flex-wrap: wrap; gap: 10px; padding: 14px 16px; border-bottom: 1px solid var(--ui-border); background: #fff; }
    .filter-field { display: flex; flex-direction: column; gap: 4px; min-width: 140px; }
    .filter-field.grow { flex: 1 1 240px; }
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
    .path-text { font-family: ui-monospace, Consolas, monospace; font-size: 12px; color: var(--ui-primary); word-break: break-all; }
    .muted { font-size: 12px; color: var(--ui-muted); }
    .warn-list { margin: 4px 0 0; padding-left: 16px; color: var(--ui-warn); font-size: 12px; }
    .row-actions { display: inline-flex; align-items: center; gap: 6px; justify-content: flex-end; }
    .pill { display: inline-flex; align-items: center; padding: 3px 9px; border-radius: 999px; font-size: 12px; font-weight: 700; background: var(--ui-surface-2); color: var(--ui-sub); white-space: nowrap; }
    .pill.ok { background: var(--ui-ok-chip); color: var(--ui-ok); }
    .pill.err { background: var(--ui-danger-chip); color: var(--ui-danger); }
    .pill.info { background: var(--ui-info-soft); color: var(--ui-info); }
    .ext-pill { display: inline-flex; align-items: center; padding: 2px 7px; border-radius: 8px; font-size: 12px; font-weight: 700; background: var(--ui-surface-2); color: var(--ui-body); text-transform: uppercase; margin-right: 8px; }
    .ext-pill.pdf { background: var(--ui-danger-chip); color: var(--ui-danger); }
    .ext-pill.xlsx, .ext-pill.xls, .ext-pill.xlsm { background: var(--ui-ok-chip); color: var(--ui-ok); }
    .empty-state { padding: 32px 20px; text-align: center; color: var(--ui-muted); font-size: 13px; }

    .pager { display: flex; align-items: center; justify-content: space-between; flex-wrap: wrap; gap: 10px; padding: 12px 160px 18px 16px; border-top: 1px solid var(--ui-border); background: #fff; font-size: 13px; color: var(--ui-sub); }
    .pager-controls { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
    .page-btn { min-width: 30px; height: 30px; padding: 0 8px; border-radius: 8px; border: 1px solid var(--ui-border); background: #fff; color: var(--ui-body); font-size: 12px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; justify-content: center; }
    .page-btn:hover:not(:disabled) { background: var(--ui-surface-2); }
    .page-btn.active { background: var(--ui-primary); border-color: var(--ui-primary); color: #fff; font-weight: 700; }
    .page-btn:disabled { opacity: .45; cursor: not-allowed; }

    @media (max-width: 640px) { .kpi-strip { grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 8px; } .kpi-icon { display: none; } .kpi-text strong { font-size: 16px; } }
    @media (max-width: 640px) { .pager { padding: 12px 16px 18px; } .panel-wrap, .subtab-strip, .kpi-strip { padding-left: 12px; padding-right: 12px; } }
  `],
  template: `
    <!-- Thanh tab con + nút hành động (cùng form với Hóa đơn / Tờ khai / Sao kê) -->
    <div class="subtab-strip">
      <div class="subtab-left">
        <button type="button" [class.active]="activeTab() === 'FILES'" (click)="activeTab.set('FILES')">
          Tài liệu đã lưu <span class="tab-count">{{ records().length }}</span>
        </button>
        <button type="button" [class.active]="activeTab() === 'UPLOAD'" (click)="activeTab.set('UPLOAD')">
          Tải tài liệu lên @if (staged().length > 0) { <span class="tab-count">{{ staged().length }}</span> }
        </button>
      </div>
      <div class="subtab-right">
        <button type="button" class="thl-btn" [disabled]="loadingList()" (click)="loadRecords()">
          <i class="fa-solid fa-rotate-right" aria-hidden="true"></i> Làm mới
        </button>
        @if (canWrite()) {
          <button type="button" class="thl-btn primary" (click)="activeTab.set('UPLOAD')">
            <i class="fa-solid fa-upload" aria-hidden="true"></i> Tải tài liệu
          </button>
        }
      </div>
    </div>

    <!-- 3 thẻ KPI gọn -->
    <div class="kpi-strip">
      <div class="kpi-card">
        <span class="kpi-icon teal"><i class="fa-regular fa-folder-open" aria-hidden="true"></i></span>
        <div class="kpi-text">
          <small>{{ stepTitle() }}</small>
          <strong>{{ records().length }} tệp</strong>
        </div>
      </div>
      <div class="kpi-card">
        <span class="kpi-icon blue"><i class="fa-solid fa-hard-drive" aria-hidden="true"></i></span>
        <div class="kpi-text">
          <small>Tổng dung lượng trên Drive</small>
          <strong>{{ formatBytes(totalBytes()) }}</strong>
        </div>
      </div>
      <div class="kpi-card">
        <span class="kpi-icon green"><i class="fa-regular fa-clock" aria-hidden="true"></i></span>
        <div class="kpi-text">
          <small>Cập nhật gần nhất</small>
          <strong>{{ latestUploadLabel() }}</strong>
        </div>
      </div>
    </div>

    <div class="panel-wrap">
      @if (statusMessage()) {
        <div role="status" class="thl-alert" [class.err]="statusError()">
          <span>{{ statusMessage() }}</span>
          <button type="button" class="thl-btn sm" (click)="statusMessage.set('')">Đóng</button>
        </div>
      }

      <!-- TAB: TÀI LIỆU ĐÃ LƯU -->
      @if (activeTab() === 'FILES') {
        <section class="surface-card">
          <div class="filter-bar">
            <div class="filter-field grow">
              <label>Tìm kiếm</label>
              <input aria-label="Tìm kiếm" type="text" class="thl-input" placeholder="Tìm theo tên tệp, mã hồ sơ, đối tác..." [ngModel]="searchQuery()" (ngModelChange)="searchQuery.set($event); page.set(1)" />
            </div>
            <button type="button" class="thl-btn" [disabled]="loadingList()" (click)="loadRecords()">
              <i class="fa-solid fa-rotate-right" aria-hidden="true"></i> Làm mới
            </button>
          </div>

          @if (loadingList()) {
            <div class="empty-state">Đang tải danh sách tài liệu…</div>
          } @else if (filteredRecords().length === 0) {
            <div class="empty-state">Chưa có tài liệu nào.</div>
          } @else {
            <div class="table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>Tên tệp chuẩn trên Drive</th>
                    <th>Dung lượng</th>
                    <th>Người tải lên</th>
                    <th>Thời gian</th>
                    <th style="text-align:right;">Xem / Tải</th>
                  </tr>
                </thead>
                <tbody>
                  @for (rec of pagedRecords(); track rec.id) {
                    <tr>
                      <td style="font-weight:600;word-break:break-word;">
                        <span class="ext-pill" [ngClass]="fileExt(rec.name)">{{ fileExt(rec.name) }}</span>
                        {{ rec.name }}
                      </td>
                      <td style="white-space:nowrap;color:var(--ui-sub);">{{ formatBytes(rec.bytes) }}</td>
                      <td class="muted">{{ rec.uploadedBy || '—' }}</td>
                      <td style="white-space:nowrap;" class="muted">{{ rec.created ? (rec.created | date:'dd/MM/yyyy HH:mm') : '—' }}</td>
                      <td style="text-align:right;white-space:nowrap;">
                        <div class="row-actions">
                          <button type="button" class="icon-action-btn" title="Xem trực tiếp" (click)="preview(rec)">
                            <i class="fa-regular fa-eye" aria-hidden="true"></i>
                          </button>
                          <button type="button" class="icon-action-btn" title="Tải xuống" (click)="download(rec)">
                            <i class="fa-solid fa-download" aria-hidden="true"></i>
                          </button>
                        </div>
                      </td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>

            <div class="pager">
              <span>Hiển thị {{ startIdx() }} – {{ endIdx() }} / {{ filteredRecords().length }} tài liệu</span>
              <div class="pager-controls">
                <select aria-label="Số dòng mỗi trang" class="thl-select" style="height:30px;" [ngModel]="pageSize()" (ngModelChange)="pageSize.set(+$event); page.set(1)">
                  <option [ngValue]="10">10 / trang</option>
                  <option [ngValue]="20">20 / trang</option>
                  <option [ngValue]="50">50 / trang</option>
                  <option [ngValue]="100">100 / trang</option>
                </select>
                <button type="button" class="page-btn" [disabled]="page() <= 1" (click)="page.set(page() - 1)">&lt;</button>
                @for (p of pageNumbers(); track p) {
                  <button type="button" class="page-btn" [class.active]="page() === p" (click)="page.set(p)">{{ p }}</button>
                }
                <button type="button" class="page-btn" [disabled]="page() >= totalPages()" (click)="page.set(page() + 1)">&gt;</button>
              </div>
            </div>
          }
        </section>
      }

      <!-- TAB: TẢI TÀI LIỆU LÊN -->
      @if (activeTab() === 'UPLOAD') {
        <section class="surface-card">
          @if (wanted(); as w) {
            <div class="thl-alert" role="status"><span>{{ step() === 'STEP3' ? 'Gửi bảng lương' : 'Gửi hợp đồng, nghiệm thu' }} tháng {{ w.month }}/{{ w.year }}. Tệp không ghi tháng sẽ được xếp vào tháng này, bạn xem lại trước khi lưu.</span></div>
          }
          @if (canWrite()) {
            <div class="dropzone"
                 [class.dragging]="isDragging()"
                 (dragover)="onDragOver($event)"
                 (dragleave)="isDragging.set(false)"
                 (drop)="onDrop($event)"
                 (click)="fileInput.click()">
              <span class="dropzone-icon"><i class="fa-solid fa-file-arrow-up" aria-hidden="true"></i></span>
              <div class="dropzone-title">Kéo thả hoặc chọn tài liệu {{ stepTitle().toLowerCase() }}</div>
              <div class="dropzone-sub">Hỗ trợ .xlsx, .xls, .csv, .pdf, .docx, .zip — tự động đổi tên chuẩn và lưu theo Năm trên Drive</div>
              <button type="button" class="thl-btn primary" [disabled]="inspecting() || uploading()" (click)="$event.stopPropagation(); fileInput.click()">
                {{ inspecting() ? 'Đang xử lý…' : 'Chọn tài liệu từ máy tính' }}
              </button>
              <input #fileInput type="file" multiple accept=".xlsx,.xlsm,.xls,.csv,.pdf,.doc,.docx,.zip" hidden (change)="onFilesSelected($event)" />
            </div>
          } @else {
            <div class="empty-state">Tài khoản của bạn chỉ có quyền xem / tải xuống trên MST {{ taxCode() }}.</div>
          }

          @if (staged().length > 0) {
            <div class="table-head-bar">
              <strong>Danh sách chờ tải lên ({{ staged().length }} tệp)</strong>
              <div class="subtab-right">
                <button type="button" class="thl-btn" [disabled]="uploading()" (click)="clearStaged()">Xóa danh sách chờ</button>
                <button type="button" class="thl-btn primary" [disabled]="uploading() || !hasPending()" (click)="uploadAll()">
                  <i class="fa-solid fa-cloud-arrow-up" aria-hidden="true"></i>
                  {{ uploading() ? 'Đang tải lên Drive…' : 'Tải lên Google Drive' }}
                </button>
              </div>
            </div>

            <div class="table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>Tệp gốc</th>
                    <th>Loại hồ sơ</th>
                    @if (step() === 'STEP4') {
                      <th>Đối tác / Công trình</th>
                    }
                    <th>Kỳ (Tháng / Năm)</th>
                    <th>Đường dẫn chuẩn trên Drive</th>
                    <th>Trạng thái</th>
                    <th></th>
                  </tr>
                </thead>
                <tbody>
                  @for (item of staged(); track item.id) {
                    <tr>
                      <td>
                        <div style="font-weight:600;color:var(--ui-ink);word-break:break-word;">{{ item.inspect.originalFileName }}</div>
                        <div class="muted">{{ formatBytes(item.inspect.sizeBytes) }}</div>
                        @if (item.inspect.warnings.length > 0) {
                          <ul class="warn-list">
                            @for (w of item.inspect.warnings; track w) {
                              <li>{{ w }}</li>
                            }
                          </ul>
                        }
                      </td>
                      <td>
                        <select aria-label="Loại tài liệu" class="thl-select" [(ngModel)]="item.docType" [disabled]="uploading()">
                          @for (c of catalog(); track c.code) {
                            <option [value]="c.code">{{ c.label }}</option>
                          }
                        </select>
                      </td>
                      @if (step() === 'STEP4') {
                        <td>
                          <input data-no-draft aria-label="VD: BBHOUSE, VCI" type="text" class="thl-input" style="width:145px;" placeholder="VD: BBHOUSE, VCI" [(ngModel)]="item.partner" [disabled]="uploading()" />
                        </td>
                      }
                      <td style="white-space:nowrap;">
                        <select class="thl-select" [(ngModel)]="item.month" [disabled]="uploading()" aria-label="Tháng">
                          @for (m of months; track m) {
                            <option [ngValue]="m">T{{ m < 10 ? '0' + m : m }}</option>
                          }
                        </select>
                        <input data-no-draft type="number" class="thl-input" style="width:74px;margin-left:4px;" min="2000" max="2100" [(ngModel)]="item.year" [disabled]="uploading()" aria-label="Năm" />
                      </td>
                      <td><div class="path-text">{{ previewPath(item) }}</div></td>
                      <td>
                        <span class="pill" [class.ok]="item.uploadStatus === 'SAVED' || item.uploadStatus === 'UPDATED'" [class.err]="item.uploadStatus === 'ERROR'" [class.info]="item.uploadStatus === 'UPLOADING'">
                          {{ statusLabel(item) }}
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
export class StepDocumentsPanelComponent {
  readonly step = input.required<StepDocKind>();
  readonly taxCode = input.required<string>();
  readonly canWrite = input<boolean>(false);

  private readonly http = inject(HttpClient);
  private readonly uploadManager = inject(DriveUploadManagerService);
  private readonly monthTargets = inject(MonthTargetStore);
  private readonly screens = inject(ScreenHistory);
  /** Tháng người dùng đang cần gửi, khi mở từ Màn hình tổng quan. */
  readonly wanted = signal<MonthTarget | null>(null);
  readonly months = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];

  readonly activeTab = signal<'FILES' | 'UPLOAD'>('FILES');
  readonly catalog = signal<StepDocCatalogItem[]>([]);
  readonly folderName = signal('');
  readonly category = signal('');
  /** Tệp đã chọn nhưng chưa lưu, còn nguyên khi chuyển tab rồi quay lại. */
  private readonly drafts = inject(DraftStore);
  private readonly draft = computed(() => this.drafts.get(`${this.step()}|${this.taxCode()}`, () => ({
    staged: signal<StagedStepFile[]>([]), inspecting: signal(false), uploading: signal(false),
    statusMessage: signal(''), statusError: signal(false)
  })));
  get staged() { return this.draft().staged; }
  get inspecting() { return this.draft().inspecting; }
  get uploading() { return this.draft().uploading; }
  get statusMessage() { return this.draft().statusMessage; }
  get statusError() { return this.draft().statusError; }
  readonly records = signal<StoredStepDoc[]>([]);

  readonly loadingList = signal(false);
  readonly isDragging = signal(false);
  readonly searchQuery = signal('');
  readonly previewTarget = signal<PreviewTarget | null>(null);

  readonly page = signal(1);
  readonly pageSize = signal(20);

  readonly stepTitle = computed(() =>
    this.step() === 'STEP3' ? 'Bảng lương, BHXH' : 'Hồ sơ hợp đồng, nghiệm thu, quyết toán'
  );

  readonly totalBytes = computed(() => this.records().reduce((acc, r) => acc + (r.bytes || 0), 0));
  readonly latestUploadLabel = computed(() => {
    const first = this.records()[0]?.created;
    if (!first) return 'Chưa có';
    try {
      return new Date(first).toLocaleDateString('vi-VN');
    } catch {
      return '—';
    }
  });

  readonly filteredRecords = computed(() => {
    const q = this.searchQuery().trim().toLowerCase();
    return this.records().filter(r => !q || r.name.toLowerCase().includes(q));
  });

  readonly totalPages = computed(() => Math.max(1, Math.ceil(this.filteredRecords().length / this.pageSize())));
  readonly pagedRecords = computed(() => {
    const p = Math.min(this.page(), this.totalPages());
    const start = (p - 1) * this.pageSize();
    return this.filteredRecords().slice(start, start + this.pageSize());
  });
  readonly startIdx = computed(() => this.filteredRecords().length === 0 ? 0 : (Math.min(this.page(), this.totalPages()) - 1) * this.pageSize() + 1);
  readonly endIdx = computed(() => Math.min(this.filteredRecords().length, Math.min(this.page(), this.totalPages()) * this.pageSize()));
  readonly pageNumbers = computed(() => {
    const total = this.totalPages();
    const cur = Math.min(this.page(), total);
    const out: number[] = [];
    const start = Math.max(1, cur - 2);
    const end = Math.min(total, start + 4);
    for (let i = Math.max(1, end - 4); i <= end; i++) out.push(i);
    return out;
  });

  readonly hasPending = computed(() => this.staged().some(s => s.uploadStatus === 'PENDING' || s.uploadStatus === 'ERROR'));

  private lastKey = '';

  constructor() {
    effect(() => {
      const s = this.step();
      const code = this.taxCode();
      const key = `${s}|${code}`;
      if (s && code && key !== this.lastKey) {
        this.lastKey = key;
        untracked(() => {
          if (!this.inspecting() && !this.uploading()) {
            this.staged.update(list => list.filter(x => x.uploadStatus === 'PENDING' || x.uploadStatus === 'ERROR'));
            this.statusMessage.set('');
            this.statusError.set(false);
          }
          this.page.set(1);
          this.activeTab.set(this.staged().length || this.inspecting() ? 'UPLOAD' : 'FILES');
          const target = this.monthTargets.take(code, s);
          this.wanted.set(target?.action === 'UPLOAD' ? target : null);
          if (target) this.activeTab.set(target.action === 'UPLOAD' ? 'UPLOAD' : 'FILES');
          else if (this.screens.initial(s)['tab'] === 'UPLOAD') this.activeTab.set('UPLOAD');
          this.searchQuery.set(target?.action === 'VIEW' ? periodSuffix(target) : '');
          this.category.set(s === 'STEP3' ? '03_BangLuong_BHXH' : '04_HoSoHopDong');
          this.folderName.set(s === 'STEP3'
            ? 'Bước 3 - Bảng lương, BHXH'
            : 'Bước 4 - Hồ sơ hợp đồng, nghiệm thu, quyết toán');
          void this.loadCatalog(s);
          void this.loadRecords();
        });
      }
    });
    this.screens.bind(s => s === this.step(),
      () => ({ tab: this.activeTab() === 'FILES' ? '' : this.activeTab() }),
      v => this.activeTab.set(v['tab'] === 'UPLOAD' ? 'UPLOAD' : 'FILES'));
    let lastReloadTick = 0;
    effect(() => {
      const done = this.uploadManager.lastCompleted();
      if (!done || done.tick === lastReloadTick) return;
      if (done.scope === this.step() && done.taxCode === this.taxCode()) {
        lastReloadTick = done.tick;
        untracked(() => void this.loadRecords());
      }
    });
  }

  private async loadCatalog(step: StepDocKind): Promise<void> {
    try {
      const res = await firstValueFrom(
        this.http.get<{ category: string; folderName: string; items: StepDocCatalogItem[] }>(
          `${apiBaseUrl()}/identity/drive/step-documents/${step}/catalog`
        )
      );
      this.catalog.set(res.items);
      this.folderName.set(res.folderName);
      this.category.set(res.category);
    } catch {
      this.catalog.set(
        step === 'STEP3'
          ? [
              { code: 'BangLuong_BHXH', label: 'Bảng lương & BHXH' },
              { code: 'BangLuong', label: 'Bảng lương' },
              { code: 'BHXH', label: 'BHXH / BHYT / BHTN' },
              { code: 'ChamCong', label: 'Bảng chấm công' },
              { code: 'ThueTNCN', label: 'Khấu trừ thuế TNCN' },
              { code: 'C12', label: 'Thông báo C12 BHXH' }
            ]
          : [
              { code: 'HDKT', label: 'Hợp đồng kinh tế / Nguyên tắc' },
              { code: 'PLHD', label: 'Phụ lục hợp đồng' },
              { code: 'BBNT', label: 'Biên bản nghiệm thu / Bàn giao' },
              { code: 'DNTT', label: 'Đề nghị thanh toán' },
              { code: 'QT', label: 'Hồ sơ quyết toán' },
              { code: 'BG', label: 'Báo giá' },
              { code: 'KHAC', label: 'Hồ sơ khác' }
            ]
      );
    }
  }

  async loadRecords(): Promise<void> {
    const code = this.taxCode();
    const cat = this.category() || (this.step() === 'STEP3' ? '03_BangLuong_BHXH' : '04_HoSoHopDong');
    if (!code) return;
    this.loadingList.set(true);
    try {
      const rows = await firstValueFrom(
        this.http.get<StoredStepDoc[]>(`${apiBaseUrl()}/identity/drive/${encodeURIComponent(code)}/files`, {
          params: { category: cat }
        })
      );
      this.records.set(rows);
    } catch {
      this.records.set([]);
    } finally {
      this.loadingList.set(false);
    }
  }

  onDragOver(ev: DragEvent): void {
    ev.preventDefault();
    if (!this.inspecting() && !this.uploading()) this.isDragging.set(true);
  }

  onDrop(ev: DragEvent): void {
    ev.preventDefault();
    this.isDragging.set(false);
    const files = Array.from(ev.dataTransfer?.files ?? []);
    if (files.length) void this.inspectFiles(files);
  }

  onFilesSelected(ev: Event): void {
    const input = ev.target as HTMLInputElement | null;
    const files = Array.from(input?.files ?? []);
    if (input) input.value = '';
    if (files.length) void this.inspectFiles(files);
  }

  private async inspectFiles(files: File[]): Promise<void> {
    const draft = this.draft();
    const wanted = this.wanted();
    draft.inspecting.set(true);
    draft.statusError.set(false);
    draft.statusMessage.set('');
    try {
      const form = new FormData();
      for (const f of files) form.append('files', f, f.name);
      const res = await firstValueFrom(
        this.http.post<StepDocInspectResult[]>(
          `${apiBaseUrl()}/identity/drive/${encodeURIComponent(this.taxCode())}/step-documents/${this.step()}/inspect`,
          form
        )
      );
      const next: StagedStepFile[] = res.map((insp, i) => ({
        id: `${Date.now()}_${i}_${Math.random().toString(36).slice(2, 7)}`,
        file: files[i],
        inspect: insp,
        docType: insp.docType,
        partner: insp.partner || '',
        year: (monthUnknown(insp.warnings) && wanted?.year) || insp.year,
        month: (monthUnknown(insp.warnings) && wanted?.month) || insp.month,
        uploadStatus: 'PENDING'
      }));
      draft.staged.update(prev => [...prev, ...next]);
    } catch (e: any) {
      draft.statusError.set(true);
      draft.statusMessage.set(e?.error?.message || 'Không phân tích được tệp tải lên.');
    } finally {
      draft.inspecting.set(false);
    }
  }

  previewPath(item: StagedStepFile): string {
    const ext = (item.inspect.originalFileName.match(/\.[^.]+$/)?.[0] || '.pdf').toLowerCase();
    const mm = String(Math.min(12, Math.max(1, Number(item.month) || 1))).padStart(2, '0');
    const yyyy = Number(item.year) || new Date().getFullYear();
    const cleanPartner = (item.partner || '')
      .normalize('NFD')
      .replace(/[\u0300-\u036f]/g, '')
      .replace(/đ/g, 'd')
      .replace(/Đ/g, 'D')
      .toUpperCase()
      .replace(/[^A-Z0-9]+/g, '_')
      .replace(/^_+|_+$/g, '');
    const fileName =
      this.step() === 'STEP4' && cleanPartner
        ? `${mm}_${this.taxCode()}_${item.docType}_${cleanPartner}_${yyyy}${mm}${ext}`
        : `${mm}_${this.taxCode()}_${item.docType}_${yyyy}${mm}${ext}`;
    return `${this.folderName()} / Năm ${yyyy} / ${fileName}`;
  }

  async uploadAll(): Promise<void> {
    const list = this.staged();
    if (!list.length || this.uploading()) return;
    const draft = this.draft();
    draft.uploading.set(true);
    draft.statusError.set(false);
    draft.statusMessage.set('');
    draft.staged.update(arr => arr.map(x => ({ ...x, uploadStatus: 'UPLOADING' })));
    try {
      const form = new FormData();
      const overrides = list.map(x => ({
        docType: x.docType,
        partner: this.step() === 'STEP4' ? x.partner : undefined,
        year: Number(x.year),
        month: Number(x.month)
      }));
      for (const x of list) form.append('files', x.file, x.file.name);
      form.append('overridesJson', JSON.stringify(overrides));

      const labelPrefix = this.step() === 'STEP3' ? 'Bảng lương, BHXH' : 'Hợp đồng, NT, QT';
      const handle = this.uploadManager.enqueuePost<StepDocBatchUploadResult>(
        this.step(),
        this.taxCode(),
        `${labelPrefix} (${list.length} tệp)`,
        list.length,
        `${apiBaseUrl()}/identity/drive/${encodeURIComponent(this.taxCode())}/step-documents/${this.step()}/upload`,
        form,
        out => ({
          status: out.failed > 0 && out.succeeded === 0 ? 'ERROR' : (out.failed > 0 ? 'PARTIAL' : 'SUCCESS'),
          message: `Đã lưu ${out.succeeded}/${out.total} tệp (${labelPrefix}).`
        })
      );
      const res = await handle.promise;
      draft.staged.update(arr =>
        arr.map((x, idx) => {
          const r = res.items[idx];
          if (!r) return x;
          return r.success
            ? { ...x, uploadStatus: r.updatedExisting ? 'UPDATED' : 'SAVED', uploadMessage: r.fileName || undefined }
            : { ...x, uploadStatus: 'ERROR', uploadMessage: r.error || 'Lỗi tải lên' };
        })
      );
      draft.statusError.set(res.failed > 0 && res.succeeded === 0);
      draft.statusMessage.set(
        `Đã lưu ${res.succeeded}/${res.total} tệp (${res.updated} cập nhật bản cũ${res.failed ? `, ${res.failed} lỗi` : ''}).`
      );
      await this.loadRecords();
    } catch (e: any) {
      draft.statusError.set(true);
      draft.statusMessage.set(e?.error?.message || 'Không tải được tài liệu lên Google Drive.');
      draft.staged.update(arr => arr.map(x => ({ ...x, uploadStatus: 'ERROR' })));
    } finally {
      draft.uploading.set(false);
    }
  }

  removeStaged(id: string): void {
    this.staged.update(arr => arr.filter(x => x.id !== id));
  }

  clearStaged(): void {
    this.staged.set([]);
  }

  statusLabel(item: StagedStepFile): string {
    switch (item.uploadStatus) {
      case 'UPLOADING': return 'Đang tải…';
      case 'SAVED': return 'Đã lưu';
      case 'UPDATED': return 'Đã cập nhật';
      case 'ERROR': return item.uploadMessage || 'Lỗi';
      default: return 'Chờ lưu';
    }
  }

  fileExt(name: string): string {
    const m = (name || '').match(/\.([^.]+)$/);
    return m ? m[1].toLowerCase() : 'file';
  }

  preview(rec: StoredStepDoc): void {
    const base = `${apiBaseUrl()}/identity/drive/${encodeURIComponent(this.taxCode())}/files/${rec.id}`;
    this.previewTarget.set({
      fileName: rec.name,
      previewUrl: `${base}/preview`,
      inlineUrl: `${base}?inline=true`,
      downloadUrl: base
    });
  }

  async download(rec: StoredStepDoc): Promise<void> {
    try {
      const blob = await firstValueFrom(
        this.http.get(`${apiBaseUrl()}/identity/drive/${encodeURIComponent(this.taxCode())}/files/${rec.id}`, {
          responseType: 'blob'
        })
      );
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = rec.name;
      a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 1000);
    } catch {
      this.statusError.set(true);
      this.statusMessage.set(`Không tải xuống được tệp "${rec.name}".`);
    }
  }

  formatBytes(bytes: number): string {
    if (!bytes) return '0 B';
    if (bytes < 1024) return `${bytes} B`;
    if (bytes < 1048576) return `${(bytes / 1024).toFixed(1)} KB`;
    return `${(bytes / 1048576).toFixed(2)} MB`;
  }
}
