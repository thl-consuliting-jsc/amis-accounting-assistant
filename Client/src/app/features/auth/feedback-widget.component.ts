import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, OnDestroy, OnInit, computed, effect, inject, input, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../../core/api-base-url';

interface PendingAttachment {
  file: File;
  previewUrl: string | null;
}

interface FeedbackAttachment {
  fileId: string;
  fileName: string;
  contentType: string;
  sizeBytes: number;
}

interface FeedbackItem {
  feedbackId: string;
  orgId: string;
  senderEmail: string;
  senderName?: string;
  companyTaxCode?: string;
  category: string;
  message: string;
  status: string;
  createdAtUtc: string;
  attachments: FeedbackAttachment[];
}

@Component({
  selector: 'app-feedback-modal',
  standalone: true,
  imports: [CommonModule],
  host: {
    '(window:paste)': 'onWindowPaste($event)'
  },
  styles: [`
    .fb-backdrop { position: fixed; inset: 0; z-index: 1250; background: rgba(15, 23, 42, .48); backdrop-filter: blur(2px); display: flex; align-items: center; justify-content: center; padding: 18px; }
    .fb-modal { width: 100%; max-width: 720px; max-height: calc(100dvh - 36px); background: #fff; border-radius: 16px; border: 1px solid #dbe5ee; box-shadow: 0 24px 60px rgba(15, 23, 42, .24); display: flex; flex-direction: column; overflow: hidden; }
    .fb-head { background: linear-gradient(135deg, #064e52, #0f766e); color: #fff; padding: 16px 20px; display: flex; align-items: center; justify-content: space-between; gap: 12px; }
    .fb-head h3 { margin: 0; font-size: 16.5px; font-weight: 700; }
    .fb-head span { font-size: 12px; opacity: .88; }
    .fb-close { background: rgba(255,255,255,.16); border: 0; color: #fff; width: 32px; height: 32px; border-radius: 8px; font-size: 18px; cursor: pointer; }
    .fb-tabs { display: flex; gap: 6px; padding: 10px 18px 0; border-bottom: 1px solid #e2e8f0; background: #f8fafc; }
    .fb-tab { border: 0; background: transparent; padding: 9px 14px; font-size: 13px; font-weight: 600; color: #64748b; border-bottom: 2px solid transparent; cursor: pointer; display: inline-flex; align-items: center; gap: 6px; }
    .fb-tab.active { color: #0f766e; border-bottom-color: #0f766e; }
    .fb-badge { background: #dc2626; color: #fff; font-size: 10.5px; font-weight: 700; padding: 1px 6px; border-radius: 999px; }
    .fb-body { padding: 18px 20px; overflow-y: auto; flex: 1; display: flex; flex-direction: column; gap: 14px; }
    .fb-label { display: block; font-size: 12.5px; font-weight: 700; color: #334155; margin-bottom: 5px; }
    .fb-select, .fb-textarea { width: 100%; box-sizing: border-box; border: 1px solid #cbd5e1; border-radius: 10px; padding: 9px 12px; font-size: 13.5px; color: #0f172a; font-family: inherit; outline: none; }
    .fb-select:focus, .fb-textarea:focus { border-color: #0f766e; box-shadow: 0 0 0 3px rgba(15, 118, 110, .12); }
    .fb-textarea { min-height: 115px; resize: vertical; }
    .fb-drop { border: 1.5px dashed #94a3b8; border-radius: 12px; padding: 14px; background: #f8fafc; text-align: center; cursor: pointer; font-size: 13px; color: #475569; transition: border-color .15s ease, background .15s ease; }
    .fb-drop:hover, .fb-drop.dragging { border-color: #0f766e; background: #f0fdfa; color: #0f766e; }
    .fb-kbd { display: inline-block; padding: 1px 6px; margin: 0 2px; border-radius: 5px; border: 1px solid #cbd5e1; background: #fff; color: #0f172a; font-size: 11.5px; font-weight: 700; font-family: inherit; box-shadow: 0 1px 0 #cbd5e1; }
    .fb-file-list { display: flex; flex-direction: column; gap: 7px; }
    .fb-file-row { display: flex; align-items: center; justify-content: space-between; gap: 10px; padding: 7px 10px; border: 1px solid #e2e8f0; border-radius: 9px; background: #fff; font-size: 12.5px; }
    .fb-file-info { display: flex; align-items: center; gap: 10px; min-width: 0; flex: 1; }
    .fb-file-thumb { width: 42px; height: 42px; border-radius: 7px; object-fit: cover; border: 1px solid #cbd5e1; flex-shrink: 0; background: #f8fafc; }
    .fb-file-name { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .fb-file-rm { border: 0; background: #fee2e2; color: #991b1b; border-radius: 6px; padding: 3px 8px; font-size: 11.5px; font-weight: 600; cursor: pointer; }
    .fb-alert { padding: 10px 12px; border-radius: 10px; font-size: 13px; font-weight: 600; background: #f0fdf4; border: 1px solid #86efac; color: #166534; }
    .fb-alert.err { background: #fef2f2; border-color: #fecaca; color: #991b1b; }
    .fb-foot { display: flex; justify-content: flex-end; gap: 8px; padding: 12px 20px; border-top: 1px solid #e2e8f0; background: #f8fafc; }
    .btn-fb { border: 1px solid #cbd5e1; background: #fff; color: #334155; border-radius: 9px; padding: 8px 14px; font-size: 13px; font-weight: 600; cursor: pointer; }
    .btn-fb.primary { background: #0f766e; border-color: #0f766e; color: #fff; }
    .btn-fb.primary:disabled { opacity: .55; cursor: not-allowed; }
    .inbox-card { border: 1px solid #e2e8f0; border-radius: 12px; padding: 14px; background: #f8fafc; display: flex; flex-direction: column; gap: 8px; }
    .inbox-top { display: flex; align-items: flex-start; justify-content: space-between; gap: 10px; flex-wrap: wrap; }
    .inbox-meta strong { font-size: 13.5px; color: #0f172a; }
    .inbox-meta div { font-size: 11.5px; color: #64748b; margin-top: 2px; }
    .inbox-msg { margin: 0; font-size: 13.5px; color: #1e293b; line-height: 1.5; white-space: pre-wrap; background: #fff; border: 1px solid #e2e8f0; border-radius: 9px; padding: 10px 12px; }
    .inbox-files { display: flex; flex-wrap: wrap; gap: 8px; }
    .inbox-img { max-width: 180px; max-height: 130px; border-radius: 8px; border: 1px solid #cbd5e1; object-fit: cover; }
    .inbox-file-link { display: inline-flex; align-items: center; gap: 5px; padding: 5px 10px; border-radius: 8px; border: 1px solid #c9dce3; background: #fff; color: #075e61; font-size: 12px; font-weight: 600; text-decoration: none; }
    .cat-pill { font-size: 11px; font-weight: 700; padding: 2px 8px; border-radius: 999px; background: #e6f4f1; color: #075e61; margin-right: 6px; }
  `],
  template: `
    @if (open()) {
      <div class="fb-backdrop" role="dialog" aria-modal="true" aria-label="Gửi phản hồi">
        <div class="fb-modal">
          <div class="fb-head">
            <div>
              <h3>Phản hồi &amp; Góp ý</h3>
              <span>Gửi tin nhắn, hình ảnh hoặc file trực tiếp tới Super Admin</span>
            </div>
            <button type="button" class="fb-close" aria-label="Đóng" (click)="closed.emit()">×</button>
          </div>

          <div class="fb-tabs">
            <button type="button" class="fb-tab" [class.active]="tab() === 'send'" (click)="tab.set('send')">
              Gửi phản hồi
            </button>
            @if (isSuperAdmin()) {
              <button type="button" class="fb-tab" [class.active]="tab() === 'inbox'" (click)="openInbox()">
                Hộp thư phản hồi (Super Admin)
                @if (newCount() > 0) {
                  <span class="fb-badge">{{ newCount() }}</span>
                }
              </button>
            }
          </div>

          @if (tab() === 'send') {
            <div class="fb-body">
              @if (notice()) {
                <div role="status" class="fb-alert" [class.err]="isError()">{{ notice() }}</div>
              }

              <div>
                <label class="fb-label">Loại phản hồi</label>
                <select class="fb-select" [value]="category()" (change)="category.set($any($event.target).value)">
                  <option value="SUGGESTION">Góp ý cải tiến</option>
                  <option value="BUG">Báo lỗi phần mềm</option>
                  <option value="SUPPORT">Cần hỗ trợ sử dụng</option>
                  <option value="OTHER">Khác</option>
                </select>
              </div>

              <div>
                <label class="fb-label">Nội dung phản hồi</label>
                <textarea
                  class="fb-textarea"
                  placeholder="Mô tả chi tiết ý kiến, lỗi gặp phải hoặc yêu cầu hỗ trợ..."
                  [value]="message()"
                  (input)="message.set($any($event.target).value)"></textarea>
              </div>

              <div>
                <label class="fb-label">Đính kèm hình ảnh / file (tối đa 5 file, mỗi file ≤ 10 MB)</label>
                <label
                  class="fb-drop"
                  [class.dragging]="dragging()"
                  style="display:block;"
                  (dragover)="onDragOver($event)"
                  (dragleave)="onDragLeave($event)"
                  (drop)="onDrop($event)">
                  <input type="file" multiple accept="image/*,.pdf,.doc,.docx,.xls,.xlsx,.xml,.txt,.zip" style="display:none;" (change)="onFilesPicked($event)" />
                  <i class="fa-solid fa-paperclip" aria-hidden="true"></i>
                  Bấm để chọn, kéo thả hoặc nhấn <kbd class="fb-kbd">Ctrl+V</kbd> để dán ảnh chụp màn hình
                </label>
              </div>

              @if (attachments().length > 0) {
                <div class="fb-file-list">
                  @for (att of attachments(); track $index) {
                    <div class="fb-file-row">
                      <div class="fb-file-info">
                        @if (att.previewUrl) {
                          <img class="fb-file-thumb" [src]="att.previewUrl" [alt]="att.file.name" />
                        }
                        <span class="fb-file-name">{{ att.file.name }} <small style="color:#64748b;">({{ formatSize(att.file.size) }})</small></span>
                      </div>
                      <button type="button" class="fb-file-rm" (click)="removeFile($index)">Xóa</button>
                    </div>
                  }
                </div>
              }
            </div>

            <div class="fb-foot">
              <button type="button" class="btn-fb" (click)="closed.emit()">Đóng</button>
              <button type="button" class="btn-fb primary" [disabled]="busy() || (!message().trim() && attachments().length === 0)" (click)="submit()">
                {{ busy() ? 'Đang gửi...' : 'Gửi phản hồi' }}
              </button>
            </div>
          } @else {
            <div class="fb-body">
              @if (loadingInbox()) {
                <div style="text-align:center;color:#64748b;padding:24px;">Đang tải phản hồi...</div>
              } @else if (items().length === 0) {
                <div style="text-align:center;color:#64748b;padding:24px;">Chưa có phản hồi nào từ nhân viên.</div>
              } @else {
                @for (it of items(); track it.feedbackId) {
                  <div class="inbox-card">
                    <div class="inbox-top">
                      <div class="inbox-meta">
                        <span class="cat-pill">{{ categoryLabel(it.category) }}</span>
                        <strong>{{ it.senderName || it.senderEmail }}</strong>
                        <div>{{ it.senderEmail }} @if (it.companyTaxCode) { · MST: {{ it.companyTaxCode }} } · {{ formatDate(it.createdAtUtc) }}</div>
                      </div>
                      <select
                        class="fb-select"
                        style="width:auto;padding:5px 8px;font-size:12px;"
                        [value]="it.status"
                        (change)="changeStatus(it.feedbackId, $any($event.target).value)">
                        <option value="NEW">Mới</option>
                        <option value="REVIEWED">Đã xem</option>
                        <option value="RESOLVED">Đã xử lý</option>
                      </select>
                    </div>

                    @if (it.message) {
                      <p class="inbox-msg">{{ it.message }}</p>
                    }

                    @if (it.attachments.length > 0) {
                      <div class="inbox-files">
                        @for (a of it.attachments; track a.fileId) {
                          @if (isImage(a.contentType)) {
                            <a [href]="fileUrl(a.fileId, false)" target="_blank" rel="noopener" [title]="a.fileName">
                              <img class="inbox-img" [src]="fileUrl(a.fileId, true)" [alt]="a.fileName" />
                            </a>
                          } @else {
                            <a class="inbox-file-link" [href]="fileUrl(a.fileId, false)" target="_blank" rel="noopener">
                              <i class="fa-solid fa-file-arrow-down" aria-hidden="true"></i>
                              {{ a.fileName }} ({{ formatSize(a.sizeBytes) }})
                            </a>
                          }
                        }
                      </div>
                    }
                  </div>
                }
              }
            </div>
            <div class="fb-foot">
              <button type="button" class="btn-fb" (click)="loadInbox()">Tải lại</button>
              <button type="button" class="btn-fb primary" (click)="closed.emit()">Đóng</button>
            </div>
          }
        </div>
      </div>
    }
  `
})
export class FeedbackModalComponent implements OnInit, OnDestroy {
  private static readonly MAX_FILES = 5;
  private static readonly MAX_FILE_BYTES = 10 * 1024 * 1024;

