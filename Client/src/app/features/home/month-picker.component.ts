import { Component, ElementRef, HostListener, inject, input, output, signal } from '@angular/core';

/** Chọn tháng và năm trong một lần bấm. */
@Component({
  selector: 'app-month-picker',
  standalone: true,
  template: `
    <button type="button" class="open" aria-haspopup="dialog" [attr.aria-expanded]="shown()" [attr.aria-label]="'Đổi tháng, đang xem tháng ' + month() + '/' + year()" (click)="toggle()">
      <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><rect x="3.500" y="5" width="17" height="15.500" rx="2.500"/><path d="M3.500 10h17M8 2.800v4M16 2.800v4"/></svg>
      <span>Tháng {{ month() }}/{{ year() }}</span>
      <svg class="caret" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.400" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="m6 9 6 6 6-6"/></svg>
    </button>
    @if (shown()) {
      <div class="pop" role="dialog" aria-label="Chọn tháng">
        <div class="years">
          <button type="button" aria-label="Năm trước" [disabled]="!has(-1)" (click)="shownYear.set(shownYear() - 1)">‹</button>
          <b aria-live="polite">Năm {{ shownYear() }}</b>
          <button type="button" aria-label="Năm sau" [disabled]="!has(1)" (click)="shownYear.set(shownYear() + 1)">›</button>
        </div>
        <div class="months">
          @for (m of months; track m) {
            <button type="button" [class.on]="m === month() && shownYear() === year()" [attr.aria-pressed]="m === month() && shownYear() === year()" (click)="choose(m)">Tháng {{ m }}</button>
          }
        </div>
      </div>
    }
  `,
  styles: `
    :host { position: relative; display: block; flex: none; }
    button { font: inherit; color: inherit; cursor: pointer; }
    button:focus-visible { outline: 3px solid var(--ui-line); outline-offset: 1px; }
    .open { display: flex; align-items: center; gap: 10px; min-height: 44px; padding: 0 14px; background: #fff; border: 1px solid var(--ui-border-strong); border-radius: 10px; font-size: 15px; font-weight: 600; white-space: nowrap; }
    .open:hover { border-color: var(--ui-primary); }
    .open svg { width: 20px; height: 20px; }
    .open .caret { width: 16px; height: 16px; margin-left: 10px; }
    .pop { position: absolute; z-index: 20; top: calc(100% + 6px); right: 0; width: 288px; box-sizing: border-box; padding: 12px; background: #fff; border: 1px solid var(--ui-border); border-radius: 14px; box-shadow: 0 16px 36px -10px rgba(15, 23, 42, .25); }
    .years { display: flex; align-items: center; justify-content: space-between; margin-bottom: 10px; font-size: 15px; }
    .years button { width: 36px; height: 36px; border: 1px solid var(--ui-border); border-radius: 8px; background: #fff; font-size: 18px; line-height: 1; }
    .years button:disabled { opacity: .4; cursor: not-allowed; }
    .months { display: grid; grid-template-columns: repeat(3, 1fr); gap: 6px; }
    .months button { min-height: 40px; border: 0; border-radius: 8px; background: none; font-size: 14px; }
    .months button:hover { background: var(--ui-soft); }
    .months button.on { background: var(--ui-primary); color: #fff; font-weight: 700; }
    @media (max-width: 560px) { .pop { right: auto; left: 0; } }
  `
})
export class MonthPickerComponent {
  readonly year = input.required<number>();
  readonly month = input.required<number>();
  readonly years = input.required<number[]>();
  readonly picked = output<{ year: number; month: number }>();
  readonly months = Array.from({ length: 12 }, (_, i) => i + 1);
  readonly shown = signal(false);
  readonly shownYear = signal(0);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  has(step: number): boolean { return this.years().includes(this.shownYear() + step); }
  toggle(): void { this.shownYear.set(this.year()); this.shown.update(x => !x); }
  choose(month: number): void { this.shown.set(false); this.picked.emit({ year: this.shownYear(), month }); }

  @HostListener('document:click', ['$event'])
  onDocumentClick(e: MouseEvent): void { if (this.shown() && !e.composedPath().includes(this.host.nativeElement)) this.shown.set(false); }
  @HostListener('document:keydown.escape')
  onEscape(): void { this.shown.set(false); }
}
