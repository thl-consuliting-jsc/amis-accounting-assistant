import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, OnInit, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../../core/api-base-url';
import { CompanyDriveStatusDto, DriveVaultSummaryDto, IamAdminService } from '../../core/auth/iam-admin.service';
import { Workspace } from '../../core/auth/workspace';
import { DriveUploadManagerService } from '../../core/storage/drive-upload-manager.service';
import { PaginationBarComponent } from '../../shared/pagination-bar.component';

export interface StoredDriveDoc {
  id: string;
  name: string;
  bytes: number;
  created?: string;
  category?: string;
  uploadedBy?: string | null;
  canArchive?: boolean;
}

const DRIVE_FOLDERS = [
  { code: 'ALL', short: 'Tất cả', label: 'Tất cả thư mục' },
  { code: '01_DuLieuRaw', short: '01 · Dữ liệu thô', label: '01 · Dữ liệu thô — Chứng từ đầu vào' },
  { code: '02_SaoKeNganHang', short: '02 · Sao kê NH', label: '02 · Sao kê ngân hàng (Năm YYYY)' },
  { code: '03_BangLuong_BHXH', short: '03 · Lương & BHXH', label: '03 · Bảng lương, BHXH (Năm YYYY)' },
  { code: '04_HoSoHopDong', short: '04 · HĐ, NT, QT', label: '04 · Hợp đồng, nghiệm thu, quyết toán (Năm YYYY)' },
  { code: '02_ChungTuGoc_ETax', short: '05 · Hóa đơn & Thuế', label: '05 · Hóa đơn & Thuế — Hóa đơn XML/PDF & Tờ khai' },
  { code: '03_FileTongHop', short: '06 · Báo cáo tổng hợp', label: '06 · Báo cáo tổng hợp — Sổ sách & Báo cáo Excel' },
  { code: '04_GoiDongBo_PGlite', short: '07 · Gói đồng bộ', label: '07 · Gói đồng bộ — Gói sao lưu dữ liệu' }
] as const;

