import { computed, signal } from '@angular/core';
import { GridColumn } from './grid-columns';

export interface GridSort { key: string; direction: 1 | -1; }

export interface GridOptions<T> {
  columns: GridColumn<T>[];
  /** Mã riêng của dòng, để bảng không vẽ lại những dòng không đổi. */
  id: (row: T, index: number) => unknown;
  /** Đơn vị ở thanh phân trang, ví dụ "hóa đơn". */
  unit: string | (() => string);
  empty: string | (() => string);
  pageSize?: number;
  /** Dòng làm mờ, ví dụ quy tắc đang tắt. */
  faded?: (row: T) => boolean;
}

/**
 * Bảng dữ liệu gốc. Tab nào dùng cũng có sẵn: cột STT, sắp xếp ba nhịp (tăng, giảm, bỏ), phân trang, số dòng mỗi trang, ẩn hiện cột.
 * Dữ liệu đã có đủ trong trình duyệt thì dùng LocalGrid, máy chủ trả từng trang thì dùng RemoteGrid.
 */
export abstract class DataGrid<T> {
  readonly sort = signal<GridSort | null>(null);
  constructor(readonly options: GridOptions<T>) {}

  abstract rows(): T[];
  abstract total(): number;
  abstract page(): number;
  abstract pageSize(): number;
  abstract goTo(page: number): void;
  abstract resize(size: number): void;
  protected abstract sorted(): void;

  get columns(): GridColumn<T>[] { return this.options.columns.filter(c => c.visible); }
  get unit(): string { return typeof this.options.unit === 'function' ? this.options.unit() : this.options.unit; }
  get empty(): string { return typeof this.options.empty === 'function' ? this.options.empty() : this.options.empty; }

  /** STT của dòng đầu trang đang xem. STT là vị trí trong bảng nên luôn 1, 2, 3… dù sắp xếp hay lọc thế nào. */
  get firstNumber(): number { return (this.page() - 1) * this.pageSize() + 1; }

  toggleSort(column: GridColumn<T>): void {
    if (!column.sortable) return;
    const now = this.sort();
    this.sort.set(now?.key !== column.key ? { key: column.key, direction: 1 } : now.direction === 1 ? { key: column.key, direction: -1 } : null);
    this.sorted();
  }

  direction(column: GridColumn<T>): 1 | -1 | 0 {
    const now = this.sort();
    return now?.key === column.key ? now.direction : 0;
  }

  protected arrange(rows: T[]): T[] {
    const now = this.sort();
    const column = now && this.options.columns.find(c => c.key === now.key);
    return column ? [...rows].sort((a, b) => column.compare(a, b, now.direction)) : rows;
  }
}

/** Trình duyệt đã có đủ dòng: sắp xếp và chia trang tại chỗ. */
export class LocalGrid<T> extends DataGrid<T> {
  private readonly wantedPage = signal(1);
  readonly pageSize = signal(20);
  private readonly all: () => T[];
  private readonly arranged = computed(() => this.arrange(this.all()));
  private readonly shown = computed(() => {
    const start = (this.page() - 1) * this.pageSize();
    return this.arranged().slice(start, start + this.pageSize());
  });

  constructor(options: GridOptions<T> & { rows: () => T[] }) {
    super(options);
    this.all = options.rows;
    if (options.pageSize) this.pageSize.set(options.pageSize);
  }

  rows(): T[] { return this.shown(); }
  total(): number { return this.all().length; }
  /** Lọc bớt dòng làm trang đang xem không còn thì về trang cuối còn dữ liệu. */
  page(): number { return Math.min(this.wantedPage(), Math.max(1, Math.ceil(this.total() / this.pageSize()))); }
  goTo(page: number): void { this.wantedPage.set(Math.max(1, page)); }
  resize(size: number): void { this.pageSize.set(size); this.reset(); }
  /** Gọi khi đổi bộ lọc hoặc đổi công ty. */
  reset(): void { this.wantedPage.set(1); }
  protected sorted(): void { this.reset(); }
}

export interface RemoteState { page: number; pageSize: number; }

/** Máy chủ trả từng trang: bảng chỉ báo cần trang nào, sắp theo cột nào. */
export class RemoteGrid<T> extends DataGrid<T> {
  private readonly arranged: () => T[];

  constructor(private readonly remote: GridOptions<T> & {
    rows: () => T[];
    total: () => number;
    state: () => RemoteState;
    load: (next: RemoteState & { sort: GridSort | null }) => void;
  }) {
    super(remote);
    // Máy chủ đã sắp theo cả tập dữ liệu, sắp lại trong trang để bảng đổi ngay khi bấm.
    this.arranged = computed(() => this.arrange(remote.rows()));
  }

  rows(): T[] { return this.arranged(); }
  total(): number { return this.remote.total(); }
  page(): number { return this.remote.state().page; }
  pageSize(): number { return this.remote.state().pageSize; }
  goTo(page: number): void { this.remote.load({ page: Math.max(1, page), pageSize: this.pageSize(), sort: this.sort() }); }
  resize(size: number): void { this.remote.load({ page: 1, pageSize: size, sort: this.sort() }); }
  protected sorted(): void { this.goTo(1); }
}