  private readonly http = inject(HttpClient);
  readonly open = input<boolean>(false);
  readonly activeTaxCode = input<string>('');
  /** Câu hỏi trợ lý chưa trả lời được, điền sẵn để người dùng khỏi gõ lại. */
  readonly draft = input<string>('');
  readonly closed = output<void>();

  readonly tab = signal<'send' | 'inbox'>('send');
  readonly isSuperAdmin = signal(false);
  readonly category = signal('SUGGESTION');
  readonly message = signal('');
  readonly attachments = signal<PendingAttachment[]>([]);
  readonly dragging = signal(false);
  readonly busy = signal(false);
  readonly notice = signal('');
  readonly isError = signal(false);

  readonly loadingInbox = signal(false);
  readonly items = signal<FeedbackItem[]>([]);
  readonly newCount = computed(() => this.items().filter(i => i.status === 'NEW').length);

  constructor() {
    effect(() => {
      const draft = this.draft();
      if (!this.open() || !draft) return;
      this.tab.set('send');
      this.category.set('SUPPORT');
      this.message.set(draft);
    });
  }

  async ngOnInit(): Promise<void> {
    try {
      const res = await firstValueFrom(this.http.get<{ isSuperAdmin: boolean }>(apiBaseUrl() + '/feedback/me/access'));
      this.isSuperAdmin.set(!!res.isSuperAdmin);
      if (res.isSuperAdmin) {
        void this.loadInbox();
      }
    } catch {}
  }

