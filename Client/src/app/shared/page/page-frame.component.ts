import { Component, input, output } from '@angular/core';
import { PageTab, PageTabsComponent } from './page-tabs.component';
import { PageStat, StatStripComponent } from './stat-strip.component';

/**
 * Khung chung của mọi trang: thanh tab và nút, các ô số liệu, rồi tới nội dung.
 * Trang mới chỉ khai báo tabs và stats, phần trình bày đã có sẵn:
 *
 * <app-page-frame name="Bảng lương" [tabs]="tabs()" [active]="tab()" (pick)="tab.set($event)" [stats]="stats()">
 *   <ng-container pageActions> <button class="thl-btn primary">Tải lên</button> </ng-container>
 *   ...nội dung của tab đang mở...
 * </app-page-frame>
 */
@Component({
  standalone: true,
  selector: 'app-page-frame',
  imports: [PageTabsComponent, StatStripComponent],
  host: { role: 'region', '[attr.aria-label]': 'name()' },
  styles: [`
    :host { display: block; color: var(--ui-ink); }
    .body { display: flex; flex-direction: column; gap: 14px; min-width: 0; padding: 10px var(--page-x, 20px) 14px; }
    @media (max-width: 720px) { .body { padding-left: var(--page-x, 12px); padding-right: var(--page-x, 12px); } }
  `],
  template: `
    <app-page-tabs [tabs]="tabs()" [active]="active()" (pick)="pick.emit($event)"><ng-content select="[pageActions]" /></app-page-tabs>
    @if (stats().length) { <app-stat-strip [stats]="stats()" /> }
    <div class="body"><ng-content /></div>
  `
})
export class PageFrameComponent<K extends string> {
  /** Tên trang, trình đọc màn hình đọc lên khi vào trang. */
  readonly name = input.required<string>();
  readonly tabs = input.required<readonly PageTab<K>[]>();
  readonly active = input.required<K>();
  readonly stats = input<readonly PageStat[]>([]);
  readonly pick = output<K>();
}
