import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../../core/api-base-url';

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
  imports: [CommonModule, FormsModule],
  styles: [`
    :host { display: block; padding: 14px 20px 28px; box-sizing: border-box; color: #0f172a; }
    .sd-shell { max-width: 1320px; margin: 0 auto; display: flex; flex-direction: column; gap: 14px; }
    .sd-card { background: #fff; border: 1px solid #dbe5ee; border-radius: 12px; padding: 16px 18px; box-shadow: 0 1px 2px rgba(15,23,42,.04); }
    .sd-head { display: flex; align-items: flex-start; justify-content: space-between; gap: 12px; flex-wrap: wrap; margin-bottom: 12px; }
    .sd-head h3 { margin: 0; font-size: 15.5px; font-weight: 700; color: #0f172a; }
    .sd-sub { margin: 4px 0 0; font-size: 12.5px; color: #64748b; }
    .sd-rule-pill { display: inline-flex; align-items: center; gap: 6px; padding: 5px 10px; border-radius: 8px; background: #f0fdfa; border: 1px solid #99f6e4; color: #0f766e; font-size: 11.5px; font-weight: 600; font-family: ui-monospace, monospace; }
    .sd-dropzone { border: 1.5px dashed #94a3b8; border-radius: 12px; padding: 22px 18px; text-align: center; background: #f8fafc; transition: border-color .15s, background .15s; cursor: pointer; }
    .sd-dropzone.dragging { border-color: #0f766e; background: #f0fdfa; }
    .sd-drop-title { font-size: 14px; font-weight: 700; color: #0f172a; margin-bottom: 6px; }
    .sd-drop-hint { font-size: 12.5px; color: #64748b; margin-bottom: 12px; }
    .sd-btn { padding: 7px 13px; border-radius: 8px; border: 1px solid #cbd5e1; background: #fff; color: #0f172a; font-size: 12.5px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; gap: 6px; }
    .sd-btn:hover:not(:disabled) { background: #f1f5f9; }
    .sd-btn:disabled { opacity: .55; cursor: not-allowed; }
    .sd-btn-primary { background: #0f766e; border-color: #0f766e; color: #fff; }
    .sd-btn-primary:hover:not(:disabled) { background: #0d5f59; }
    .sd-btn-danger { background: #fef2f2; border-color: #fecaca; color: #b91c1c; }
    .sd-btn-sm { padding: 5px 10px; font-size: 12px; }
    .sd-alert { padding: 10px 14px; border-radius: 9px; font-size: 13px; font-weight: 500; border: 1px solid #99f6e4; background: #f0fdfa; color: #0f766e; }
    .sd-alert.err { border-color: #fecaca; background: #fef2f2; color: #b91c1c; }
    .sd-table-wrap { overflow-x: auto; border: 1px solid #e2e8f0; border-radius: 10px; }
    table { width: 100%; border-collapse: collapse; font-size: 12.5px; }
    th, td { padding: 8px 10px; border-bottom: 1px solid #e2e8f0; text-align: left; vertical-align: middle; }
    th { background: #f8fafc; color: #475569; font-weight: 600; white-space: nowrap; font-size: 11.5px; }
    tr:last-child td { border-bottom: 0; }
    .sd-input, .sd-select { padding: 6px 8px; border-radius: 7px; border: 1px solid #cbd5e1; background: #fff; color: #0f172a; font-size: 12.5px; }
    .sd-path { font-family: ui-monospace, monospace; font-size: 11px; color: #0f766e; word-break: break-all; }
    .sd-warn { margin: 4px 0 0; padding-left: 16px; color: #b45309; font-size: 11px; }
    .sd-toolbar { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
    .sd-stat { font-size: 11.5px; color: #64748b; }
    .sd-pill { display: inline-block; padding: 2px 8px; border-radius: 999px; font-size: 11px; font-weight: 600; white-space: nowrap; }
    .sd-pill.SAVED, .sd-pill.UPDATED { background: #dcfce7; color: #166534; }
    .sd-pill.ERROR { background: #fee2e2; color: #b91c1c; }
    .sd-pill.PENDING { background: #f1f5f9; color: #475569; }
    .sd-pill.UPLOADING { background: #e0f2fe; color: #0369a1; }
  `],
  template: `
    <div class="sd-shell">
      <section class="sd-card">
        <div class="sd-head">
          <div>
            <h3>{{ stepTitle() }} (MST {{ taxCode() }})</h3>
            <p class="sd-sub">{{ stepSubtitle() }}</p>
          </div>
          <span class="sd-rule-pill">{{ rulePattern() }}</span>
        </div>

        @if (canWrite()) {
          <div class="sd-dropzone"
               [class.dragging]="isDragging()"
               (dragover)="onDragOver($event)"
               (dragleave)="isDragging.set(false)"
               (drop)="onDrop($event)"
               (click)="fileInput.click()">
            <div class="sd-drop-title">
              Kéo &amp; thả 1 hoặc nhiều tài liệu {{ step() === 'STEP3' ? 'Bảng lương, BHXH' : 'Hợp đồng, BBNT, ĐNTT, Quyết toán' }} vào đây
            </div>
            <div class="sd-drop-hint">
              Hệ thống tự nhận diện loại tài liệu, kỳ (tháng/năm), {{ step() === 'STEP4' ? 'đối tác, ' : '' }}đổi tên đúng chuẩn THL và lưu vào thư mục <strong>Năm YYYY</strong> trên Google Drive.
            </div>
            <button type="button" class="sd-btn sd-btn-primary" [disabled]="inspecting() || uploading()" (click)="$event.stopPropagation(); fileInput.click()">
              <i class="fa-solid fa-file-arrow-up" aria-hidden="true"></i>
              {{ inspecting() ? 'Đang phân tích tên tệp…' : 'Chọn tài liệu tải lên' }}
            </button>
            <input #fileInput type="file" multiple accept=".xlsx,.xlsm,.xls,.csv,.pdf,.doc,.docx,.zip" hidden (change)="onFilesSelected($event)" />
          </div>
        } @else {
          <div class="sd-alert">
            Tài khoản của bạn đang có quyền <strong>Chỉ xem / tải xuống</strong> tài liệu trên MST {{ taxCode() }}.
          </div>
        }

        @if (statusMessage()) {
          <div role="status" class="sd-alert" [class.err]="statusError()" style="margin-top:12px;">
            {{ statusMessage() }}
          </div>
        }

        @if (staged().length > 0) {
          <div style="margin-top:16px;">
            <div class="sd-head" style="margin-bottom:10px;">
              <div>
                <strong style="font-size:14px;">Xem trước quy tắc đổi tên &amp; thư mục Drive ({{ staged().length }} tệp)</strong>
                <div class="sd-stat">Chỉnh loại tài liệu, kỳ{{ step() === 'STEP4' ? ', tên đối tác' : '' }} nếu cần rồi bấm lưu. Tải lại cùng kỳ/loại sẽ cập nhật đè tại chỗ, không tạo tệp trùng.</div>
              </div>
              <div class="sd-toolbar">
                <button type="button" class="sd-btn" [disabled]="uploading()" (click)="clearStaged()">Xóa danh sách chờ</button>
                <button type="button" class="sd-btn sd-btn-primary" [disabled]="uploading() || !hasPending()" (click)="uploadAll()">
                  <i class="fa-solid fa-cloud-arrow-up" aria-hidden="true"></i>
                  {{ uploading() ? 'Đang chuẩn hóa & đẩy lên Drive…' : 'Lưu chuẩn lên Google Drive' }}
                </button>
              </div>
            </div>

            <div class="sd-table-wrap">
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
                        <div style="font-weight:600;color:#0f172a;word-break:break-word;">{{ item.inspect.originalFileName }}</div>
                        <div class="sd-stat">{{ formatBytes(item.inspect.sizeBytes) }}</div>
                        @if (item.inspect.warnings.length > 0) {
                          <ul class="sd-warn">
                            @for (w of item.inspect.warnings; track w) {
                              <li>{{ w }}</li>
                            }
                          </ul>
                        }
                      </td>
                      <td>
                        <select class="sd-select" [(ngModel)]="item.docType" [disabled]="uploading()">
                          @for (c of catalog(); track c.code) {
                            <option [value]="c.code">{{ c.label }}</option>
                          }
                        </select>
                      </td>
                      @if (step() === 'STEP4') {
                        <td>
                          <input type="text" class="sd-input" style="width:140px;" placeholder="VD: BBHOUSE, VCI" [(ngModel)]="item.partner" [disabled]="uploading()" />
                        </td>
                      }
                      <td style="white-space:nowrap;">
                        <select class="sd-select" [(ngModel)]="item.month" [disabled]="uploading()" aria-label="Tháng">
                          @for (m of months; track m) {
                            <option [ngValue]="m">T{{ m < 10 ? '0' + m : m }}</option>
                          }
                        </select>
                        <input type="number" class="sd-input" style="width:72px;margin-left:4px;" min="2000" max="2100" [(ngModel)]="item.year" [disabled]="uploading()" aria-label="Năm" />
                      </td>
                      <td>
                        <div class="sd-path">{{ previewPath(item) }}</div>
                      </td>
                      <td>
                        <span class="sd-pill" [ngClass]="item.uploadStatus">{{ statusLabel(item) }}</span>
                      </td>
                      <td style="text-align:right;">
                        <button type="button" class="sd-btn sd-btn-sm sd-btn-danger" [disabled]="uploading()" (click)="removeStaged(item.id)">Bỏ</button>
                      </td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          </div>
        }
      </section>

      <section class="sd-card">
        <div class="sd-head">
          <div>
            <h3>Tài liệu đã lưu trên Google Drive ({{ filteredRecords().length }})</h3>
            <p class="sd-sub">Thư mục: {{ folderName() }}</p>
          </div>
          <div class="sd-toolbar">
            <input type="text" class="sd-input" placeholder="Tìm tên tệp..." [ngModel]="searchQuery()" (ngModelChange)="searchQuery.set($event)" />
            <button type="button" class="sd-btn" [disabled]="loadingList()" (click)="loadRecords()">Làm mới</button>
          </div>
        </div>

        @if (loadingList()) {
          <div style="padding:18px;text-align:center;color:#64748b;">Đang tải danh sách tài liệu…</div>
        } @else if (filteredRecords().length === 0) {
          <div style="padding:20px;text-align:center;color:#64748b;background:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;">
            Chưa có tài liệu nào được tải lên ở {{ step() === 'STEP3' ? 'Bước 3' : 'Bước 4' }} cho MST {{ taxCode() }}.
          </div>
        } @else {
          <div class="sd-table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Tên tệp chuẩn trên Drive</th>
                  <th>Dung lượng</th>
                  <th>Người tải lên</th>
                  <th>Thời gian</th>
                  <th style="text-align:right;">Thao tác</th>
                </tr>
              </thead>
              <tbody>
                @for (rec of filteredRecords(); track rec.id) {
                  <tr>
                    <td style="font-weight:600;word-break:break-word;">{{ rec.name }}</td>
                    <td style="white-space:nowrap;color:#475569;">{{ formatBytes(rec.bytes) }}</td>
                    <td style="color:#64748b;">{{ rec.uploadedBy || '—' }}</td>
                    <td style="white-space:nowrap;color:#64748b;">{{ rec.created ? (rec.created | date:'dd/MM/yyyy HH:mm') : '—' }}</td>
                    <td style="text-align:right;white-space:nowrap;">
                      <button type="button" class="sd-btn sd-btn-sm" (click)="download(rec)">Tải xuống</button>
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }
      </section>
    </div>
  `
})
export class StepDocumentsPanelComponent {
  readonly step = input.required<StepDocKind>();
  readonly taxCode = input.required<string>();
  readonly canWrite = input<boolean>(false);

