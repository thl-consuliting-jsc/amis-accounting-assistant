import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, OnDestroy, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { DomSanitizer, SafeResourceUrl } from '@angular/platform-browser';
import { firstValueFrom } from 'rxjs';
import { ExcelPreviewComponent } from './excel-preview.component';

export interface PreviewTarget {
  fileName: string;
  previewUrl: string;
  inlineUrl: string;
  downloadUrl: string;
}

interface PreviewSheet {
  name: string;
  totalRows: number;
  totalColumns: number;
  truncated: boolean;
  rows: string[][];
}

interface PreviewApiResult {
  fileName: string;
  kind: 'spreadsheet' | 'text' | 'pdf' | 'image' | 'unsupported';
  contentType: string;
  sheets?: PreviewSheet[];
  textContent?: string;
  message?: string;
}

@Component({
  standalone: true,
  selector: 'app-document-preview-modal',
  imports: [CommonModule, ExcelPreviewComponent],
  host: {
    '(window:keydown.escape)': 'onEscape()'
  },
  styles: [`
    .pv-backdrop { position: fixed; inset: 0; z-index: 1400; background: rgba(15, 23, 42, .58); backdrop-filter: blur(2px); display: flex; align-items: center; justify-content: center; padding: 18px; }
    .pv-modal { width: min(1240px, 100%); height: min(88dvh, 860px); background: #fff; border-radius: 14px; border: 1px solid #cbd5e1; box-shadow: 0 24px 64px rgba(15, 23, 42, .32); display: flex; flex-direction: column; overflow: hidden; }
    .pv-modal.excel { width: 100%; height: 100%; border-radius: 6px; }
    .excel .pv-head { background: #217346; padding: 7px 12px; border-bottom: 0; }
    .excel .pv-title strong { color: white; font-size: 13px; }
    .excel .pv-badge, .excel .pv-close, .excel .pv-btn { background: white; color: #185c37; border-color: transparent; }
    .excel .pv-body { overflow: hidden; }
    .pv-readonly { background: #fff4ce; color: #473c16; padding: 5px 14px; font-size: 12px; }
    .pv-head { display: flex; align-items: center; justify-content: space-between; gap: 12px; padding: 12px 18px; border-bottom: 1px solid #e2e8f0; background: #f8fafc; }
    @media (max-width: 580px) {
      .pv-backdrop { padding: 4px; }
      .pv-head { padding: 8px; gap: 6px; }
    }
    .pv-title { display: flex; align-items: center; gap: 10px; min-width: 0; }
    .pv-title strong { font-size: 14.5px; color: #0f172a; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .pv-badge { font-size: 11px; font-weight: 700; padding: 2px 8px; border-radius: 999px; background: #e6f4f1; color: #0f766e; text-transform: uppercase; flex-shrink: 0; }
    .pv-actions { display: flex; align-items: center; gap: 8px; flex-shrink: 0; }
    .pv-btn { border: 1px solid #cbd5e1; background: #fff; color: #0f172a; border-radius: 8px; padding: 6px 12px; font-size: 12.5px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; gap: 6px; }
    .pv-btn:hover { background: #f1f5f9; }
    .pv-btn.primary { background: #0f766e; border-color: #0f766e; color: #fff; }
    .pv-btn.primary:hover { background: #0d5f59; }
    .pv-close { width: 32px; height: 32px; border: 1px solid #cbd5e1; background: #fff; color: #334155; border-radius: 8px; font-size: 18px; cursor: pointer; display: inline-flex; align-items: center; justify-content: center; }
    .pv-close:hover { background: #f1f5f9; color: #0f172a; }
    .pv-sheets { display: flex; align-items: center; gap: 6px; padding: 8px 16px; border-bottom: 1px solid #e2e8f0; background: #fff; overflow-x: auto; }
    .pv-sheet-tab { border: 1px solid #cbd5e1; background: #f8fafc; color: #475569; border-radius: 7px; padding: 5px 11px; font-size: 12px; font-weight: 600; cursor: pointer; white-space: nowrap; }
    .pv-sheet-tab.active { background: #0f766e; border-color: #0f766e; color: #fff; }
    .pv-sheet-meta { margin-left: auto; font-size: 12px; color: #64748b; white-space: nowrap; }
    .pv-body { flex: 1; min-height: 0; overflow: auto; background: #f8fafc; position: relative; }
    .pv-center { height: 100%; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 12px; padding: 28px; text-align: center; color: #475569; font-size: 13.5px; }
    .pv-pdf { width: 100%; height: 100%; border: 0; display: block; background: #525659; }
    .pv-img-wrap { min-height: 100%; display: flex; align-items: center; justify-content: center; padding: 20px; box-sizing: border-box; }
    .pv-img { max-width: 100%; max-height: 100%; object-fit: contain; border-radius: 8px; box-shadow: 0 8px 24px rgba(15,23,42,.12); background: #fff; }
    .pv-text { margin: 0; padding: 18px 20px; font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace; font-size: 12.5px; line-height: 1.55; color: #0f172a; white-space: pre-wrap; word-break: break-word; background: #fff; min-height: 100%; box-sizing: border-box; }
    .pv-grid-wrap { width: 100%; height: 100%; overflow: auto; background: #fff; }
    .pv-grid { border-collapse: collapse; font-size: 12px; min-width: 100%; font-variant-numeric: tabular-nums; }
    .pv-grid td, .pv-grid th { border: 1px solid #e2e8f0; padding: 5px 9px; white-space: nowrap; max-width: 340px; overflow: hidden; text-overflow: ellipsis; color: #0f172a; }
    .pv-grid thead th { background: #f1f5f9; color: #475569; font-weight: 700; text-align: center; position: sticky; top: 0; z-index: 3; font-size: 11px; }
    .pv-grid thead th.row-num { left: 0; z-index: 4; min-width: 40px; }
    .pv-grid tbody td.row-num { background: #f8fafc; color: #64748b; text-align: right; position: sticky; left: 0; z-index: 1; min-width: 40px; font-weight: 600; }
    .pv-grid tbody tr:hover td { background: #f0fdfa; }
    .pv-spin { width: 22px; height: 22px; border: 3px solid #ccfbf1; border-top-color: #0f766e; border-radius: 50%; animation: pvSpin .75s linear infinite; }
    @keyframes pvSpin { to { transform: rotate(360deg); } }
  `],
  template: `
    @if (target(); as t) {
      <div class="pv-backdrop" role="dialog" aria-modal="true" [attr.aria-label]="'Xem tệp ' + t.fileName" (click)="close()">
        <div class="pv-modal" [class.excel]="isExcel()" (click)="$event.stopPropagation()">
          <div class="pv-head">
            <div class="pv-title">
              <span class="pv-badge">{{ fileExt(t.fileName) }}</span>
              <strong [title]="t.fileName">{{ t.fileName }}</strong>
            </div>
            <div class="pv-actions">
              <button type="button" class="pv-btn primary" (click)="downloadCurrent()">
                <i class="fa-solid fa-download" aria-hidden="true"></i> Tải xuống
              </button>
              <button type="button" class="pv-close" aria-label="Đóng" (click)="close()">×</button>
            </div>
          </div>

          @if (isExcel() && !basicPreview()) {
            <div class="pv-readonly"><strong>Chỉ xem</strong> · Chọn ô để xem giá trị hoặc công thức trên thanh fx.</div>
          }
          @if (data()?.kind === 'spreadsheet' && sheets().length > 0) {
            <div class="pv-sheets">
              @for (s of sheets(); track $index) {
                <button
                  type="button"
                  class="pv-sheet-tab"
                  [class.active]="activeSheetIdx() === $index"
                  (click)="activeSheetIdx.set($index)">
                  {{ s.name }}
                </button>
              }
              @if (currentSheet(); as cs) {
                <span class="pv-sheet-meta">
                  {{ cs.totalRows }} dòng × {{ cs.totalColumns }} cột
                  @if (cs.truncated) { · Hiển thị tối đa 300 dòng đầu }
                </span>
              }
            </div>
          }

          <div class="pv-body">
            @if (isExcel() && !basicPreview()) {
              <app-excel-preview [url]="t.downloadUrl" [legacy]="fileExt(t.fileName) === 'XLS'"
                (showBasic)="openBasicPreview(t)" />
            } @else if (loading()) {
              <div class="pv-center">
                <span class="pv-spin" aria-hidden="true"></span>
                <span>Đang tải nội dung xem trực tiếp…</span>
              </div>
            } @else if (error()) {
              <div class="pv-center">
                <div style="color:#b91c1c;font-weight:600;">{{ error() }}</div>
                <button type="button" class="pv-btn primary" (click)="downloadCurrent()">Tải xuống tệp</button>
              </div>
            } @else if (data(); as d) {
              @if (d.kind === 'pdf' && safeBlobUrl()) {
                <iframe class="pv-pdf" [src]="safeBlobUrl()!" [title]="t.fileName"></iframe>
              } @else if (d.kind === 'image' && rawBlobUrl()) {
                <div class="pv-img-wrap">
                  <img class="pv-img" [src]="rawBlobUrl()!" [alt]="t.fileName" />
                </div>
              } @else if (d.kind === 'spreadsheet') {
                @if (currentSheet(); as cs) {
                  @if (cs.rows.length === 0) {
                    <div class="pv-center">Trang tính trống.</div>
                  } @else {
                    <div class="pv-grid-wrap">
                      <table class="pv-grid">
                        <thead>
                          <tr>
                            <th class="row-num">#</th>
                            @for (col of colLetters(cs); track $index) {
                              <th>{{ col }}</th>
                            }
                          </tr>
                        </thead>
                        <tbody>
                          @for (row of cs.rows; track $index; let rIdx = $index) {
                            <tr>
                              <td class="row-num">{{ rIdx + 1 }}</td>
                              @for (cell of row; track $index) {
                                <td [title]="cell">{{ cell }}</td>
                              }
                            </tr>
                          }
                        </tbody>
                      </table>
                    </div>
                  }
                }
              } @else if (d.kind === 'text') {
                <pre class="pv-text">{{ d.textContent || '' }}</pre>
              } @else {
                <div class="pv-center">
                  <div>{{ d.message || 'Định dạng này chưa hỗ trợ xem trực tiếp trên trình duyệt.' }}</div>
                  <button type="button" class="pv-btn primary" (click)="downloadCurrent()">Tải xuống để mở</button>
                </div>
              }
            }
          </div>
          @if (isExcel() && !basicPreview() && error()) {
            <div role="alert" style="padding:8px 16px;color:#b91c1c">{{ error() }}</div>
          }
        </div>
      </div>
    }
  `
})
export class DocumentPreviewModalComponent implements OnDestroy {
  readonly target = input<PreviewTarget | null>(null);
  readonly closed = output<void>();
  readonly isExcel = computed(() => /\.xls[xm]?$/i.test(this.target()?.fileName ?? ''));
  readonly basicPreview = signal(false);

