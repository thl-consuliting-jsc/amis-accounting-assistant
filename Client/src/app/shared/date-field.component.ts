import { Component, ElementRef, booleanAttribute, forwardRef, input, signal, viewChild } from '@angular/core';
import { ControlValueAccessor, NG_VALUE_ACCESSOR } from '@angular/forms';

const two = (n: number) => String(n).padStart(2, '0');

/** "2026-11-29" thành "29/11/2026". */
export function dateText(iso: string): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(iso);
  return m ? `${m[3]}/${m[2]}/${m[1]}` : '';
}

/**
 * Đọc ngày người dùng gõ, luôn theo thứ tự ngày, tháng, năm: 29/11/2026, 29-11-26, 29.11.2026, 29112026, 291126.
 * Bỏ năm thì lấy năm nay. Dán 2026-11-29 cũng được. Không phải ngày có thật thì trả về null.
 */
export function readDate(text: string, thisYear = new Date().getFullYear()): string | null {
  const t = text.trim();
  const iso = /^(\d{4})-(\d{1,2})-(\d{1,2})$/.exec(t);
  const m = iso ? [t, iso[3], iso[2], iso[1]]
    : /^(\d{1,2})[/.\-\s](\d{1,2})(?:[/.\-\s](\d{4}|\d{2}))?$/.exec(t) ?? /^(\d{2})(\d{2})(\d{4}|\d{2})?$/.exec(t);
  if (!m) return null;
  const day = Number(m[1]), month = Number(m[2]), year = !m[3] ? thisYear : m[3].length === 2 ? 2000 + Number(m[3]) : Number(m[3]);
  const d = new Date(year, month - 1, day);
  return year >= 1900 && year <= 2100 && d.getMonth() === month - 1 && d.getDate() === day ? `${year}-${two(month)}-${two(day)}` : null;
}

/**
 * Ô ngày chung của mọi trang: gõ thẳng ngày hoặc bấm biểu tượng lịch để chọn. Giá trị trao đổi là "yyyy-MM-dd" như ô ngày của trình duyệt.
 * Ngày gõ sai thì viền đỏ, rời ô thì trở về ngày đang dùng, nên ngày nhìn thấy luôn là ngày web sẽ chạy.
 */
@Component({
  standalone: true,
  selector: 'app-date-field',
  providers: [{ provide: NG_VALUE_ACCESSOR, useExisting: forwardRef(() => DateFieldComponent), multi: true }],
  styles: [`
    :host { display: block; min-width: 0; }
    .box { position: relative; display: flex; align-items: center; height: 33px; box-sizing: border-box; background: #fff; border: 1px solid var(--ui-border-strong); border-radius: 8px; }
    .box:focus-within { border-color: var(--ui-primary); outline: 2px solid var(--ui-primary); outline-offset: 1px; }
    .box.bad { border-color: var(--ui-danger); outline-color: var(--ui-danger); }
    .box.bad .typed { color: var(--ui-danger); }
    .typed { flex: 1; min-width: 0; width: 100%; height: 100%; box-sizing: border-box; padding: 0 0 0 10px; border: 0; border-radius: 8px; background: transparent; color: var(--ui-ink); font: inherit; font-size: 13px; font-weight: 500; font-variant-numeric: tabular-nums; }
    /* Viền khi đang gõ nằm ở cả khung, không chỉ quanh chữ. */
    .box .typed:focus-visible { outline: none !important; }
    .typed:disabled { cursor: not-allowed; opacity: .6; }
    .open { flex: 0 0 32px; height: 100%; padding: 0; border: 0; background: transparent; color: var(--ui-muted); font-size: 13px; cursor: pointer; }
    .open:hover:not(:disabled) { color: var(--ui-primary); }
    /* Ô của trình duyệt chỉ dùng để mở bảng lịch, không nhận chuột hay phím. */
    .native { position: absolute; left: 0; bottom: 0; width: 100%; height: 1px; padding: 0; border: 0; opacity: 0; pointer-events: none; }
  `],
  template: `
    <span class="box" [class.bad]="bad() || invalid()">
      <input #typed class="typed" type="text" inputmode="numeric" autocomplete="off" placeholder="dd/mm/yyyy" maxlength="10"
        [value]="text()" [disabled]="off()" [attr.aria-invalid]="bad() || invalid() || null" [attr.aria-describedby]="describedBy() || null"
        [title]="bad() ? 'Ngày chưa đúng. Gõ theo ngày/tháng/năm, ví dụ 29/11/2026.' : ''"
        (focus)="fresh = true" (click)="pickAll()" (input)="typing($any($event))" (blur)="leave()"
        (keydown.enter)="settle()" (keydown.alt.arrowdown)="openCalendar(); $event.preventDefault()" />
      <button type="button" class="open" tabindex="-1" aria-hidden="true" title="Chọn trên lịch" [disabled]="off()" (click)="openCalendar(); $event.preventDefault()"><i class="fa-regular fa-calendar"></i></button>
      <input #native class="native" type="date" tabindex="-1" aria-hidden="true" [value]="iso()" [disabled]="off()" (change)="picked($any($event.target).value)" />
    </span>
  `
})
export class DateFieldComponent implements ControlValueAccessor {
  /** Ô bắt buộc có ngày: xóa trắng rồi rời ô thì ngày cũ trở lại. */
  readonly needed = input(false, { transform: booleanAttribute });
  readonly invalid = input(false);
  readonly describedBy = input<string | null>(null);