  private readonly http = inject(HttpClient);
  readonly months = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];

  readonly catalog = signal<StepDocCatalogItem[]>([]);
  readonly folderName = signal('');
  readonly category = signal('');
  readonly staged = signal<StagedStepFile[]>([]);
  readonly records = signal<StoredStepDoc[]>([]);

  readonly inspecting = signal(false);
  readonly uploading = signal(false);
  readonly loadingList = signal(false);
  readonly isDragging = signal(false);
  readonly statusMessage = signal('');
  readonly statusError = signal(false);
  readonly searchQuery = signal('');

  readonly stepTitle = computed(() =>
    this.step() === 'STEP3' ? 'Bước 3 · Bảng lương, BHXH' : 'Bước 4 · Hồ sơ hợp đồng, nghiệm thu, quyết toán'
  );
  readonly stepSubtitle = computed(() =>
    this.step() === 'STEP3'
      ? 'Tải bảng lương, bảng chấm công, thông báo C12, BHXH hàng tháng — tự động đổi tên chuẩn & lưu vào Kho Google Drive theo Năm YYYY.'
      : 'Tải hợp đồng kinh tế, phụ lục, biên bản nghiệm thu, đề nghị thanh toán, quyết toán — tự động chuẩn hóa tên & lưu theo Năm YYYY.'
  );
  readonly rulePattern = computed(() =>
    this.step() === 'STEP3'
      ? 'Bước 3 - Bảng lương, BHXH / Năm YYYY / <MM>_<MST>_<Loai>_<YYYYMM>.ext'
      : 'Bước 4 - Hồ sơ hợp đồng, nghiệm thu, quyết toán / Năm YYYY / <MM>_<MST>_<Loai>_<DoiTac>_<YYYYMM>.ext'
  );

  readonly filteredRecords = computed(() => {
    const q = this.searchQuery().trim().toLowerCase();
    return this.records().filter(r => !q || r.name.toLowerCase().includes(q));
  });

  readonly hasPending = computed(() => this.staged().some(s => s.uploadStatus === 'PENDING' || s.uploadStatus === 'ERROR'));

  constructor() {
    effect(() => {
      const s = this.step();
      const code = this.taxCode();
      if (s && code) {
        this.staged.set([]);
        this.statusMessage.set('');
        this.statusError.set(false);
        this.category.set(s === 'STEP3' ? '03_BangLuong_BHXH' : '04_HoSoHopDong');
        this.folderName.set(s === 'STEP3'
          ? 'Bước 3 - Bảng lương, BHXH'
          : 'Bước 4 - Hồ sơ hợp đồng, nghiệm thu, quyết toán');
        void this.loadCatalog(s);
        void this.loadRecords();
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
    this.inspecting.set(true);
    this.statusError.set(false);
    this.statusMessage.set('');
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
        year: insp.year,
        month: insp.month,
        uploadStatus: 'PENDING'
      }));
      this.staged.update(prev => [...prev, ...next]);
    } catch (e: any) {
      this.statusError.set(true);
      this.statusMessage.set(e?.error?.message || 'Không phân tích được tệp tải lên.');
    } finally {
      this.inspecting.set(false);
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
    this.uploading.set(true);
    this.statusError.set(false);
    this.statusMessage.set('');
    this.staged.update(arr => arr.map(x => ({ ...x, uploadStatus: 'UPLOADING' })));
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

      const res = await firstValueFrom(
        this.http.post<StepDocBatchUploadResult>(
          `${apiBaseUrl()}/identity/drive/${encodeURIComponent(this.taxCode())}/step-documents/${this.step()}/upload`,
          form
        )
      );
      this.staged.update(arr =>
        arr.map((x, idx) => {
          const r = res.items[idx];
          if (!r) return x;
          return r.success
            ? { ...x, uploadStatus: r.updatedExisting ? 'UPDATED' : 'SAVED', uploadMessage: r.fileName || undefined }
            : { ...x, uploadStatus: 'ERROR', uploadMessage: r.error || 'Lỗi tải lên' };
        })
      );
      this.statusError.set(res.failed > 0 && res.succeeded === 0);
      this.statusMessage.set(
        `Đã hoàn tất: ${res.succeeded}/${res.total} tệp thành công (${res.updated} cập nhật bản cũ${res.failed ? `, ${res.failed} lỗi` : ''}).`
      );
      await this.loadRecords();
    } catch (e: any) {
      this.statusError.set(true);
      this.statusMessage.set(e?.error?.message || 'Không tải được tài liệu lên Google Drive.');
      this.staged.update(arr => arr.map(x => ({ ...x, uploadStatus: 'ERROR' })));
    } finally {
      this.uploading.set(false);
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
      case 'SAVED': return 'Đã lưu chuẩn';
      case 'UPDATED': return 'Đã cập nhật';
      case 'ERROR': return item.uploadMessage || 'Lỗi';
      default: return 'Chờ lưu';
    }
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
    if (!bytes) return '—';
    if (bytes < 1024) return `${bytes} B`;
    if (bytes < 1048576) return `${(bytes / 1024).toFixed(1)} KB`;
    return `${(bytes / 1048576).toFixed(2)} MB`;
  }
}
