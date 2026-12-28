import { Location } from '@angular/common';
import { DestroyRef, Injectable, effect, inject, signal, untracked } from '@angular/core';

/** Tên màn hình trên địa chỉ. Địa chỉ chỉ ghi màn, tab, kỳ; không ghi MST hay số liệu. */
const SLUGS: Record<string, string> = {
  HOME: 'tong-quan', INVOICES: 'hoa-don', SUPPLIERS: 'nha-cung-cap', TAX: 'to-khai', BANK: 'sao-ke', STEP3: 'bang-luong',
  STEP4: 'hop-dong', STEP5: 'phan-loai', MASTER_A: 'du-lieu-nen', SCHEDULES: 'lich-dong-bo', HISTORY: 'lich-su-dong-bo',
  OVERVIEW: 'tong-hop', DRIVE: 'kho-drive', IAM: 'quan-tri'
};
const SCREENS = Object.fromEntries(Object.entries(SLUGS).map(([screen, slug]) => [slug, screen]));
// Kết quả liên kết Google Drive do máy chủ gắn vào, giữ tới khi người dùng sang bước khác.
const KEPT = ['drive', 'drive_detail'];
const DATES_MS = 2000;

export type ScreenValues = Record<string, string>;
export interface ScreenEntry { index: number; screen: string; company: string; values: ScreenValues; }
interface Binding { accepts: (screen: string) => boolean; write: (values: ScreenValues, screen: string) => void; }

/**
 * Mỗi lần người dùng chuyển màn, tab hoặc kỳ là một bước trong lịch sử trình duyệt, để nút Back, Tiến và F5 dùng được.
 * Công ty đang mở nằm trong trạng thái của tab trình duyệt (history.state), không lên địa chỉ.
 */
@Injectable({ providedIn: 'root' })
export class ScreenHistory {
  private readonly location = inject(Location);
  readonly screen = signal('');
  private company = '';
  private values: ScreenValues = {};
  private index = 0;
  private kept: ScreenValues = {};
  /** Chỉ thao tác của người dùng mới thêm bước mới. Web tự đổi (tải xong, tự chọn tháng) thì sửa bước đang đứng. */
  private acted = false;
  private pushedAt = 0;
  private returning = false;
  private readonly bindings = new Set<Binding>();

  constructor() {
    for (const type of ['pointerdown', 'click', 'keydown', 'change']) {
      document.addEventListener(type, () => { this.acted = true; }, { capture: true, passive: true });
    }
  }

  /** Đọc địa chỉ lúc mở trang hoặc F5. */
  start(): ScreenEntry {
    const entry = this.read();
    const query = new URLSearchParams(location.search);
    this.accept(entry);
    this.kept = Object.fromEntries(KEPT.filter(k => query.has(k)).map(k => [k, query.get(k)!]));
    return entry;
  }

  read(): ScreenEntry {
    const query = new URLSearchParams(location.search);
    const values: ScreenValues = {};
    query.forEach((value, key) => { if (key !== 'man' && !KEPT.includes(key) && /^[\w-]{1,20}$/.test(value)) values[key] = value; });
    const saved = history.state?.thl;
    return { index: saved?.index ?? 0, company: saved?.company ?? '', screen: SCREENS[query.get('man') ?? ''] ?? '', values };
  }

  /** Tab, kỳ đã ghi cho màn này. Rỗng nếu vừa mở mới từ thanh bên. */
  initial(screen: string): ScreenValues {
    return screen === untracked(this.screen) ? { ...this.values } : {};
  }

  onMove(handler: (entry: ScreenEntry) => void): () => void {
    const sub = this.location.subscribe(() => {
      if (location.pathname !== '/') return;
      if (this.returning) { this.returning = false; return; }
      handler(this.read());
    });
    return () => sub.unsubscribe();
  }

  isCurrent(entry: ScreenEntry): boolean {
    return entry.index === this.index;
  }

  /** Đã được phép rời màn: nhận bước vừa Back/Tiến tới làm bước hiện tại. */
  accept(entry: ScreenEntry): void {
    this.index = entry.index;
    this.company = entry.company;
    this.values = { ...entry.values };
    this.kept = {};
    this.acted = false;
    this.screen.set(entry.screen);
  }

  /** Người dùng chọn ở lại: đưa địa chỉ về đúng màn đang hiện. */
  stay(): void {
    const delta = this.index - (history.state?.thl?.index ?? this.index);
    if (!delta) return;
    this.returning = true;
    history.go(delta);
  }

  /** Màn còn đang mở thì tự đổi tab, kỳ theo bước vừa nhận. */
  restore(): void {
    const screen = this.screen();
    for (const b of [...this.bindings]) if (b.accepts(screen)) b.write({ ...this.values }, screen);
  }

  open(screen: string, company: string): void {
    if (screen === untracked(this.screen) && company === this.company) return;
    const first = !untracked(this.screen) || !this.company;
    if (!first || screen !== untracked(this.screen)) this.values = {};
    this.company = company;
    this.screen.set(screen);
    this.write(false);
  }

  /** Ghi tab, kỳ vào bước đang đứng mà không thêm bước mới, dùng ngay trước khi rời màn. */
  save(screen: string, values: Record<string, string | number>): void {
    this.report(screen, values, true);
  }

  /** Gọi trong constructor của màn, sau effect khởi tạo của nó. */
  bind(accepts: (screen: string) => boolean, read: (screen: string) => Record<string, string | number>, write: Binding['write']): void {
    const binding = { accepts, write };
    this.bindings.add(binding);
    inject(DestroyRef).onDestroy(() => this.bindings.delete(binding));
    effect(() => {
      const screen = this.screen();
      if (!accepts(screen)) return;
      const values = read(screen);
      untracked(() => this.report(screen, values, false));
    });
  }

  private report(screen: string, values: Record<string, string | number>, replace: boolean): void {
    if (screen !== untracked(this.screen)) return;
    const next = { ...this.values };
    for (const [key, value] of Object.entries(values)) {
      if (value === '' || value === 0) delete next[key]; else next[key] = String(value);
    }
    const changed = [...new Set([...Object.keys(next), ...Object.keys(this.values)])].filter(k => next[k] !== this.values[k]);
    if (!changed.length) return;
    this.values = next;
    // Gõ một ngày làm bộ lọc đổi nhiều lần liên tiếp, chỉ tính là một bước.
    const typingDate = changed.every(k => k === 'tu' || k === 'den') && Date.now() - this.pushedAt < DATES_MS;
    this.write(replace || typingDate);
  }

  private write(replace: boolean): void {
    const push = this.acted && !replace;
    if (push) {
      this.index++;
      this.kept = {};
      this.acted = false;
      this.pushedAt = Date.now();
    }
    const query = new URLSearchParams({ man: SLUGS[untracked(this.screen)] ?? SLUGS['HOME'], ...this.values, ...this.kept }).toString();
    const thl = { index: this.index, company: this.company };
    if (push) this.location.go('/', query, { thl });
    else this.location.replaceState('/', query, { ...history.state, thl });
  }
}
