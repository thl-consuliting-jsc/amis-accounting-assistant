import { DatePipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, computed, inject, input, OnInit, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { PaginationBarComponent } from '../../shared/pagination-bar.component';

interface MoneyQuestion {
  entryId: string; isIncome: boolean; date: string; amount: number; partnerName: string; description: string;
  answer: string; suggestion: string; suggestionFrom: 'CONTENT' | 'HISTORY' | ''; answeredBy: string; answeredAtUtc: string | null;
  /** Web tự điền theo các lần trước, chưa ai xác nhận. */
  autoAnswered?: boolean;
}
type StatusFilter = 'ALL' | 'OPEN' | 'DONE' | 'CHECK' | 'AUTO';

const ASK_ACCOUNTANT = 'Nhờ kế toán xem giúp';
const OTHER = '__other';
// Nhãn phải trùng với MonthOverviewService.GuessAnswer trên máy chủ.
const OUT_OPTIONS = [
  'Mua hàng, đã có hóa đơn', 'Mua hàng, chưa có hóa đơn', 'Trả thầu phụ, nhân công', 'Lương', 'Tạm ứng',
  'Nộp BHXH', 'Nộp thuế', 'Rút tiền nộp quỹ', 'Trả tiền vay', 'Phí ngân hàng'
];
const IN_OPTIONS = ['Khách trả tiền hàng', 'Khách ứng trước', 'Tiền vay', 'Góp vốn', 'Hoàn tiền'];

const plain = (s: string) => s.normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/đ/gi, 'd').toLowerCase();
/** Ngân hàng hay chèn khoảng trắng giữa tên, nên chỉ so chữ và số như AnswerMemory trên máy chủ. */
const partnerKey = (s: string) => plain(s).replace(/[^a-z0-9]+/g, '');

/** Bảng các khoản tiền web chưa rõ: trả lời từng dòng hoặc nhiều dòng một lần. */
@Component({
  selector: 'app-money-questions',
  standalone: true,
  imports: [DatePipe, FormsModule, PaginationBarComponent],
  styleUrl: './money-questions.component.css',
  templateUrl: './money-questions.component.html'
})
export class MoneyQuestionsComponent implements OnInit {
  readonly baseUrl = input.required<string>();
  readonly year = input.required<number>();
  readonly month = input.required<number>();
  readonly canWrite = input(false);
  readonly done = output<void>();

  private readonly http = inject(HttpClient);

  readonly other = OTHER;
  readonly emptySet: ReadonlySet<string> = new Set();
  readonly questions = signal<MoneyQuestion[]>([]);
  readonly loading = signal(true);
  readonly error = signal('');
  readonly saving = signal<ReadonlySet<string>>(new Set());
  readonly selected = signal<ReadonlySet<string>>(new Set());
  readonly undo = signal<{ q: MoneyQuestion; answer: string }[]>([]);
  readonly undoText = signal('');

  readonly status = signal<StatusFilter>('ALL');
  readonly direction = signal<'ALL' | 'IN' | 'OUT'>('ALL');
  readonly sort = signal<'DATE' | 'PARTNER' | 'AMOUNT'>('DATE');
  readonly query = signal('');
  readonly page = signal(1);
  readonly pageSize = signal(20);

  /** Dòng đang tự gõ câu trả lời; khóa 'BULK' là ô của thanh chọn nhiều. */
  readonly typing = signal<Record<string, string>>({});

  readonly openCount = computed(() => this.questions().filter(q => !q.answer).length);
  readonly checkCount = computed(() => this.questions().filter(q => this.mismatch(q)).length);
  readonly auto = computed(() => this.questions().filter(q => q.autoAnswered));
  readonly doneCount = computed(() => this.questions().length - this.openCount());

  readonly filtered = computed(() => {
    const words = plain(this.query()).split(/\s+/).filter(Boolean);
    const st = this.status(), dir = this.direction(), sort = this.sort();
    const rows = this.questions().filter(q => {
      if (st === 'OPEN' && q.answer || st === 'DONE' && !q.answer || st === 'CHECK' && !this.mismatch(q) || st === 'AUTO' && !q.autoAnswered) return false;
      if (dir !== 'ALL' && q.isIncome !== (dir === 'IN')) return false;
      const text = plain(`${q.partnerName} ${q.description} ${q.answer} ${q.amount} ${this.money(q.amount)}`);
      return words.every(w => text.includes(w));
    });
    return rows.sort((a, b) =>
      sort === 'AMOUNT' ? b.amount - a.amount
        : (sort === 'PARTNER' ? plain(a.partnerName || 'zzz').localeCompare(plain(b.partnerName || 'zzz')) : 0) || a.date.localeCompare(b.date));
  });
  readonly paged = computed(() => {
    const last = Math.max(1, Math.ceil(this.filtered().length / this.pageSize()));
    const start = (Math.min(this.page(), last) - 1) * this.pageSize();
    return this.filtered().slice(start, start + this.pageSize());
  });
  readonly totalIn = computed(() => this.sum(this.filtered().filter(q => q.isIncome)));
  readonly totalOut = computed(() => this.sum(this.filtered().filter(q => !q.isIncome)));

