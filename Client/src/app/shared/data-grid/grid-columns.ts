type Value = string | number | null | undefined;
export type GridAlign = 'left' | 'right' | 'center';
export type GridTone = 'ok' | 'warn' | 'danger' | 'info' | 'neutral';
export interface GridPill { text: string; tone: GridTone; icon?: string; }
/** Nút thao tác luôn là icon; tên nút hiện khi rê chuột và được trình đọc màn hình đọc lên. */
export interface GridAction<T> {
  icon: string | ((row: T) => string);
  title: string | ((row: T) => string);
  run: (row: T) => void;
  hidden?: (row: T) => boolean;
  disabled?: (row: T) => boolean;
  /** Màu icon: ok là xác nhận (xanh), danger là xóa (đỏ). */
  tone?: 'ok' | 'danger';
}

export interface ColumnOptions<T> {
  key: string;
  label: string | (() => string);
  /** Bấm tiêu đề để sắp xếp. Mặc định bật, trừ cột nút bấm. */
  sortable?: boolean;
  align?: GridAlign;
  /** Quá bề rộng này thì cắt bằng dấu …, rê chuột thấy đủ chữ. */
  maxWidth?: number;
  /** Màn hẹp thì cột co dần từ maxWidth về số này, để các cột sau không bị đẩy ra ngoài. */
  minWidth?: number;
  /** Cho xuống dòng thay vì cắt. */
  wrap?: boolean;
  /** Lớp chữ, ghép được: strong, mono, muted, in, out. */
  look?: string;
  hidden?: () => boolean;
}

/** Cột gốc. Mọi loại cột kế thừa: tiêu đề, căn lề, ẩn hiện, cách sắp xếp. */
export abstract class GridColumn<T> {
  readonly key: string;
  readonly sortable: boolean;
  readonly align: GridAlign;
  readonly kind: 'text' | 'pill' | 'actions' = 'text';

  constructor(readonly options: ColumnOptions<T>) {
    this.key = options.key;
    this.sortable = options.sortable ?? true;
    this.align = options.align ?? 'left';
  }

  get label(): string { return typeof this.options.label === 'function' ? this.options.label() : this.options.label; }
  get visible(): boolean { return !this.options.hidden?.(); }

  /** Giá trị dùng để sắp xếp. */
  abstract value(row: T): Value;
  /** Chữ hiện trong ô. */
  text(row: T): string { return String(this.value(row) ?? '') || '—'; }

  /** Ô trống luôn xếp cuối, dù sắp tăng hay giảm. */
  compare(a: T, b: T, direction: 1 | -1): number {
    const x = this.value(a), y = this.value(b);
    const noX = x == null || x === '', noY = y == null || y === '';
    if (noX || noY) return Number(noX) - Number(noY);
    return direction * (typeof x === 'number' && typeof y === 'number' ? x - y
      : String(x).localeCompare(String(y), 'vi', { numeric: true, sensitivity: 'base' }));
  }
}

export class TextColumn<T> extends GridColumn<T> {
  constructor(options: ColumnOptions<T> & { value: (row: T) => Value; text?: (row: T) => string }) {
    super(options);
    this.read = options.value;
    this.show = options.text;
  }
  private readonly read: (row: T) => Value;
  private readonly show?: (row: T) => string;
  value(row: T): Value { return this.read(row); }
  override text(row: T): string { return this.show ? this.show(row) : super.text(row); }
}

/** Số và số tiền: căn phải, có dấu ngăn hàng nghìn. */
export class NumberColumn<T> extends TextColumn<T> {
  constructor(options: ColumnOptions<T> & { value: (row: T) => Value; text?: (row: T) => string }) {
    super({ align: 'right', ...options, text: options.text ?? (row => {
      const n = options.value(row);
      return n == null || n === '' ? '—' : typeof n === 'number' ? n.toLocaleString('vi-VN') : n;
    }) });
  }
}

export class DateColumn<T> extends TextColumn<T> {
  constructor(options: ColumnOptions<T> & { value: (row: T) => string | null | undefined; time?: boolean }) {
    super({ ...options, value: row => {
      const at = Date.parse(options.value(row) ?? '');
      return Number.isNaN(at) ? null : at;
    }, text: row => {
      const raw = options.value(row), d = new Date(raw ?? '');
      if (Number.isNaN(d.getTime())) return raw || '—';
      const two = (n: number) => String(n).padStart(2, '0');
      return `${two(d.getDate())}/${two(d.getMonth() + 1)}/${d.getFullYear()}` + (options.time ? ` ${two(d.getHours())}:${two(d.getMinutes())}` : '');
    } });
  }
}

/** Nhãn màu, ví dụ "Mới", "Đã đồng bộ". */
export class PillColumn<T> extends GridColumn<T> {
  override readonly kind = 'pill';
  constructor(options: ColumnOptions<T> & { pill: (row: T) => GridPill }) { super(options); this.pill = options.pill; }
  readonly pill: (row: T) => GridPill;
  value(row: T): string { return this.pill(row).text; }
}

/** Các nút icon ở cuối dòng: xem, in, tải, sửa, xóa. */
export class ActionColumn<T> extends GridColumn<T> {
  override readonly kind = 'actions';
  constructor(options: ColumnOptions<T> & { actions: GridAction<T>[] }) { super({ align: 'center', ...options, sortable: false }); this.actions = options.actions; }
  readonly actions: GridAction<T>[];
  value(): null { return null; }
  shown(row: T) {
    const read = (v: string | ((row: T) => string)) => typeof v === 'function' ? v(row) : v;
    return this.actions.filter(a => !a.hidden?.(row)).map(a => ({ icon: read(a.icon), title: read(a.title), tone: a.tone ?? '', disabled: !!a.disabled?.(row), run: () => a.run(row) }));
  }
}
