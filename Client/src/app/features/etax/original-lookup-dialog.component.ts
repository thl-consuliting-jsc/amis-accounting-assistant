import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, afterNextRender, computed, inject, input, output, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { DomSanitizer } from '@angular/platform-browser';
import { ETaxApiService, OriginalChallenge, OriginalLookup } from './etax-api.service';
import { httpErrorMessage } from '../../shared/http-error-message';

/** Hóa đơn mà web không tự lấy được bản gốc: đưa sẵn mã và trang tra cứu của hãng, rồi nhận PDF tải lên. */
@Component({
  selector: 'app-original-lookup-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <dialog #box [class.expanded]="embedded()" aria-labelledby="orig-lookup-title" (close)="closed.emit()"
      (cancel)="!submitting()" (click)="outside($event)">
      <div class="body">
        <header>
          <h3 id="orig-lookup-title">Hóa đơn gốc số {{ number() }}</h3>
          <button type="button" class="icon" aria-label="Đóng" [disabled]="submitting()" (click)="box.close()"><i class="fa-solid fa-xmark" aria-hidden="true"></i></button>
        </header>
        @if (!interactive()) { <p>{{ reason() }}</p> }
        <dl>
          @if (lookup().provider) { <dt>Hãng hóa đơn</dt><dd>{{ lookup().provider }}</dd> }
          @for (f of fields(); track f.label) {
            <dt>{{ f.label }}</dt>
            <dd>
              @if (f.value) {
                <code>{{ f.value }}</code>
                <button type="button" class="icon" [attr.aria-label]="'Chép ' + f.label" (click)="copy(f.value)">
                  <i class="fa-solid" [class.fa-check]="copied() === f.value" [class.fa-copy]="copied() !== f.value" aria-hidden="true"></i>
                </button>
              } @else { <span class="none">Dữ liệu hóa đơn không có mã này. Xem trong email hoặc bản in bên bán gửi.</span> }
            </dd>
          }
        </dl>
        @if (interactive()) {
          <form data-no-draft (submit)="$event.preventDefault(); submit()">
            @if (!lookup().key) {
              <label for="orig-key">Mã tra cứu bên bán gửi</label>
              <input id="orig-key" maxlength="256" autocomplete="off" placeholder="Xem email hoặc bản in hóa đơn"
                [value]="manualKey()" (input)="manualKey.set($any($event.target).value)" [disabled]="submitting()" required>
            }
            <div class="challenge">
              <div class="line">
                <label [attr.for]="isSlider() ? 'orig-slider' : 'orig-answer'">{{ isSlider() ? 'Kéo mảnh ghép khớp hình' : 'Mã xác nhận' }}</label>
                <button type="button" class="ui-btn" [disabled]="loading() || submitting()" (click)="refresh()">
                  <i class="fa-solid fa-rotate" aria-hidden="true"></i> Đổi mã
                </button>
              </div>
              @if (isSlider()) {
                @if (challenge(); as c) {
                  <div class="slider-stage">
                    <img class="slider-bg" [src]="c.image" alt="Ảnh nền mảnh ghép" (load)="onSliderBgLoad($event)" (error)="imageFailed()">
                    @if (c.puzzleImage) {
                      <img class="slider-piece" [src]="c.puzzleImage" alt="Mảnh ghép"
                        [style.top.px]="(c.offsetY || 0) * sliderScale()"
                        [style.left.px]="sliderOffset() * sliderScale()">
                    }
                  </div>
                  <input id="orig-slider" type="range" class="slider-range" min="0" [max]="sliderMax()" step="1"
                    [value]="sliderOffset()" (input)="sliderOffset.set(+$any($event.target).value)" [disabled]="submitting()">
                } @else {
                  <div class="line"><span role="status">{{ loading() ? 'Đang lấy mảnh ghép…' : 'Chưa có mảnh ghép' }}</span></div>
                }
              } @else {
                <div class="line">
                  @if (challenge(); as c) {
                    <img [src]="c.image" alt="Ảnh mã xác nhận" (error)="imageFailed()">
                  } @else {
                    <span role="status">{{ loading() ? 'Đang lấy ảnh…' : 'Chưa có ảnh' }}</span>
                  }
                  <input id="orig-answer" #answerField placeholder="Nhập mã trong ảnh" maxlength="16" autocomplete="off"
                    autocapitalize="off" spellcheck="false" pattern="[a-zA-Z0-9]+" required [value]="answer()"
                    (input)="answer.set(answerField.value)" [disabled]="!challenge() || submitting()">
                </div>
              }
            </div>
            @if (error()) { <p class="warning" role="alert">{{ error() }}</p> }
            <button type="submit" class="ui-btn primary" [disabled]="!ready()">
              <i class="fa-solid fa-download" aria-hidden="true"></i>{{ submitting() ? 'Đang tải hóa đơn…' : 'Tải hóa đơn' }}
            </button>
          </form>
        } @else if (lookup().url) {
          <p>{{ guidance() }} @if (canUpload()) { Tải PDF từ hãng rồi chọn “Tải PDF lên” để lưu vào THL. }</p>
        }
        @if (!interactive() && portal(); as src) {
          <button type="button" class="ui-btn" (click)="togglePortal()">{{ embedded() ? 'Đóng trang EasyInvoice' : 'Tra cứu ngay tại đây' }}</button>
          @if (embedded()) {
            <p>Nếu ảnh không hiện hoặc mã hết hạn, hãy mở trang ở tab riêng.</p>
            <iframe title="Tra cứu EasyInvoice" sandbox="allow-forms allow-scripts allow-same-origin allow-downloads allow-popups" referrerpolicy="no-referrer" [src]="src"></iframe>
          }
        }
        @if (canUpload() && lookup().sellerTaxCode) {
          <details class="custom-url-box">
            <summary>Cấu hình link tra cứu riêng cho MST {{ lookup().sellerTaxCode }}</summary>
            <div class="custom-url-row">
              <input type="url" placeholder="https://cong-tra-cuu.vnpt-invoice.com.vn"
                [value]="customUrl()" (input)="customUrl.set($any($event.target).value)" [disabled]="savingUrl()">
              <button type="button" class="ui-btn" [disabled]="savingUrl() || !customUrl().trim()" (click)="saveCustomUrl()">
                {{ savingUrl() ? 'Đang lưu…' : 'Lưu link' }}
              </button>
            </div>
            @if (urlSavedNote()) { <p class="ok-note">{{ urlSavedNote() }}</p> }
          </details>
        }
        <footer>
          @if (canUpload()) { <button type="button" class="ui-btn" [disabled]="submitting()" (click)="upload.emit()"><i class="fa-solid fa-upload" aria-hidden="true"></i> Tải PDF lên</button> }
          @if (lookup().url; as url) {
            <a class="ui-btn" [class.primary]="!interactive()" [href]="url" target="_blank" rel="noopener noreferrer" (click)="lookup().key && copy(lookup().key!)">
              <i class="fa-solid fa-arrow-up-right-from-square" aria-hidden="true"></i> {{ lookup().key ? 'Chép mã và mở trang' : 'Mở trang tra cứu' }}</a>
          }
        </footer>
      </div>
    </dialog>`,
  styles: `
    dialog.expanded { width: min(1080px, calc(100vw - 24px)); max-height: 94dvh; overflow: auto; }
    iframe { width: 100%; height: 52dvh; border: 1px solid #d7e0e5; }
    dialog { width: min(480px, calc(100vw - 24px)); padding: 0; border: 1px solid var(--ui-border, #d7e0e5); border-radius: 14px; background: #fff; color: var(--ui-ink, #0f172a); }
    dialog::backdrop { background: rgb(15 30 36 / 45%); }
    .body { padding: 18px 20px; }
    header, footer, dd { display: flex; align-items: center; gap: 8px; }
    header { justify-content: space-between; }
    h3 { margin: 0; font-size: 17px; }
    header { margin-bottom: 14px; }
    form { display: grid; gap: 10px; padding-bottom: 16px; border-bottom: 1px solid #dfe7ef; margin-bottom: 14px; }
    form .primary { justify-content: center; }
    .challenge { background: #f7f9fc; border: 1px solid #dfe7ef; border-radius: 10px; padding: 12px; }
    .line { display: flex; gap: 10px; flex-wrap: wrap; justify-content: space-between; align-items: center; }
    .line + .line { margin-top: 10px; }
    .line .ui-btn { min-height: 32px; background: #fff; padding: 0 10px; }
    .line img { object-fit: contain; width: 136px; height: 44px; }
    .slider-stage { position: relative; margin-top: 10px; width: 100%; overflow: hidden; border-radius: 8px; border: 1px solid #d7e0e5; background: #e2e8f0; }
    .slider-bg { display: block; width: 100%; height: auto; user-select: none; }
    .slider-piece { position: absolute; left: 0; pointer-events: none; user-select: none; }
    .slider-range { width: 100%; margin-top: 8px; accent-color: var(--ui-primary, #0f766e); cursor: grab; }
    .custom-url-box { margin: 10px 0 14px; font-size: 13px; color: var(--ui-muted, #5a6b73); }
    .custom-url-box summary { cursor: pointer; font-weight: 600; user-select: none; }
    .custom-url-row { display: flex; gap: 8px; margin-top: 8px; align-items: center; }
    .ok-note { color: #0f766e; font-size: 13px; margin: 6px 0 0; }
    label, .line span { font-size: 14px; font-weight: 600; }
    input { box-sizing: border-box; flex: 1 1 155px; min-width: 0; height: 40px; padding: 0 10px; border-radius: 8px;
      border: 1px solid #c5d3e3; background: white; color: inherit; font-size: 16px; }
    input:focus-visible { outline: 2px solid #2563eb; }
    .warning { color: #ad2c20; margin: 0; }
    button:disabled { opacity: .55; cursor: default; }
    p { margin: 10px 0 14px; font-size: 14px; line-height: 1.5; }
    dl { display: grid; grid-template-columns: max-content minmax(0, 1fr); gap: 8px 14px; align-items: center; margin: 0 0 18px; font-size: 14px; }
    dt { color: var(--ui-muted, #5a6b73); }
    dd { margin: 0; min-height: 32px; }
    code { font-size: 15px; font-weight: 600; overflow-wrap: anywhere; user-select: all; }
    .none { color: var(--ui-muted, #5a6b73); line-height: 1.4; }
    .icon { width: 32px; height: 32px; flex: none; border: 1px solid var(--ui-border, #d7e0e5); border-radius: 8px; background: transparent; color: inherit; cursor: pointer; }
    footer { justify-content: flex-end; flex-wrap: wrap; }
    .ui-btn { display: inline-flex; align-items: center; gap: 7px; min-height: 38px; padding: 0 14px; border: 1px solid var(--ui-border, #d7e0e5); border-radius: 9px; background: transparent; color: inherit; font: inherit; font-size: 14px; font-weight: 600; text-decoration: none; cursor: pointer; }
    .ui-btn.primary { border-color: transparent; background: var(--ui-primary, #0f766e); color: #fff; }
    .icon:focus-visible, .ui-btn:focus-visible { outline: 2px solid var(--ui-primary, #0f766e); outline-offset: 2px; }`
})
export class OriginalLookupDialogComponent {
  readonly number = input.required<number | string>();
  readonly taxCode = input.required<string>();
  readonly invoiceId = input.required<string>();
  readonly series = input<string | null>();
  readonly downloaded = output<void>();
  private readonly api = inject(ETaxApiService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly answerField = viewChild<ElementRef<HTMLInputElement>>('answerField');
  readonly interactive = computed(() => this.canUpload() && !!this.lookup().supportsImageChallenge);
  readonly isSlider = computed(() => (this.challenge()?.kind || this.lookup().challengeKind) === 'SLIDER');
  readonly manualKey = signal('');
  readonly answer = signal('');
  readonly customUrl = signal('');
  readonly savingUrl = signal(false);
  readonly urlSavedNote = signal('');
  readonly sliderOffset = signal(0);
  readonly sliderMax = signal(260);
  readonly sliderScale = signal(1);
  readonly challenge = signal<OriginalChallenge | null>(null);
  readonly loading = signal(false);
  readonly submitting = signal(false);
  readonly error = signal('');
  readonly ready = computed(() => !!this.challenge() && !this.submitting() &&
    (this.isSlider() ? this.sliderOffset() > 0 : !!this.answer().trim()) &&
    !!(this.lookup().key || this.manualKey().trim()));
  readonly lookup = input.required<OriginalLookup>();
  readonly reason = input.required<string>();
  readonly canUpload = input(false);
  readonly upload = output<void>();
  readonly closed = output<void>();
  readonly copied = signal('');
  readonly embedded = signal(false);
  private readonly sanitizer = inject(DomSanitizer);
  readonly portal = computed(() => {
    const { url, sellerTaxCode } = this.lookup();
    if (!url || !/^[0-9]{10}(-[0-9]{3})?$/.test(sellerTaxCode)) return null;
    const host = sellerTaxCode + 'hd.easyinvoice.vn';
    if (![ 'http://' + host + '/', 'https://' + host + '/' ].includes(url)) return null;
    return this.sanitizer.bypassSecurityTrustResourceUrl('https://' + host + '/Search/Index');
  });

  togglePortal() {
    this.embedded.update(open => !open);
    const key = this.lookup().key;
    if (key && this.embedded()) this.copy(key);
  }

  guidance() {
    const provider = this.lookup().provider || '';
    if (/viettel/i.test(provider)) return 'Nhập mã bí mật bên bán gửi trên trang Viettel.';
    if (/VNPT|Thái Sơn|EasyInvoice/i.test(provider)) return 'Dán mã tra cứu và nhập các số trong ảnh trên trang của hãng.';
    return 'Hoàn tất xác minh trên trang của hãng.';
  }
  private readonly box = viewChild.required<ElementRef<HTMLDialogElement>>('box');

  constructor() {
    afterNextRender(() => {
      this.box().nativeElement.showModal();
      if (this.interactive()) this.refresh();
    });
  }

  onSliderBgLoad(event: Event) {
    const img = event.target as HTMLImageElement | null;
    if (!img || !img.naturalWidth) return;
    this.sliderScale.set(img.clientWidth / img.naturalWidth);
    this.sliderMax.set(Math.max(40, img.naturalWidth - 40));
  }

  refresh(message = '') {
    if (this.loading() || this.submitting()) return;
    this.loading.set(true);
    this.challenge.set(null);
    this.answer.set('');
    this.sliderOffset.set(0);
    this.error.set(message);
    this.api.originalCaptcha(this.taxCode(), this.invoiceId()).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: challenge => {
        this.challenge.set(challenge);
        this.loading.set(false);
        if (this.lookup().key || this.manualKey()) requestAnimationFrame(() => this.answerField()?.nativeElement.focus());
      },
      error: async err => {
        this.error.set([message, await httpErrorMessage(err, 'Không lấy được ảnh. Hãy đổi mã hoặc mở trang của hãng.')].join(' ').trim());
        this.loading.set(false);
      }
    });
  }

  imageFailed() {
    this.challenge.set(null);
    this.error.set('Không hiển thị được ảnh xác nhận. Hãy đổi mã.');
  }

  submit() {
    const current = this.challenge();
    if (!current || !this.ready()) return;
    this.submitting.set(true);
    this.error.set('');
    const tab = window.open('about:blank', '_blank');
    if (tab) {
      tab.document.title = `Hóa đơn gốc ${this.series() || this.taxCode()}-${this.number()}`;
      tab.document.body.innerHTML =
        `<div style="font-family:system-ui,-apple-system,sans-serif;display:flex;align-items:center;justify-content:center;height:90vh;color:#1e293b;flex-direction:column;gap:8px;">` +
        `<div style="font-size:16px;font-weight:600;">Đang tải hóa đơn gốc số ${this.number()}...</div>` +
        `<div style="font-size:13px;color:#64748b;">Tệp PDF sẽ hiển thị ngay tại đây và tự động lưu vào kho Google Drive.</div>` +
        `</div>`;
    }
    this.api.downloadVerifiedOriginal(
      this.taxCode(), this.invoiceId(), current.sessionId,
      this.isSlider() ? '' : this.answer().trim(),
      this.manualKey().trim(),
      this.isSlider() ? this.sliderOffset() : null)
      .subscribe({
        next: blob => {
          const pdfBlob = blob.type === 'application/pdf' ? blob : new Blob([blob], { type: 'application/pdf' });
          const blobUrl = URL.createObjectURL(pdfBlob);
          if (tab && !tab.closed) tab.location.href = blobUrl;
          else window.open(blobUrl, '_blank');
          setTimeout(() => URL.revokeObjectURL(blobUrl), 5 * 60 * 1000);
          this.downloaded.emit();
        },
        error: async err => {
          if (tab && !tab.closed) tab.close();
          const reason = await httpErrorMessage(err, 'Chưa tải được PDF. Thử lại hoặc mở trang của hãng.');
          this.submitting.set(false);
          if (this.destroyRef.destroyed) return;
          if (err.status === 422 || err.status === 400) this.refresh(reason);
          else { this.challenge.set(null); this.error.set(reason); }
        }
      });
  }

  fields() {
    const fields = [{ label: 'MST bên bán', value: this.lookup().sellerTaxCode }];
    return this.interactive() && !this.lookup().key ? fields : [...fields, { label: 'Mã tra cứu', value: this.lookup().key }];
  }

  /** Không viết thẳng trong mẫu: biểu thức trả về false khiến Angular chặn luôn cú bấm vào liên kết bên trong. */
  outside(event: Event) {
    if (!this.submitting() && event.target === this.box().nativeElement) this.box().nativeElement.close();
  }

  copy(value: string) {
    navigator.clipboard?.writeText(value).then(() => this.copied.set(value), () => { /* mã vẫn hiện để chép tay */ });
  }

  saveCustomUrl() {
    const sellerTaxCode = this.lookup().sellerTaxCode?.trim();
    const lookupUrl = this.customUrl().trim();
    if (!sellerTaxCode || !lookupUrl || this.savingUrl()) return;
    this.savingUrl.set(true);
    this.urlSavedNote.set('');
    this.api.saveOriginalSetting(this.taxCode(), { sellerTaxCode, provider: this.lookup().provider || null, lookupUrl })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.savingUrl.set(false);
          this.urlSavedNote.set('Đã lưu cấu hình link tra cứu cho MST này.');
          if (this.interactive()) this.refresh();
        },
        error: async err => {
          this.savingUrl.set(false);
          this.error.set(await httpErrorMessage(err, 'Không lưu được đường dẫn tra cứu.'));
        }
      });
  }
}