@Component({
  standalone: true,
  selector: 'app-drive-panel',
  imports: [CommonModule, FormsModule, RouterLink, PaginationBarComponent],
  styles: [`
    :host { display: block; width: 100%; }
    .dp-grid { display: grid; grid-template-columns: 1.15fr 1fr; gap: 16px; margin-bottom: 16px; }
    .dp-card { background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; padding: 16px 18px; box-shadow: 0 1px 2px rgba(15,23,42,.04); }
    .dp-card-head { display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; margin-bottom: 12px; }
    .dp-card-head h3 { margin: 0; font-size: 16px; font-weight: 700; color: var(--ui-ink); }
    .dp-badge { display: inline-flex; align-items: center; gap: 5px; padding: 3px 10px; border-radius: 999px; font-size: 12px; font-weight: 600; }
    .dp-badge.ok { background: var(--ui-ok-chip); color: var(--ui-ok); }
    .dp-badge.warn { background: var(--ui-warn-chip); color: var(--ui-warn); }
    .dp-row { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; margin-bottom: 10px; }
    .dp-select, .dp-input { padding: 8px 11px; border-radius: 8px; border: 1px solid var(--ui-border-strong); background: #fff; color: var(--ui-ink); font-size: 13px; }
    .dp-btn { padding: 8px 13px; border-radius: 8px; border: 1px solid var(--ui-border-strong); background: #fff; color: var(--ui-ink); font-size: 13px; font-weight: 600; cursor: pointer; transition: background .15s; }
    .dp-btn:hover:not(:disabled) { background: var(--ui-surface-2); }
    .dp-btn:disabled { opacity: .55; cursor: not-allowed; }
    .dp-btn-primary { background: var(--ui-primary); border-color: var(--ui-primary); color: #fff; }
    .dp-btn-primary:hover:not(:disabled) { background: var(--ui-primary-dark); }
    .dp-btn-danger { background: var(--ui-danger-soft); border-color: var(--ui-danger-line); color: var(--ui-danger); }
    .dp-btn-danger:hover:not(:disabled) { background: var(--ui-danger-chip); }
    .dp-meta-box { background: var(--ui-surface); border: 1px solid var(--ui-border); border-radius: 12px; padding: 12px 14px; margin: 10px 0; font-size: 13px; }
    .dp-bar-track { height: 8px; border-radius: 999px; background: var(--ui-border); overflow: hidden; margin: 8px 0 6px; }
    .dp-bar-fill { height: 100%; background: var(--ui-primary); border-radius: 999px; transition: width .25s ease; }
    .dp-bar-fill.warn { background: #d97706; }
    .dp-bar-fill.err { background: var(--ui-danger); }
    .dp-dropzone { border: 1.5px dashed #94a3b8; border-radius: 12px; padding: 16px; text-align: center; background: var(--ui-surface); transition: border-color .15s, background .15s; }
    .dp-dropzone.dragging { border-color: var(--ui-primary); background: var(--ui-softer); }
    .dp-folders { display: flex; gap: 6px; flex-wrap: wrap; margin-bottom: 12px; }
    .dp-folder-tab { padding: 7px 12px; border-radius: 8px; border: 1px solid var(--ui-border); background: var(--ui-surface); color: var(--ui-sub); font-size: 13px; font-weight: 600; cursor: pointer; }
    .dp-folder-tab.active { background: var(--ui-primary); border-color: var(--ui-primary); color: #fff; }
    .dp-status-msg { margin: 8px 0 0; font-size: 13px; color: var(--ui-primary); font-weight: 500; overflow-wrap: anywhere; }
    .dp-status-msg.err { color: var(--ui-danger); }
    .dp-table-wrap { overflow-x: auto; border: 1px solid var(--ui-border); border-radius: 12px; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    th, td { padding: 10px 12px; border-bottom: 1px solid var(--ui-border); text-align: left; }
    th { background: var(--ui-surface); color: var(--ui-muted); font-weight: 600; white-space: nowrap; }
    tr:last-child td { border-bottom: 0; }
    @media (max-width: 900px) { .dp-table-wrap > table { min-width: 780px; } }
    .dp-cat-tag { display: inline-block; padding: 2px 8px; border-radius: 8px; background: var(--ui-surface-2); color: var(--ui-body); font-size: 12px; font-weight: 600; }
    .dp-select, .dp-input, .dp-dropzone input { max-width: 100%; box-sizing: border-box; }
    @media (max-width: 1100px) {
      .dp-grid { grid-template-columns: minmax(0, 1fr); }
    }
  `],
  template: `
    @if (!codes().length) {
      <div class="dp-card">
        <h3 style="margin:0 0 8px;font-size:16px;">Chưa có doanh nghiệp (MST) nào được cấp quyền Kho Drive</h3>
        @if (workspace().role === 'OWNER') {
          <p style="margin:0 0 12px;color:var(--ui-sub);font-size:13px;">
            Hãy sang trang <strong>Quản trị tài khoản</strong> để gắn MST doanh nghiệp vào tổ chức và liên kết Kho Google Drive.
          </p>
          <a routerLink="/admin/iam" class="dp-btn dp-btn-primary" style="text-decoration:none;display:inline-block;">Mở Quản trị tài khoản &amp; Kho Drive →</a>
        } @else {
          <p style="margin:0;color:var(--ui-muted);font-size:13px;">
            Tài khoản của bạn chưa được phân quyền đọc/tải chứng từ theo MST cụ thể. Nếu bạn là Quản lý Drive, xem danh sách kho dung lượng được giao ở mục bên dưới.
          </p>
        }
      </div>
    } @else {
      <div class="dp-grid">
        <section class="dp-card">
          <div class="dp-card-head">
            <h3>1. Kho Google Drive của Doanh nghiệp</h3>
            @if (driveStatus()?.isLinked) {
              <span class="dp-badge ok">● Đã kết nối Drive</span>
            } @else {
              <span class="dp-badge warn">○ Chưa gắn kho Drive</span>
            }
          </div>

          <div class="dp-row">
            <label style="font-size:13px;font-weight:600;color:var(--ui-body);">
              Chứng từ theo MST
              <select class="dp-select" style="margin-left:6px;" [value]="mst()" (change)="pick($any($event.target).value)" [disabled]="busy()">
                @for (code of codes(); track code) {
                  <option [value]="code">{{ code }}</option>
                }
              </select>
            </label>
          </div>

          @if (driveStatus(); as st) {
            @if (st.isLinked) {
              <div class="dp-meta-box">
                <div style="display:flex;justify-content:space-between;gap:8px;flex-wrap:wrap;">
                  <span>Gmail chủ kho: <strong>{{ st.ownerEmail }}</strong></span>
                  <span style="color:var(--ui-primary);font-weight:600;">{{ st.documentCount }} chứng từ ({{ formatBytes(st.totalDocumentBytes) }})</span>
                </div>
                <div class="dp-bar-track">
                  <div class="dp-bar-fill"
                       [class.warn]="usagePercent(st) >= 80 && usagePercent(st) < 90"
                       [class.err]="usagePercent(st) >= 90"
                       [style.width.%]="usagePercent(st)"></div>
                </div>
                <div style="display:flex;justify-content:space-between;font-size:12px;color:var(--ui-muted);flex-wrap:wrap;gap:6px;">
                  <span>Đã dùng: <strong>{{ formatGb(st.usageBytes) }}</strong>@if (st.limitBytes) { / {{ formatGb(st.limitBytes) }} }</span>
                  <span>Còn trống: <strong style="color:var(--ui-ink);">{{ st.freeBytes != null ? formatGb(st.freeBytes) : 'Chưa xác minh' }}</strong></span>
                </div>
                @if (st.updatedAtUtc) {
                  <div style="margin-top:6px;font-size:12px;color:var(--ui-muted);">
                    Kiểm tra dung lượng gần nhất: <strong>{{ st.updatedAtUtc | date:'dd/MM/yyyy HH:mm' }}</strong> (tự động làm mới định kỳ)
                  </div>
                }
                @if (st.refreshWarning) {
                  <div style="margin-top:8px;padding:8px 10px;border-radius:8px;background:var(--ui-danger-soft);border:1px solid var(--ui-danger-line);color:var(--ui-danger);font-size:12px;line-height:1.45;">
                    <strong>Chưa đồng bộ được dung lượng mới từ Google Drive:</strong> {{ st.refreshWarning }}
                  </div>
                }
              </div>
            } @else {
              <div class="dp-meta-box" style="background:var(--ui-warn-soft);border-color:var(--ui-warn-line);color:var(--ui-warn);">
                MST <strong>{{ mst() }}</strong> chưa được gắn với kho Google Drive nào.
                @if (workspace().role === 'OWNER' && can('MANAGE')) {
                  Hãy chọn kho Drive sẵn có bên dưới hoặc bấm <strong>Liên kết hoặc đổi Gmail kho</strong> để kết nối Gmail mới (cần trống ≥ 10 GB).
                } @else {
                  Vui lòng báo Chủ công ty gắn kho Google Drive cho MST này.
                }
              </div>
            }
          }

          @if (['OWNER', 'DRIVE_MANAGER'].includes(workspace().role) && can('MANAGE')) {
            @if (workspace().role === 'OWNER' && availableVaults().length > 0) {
              <div class="dp-row" style="margin-top:10px;padding-top:10px;border-top:1px dashed var(--ui-border);">
                <select aria-label="Chọn kho Drive" class="dp-select" style="flex:1;min-width:180px;" [(ngModel)]="selectedExistingVaultId" [disabled]="busy()">
                  <option value="">— Chọn kho Drive đã có của tổ chức —</option>
                  @for (v of availableVaults(); track v.vaultId) {
                    <option [value]="v.vaultId">{{ v.ownerEmail }} (Trống {{ v.freeBytes != null ? formatGb(v.freeBytes) : '?' }})</option>
                  }
                </select>
                <button type="button" class="dp-btn" [disabled]="busy() || !selectedExistingVaultId" (click)="assignExistingVault()">
                  Gán kho sẵn có (1 chạm)
                </button>
              </div>
            }

            <div class="dp-row" style="margin-top:8px;">
              <button type="button" class="dp-btn dp-btn-primary" [disabled]="busy()" (click)="link()">
                Liên kết hoặc đổi Gmail kho
              </button>
              @if (workspace().role === 'OWNER') {
                <button type="button" class="dp-btn dp-btn-danger" [disabled]="busy()" (click)="unlink()">
                  Ngắt kho cho MST này
                </button>
              }
            </div>
          }
        </section>

        <section class="dp-card">
          <div class="dp-card-head">
            <h3>2. Tải chứng từ lên Kho Drive</h3>
            <span style="font-size:12px;color:var(--ui-muted);">Tối đa 25 MB / tệp</span>
          </div>

          @if (can('WRITE')) {
            <div class="dp-row">
              <label style="font-size:13px;font-weight:600;color:var(--ui-body);width:100%;">
                Lưu vào thư mục chuẩn trên Google Drive:
                <select class="dp-select" style="width:100%;margin-top:5px;" [(ngModel)]="uploadCategory" [disabled]="busy()">
                  @for (f of uploadFolders; track f.code) {
                    <option [value]="f.code">{{ f.label }}</option>
                  }
                </select>
              </label>
            </div>

            <div class="dp-dropzone"
                 [class.dragging]="isDragging()"
                 (dragover)="onDragOver($event)"
                 (dragleave)="isDragging.set(false)"
                 (drop)="onDrop($event)">
              <div style="font-weight:600;font-size:14px;color:var(--ui-ink);margin-bottom:10px;">
                Kéo &amp; thả chứng từ (XML, PDF, Excel, ZIP...) vào đây
              </div>
              <label class="dp-btn" style="display:inline-block;">
                Chọn chứng từ (tối đa 25 MB)
                <input type="file" style="margin-left:6px;max-width:210px;font-size:12px;" [disabled]="busy()" (change)="selectFile($any($event.target))" />
              </label>
            </div>
            @if (pendingFile(); as file) {
              <div class="dp-meta-box">
                <strong>Chứng từ chờ gửi</strong>
                <div>{{ file.name }} · {{ formatBytes(file.size) }}</div>
                <div>Đích đến: {{ folderShortName(uploadCategory) }} · MST {{ mst() }}</div>
                <div class="dp-row" style="margin-top:10px;">
                  <button type="button" class="dp-btn dp-btn-primary" [disabled]="busy()" (click)="sendSelectedFile()">Gửi chứng từ</button>
                  <button type="button" class="dp-btn" [disabled]="busy()" (click)="clearSelection()">Bỏ chọn</button>
                </div>
              </div>
            }
          } @else {
            <div class="dp-meta-box" style="color:var(--ui-muted);">
              Tài khoản của bạn đang có quyền <strong>Chỉ xem / tải xuống</strong> trên MST {{ mst() }}.
            </div>
          }

          <p role="status" class="dp-status-msg" [class.err]="isError()">
            {{ busy() ? 'Đang xử lý kết nối Google Drive…' : message() }}
          </p>
        </section>
      </div>

      <section class="dp-card">
        <div class="dp-card-head">
          <div>
            <h3>3. Kho chứng từ đã lưu của MST {{ mst() }}</h3>
            <small style="color:var(--ui-muted);font-size:12px;">Phân loại theo 4 thư mục chuẩn lưu trữ kế toán THL</small>
          </div>
          <div class="dp-row" style="margin:0;">
            <input aria-label="Tìm nhanh tên chứng từ" type="text" class="dp-input" placeholder="Tìm nhanh tên chứng từ..." [ngModel]="searchQuery()" (ngModelChange)="searchQuery.set($event); page.set(1)" />
            @if (can('READ')) {
              <button type="button" class="dp-btn dp-btn-primary" [disabled]="busy()" (click)="load()">Xem chứng từ</button>
            }
          </div>
        </div>

        <div class="dp-folders">
          @for (f of allFolders; track f.code) {
            <button type="button"
                    class="dp-folder-tab"
                    [class.active]="activeFolder() === f.code"
                    (click)="activeFolder.set(f.code); page.set(1)">
              {{ f.short }} ({{ countByFolder(f.code) }})
            </button>
          }
        </div>

        @if (!can('READ')) {
          <div class="dp-meta-box" style="color:var(--ui-muted);">Bạn không có quyền xem danh sách chứng từ trên MST này.</div>
        } @else if (filteredFiles().length === 0) {
          <div class="dp-meta-box" style="text-align:center;color:var(--ui-muted);padding:22px;">
            @if (!driveStatus()?.isLinked) {
              Chưa liên kết kho Google Drive cho MST {{ mst() }}.
            } @else if (files().length === 0) {
              Kho đã sẵn sàng nhưng chưa có chứng từ nào được tải lên cho MST {{ mst() }}.
            } @else {
              Không có chứng từ nào khớp bộ lọc thư mục / từ khóa hiện tại.
            }
          </div>
        } @else {
          <div class="dp-table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Tên chứng từ</th>
                  <th>Thư mục</th>
                  <th>Dung lượng</th>
                  <th>Người tải lên</th>
                  <th>Thời gian</th>
                  <th style="text-align:right;">Thao tác</th>
                </tr>
              </thead>
              <tbody>
                @for (doc of pagedFiles(); track doc.id) {
                  <tr>
                    <td style="font-weight:600;color:var(--ui-ink);overflow-wrap:anywhere;">{{ doc.name }}</td>
                    <td><span class="dp-cat-tag">{{ folderShortName(doc.category) }}</span></td>
                    <td style="white-space:nowrap;color:var(--ui-sub);">{{ formatBytes(doc.bytes) }}</td>
                    <td style="color:var(--ui-muted);">{{ doc.uploadedBy || '—' }}</td>
                    <td style="white-space:nowrap;color:var(--ui-muted);">{{ doc.created ? (doc.created | date:'dd/MM/yyyy HH:mm') : '—' }}</td>
                    <td style="text-align:right;white-space:nowrap;">
                      <button type="button" class="dp-btn" [disabled]="busy()" (click)="download(doc)">Tải xuống</button>
                      @if (doc.canArchive) {
                        <button type="button" class="dp-btn dp-btn-danger" [disabled]="busy()" (click)="archive(doc)">Xóa</button>
                      }
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <app-pagination-bar
            [total]="filteredFiles().length"
            [page]="page()"
            [pageSize]="pageSize()"
            unit="chứng từ"
            (pageChange)="page.set($event)"
            (pageSizeChange)="pageSize.set($event); page.set(1)" />
        }
      </section>
    }
  `
})
export class DrivePanelComponent implements OnInit {
  readonly workspace = input.required<Workspace>();
  readonly availableVaults = input<DriveVaultSummaryDto[]>([]);
  readonly vaultChanged = output<void>();