  ngOnDestroy(): void {
    this.clearAttachments();
  }

  onWindowPaste(ev: ClipboardEvent): void {
    if (!this.open() || this.tab() !== 'send' || this.busy()) return;
    const clipboard = ev.clipboardData;
    if (!clipboard) return;

    const pastedFiles: File[] = [];
    if (clipboard.items && clipboard.items.length > 0) {
      for (let i = 0; i < clipboard.items.length; i++) {
        const item = clipboard.items[i];
        if (item.kind === 'file') {
          const file = item.getAsFile();
          if (file) pastedFiles.push(file);
        }
      }
    }
    if (pastedFiles.length === 0 && clipboard.files && clipboard.files.length > 0) {
      pastedFiles.push(...Array.from(clipboard.files));
    }
    if (pastedFiles.length === 0) return;

    ev.preventDefault();
    const normalized = pastedFiles.map((file, idx) => this.normalizePastedFile(file, idx));
    this.addFiles(normalized, 'paste');
  }

  onDragOver(ev: DragEvent): void {
    ev.preventDefault();
    this.dragging.set(true);
  }

  onDragLeave(ev: DragEvent): void {
    ev.preventDefault();
    this.dragging.set(false);
  }

  onDrop(ev: DragEvent): void {
    ev.preventDefault();
    this.dragging.set(false);
    const dropped = ev.dataTransfer?.files;
    if (!dropped || dropped.length === 0) return;
    this.addFiles(Array.from(dropped), 'drop');
  }

