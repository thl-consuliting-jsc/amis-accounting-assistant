import { NgTemplateOutlet } from '@angular/common';
import { Component, Directive, TemplateRef, booleanAttribute, computed, contentChildren, inject, input } from '@angular/core';
import { PaginationBarComponent } from '../pagination-bar.component';
import { DataGrid } from './data-grid';
import { ActionColumn, GridColumn, PillColumn } from './grid-columns';

/** Ô tự vẽ: <ng-template gridCell="mã cột" let-row>…</ng-template>. Các tính năng khác của bảng vẫn giữ nguyên. */
@Directive({ selector: 'ng-template[gridCell]', standalone: true })
export class GridCellDirective {
  readonly gridCell = input.required<string>();
  readonly template = inject<TemplateRef<{ $implicit: any }>>(TemplateRef);
}

@Component({
  selector: 'app-data-grid',
  standalone: true,
  imports: [NgTemplateOutlet, PaginationBarComponent],
  template: `
    @if (grid().bulk.length) {
      @let n = grid().picked.length;
      <div class="bulk" [class.flat]="flat()" [class.on]="n" role="group" aria-label="Thao tác hàng loạt">
        <span class="count" aria-live="polite">@if (n) { Đã chọn <b>{{ n }}</b> {{ grid().unit }} } @else { Tích chọn {{ grid().unit }} để thao tác hàng loạt }</span>
        @for (a of grid().bulk; track a.label) {
          <button type="button" [disabled]="!n || a.disabled?.()" (click)="a.run(grid().picked)"><i [class]="a.icon" aria-hidden="true"></i> {{ a.label }}</button>
        }
        @if (n) { <button type="button" class="clear" (click)="grid().clearPicked()">Bỏ chọn</button> }
      </div>
    }
    <div class="frame" [class.flat]="flat()" [style.max-height]="maxHeight() || null">
      <table>
        <thead>
          <tr>
            @if (grid().bulk.length) {
              <th class="pick"><label><input type="checkbox" aria-label="Chọn tất cả dòng của trang này" [disabled]="loading() || refreshing() || !grid().rows().length"
                [checked]="grid().pagePicked === 'all'" [indeterminate]="grid().pagePicked === 'some'" (change)="grid().pickPage($any($event.target).checked)"></label></th>
            }
            <th class="stt">STT</th>
            @for (c of grid().columns; track c.key) {
              <th [class]="c.align" [class.pin]="actions(c)" [attr.aria-sort]="!c.sortable ? null : grid().direction(c) === 1 ? 'ascending' : grid().direction(c) === -1 ? 'descending' : 'none'">
                @if (c.sortable) {
                  <button type="button" [class.on]="grid().direction(c)" (click)="grid().toggleSort(c)">{{ c.label }}
                    <svg viewBox="0 0 10 14" aria-hidden="true"><path [class.dim]="grid().direction(c) === -1" d="M5 1 9 6H1Z"/><path [class.dim]="grid().direction(c) === 1" d="M5 13 1 8h8Z"/></svg>
                  </button>
                } @else { {{ c.label }} }
              </th>
            }
          </tr>
        </thead>
        <tbody [class.stale]="refreshing()">
          @for (row of loading() ? [] : grid().rows(); track grid().options.id(row, $index)) {
            <tr [class.faded]="grid().options.faded?.(row)" [class.picked]="grid().bulk.length && grid().isPicked(row, $index)">
              @if (grid().bulk.length) {
                <td class="pick"><label><input type="checkbox" [attr.aria-label]="'Chọn dòng ' + (grid().firstNumber + $index)"
                  [disabled]="refreshing()" [checked]="grid().isPicked(row, $index)" (change)="grid().pick(row, $index, $any($event.target).checked)"></label></td>
              }
              <td class="stt">{{ grid().firstNumber + $index }}</td>
              @for (c of grid().columns; track c.key) {
                <td class="{{ c.align }} {{ c.options.look ?? '' }}" [class.pin]="actions(c)" [class.wrap]="c.options.wrap" [class.cut]="c.options.maxWidth && !c.options.wrap"
                    [style.max-width]="limit(c)" [title]="c.options.maxWidth && !c.options.wrap ? c.text(row) : ''">
                  @if (cells().get(c.key); as cell) {
                    <ng-container *ngTemplateOutlet="cell; context: { $implicit: row }" />
                  } @else if (pill(c); as p) {
                    @let v = p.pill(row);
                    <span class="pill {{ v.tone }}">@if (v.icon) { <i class="fa-solid {{ v.icon }}" aria-hidden="true"></i> }{{ v.text }}</span>
                  } @else if (actions(c); as a) {
                    <span class="acts">
                      @for (x of a.shown(row); track $index) {
                        <button type="button" [class]="x.tone" [disabled]="x.disabled" [title]="x.title" [attr.aria-label]="x.title" (click)="x.run()"><i class="{{ x.icon }}" aria-hidden="true"></i></button>
                      }
                    </span>
                  } @else { {{ c.text(row) }} }
                </td>
              }
            </tr>
          } @empty {
            <tr><td class="empty" [attr.colspan]="grid().columns.length + (grid().bulk.length ? 2 : 1)">{{ loading() ? 'Đang tải dữ liệu…' : grid().empty }}</td></tr>
          }
        </tbody>
      </table>
    </div>
    <app-pagination-bar [class.inset]="flat()" [total]="loading() ? 0 : grid().total()" [page]="grid().page()" [pageSize]="grid().pageSize()" [unit]="grid().unit"
      (pageChange)="grid().goTo($event)" (pageSizeChange)="grid().resize($event)" />
  `,
  styles: `
    :host { display: block; min-width: 0; container-type: inline-size; }
    .frame { overflow: auto; background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; box-shadow: 0 1px 2px rgba(15, 23, 42, .04); }
    .frame.flat { border-width: 1px 0; border-radius: 0; box-shadow: none; }
    .inset { display: block; padding-left: 12px; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; color: var(--ui-body); }
    th, td { padding: 9px 8px; border-bottom: 1px solid var(--ui-surface-2); text-align: left; vertical-align: middle; white-space: nowrap; }
    th { position: sticky; top: 0; z-index: 1; padding: 12px 8px; background: var(--ui-surface); color: var(--ui-body); font-size: 12px; font-weight: 700; border-bottom-color: var(--ui-border); }
    tbody tr:last-child td { border-bottom: 0; }
    tbody tr:hover td { background: var(--ui-softer); }
    tbody tr.picked td { background: var(--ui-soft) !important; }
    .pick { width: 1%; padding: 0; }
    .pick label { display: flex; align-items: center; justify-content: center; width: 38px; min-height: 36px; padding-left: 6px; cursor: pointer; }
    .pick input { width: 16px; height: 16px; margin: 0; accent-color: var(--ui-primary); cursor: pointer; }
    .pick + .stt { padding-left: 4px; }
    .bulk { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; min-height: 32px; margin-bottom: 8px; font-size: 13px; color: var(--ui-muted); }
    .bulk.flat { margin: 0; padding: 8px 12px; }
    .bulk .count { margin-right: 4px; }
    .bulk.on .count, .bulk b { color: var(--ui-primary-dark); font-weight: 700; }
    .bulk button { display: inline-flex; align-items: center; gap: 6px; min-height: 32px; padding: 0 12px; border: 1px solid var(--ui-border-strong); border-radius: 8px; background: #fff; color: var(--ui-body); font: inherit; font-weight: 600; cursor: pointer; }
    .bulk button:disabled { opacity: .5; cursor: not-allowed; }
    .bulk button:hover:not(:disabled) { background: var(--ui-soft); border-color: var(--ui-line); color: var(--ui-primary-dark); }
    .bulk button.clear { border-color: transparent; background: none; color: var(--ui-muted); }
    .right { text-align: right; font-variant-numeric: tabular-nums; }
    .center { text-align: center; }
    .stt { width: 1%; padding-left: 12px; text-align: center; font-variant-numeric: tabular-nums; }
    td.stt { color: var(--ui-muted); }
    th button { display: inline-flex; align-items: center; gap: 6px; padding: 0; border: 0; background: none; font: inherit; color: inherit; cursor: pointer; }
    th svg { flex: none; width: 8px; height: 12px; fill: var(--ui-muted); opacity: .55; }
    th button:hover, th button.on { color: var(--ui-primary-dark); }
    th button.on svg { fill: var(--ui-primary-dark); opacity: 1; }
    th .on .dim { opacity: .25; }
    button:focus-visible { outline: 2px solid var(--ui-primary-dark); outline-offset: 2px; border-radius: 4px; }
    @container (min-width: 700px) { td.pin { position: sticky; right: 0; background: #fff; } th.pin { right: 0; z-index: 2; } }
    td.cut { overflow: hidden; text-overflow: ellipsis; }
    td.wrap { min-width: 160px; white-space: normal; overflow-wrap: anywhere; line-height: 1.4; }
    .strong { font-weight: 700; color: var(--ui-ink); }
    .mono { font-family: ui-monospace, Consolas, monospace; font-size: 12px; }
    .muted { color: var(--ui-muted); }
    .in { color: var(--ui-ok); font-weight: 600; }
    .out { color: var(--ui-danger); font-weight: 600; }
    .stale { opacity: .6; }
    .faded { opacity: .55; }
    .empty { padding: 32px 20px; text-align: center; color: var(--ui-muted); white-space: normal; }
    .pill { display: inline-flex; align-items: center; gap: 6px; padding: 3px 9px; border-radius: 999px; font-size: 12px; font-weight: 700; background: var(--ui-surface-2); color: var(--ui-body); }
    .pill.ok { background: var(--ui-ok-chip); color: var(--ui-ok); }
    .pill.warn { background: var(--ui-warn-chip); color: var(--ui-warn); }
    .pill.danger { background: var(--ui-danger-chip); color: var(--ui-danger); }
    .pill.info { background: var(--ui-info-chip); color: var(--ui-info); }
    .acts { display: inline-flex; gap: 6px; vertical-align: middle; }
    .acts button { display: inline-flex; align-items: center; justify-content: center; width: 30px; min-height: 30px; padding: 0; border: 1px solid var(--ui-border-strong); border-radius: 8px; background: #fff; color: var(--ui-body); font: inherit; cursor: pointer; }
    .acts button.danger { color: var(--ui-danger); }
    .acts button.ok { color: var(--ui-ok); }
    .acts button:disabled { opacity: .45; cursor: not-allowed; }
    .acts button:hover:not(:disabled, .danger) { background: var(--ui-soft); border-color: var(--ui-line); color: var(--ui-primary-dark); }
    .acts button.danger:hover:not(:disabled) { background: var(--ui-danger-soft); border-color: var(--ui-danger-line); }
  `
})
export class DataGridComponent {
  readonly grid = input.required<DataGrid<any>>();
  readonly loading = input(false, { transform: booleanAttribute });
  /** Đang lấy trang khác mà dòng cũ còn hiện: làm mờ và khóa ô tích, để không tích nhầm dòng của trang trước. */
  readonly refreshing = input(false, { transform: booleanAttribute });
  /** Bảng nằm trong một thẻ có sẵn viền. */
  readonly flat = input(false, { transform: booleanAttribute });
  /** Đặt chiều cao thì thân bảng cuộn, dòng tiêu đề đứng yên. */
  readonly maxHeight = input('');
  private readonly templates = contentChildren(GridCellDirective);
  readonly cells = computed(() => new Map(this.templates().map(t => [t.gridCell(), t.template])));

  limit({ options: { maxWidth, minWidth } }: GridColumn<any>): string | null {
    if (!maxWidth) return null;
    return minWidth ? `clamp(${minWidth}px, calc(45cqw - 370px), ${maxWidth}px)` : maxWidth + 'px';
  }
  pill(c: GridColumn<any>): PillColumn<any> | null { return c instanceof PillColumn ? c : null; }
  actions(c: GridColumn<any>): ActionColumn<any> | null { return c instanceof ActionColumn ? c : null; }
}
