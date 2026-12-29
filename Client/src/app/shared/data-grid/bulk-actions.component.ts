import { Component, input } from '@angular/core';
import { DataGrid } from './data-grid';

/** Các nút làm một lần cho mọi dòng đã tích. Đặt ở cuối hàng tìm kiếm của trang, cùng `grid` với bảng bên dưới. */
@Component({
  selector: 'app-bulk-actions',
  standalone: true,
  template: `
    @if (grid().bulk.length) {
      @let n = grid().picked.length;
      <div role="group" aria-label="Thao tác hàng loạt">
        @for (a of grid().bulk; track a.label) {
          <button type="button" class="thl-btn" [title]="a.title ?? a.label" [attr.aria-label]="a.title ?? a.label" [disabled]="!n || a.disabled?.()" (click)="a.run(grid().picked)">
            <i [class]="a.icon" aria-hidden="true"></i> {{ a.label }}@if (n) { ({{ n }}) }
          </button>
        }
        @if (n) { <button type="button" class="thl-btn clear" title="Bỏ chọn" aria-label="Bỏ chọn" (click)="grid().clearPicked()"><i class="fa-solid fa-xmark" aria-hidden="true"></i></button> }
        <span class="count" aria-live="polite">@if (n) { Đã chọn {{ n }} {{ grid().unit }} }</span>
      </div>
    }
  `,
  styles: `
    :host { display: contents; }
    div { position: relative; display: flex; gap: 8px; align-self: flex-end; }
    button { white-space: nowrap; }
    .clear { padding: 0 9px; color: var(--ui-muted); }
    /* Chỉ để trình đọc màn hình đọc lên. */
    .count { position: absolute; width: 1px; height: 1px; overflow: hidden; clip-path: inset(50%); white-space: nowrap; }
  `
})
export class BulkActionsComponent {
  readonly grid = input.required<DataGrid<any>>();
}