  onFilesPicked(ev: Event): void {
    const input = ev.target as HTMLInputElement;
    if (!input.files || input.files.length === 0) return;
    this.addFiles(Array.from(input.files), 'pick');
    input.value = '';
  }

  removeFile(idx: number): void {
    const list = this.attachments();
    const target = list[idx];
    if (target?.previewUrl) URL.revokeObjectURL(target.previewUrl);
    this.attachments.set(list.filter((_, i) => i !== idx));
  }

  private clearAttachments(): void {
    for (const att of this.attachments()) {
      if (att.previewUrl) URL.revokeObjectURL(att.previewUrl);
    }
    this.attachments.set([]);
  }

  private normalizePastedFile(file: File, index: number): File {
    const isGenericImage =
      this.isImage(file.type) &&
      (!file.name || /^image\.(png|jpe?g|gif|webp|bmp)$/i.test(file.name));
    if (!isGenericImage) return file;

    const rawExt = (file.type.split('/')[1] || 'png').toLowerCase().replace(/[^a-z0-9]/g, '');
    const ext = rawExt === 'jpeg' ? 'jpg' : rawExt || 'png';
    const now = new Date();
    const pad = (n: number) => String(n).padStart(2, '0');
    const stamp =
      `${now.getFullYear()}${pad(now.getMonth() + 1)}${pad(now.getDate())}-` +
      `${pad(now.getHours())}${pad(now.getMinutes())}${pad(now.getSeconds())}`;
    const suffix = index > 0 ? `-${index + 1}` : '';
    return new File([file], `anh-chup-${stamp}${suffix}.${ext}`, {
      type: file.type || 'image/png',
      lastModified: Date.now()
    });
  }