  private readonly http = inject(HttpClient);
  private readonly sanitizer = inject(DomSanitizer);

  readonly loading = signal(false);
  readonly error = signal('');
  readonly data = signal<PreviewApiResult | null>(null);
  readonly activeSheetIdx = signal(0);
  readonly rawBlobUrl = signal<string | null>(null);
  readonly safeBlobUrl = signal<SafeResourceUrl | null>(null);

  readonly sheets = computed(() => this.data()?.sheets ?? []);
  readonly currentSheet = computed(() => this.sheets()[this.activeSheetIdx()] ?? null);

  private activeRequestId = 0;
  private readonly previewCache = new Map<string, PreviewApiResult>();
  private readonly blobCache = new Map<string, { blob: Blob; kind: 'pdf' | 'image'; contentType: string }>();

  colLetters(sheet: PreviewSheet): string[] {
    const count = Math.min(sheet.rows[0]?.length ?? sheet.totalColumns ?? 0, 40);
    const out: string[] = [];
    for (let i = 0; i < count; i++) {
      let n = i + 1;
      let label = '';
      while (n > 0) {
        const rem = (n - 1) % 26;
        label = String.fromCharCode(65 + rem) + label;
        n = Math.floor((n - 1) / 26);
      }
      out.push(label);
    }
    return out;
  }