  readonly picked = computed(() => this.questions().filter(q => this.selected().has(q.entryId)));
  readonly allPicked = computed(() => this.filtered().length > 0 && this.filtered().every(q => this.selected().has(q.entryId)));
  readonly mixed = computed(() => this.picked().some(q => q.isIncome) && this.picked().some(q => !q.isIncome));
  readonly bulkOptions = computed(() => this.mixed() || !this.picked().length ? [ASK_ACCOUNTANT] : this.optionsFor(this.picked()[0]));
  readonly suggested = computed(() => this.filtered().filter(q => !q.answer && q.suggestion));

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set('');
    try {
      this.questions.set(await firstValueFrom(this.http.get<MoneyQuestion[]>(`${this.baseUrl()}/questions`, { params: this.period() })));
      this.selected.set(new Set());
      this.undo.set([]);
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không tải được các khoản tiền. Hãy thử lại.');
    } finally {
      this.loading.set(false);
    }
  }

  private period(): Record<string, number> {
    return { year: this.year(), month: this.month() };
  }

  money(amount: number): string {
    return new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 0 }).format(amount);
  }

  private sum(rows: MoneyQuestion[]): number {
    return rows.reduce((t, q) => t + q.amount, 0);
  }

  mismatch(q: MoneyQuestion): boolean {
    return !!q.answer && q.answer !== ASK_ACCOUNTANT && q.suggestionFrom === 'CONTENT' && q.answer !== q.suggestion;
  }

  optionsFor(q: MoneyQuestion): string[] {
    return [...(q.isIncome ? IN_OPTIONS : OUT_OPTIONS), ASK_ACCOUNTANT];
  }

  isCustom(q: MoneyQuestion): boolean {
    return !!q.answer && !this.optionsFor(q).includes(q.answer);
  }

  filterBy(change: () => void): void {
    change();
    this.page.set(1);
    this.selected.set(new Set());
  }

  toggle(id: string): void {
    this.selected.update(s => {
      const next = new Set(s);
      if (!next.delete(id)) next.add(id);
      return next;
    });
  }

  toggleAll(): void {
    this.selected.set(this.allPicked() ? new Set() : new Set(this.filtered().map(q => q.entryId)));
  }

  pickSamePartner(q: MoneyQuestion): void {
    const name = partnerKey(q.partnerName);
    this.selected.set(new Set(this.filtered().filter(x => x.isIncome === q.isIncome && partnerKey(x.partnerName) === name).map(x => x.entryId)));
  }

  samePartner(q: MoneyQuestion): number {
    const name = partnerKey(q.partnerName);
    if (!name) return 0;
    return this.filtered().filter(x => x.isIncome === q.isIncome && partnerKey(x.partnerName) === name).length;
  }

  startTyping(key: string, value = ''): void {
    this.typing.update(t => ({ ...t, [key]: value }));
  }

  stopTyping(key: string): void {
    this.typing.update(({ [key]: _, ...rest }) => rest);
  }

  async choose(q: MoneyQuestion, value: string, pick?: HTMLSelectElement): Promise<void> {
    if (value === OTHER) {
      this.startTyping(q.entryId, this.isCustom(q) ? q.answer : '');
      return;
    }
    this.stopTyping(q.entryId);
    // Lưu không được thì ô chọn phải về câu cũ, không để người dùng tưởng đã lưu.
    if (!await this.save([{ q, answer: value }]) && pick) pick.value = q.answer;
  }

  chooseBulk(value: string): void {
    if (value === OTHER) this.startTyping('BULK');
    else if (value) void this.applyBulk(value);
  }

  async applyBulk(value: string): Promise<void> {
    if (await this.save(this.picked().map(q => ({ q, answer: value })), `Đã ghi “${value}” cho`)) {
      this.selected.set(new Set());
      this.stopTyping('BULK');
    }
  }

  acceptSuggestions(): void {
    void this.save(this.suggested().map(q => ({ q, answer: q.suggestion })), 'Đã nhận gợi ý cho');
  }

  /** Người dùng xác nhận câu web tự điền, từ đó web coi như câu trả lời thật. */
  confirmAuto(rows: MoneyQuestion[]): void {
    void this.save(rows.map(q => ({ q, answer: q.answer })));
  }

  async undoLast(): Promise<void> {
    await this.save(this.undo());
  }

  async save(items: { q: MoneyQuestion; answer: string }[], undoText = ''): Promise<boolean> {
    const changes = items.map(x => ({ q: x.q, answer: x.answer.trim() })).filter(x => x.answer !== x.q.answer || x.q.autoAnswered);
    if (!this.canWrite() || this.saving().size) return false;
    if (!changes.length) return true;
    this.saving.set(new Set(changes.map(x => x.q.entryId)));
    this.error.set('');
    this.undo.set([]);
    try {
      const saved = await firstValueFrom(this.http.put<MoneyQuestion[]>(`${this.baseUrl()}/answers`,
        changes.map(x => ({ entryId: x.q.entryId, answer: x.answer, amount: x.q.amount })), { params: this.period() }));
      // Máy chủ trả thêm những khoản cùng đối tác vừa được tự điền theo câu này.
      const byId = new Map(saved.map(q => [q.entryId, q]));
      const savedCount = changes.filter(x => byId.has(x.q.entryId)).length;
      this.questions.update(list => list.map(x => {
        const hit = byId.get(x.entryId);
        return hit ? { ...hit, suggestion: hit.suggestion || x.suggestion, suggestionFrom: hit.suggestionFrom || x.suggestionFrom } : x;
      }));
      changes.forEach(x => this.stopTyping(x.q.entryId));
      if (undoText) {
        this.undo.set(changes.filter(x => byId.has(x.q.entryId)).map(x => ({ q: byId.get(x.q.entryId)!, answer: x.q.answer })));
        this.undoText.set(`${undoText} ${savedCount} khoản.`);
      }
      if (savedCount < changes.length) {
        this.error.set(`${changes.length - savedCount} khoản chưa lưu vì sao kê vừa được đọc lại. Hãy bấm Tải lại.`);
      }
      return true;
    } catch (e: any) {
      this.error.set(e?.error?.message || (e?.status === 403 ? 'Tài khoản của bạn chưa có quyền trả lời.' : 'Chưa lưu được câu trả lời. Hãy thử lại.'));
      return false;
    } finally {
      this.saving.set(new Set());
    }
  }
}