  readonly allFolders = DRIVE_FOLDERS;
  readonly uploadFolders = DRIVE_FOLDERS.slice(1);

  readonly codes = computed(() =>
    Object.keys(this.workspace().companies).filter(k =>
      this.workspace().companies[k].some(p => p.startsWith('DRIVE:'))
    )
  );
  readonly chosen = signal('');
  readonly mst = computed(() => (this.codes().includes(this.chosen()) ? this.chosen() : this.codes()[0] || ''));
  readonly files = signal<StoredDriveDoc[]>([]);
  readonly driveStatus = signal<CompanyDriveStatusDto | null>(null);
  readonly activeFolder = signal<string>('ALL');
  readonly searchQuery = signal<string>('');
  readonly page = signal(1);
  readonly pageSize = signal(20);

  readonly pagedFiles = computed(() => {
    const start = (this.page() - 1) * this.pageSize();
    return this.filteredFiles().slice(start, start + this.pageSize());
  });
  readonly message = signal('');
  readonly isError = signal(false);
  readonly busy = signal(false);
  readonly isDragging = signal(false);
  readonly pendingFile = signal<File | null>(null);
  readonly pendingTaxCode = signal('');

  uploadCategory = '01_DuLieuRaw';
  selectedExistingVaultId = '';

  readonly filteredFiles = computed(() => {
    const folder = this.activeFolder();
    const q = this.searchQuery().trim().toLowerCase();
    return this.files().filter(f => {
      const cat = f.category || '01_DuLieuRaw';
      if (folder !== 'ALL' && cat !== folder) return false;
      if (q && !f.name.toLowerCase().includes(q)) return false;
      return true;
    });
  });

