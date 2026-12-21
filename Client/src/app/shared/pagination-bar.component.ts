import { CommonModule } from '@angular/common';
import { Component, computed, input, output } from '@angular/core';
import { FormsModule } from '@angular/forms';

@Component({
  standalone: true,
  selector: 'app-pagination-bar',
  imports: [CommonModule, FormsModule],
  styles: [`
    .pg-bar { display: flex; align-items: center; justify-content: flex-end; flex-wrap: wrap; gap: 8px; padding: 12px 160px 18px 4px; font-size: 12.5px; color: #475569; }
    .pg-info { margin-right: auto; }
    .pg-select { width: auto; min-width: 96px; height: 30px; padding: 0 8px; border-radius: 7px; border: 1px solid #cbd5e1; background: #fff; color: #0f172a; font-size: 12.5px; }
    .pg-btn { min-width: 30px; height: 30px; padding: 0 8px; border-radius: 7px; border: 1px solid #cbd5e1; background: #fff; color: #334155; font-size: 12.5px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; justify-content: center; }
    .pg-btn:hover:not(:disabled):not(.active) { background: #f1f5f9; }
    .pg-btn.active { background: #0f766e; border-color: #0f766e; color: #fff; }
    .pg-btn:disabled { opacity: .45; cursor: not-allowed; }
    @media (max-width: 640px) { .pg-bar { padding: 12px 4px 18px; } }
  `],
  template: `
    @if (total() > 0) {
      <footer class="pg-bar">
        <span class="pg-info">Hiển thị {{ startIndex() }} – {{ endIndex() }} / {{ total() }} {{ unit() }}</span>
        <select class="pg-select" [ngModel]="pageSize()" (ngModelChange)="pageSizeChange.emit(+$event)">
          @for (sz of sizes; track sz) {
            <option [ngValue]="sz">{{ sz }} / trang</option>
          }
        </select>
        <button type="button" class="pg-btn" [disabled]="safePage() <= 1" (click)="pageChange.emit(safePage() - 1)" aria-label="Trang trước">
          <i class="fa-solid fa-chevron-left" aria-hidden="true"></i>
        </button>
        @for (p of pages(); track p) {
          <button type="button" class="pg-btn" [class.active]="p === safePage()" (click)="pageChange.emit(p)">{{ p }}</button>
        }
        <button type="button" class="pg-btn" [disabled]="safePage() >= totalPages()" (click)="pageChange.emit(safePage() + 1)" aria-label="Trang sau">
          <i class="fa-solid fa-chevron-right" aria-hidden="true"></i>
        </button>
      </footer>
    }
  `
})
export class PaginationBarComponent {
  readonly total = input.required<number>();
  readonly page = input.required<number>();
  readonly pageSize = input<number>(20);
  readonly unit = input<string>('bản ghi');

  readonly pageChange = output<number>();
  readonly pageSizeChange = output<number>();

  readonly sizes = [10, 20, 50, 100];

  readonly totalPages = computed(() => Math.max(1, Math.ceil(this.total() / Math.max(1, this.pageSize()))));
  readonly safePage = computed(() => Math.min(this.totalPages(), Math.max(1, this.page())));
  readonly startIndex = computed(() => this.total() === 0 ? 0 : (this.safePage() - 1) * this.pageSize() + 1);
  readonly endIndex = computed(() => Math.min(this.total(), this.safePage() * this.pageSize()));

  readonly pages = computed(() => {
    const tp = this.totalPages();
    const cur = this.safePage();
    const start = Math.max(1, cur - 2);
    const end = Math.min(tp, start + 4);
    const adjustedStart = Math.max(1, end - 4);
    const arr: number[] = [];
    for (let i = adjustedStart; i <= end; i++) arr.push(i);
    return arr;
  });
}