  constructor() {
    effect(() => {
      const t = this.target();
      untracked(() => {
        ++this.activeRequestId;
        this.loading.set(false);
        this.basicPreview.set(false);
        this.revokeBlob();
        this.data.set(null);
        this.error.set('');
        this.activeSheetIdx.set(0);
        if (t && !this.isExcel()) void this.load(t);
      });
    });
  }

  openBasicPreview(t: PreviewTarget): void {
    this.basicPreview.set(true);
    void this.load(t);
  }

  ngOnDestroy(): void {
    ++this.activeRequestId;
    this.revokeBlob();
  }

  onEscape(): void {
    if (this.target()) this.close();
  }

  close(): void {
    this.revokeBlob();
    this.closed.emit();
  }

  fileExt(name: string): string {
    const m = (name || '').match(/\.([^.]+)$/);
    return m ? m[1].toUpperCase() : 'FILE';
  }

  private revokeBlob(): void {
    const url = this.rawBlobUrl();
    if (url) URL.revokeObjectURL(url);
    this.rawBlobUrl.set(null);
    this.safeBlobUrl.set(null);
  }

  private async load(t: PreviewTarget): Promise<void> {
    const reqId = ++this.activeRequestId;
    const ext = this.fileExt(t.fileName).toLowerCase();

    if (ext === 'pdf' || ['png', 'jpg', 'jpeg', 'gif', 'webp', 'bmp'].includes(ext)) {
      const cachedBlob = this.blobCache.get(t.inlineUrl);
      if (cachedBlob) {
        const url = URL.createObjectURL(cachedBlob.blob);
        this.rawBlobUrl.set(url);
        this.safeBlobUrl.set(this.sanitizer.bypassSecurityTrustResourceUrl(url));
        this.data.set({ fileName: t.fileName, kind: cachedBlob.kind, contentType: cachedBlob.contentType });
        return;
      }
      this.loading.set(true);
      try {
        const blob = await firstValueFrom(this.http.get(t.inlineUrl, { responseType: 'blob' }));
        if (reqId !== this.activeRequestId) return;
        const mime = ext === 'pdf' ? 'application/pdf' : (blob.type || `image/${ext === 'jpg' ? 'jpeg' : ext}`);
        const typedBlob = blob.type === mime ? blob : new Blob([blob], { type: mime });
        const kind: 'pdf' | 'image' = ext === 'pdf' ? 'pdf' : 'image';
        this.blobCache.set(t.inlineUrl, { blob: typedBlob, kind, contentType: mime });
        const url = URL.createObjectURL(typedBlob);
        this.rawBlobUrl.set(url);
        this.safeBlobUrl.set(this.sanitizer.bypassSecurityTrustResourceUrl(url));
        this.data.set({ fileName: t.fileName, kind, contentType: mime });
      } catch (e: any) {
        if (reqId !== this.activeRequestId) return;
        this.error.set(e?.error?.message || `Không mở xem trực tiếp được tệp "${t.fileName}".`);
      } finally {
        if (reqId === this.activeRequestId) this.loading.set(false);
      }
      return;
    }

    const cached = this.previewCache.get(t.previewUrl);
    if (cached) {
      this.data.set(cached);
      return;
    }

    this.loading.set(true);
    try {
      const res = await firstValueFrom(this.http.get<PreviewApiResult>(t.previewUrl));
      if (reqId !== this.activeRequestId) return;
      this.previewCache.set(t.previewUrl, res);
      this.data.set(res);
    } catch (e: any) {
      if (reqId !== this.activeRequestId) return;
      this.error.set(e?.error?.message || `Không mở xem trực tiếp được tệp "${t.fileName}".`);
    } finally {
      if (reqId === this.activeRequestId) this.loading.set(false);
    }
  }

  async downloadCurrent(): Promise<void> {
    const t = this.target();
    if (!t) return;
    if (this.isExcel() && !this.basicPreview()) this.error.set('');
    try {
      const blob = await firstValueFrom(this.http.get(t.downloadUrl, { responseType: 'blob' }));
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = t.fileName;
      a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 1500);
    } catch {
      if (this.target() === t) this.error.set(`Không tải xuống được tệp "${t.fileName}".`);
    }
  }
}