  readonly iso = signal('');
  readonly text = signal('');
  readonly bad = signal(false);
  readonly off = signal(false);
  protected fresh = false;
  private readonly field = viewChild.required<ElementRef<HTMLInputElement>>('typed');
  private readonly native = viewChild.required<ElementRef<HTMLInputElement>>('native');
  private changed: (iso: string) => void = () => {};
  private touched: () => void = () => {};

  writeValue(value: string | null): void {
    const iso = (value ?? '').slice(0, 10);
    // Trang ghi lại đúng ngày vừa gõ thì giữ nguyên ô, để con trỏ không nhảy.
    if (iso !== this.iso() || !this.text()) this.show(iso);
  }
  registerOnChange(fn: (iso: string) => void): void { this.changed = fn; }
  registerOnTouched(fn: () => void): void { this.touched = fn; }
  setDisabledState(off: boolean): void { this.off.set(off); }

  /** Lần bấm đầu tiên bôi đen cả ngày để gõ đè luôn, bấm thêm lần nữa thì sửa từng số. */
  protected pickAll(): void {
    const e = this.field().nativeElement;
    if (this.fresh && e.selectionStart === e.selectionEnd) e.select();
    this.fresh = false;
  }

  protected typing(event: InputEvent): void {
    const e = this.field().nativeElement;
    // Gõ liền 29112026 thì tự thêm dấu gạch.
    // Người quen gõ dấu gạch thì không bị thành hai dấu.
    if (/\/[/.\-\s]$/.test(e.value)) e.value = e.value.slice(0, -1);
    else if (event.inputType === 'insertText' && e.selectionStart === e.value.length && /^(\d{2}|\d{1,2}\/\d{2})$/.test(e.value)) e.value += '/';
    this.text.set(e.value);
    // Đủ ngày, tháng và năm 4 số mới dùng ngay; gõ tắt thì đợi rời ô hoặc nhấn Enter.
    const whole = /\d{4}$|^\d{4}-/.test(e.value) && e.value.length >= 8;
    const iso = whole ? readDate(e.value) : null;
    this.bad.set(whole && !iso);
    if (iso) this.use(iso);
  }

  /** Nhấn Enter: nhận ngày gõ tắt, ngày sai thì báo đỏ để sửa. */
  protected settle(): void {
    const text = this.text().trim(), iso = readDate(text);
    if (iso) { this.use(iso); this.show(iso); }
    else if (text || this.needed()) this.bad.set(true);
    else this.use('');
  }

  protected leave(): void {
    this.settle();
    this.show(this.iso());
    this.touched();
  }

  protected openCalendar(): void {
    try { this.native().nativeElement.showPicker(); } catch { this.field().nativeElement.focus(); }
  }

  protected picked(iso: string): void {
    if (iso || !this.needed()) this.use(iso);
    this.show(this.iso());
  }

  private use(iso: string): void {
    if (iso === this.iso()) return;
    this.iso.set(iso);
    this.changed(iso);
  }

  private show(iso: string): void {
    this.iso.set(iso);
    this.text.set(dateText(iso));
    this.bad.set(false);
    // Ô có thể đang giữ chữ gõ dở trong khi text() không đổi.
    const e = this.field().nativeElement;
    if (e.value !== this.text()) e.value = this.text();
    const n = this.native().nativeElement;
    if (n.value !== iso) n.value = iso;
  }
}