  private addFiles(incoming: File[], source: 'paste' | 'pick' | 'drop'): void {
    const current = this.attachments();
    const valid: PendingAttachment[] = [];
    let oversizedCount = 0;

    for (const file of incoming) {
      if (file.size > FeedbackModalComponent.MAX_FILE_BYTES) {
        oversizedCount++;
        continue;
      }
      const previewUrl = this.isImage(file.type) ? URL.createObjectURL(file) : null;
      valid.push({ file, previewUrl });
    }

    const slotsLeft = Math.max(0, FeedbackModalComponent.MAX_FILES - current.length);
    const accepted = valid.slice(0, slotsLeft);
    const trimmed = valid.slice(slotsLeft);
    for (const att of trimmed) {
      if (att.previewUrl) URL.revokeObjectURL(att.previewUrl);
    }

    if (accepted.length > 0) {
      this.attachments.set([...current, ...accepted]);
    }

    if (oversizedCount > 0 || trimmed.length > 0) {
      this.isError.set(true);
      const parts: string[] = [];
      if (oversizedCount > 0) parts.push(`${oversizedCount} file vượt quá 10 MB đã bị bỏ qua`);
      if (trimmed.length > 0) parts.push(`chỉ được đính kèm tối đa ${FeedbackModalComponent.MAX_FILES} file`);
      this.notice.set(`Lưu ý: ${parts.join('; ')}.`);
    } else if (source === 'paste' && accepted.length > 0) {
      this.isError.set(false);
      this.notice.set(`Đã dán ${accepted.length} ảnh từ clipboard.`);
    }
  }

  async submit(): Promise<void> {
    this.busy.set(true);
    this.notice.set('');
    this.isError.set(false);
    try {
      const form = new FormData();
      form.append('message', this.message().trim());
      form.append('category', this.category());
      if (this.activeTaxCode()) form.append('taxCode', this.activeTaxCode());
      for (const att of this.attachments()) form.append('files', att.file, att.file.name);

      await firstValueFrom(this.http.post(apiBaseUrl() + '/feedback', form));
      this.message.set('');
      this.clearAttachments();
      this.notice.set('Đã gửi phản hồi thành công tới Super Admin. Cảm ơn bạn!');
      if (this.isSuperAdmin()) void this.loadInbox();
    } catch (e: any) {
      this.isError.set(true);
      this.notice.set(e?.error?.message || 'Không gửi được phản hồi. Vui lòng thử lại.');
    } finally {
      this.busy.set(false);
    }
  }

  openInbox(): void {
    this.tab.set('inbox');
    void this.loadInbox();
  }

  async loadInbox(): Promise<void> {
    if (!this.isSuperAdmin()) return;
    this.loadingInbox.set(true);
    try {
      const rows = await firstValueFrom(this.http.get<FeedbackItem[]>(apiBaseUrl() + '/feedback'));
      this.items.set(rows || []);
    } catch {
      this.items.set([]);
    } finally {
      this.loadingInbox.set(false);
    }
  }

  async changeStatus(feedbackId: string, status: string): Promise<void> {
    try {
      await firstValueFrom(this.http.patch(apiBaseUrl() + `/feedback/${feedbackId}/status`, { status }));
      this.items.update(list => list.map(i => (i.feedbackId === feedbackId ? { ...i, status } : i)));
    } catch {}
  }

  fileUrl(fileId: string, inline: boolean): string {
    return `${apiBaseUrl()}/feedback/files/${fileId}?inline=${inline ? 'true' : 'false'}`;
  }

  isImage(contentType: string): boolean {
    return (contentType || '').toLowerCase().startsWith('image/');
  }

  categoryLabel(cat: string): string {
    const map: Record<string, string> = {
      SUGGESTION: 'Góp ý',
      BUG: 'Báo lỗi',
      SUPPORT: 'Hỗ trợ',
      OTHER: 'Khác'
    };
    return map[(cat || '').toUpperCase()] || cat;
  }

  formatSize(bytes: number): string {
    if (bytes < 1024) return `${bytes} B`;
    if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
    return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
  }

  formatDate(iso: string): string {
    try {
      return new Date(iso).toLocaleString('vi-VN');
    } catch {
      return iso;
    }
  }
}
