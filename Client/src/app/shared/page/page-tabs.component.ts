import { Component, input, output } from '@angular/core';

/** Một tab trong trang. count là số nằm cạnh tên, alert là nhãn đỏ cần chú ý, ví dụ "3 chặn". */
export interface PageTab<K extends string = string> {
  key: K;
  label: string;
  count?: number | string;
  alert?: string;
}

/** Thanh tab ở đầu trang, bên phải là các nút của trang (đặt trong thẻ, dùng class thl-btn). */
@Component({
  standalone: true,
  selector: 'app-page-tabs',
  styles: [`
    :host { display: flex; align-items: center; justify-content: space-between; flex-wrap: wrap; gap: 10px; padding: 14px var(--page-x, 20px) 8px; }
    .tabs { display: flex; align-items: center; flex-wrap: wrap; gap: 4px; max-width: 100%; box-sizing: border-box; background: #fff; border: 1px solid var(--ui-border); border-radius: 8px; padding: 3px; }
    .tabs button { min-height: 30px; padding: 0 13px; border-radius: 8px; border: 0; background: transparent; color: var(--ui-sub); font: inherit; font-size: 13px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; gap: 6px; transition: background .14s, color .14s; }
    .tabs button:hover { color: var(--ui-ink); background: var(--ui-surface-2); }
    .tabs button.active { background: var(--ui-soft); color: var(--ui-primary); font-weight: 700; }
    .count, .alert { padding: 1px 6px; border-radius: 999px; font-size: 12px; font-weight: 700; white-space: nowrap; }
    .count { background: var(--ui-surface-2); color: var(--ui-sub); }
    .active .count { background: #fff; color: var(--ui-primary); }
    .alert { background: var(--ui-danger-chip); color: var(--ui-danger); }
    .actions { display: flex; align-items: center; justify-content: flex-end; flex-wrap: wrap; gap: 8px; margin-left: auto; }
    .actions:empty { display: none; }
    @media (max-width: 720px) { :host { padding-left: var(--page-x, 12px); padding-right: var(--page-x, 12px); } .actions { justify-content: flex-start; margin-left: 0; } }
  `],
  template: `
    <div class="tabs">
      @for (t of tabs(); track t.key) {
        <button type="button" [class.active]="t.key === active()" [attr.aria-current]="t.key === active() ? 'true' : null" (click)="pick.emit(t.key)">
          {{ t.label }}
          @if (t.count != null) { <span class="count">{{ t.count }}</span> }
          @if (t.alert) { <span class="alert">{{ t.alert }}</span> }
        </button>
      }
    </div>
    <div class="actions"><ng-content /></div>
  `
})
export class PageTabsComponent<K extends string> {
  readonly tabs = input.required<readonly PageTab<K>[]>();
  readonly active = input.required<K>();
  readonly pick = output<K>();
}