  private readonly http = inject(HttpClient);
  private readonly uploadManager = inject(DriveUploadManagerService);

  private lastReloadTick = 0;
  constructor() {
    effect(() => {
      const done = this.uploadManager.lastCompleted();
      if (!done || done.tick === this.lastReloadTick) return;
      if (done.taxCode === this.mst() && this.can('READ')) {
        this.lastReloadTick = done.tick;
        untracked(() => {
          void this.refreshFilesQuietly();
        });
      }
    });
  }
  private readonly iam = inject(IamAdminService);

  ngOnInit(): void {
    if (this.mst()) {
      void this.refreshCurrentMst(true);
    }
  }

  can(op: string): boolean {
    return Boolean(this.workspace().companies[this.mst()]?.includes('DRIVE:' + op));
  }

  pick(code: string): void {
    this.clearSelection();
    this.chosen.set(code);
    this.files.set([]);
    this.driveStatus.set(null);
    this.message.set('');
    this.isError.set(false);
    void this.refreshCurrentMst(true);
  }

  url(): string {
    return apiBaseUrl() + '/identity/drive/' + encodeURIComponent(this.mst());
  }

  private async refreshCurrentMst(silent = false): Promise<void> {
    const code = this.mst();
    if (!code) return;
    try {
      const st = await firstValueFrom(this.http.get<CompanyDriveStatusDto>(this.url() + '/status'));
      this.driveStatus.set(st);
      if (st.vaultId) this.selectedExistingVaultId = st.vaultId;
      if (st.isLinked && this.can('READ')) {
        const docs = await firstValueFrom(this.http.get<StoredDriveDoc[]>(this.url() + '/files'));
        this.files.set(docs);
        if (!silent) {
          this.isError.set(false);
          this.message.set(`Đã tải danh sách (${docs.length} chứng từ).`);
        }
      } else {
        this.files.set([]);
      }
    } catch {
      if (!silent) {
        this.isError.set(true);
        this.message.set('Không kiểm tra được trạng thái kho Drive của MST này.');
      }
    }
  }

  async run(action: () => Promise<void>): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.isError.set(false);
    try {
      await action();
    } catch (e: any) {
      this.isError.set(true);
      this.message.set(
        e?.error?.message ||
          (e?.status === 404
            ? 'Chưa liên kết kho Google Drive cho MST này. Hãy liên kết hoặc gán kho trước.'
            : 'Không thực hiện được thao tác. Vui lòng kiểm tra quyền truy cập và kết nối Google Drive.')
      );
    } finally {
      this.busy.set(false);
    }
  }

  link(): Promise<void> {
    return this.run(async () => {
      const result = await firstValueFrom(
        this.http.get<{ authorizationUrl: string }>(apiBaseUrl() + '/identity/auth/google/start', {
          params: { mode: 'link_vault', taxCode: this.mst(), returnUrl: '/' }
        })
      );
      location.assign(result.authorizationUrl);
    });
  }

  assignExistingVault(): Promise<void> | undefined {
    if (!this.selectedExistingVaultId) return;
    return this.run(async () => {
      await this.iam.assignCompanyVault(this.workspace().orgId, this.mst(), this.selectedExistingVaultId);
      this.message.set(`Đã gán kho Google Drive cho MST ${this.mst()}.`);
      await this.refreshCurrentMst(true);
      this.vaultChanged.emit();
    });
  }

  unlink(): Promise<void> | undefined {
    if (!confirm('Ngừng kết nối kho Drive của ứng dụng với MST ' + this.mst() + '? Các tệp gốc đã tải lên vẫn được giữ an toàn trên Google Drive.')) {
      return;
    }
    return this.run(async () => {
      await firstValueFrom(this.http.post(this.url() + '/unlink', {}));
      this.files.set([]);
      await this.refreshCurrentMst(true);
      this.message.set('Đã ngắt kho cho MST này.');
      this.vaultChanged.emit();
    });
  }

  load(): Promise<void> {
    return this.run(async () => {
      const docs = await firstValueFrom(this.http.get<StoredDriveDoc[]>(this.url() + '/files'));
      this.files.set(docs);
      await this.refreshCurrentMst(true);
      this.message.set(docs.length + ' chứng từ');
    });
  }

  onDragOver(ev: DragEvent): void {
    ev.preventDefault();
    if (!this.busy()) this.isDragging.set(true);
  }

  onDrop(ev: DragEvent): void {
    ev.preventDefault();
    this.isDragging.set(false);
    this.selectFiles(ev.dataTransfer?.files);
  }

  selectFile(inputEl: HTMLInputElement): void {
    this.selectFiles(inputEl.files);
    inputEl.value = '';
  }

  clearSelection(): void {
    this.pendingFile.set(null);
    this.pendingTaxCode.set('');
  }

  private selectFiles(files: FileList | null | undefined): void {
    if (this.busy() || !files?.length) return;
    if (files.length !== 1) {
      this.isError.set(true);
      this.message.set('Chỉ chọn một tệp mỗi lần.');
      return;
    }
    const file = files[0];
    if (file.size <= 0 || file.size > 25 * 1024 * 1024) {
      this.isError.set(true);
      this.message.set('Tệp phải có dung lượng lớn hơn 0 và không quá 25 MB.');
      return;
    }
    if (!/^[^\\/\x00-\x1f\x7f]{1,255}\.(xml|pdf|xls|xlsx|xlsm|csv|doc|docx|docm|zip|rar|7z|jpg|jpeg|png|webp|heic|tif|tiff|ods|txt|json|gz|ofx|mt940)$/i.test(file.name)) {
      this.isError.set(true);
      this.message.set('Tên hoặc định dạng tệp không được hỗ trợ.');
      return;
    }
    this.pendingFile.set(file);
    this.pendingTaxCode.set(this.mst());
    this.isError.set(false);
    this.message.set('Đã chọn tệp. Kiểm tra thư mục đích rồi bấm Gửi chứng từ.');
  }

  sendSelectedFile(): Promise<void> | undefined {
    const file = this.pendingFile();
    const code = this.pendingTaxCode();
    if (!file || !code || code !== this.mst() || !this.can('WRITE') || !this.driveStatus()?.isLinked || this.busy()) return;
    const category = this.uploadCategory;
    if (!this.uploadFolders.some(folder => folder.code === category)) return;
    return this.uploadSingleFile(file, code, category);
  }

  private async refreshFilesQuietly(): Promise<void> {
    if (!this.can('READ')) return;
    try {
      const docs = await firstValueFrom(this.http.get<StoredDriveDoc[]>(this.url() + '/files'));
      this.files.set(docs);
      const st = await firstValueFrom(this.http.get<CompanyDriveStatusDto>(this.url() + '/status'));
      this.driveStatus.set(st);
    } catch {}
  }

  private uploadSingleFile(file: File, code: string, category: string): Promise<void> {
    const form = new FormData();
    form.append('file', file);
    form.append('category', category);
    return this.run(async () => {
      const handle = this.uploadManager.enqueuePost<{ duplicate: boolean; category?: string }>(
        'DRIVE',
        code,
        `Kho Drive · ${file.name}`,
        1,
        apiBaseUrl() + '/identity/drive/' + encodeURIComponent(code) + '/files',
        form,
        out => ({
          status: 'SUCCESS',
          message: out.duplicate
            ? `Tệp "${file.name}" đã tồn tại trên kho Drive.`
            : `Đã tải xong "${file.name}" lên Kho Google Drive.`
        })
      );
      const result = await handle.promise;
      if (result.duplicate) {
        this.message.set(`Tệp "${file.name}" đã tồn tại trong kho của MST này.`);
      } else {
        this.message.set(`Đã tải lên "${file.name}" vào thư mục ${this.folderShortName(category)}.`);
      }
      this.clearSelection();
      if (this.mst() === code) await this.refreshFilesQuietly();
    });
  }

  archive(doc: StoredDriveDoc): Promise<void> | undefined {
    if (!doc.canArchive || !confirm(`Chuyển "${doc.name}" vào kho lưu trữ ẩn của tổ chức?`)) return;
    return this.run(async () => {
      await firstValueFrom(this.http.delete(this.url() + '/files/' + encodeURIComponent(doc.id)));
      await this.refreshFilesQuietly();
      this.message.set(`Đã chuyển "${doc.name}" vào kho lưu trữ.`);
    });
  }

  download(doc: { id: string; name: string }): Promise<void> {
    return this.run(async () => {
      const blob = await firstValueFrom(this.http.get(this.url() + '/files/' + doc.id, { responseType: 'blob' }));
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = doc.name;
      a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 1000);
    });
  }

  countByFolder(code: string): number {
    if (code === 'ALL') return this.files().length;
    return this.files().filter(f => (f.category || '01_DuLieuRaw') === code).length;
  }

  folderShortName(cat?: string): string {
    const found = DRIVE_FOLDERS.find(f => f.code === (cat || '01_DuLieuRaw'));
    return found ? found.short : (cat || '01 · Dữ liệu thô');
  }

  usagePercent(st: CompanyDriveStatusDto): number {
    if (!st.limitBytes || st.limitBytes <= 0) return 15;
    return Math.min(100, Math.max(2, Math.round((st.usageBytes / st.limitBytes) * 100)));
  }

  formatGb(bytes: number): string {
    return (bytes / 1073741824).toFixed(2) + ' GB';
  }

  formatBytes(bytes: number): string {
    if (bytes < 1024) return bytes + ' B';
    if (bytes < 1048576) return (bytes / 1024).toFixed(1) + ' KB';
    if (bytes < 1073741824) return (bytes / 1048576).toFixed(2) + ' MB';
    return (bytes / 1073741824).toFixed(2) + ' GB';
  }
}
