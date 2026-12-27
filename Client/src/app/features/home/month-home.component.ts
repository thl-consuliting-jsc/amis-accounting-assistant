import { DatePipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, output, signal, untracked, viewChild, ElementRef } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../../core/api-base-url';
import { DriveUploadManagerService } from '../../core/storage/drive-upload-manager.service';

type CellStatus = 'OK' | 'TODO' | 'WAIT' | 'NONE';
interface MonthCell { status: CellStatus; text: string; detail: string; }
interface MonthTask { row: string; action: 'UPLOAD' | 'ANSWER' | 'CLASSIFY'; title: string; detail: string; canSkip: boolean; }
interface MonthOverview { month: number; ended: boolean; cells: Record<string, MonthCell>; tasks: MonthTask[]; approvalStatus: string; }
interface YearOverview { taxCode: string; companyName: string; year: number; focusMonth: number; months: MonthOverview[]; }
interface MoneyQuestion { entryId: string; isIncome: boolean; date: string; amount: number; partnerName: string; description: string; answer: string; suggestion: string; answeredBy: string; answeredAtUtc: string | null; }
type DocKind = 'BANK' | 'STEP3' | 'STEP4' | 'UNKNOWN';
interface IntakeResult {
  fileName: string; kind: DocKind; docType: string; bankCode: string; accountNumber: string;
  partner: string; year: number; month: number; monthFound: boolean; note: string;
}
interface UploadItemResult { success: boolean; error?: string | null; updatedExisting: boolean; }
interface UploadBatchResult { total: number; succeeded: number; failed: number; items: UploadItemResult[]; }
interface IntakeFile extends IntakeResult {
  id: number; file: File; choice: string; state: 'READY' | 'SENDING' | 'SAVED' | 'REPLACED' | 'ERROR'; error: string;
}

const ROWS: { key: string; label: string; who: string; section: string }[] = [
  { key: 'INVOICE', label: 'Hóa đơn điện tử', who: 'web tự lấy', section: 'INVOICES' },
  { key: 'TAX', label: 'Tờ khai, giấy nộp tiền', who: 'web tự lấy', section: 'TAX' },
  { key: 'BANK', label: 'Sao kê ngân hàng', who: 'bạn gửi', section: 'BANK' },
  { key: 'PAYROLL', label: 'Bảng lương, BHXH', who: 'bạn gửi', section: 'STEP3' },
  { key: 'CONTRACT', label: 'Hợp đồng, nghiệm thu', who: 'bạn gửi', section: 'STEP4' },
  { key: 'CLASSIFY', label: 'Phân loại, hạch toán', who: 'web làm', section: 'STEP5' },
  { key: 'AMIS', label: 'File nhập MISA', who: 'kế toán duyệt', section: 'STEP5' }
];

// "loại|mã": mã trống nghĩa là không cần nói rõ hơn.
const DOC_CHOICES = [
  { value: 'BANK|', label: 'Sao kê ngân hàng' },
  { value: 'STEP3|BangLuong', label: 'Bảng lương' },
  { value: 'STEP3|BangLuong_BHXH', label: 'Bảng lương kèm BHXH' },
  { value: 'STEP3|BHXH', label: 'BHXH, BHYT, BHTN' },
  { value: 'STEP3|ChamCong', label: 'Bảng chấm công' },
  { value: 'STEP3|ThueTNCN', label: 'Khấu trừ thuế TNCN' },
  { value: 'STEP3|C12', label: 'Thông báo C12 BHXH' },
  { value: 'STEP4|HDKT', label: 'Hợp đồng' },
  { value: 'STEP4|PLHD', label: 'Phụ lục hợp đồng' },
  { value: 'STEP4|BBNT', label: 'Biên bản nghiệm thu' },
  { value: 'STEP4|DNTT', label: 'Đề nghị thanh toán' },
  { value: 'STEP4|QT', label: 'Hồ sơ quyết toán' },
  { value: 'STEP4|BG', label: 'Báo giá' },
  { value: 'STEP4|KHAC', label: 'Hồ sơ khác' }
];

const ASK_ACCOUNTANT = 'Nhờ kế toán xem giúp';

@Component({
  selector: 'app-month-home',
  standalone: true,
  imports: [DatePipe, FormsModule],
  styleUrl: './month-home.component.css',
  templateUrl: './month-home.component.html'
})
export class MonthHomeComponent {
  readonly taxCode = input.required<string>();
  readonly canWrite = input(false);
  readonly openSection = output<string>();

  private readonly http = inject(HttpClient);
  private readonly uploads = inject(DriveUploadManagerService);
  private readonly fileInput = viewChild<ElementRef<HTMLInputElement>>('fileInput');

  readonly rows = ROWS;
  readonly docChoices = DOC_CHOICES;
  readonly askAccountant = ASK_ACCOUNTANT;
  readonly outOptions = [
    'Mua hàng, đã có hóa đơn', 'Mua hàng, chưa có hóa đơn', 'Trả thầu phụ, nhân công', 'Lương', 'Tạm ứng',
    'Nộp BHXH', 'Nộp thuế', 'Rút tiền nộp quỹ', 'Trả tiền vay', 'Phí ngân hàng'
  ];
  readonly inOptions = ['Khách trả tiền hàng', 'Khách ứng trước', 'Tiền vay', 'Góp vốn', 'Hoàn tiền'];
  readonly thisYear = new Date().getFullYear();
  readonly years = [this.thisYear, this.thisYear - 1, this.thisYear - 2];

  readonly year = signal(new Date().getMonth() === 0 ? this.thisYear - 1 : this.thisYear);
  readonly month = signal(0);
  readonly data = signal<YearOverview | null>(null);
  readonly loading = signal(false);
  readonly error = signal('');
  readonly notice = signal('');
  readonly busy = signal('');
  readonly dragging = signal(false);
  readonly view = signal<'OVERVIEW' | 'FILES' | 'QUESTIONS'>('OVERVIEW');

  readonly files = signal<IntakeFile[]>([]);
  readonly questions = signal<MoneyQuestion[]>([]);
  readonly questionLimit = signal(10);
  readonly otherOpen = signal<Record<string, string>>({});
  readonly savingAnswer = signal('');

  readonly current = computed(() => this.data()?.months.find(m => m.month === this.month()) ?? null);
  readonly approvedMonths = computed(() => this.data()?.months.filter(m => m.approvalStatus === 'APPROVED').map(m => m.month) ?? []);
  readonly headline = computed(() => {
    const m = this.current();
    if (!m) return '';
    const label = `Tháng ${m.month}/${this.year()}`;
    if (!m.ended) return `${label} chưa kết thúc`;
    if (m.tasks.length) return this.canWrite() ? `${label} còn ${m.tasks.length} việc cần bạn làm` : `${label} còn thiếu ${m.tasks.length} việc`;
    if (m.approvalStatus === 'APPROVED') return `${label} đã xong`;
    if (this.waitingForWeb()) return `${label} đang chờ web lấy hóa đơn`;
    if (this.blank()) return `${label} chưa có dữ liệu`;
    return `${label}: phần của bạn đã xong`;
  });
  readonly subline = computed(() => {
    const m = this.current();
    if (!m) return '';
    if (!m.ended) return 'Hết tháng web sẽ báo những việc cần làm. Có tài liệu nào bạn vẫn gửi trước được.';
    if (m.tasks.length) {
      return this.waitingForWeb()
        ? 'Web vẫn đang lấy hóa đơn, tờ khai. Bạn cứ làm các việc dưới đây trước.'
        : 'Hóa đơn và tờ khai web đã lấy xong. Làm hết các việc dưới đây rồi kế toán duyệt là có file nhập MISA.';
    }
    if (m.approvalStatus === 'APPROVED') return 'Kế toán đã duyệt. Bạn tải được file nhập MISA ở cuối trang.';
    if (this.waitingForWeb()) return 'Hóa đơn hoặc tờ khai chưa lấy đủ đến ngày cuối tháng. Kế toán có thể xem ở phần Lịch đồng bộ.';
    if (this.blank()) return 'Web chưa có tài liệu nào của tháng này.';
    return 'Kế toán đang kiểm tra. Duyệt xong là tải được file nhập MISA.';
  });
  private readonly waitingForWeb = computed(() => {
    const c = this.current()?.cells;
    return c?.['INVOICE'].status === 'WAIT' || c?.['TAX'].status === 'WAIT';
  });
  private readonly blank = computed(() => Object.values(this.current()?.cells ?? {}).every(c => c.status === 'NONE'));

  readonly pendingFiles = computed(() => this.files().filter(f => f.state === 'READY' || f.state === 'ERROR'));
  readonly unresolved = computed(() => this.pendingFiles().filter(f => !f.choice).length);
  readonly duplicateIds = computed(() => {
    const seen = new Map<string, number>();
    const dup = new Set<number>();
    for (const f of this.files()) {
      if (!f.choice || f.state === 'ERROR') continue;
      const extra = f.choice === 'BANK|' ? `${f.bankCode}|${f.accountNumber}` : f.partner;
      const key = [f.choice, f.year, f.month, extra].join('|');
      if (seen.has(key)) dup.add(f.id); else seen.set(key, f.id);
    }
    return dup;
  });
  readonly openQuestions = computed(() => this.questions().filter(q => !q.answer).length);
  readonly answeredCount = computed(() => this.questions().length - this.openQuestions());
  readonly shownQuestions = computed(() => this.questions().slice(0, this.questionLimit()));

  private nextId = 1;
  private request = 0;

  constructor() {
    effect(() => {
      this.taxCode();
      this.year();
      untracked(() => {
        this.data.set(null);
        this.month.set(0);
        this.files.set([]);
        this.questions.set([]);
        this.view.set('OVERVIEW');
        void this.load();
      });
    });
  }

  private url(path = ''): string {
    return `${apiBaseUrl()}/accounting-flow/${encodeURIComponent(this.taxCode())}/overview${path}`;
  }

  private step5Url(path: string): string {
    return `${apiBaseUrl()}/accounting-flow/${encodeURIComponent(this.taxCode())}/step5${path}`;
  }

  private fail(e: any, fallback: string): void {
    this.error.set(e?.error?.message || (e?.status === 403 ? 'Tài khoản của bạn chưa có quyền làm việc này.' : fallback));
  }

  async load(): Promise<void> {
    const id = ++this.request;
    this.loading.set(true);
    this.error.set('');
    try {
      const data = await firstValueFrom(this.http.get<YearOverview>(this.url(), { params: { year: this.year() } }));
      if (id !== this.request) return;
      this.data.set(data);
      if (!this.month()) this.month.set(data.focusMonth);
    } catch (e) {
      if (id === this.request) this.fail(e, 'Không tải được tình trạng các tháng. Hãy thử lại.');
    } finally {
      if (id === this.request) this.loading.set(false);
    }
  }

  selectMonth(month: number): void {
    this.month.set(month);
    this.notice.set('');
  }

  showOverview(): void {
    this.view.set('OVERVIEW');
    this.files.set([]);
    void this.load();
  }

  async runTask(task: MonthTask): Promise<void> {
    if (task.action === 'UPLOAD') this.fileInput()?.nativeElement.click();
    else if (task.action === 'ANSWER') await this.loadQuestions();
    else await this.classify([this.month()]);
  }

  async setSkip(row: string, skipped: boolean): Promise<void> {
    this.busy.set(row);
    this.error.set('');
    try {
      await firstValueFrom(this.http.put(this.url('/skips'), { row, skipped }, { params: { year: this.year(), month: this.month() } }));
      await this.load();
    } catch (e) {
      this.fail(e, 'Chưa lưu được. Hãy thử lại.');
    } finally {
      this.busy.set('');
    }
  }

  /** Các mục đã báo "không có" ở tháng đang xem, để người dùng đổi ý được. */
  skippedRows(): { key: string; label: string }[] {
    const m = this.current();
    if (!m || m.approvalStatus === 'APPROVED' || m.approvalStatus === 'SUBMITTED') return [];
    return ROWS.filter(r => m.cells[r.key]?.text === 'Không có');
  }

  onPick(event: Event): void {
    const el = event.target as HTMLInputElement;
    const picked = Array.from(el.files ?? []);
    el.value = '';
    void this.inspect(picked);
  }

  onDrop(event: DragEvent): void {
    event.preventDefault();
    this.dragging.set(false);
    if (this.canWrite()) void this.inspect(Array.from(event.dataTransfer?.files ?? []));
  }

  private async inspect(picked: File[]): Promise<void> {
    if (!picked.length || this.busy()) return;
    this.error.set('');
    this.notice.set('');
    this.busy.set('INSPECT');
    try {
      const taxCode = this.taxCode();
      // Gửi từng nhóm nhỏ để không vượt giới hạn 100 MB mỗi lần.
      for (const group of this.chunks(picked)) {
        const form = new FormData();
        group.forEach(f => form.append('files', f, f.name));
        const results = await firstValueFrom(this.http.post<IntakeResult[]>(this.url('/inspect'), form, { params: { year: this.year(), month: this.month() } }));
        if (taxCode !== this.taxCode()) return;
        this.files.update(list => [...list, ...results.map((r, i): IntakeFile => ({
          ...r, id: this.nextId++, file: group[i],
          choice: r.kind === 'UNKNOWN' ? '' : r.kind === 'BANK' ? 'BANK|' : `${r.kind}|${r.docType}`,
          state: 'READY', error: ''
        }))]);
        this.view.set('FILES');
      }
    } catch (e) {
      this.fail(e, 'Không đọc được file. Hãy thử lại.');
    } finally {
      this.busy.set('');
    }
  }

  private chunks<T extends File | IntakeFile>(items: T[]): T[][] {
    const groups: T[][] = [];
    let size = Infinity;
    for (const item of items) {
      const bytes = item instanceof File ? item.size : item.file.size;
      if (size + bytes > 60 * 1024 * 1024) { groups.push([]); size = 0; }
      groups[groups.length - 1].push(item);
      size += bytes;
    }
    return groups;
  }

  patchFile(id: number, patch: Partial<IntakeFile>): void {
    this.files.update(list => list.map(f => f.id === id ? { ...f, ...patch } : f));
  }

  removeFile(id: number): void {
    this.files.update(list => list.filter(f => f.id !== id));
    if (!this.files().length) this.view.set('OVERVIEW');
  }

  async sendFiles(): Promise<void> {
    if (this.busy() || this.unresolved() || this.duplicateIds().size) return;
    const batch = this.pendingFiles();
    this.busy.set('SEND');
    this.error.set('');
    const bankMonths = new Set<string>();
    try {
      for (const kind of ['BANK', 'STEP3', 'STEP4'] as const) {
        for (const group of this.chunks(batch.filter(f => f.choice.startsWith(kind)))) {
          await this.sendGroup(kind, group);
        }
      }
      for (const f of this.files()) {
        if (batch.some(b => b.id === f.id) && f.choice === 'BANK|' && f.state !== 'ERROR') bankMonths.add(`${f.year}-${f.month}`);
      }
    } finally {
      this.busy.set('');
    }
    // Có sao kê mới thì phân loại lại ngay để ra câu hỏi, khỏi bắt người dùng bấm thêm bước.
    const months = [...bankMonths].map(k => k.split('-').map(Number)).filter(([y]) => y === this.year()).map(([, m]) => m);
    await this.load();
    if (months.length) await this.classify(months);
  }

  private async sendGroup(kind: 'BANK' | 'STEP3' | 'STEP4', group: IntakeFile[]): Promise<void> {
    const ids = new Set(group.map(f => f.id));
    this.files.update(list => list.map(f => ids.has(f.id) ? { ...f, state: 'SENDING', error: '' } : f));
    const form = new FormData();
    group.forEach(f => form.append('files', f.file, f.file.name));
    form.append('overridesJson', JSON.stringify(group.map(f => kind === 'BANK'
      ? { originalFileName: f.fileName, year: f.year, month: f.month }
      : { docType: f.choice.split('|')[1], partner: kind === 'STEP4' ? f.partner || f.fileName.replace(/\.[^.]+$/, '') : undefined, year: f.year, month: f.month })));
    const code = encodeURIComponent(this.taxCode());
    const url = kind === 'BANK'
      ? `${apiBaseUrl()}/bank/${code}/statements/upload`
      : `${apiBaseUrl()}/identity/drive/${code}/step-documents/${kind}/upload`;
    try {
      const res = await this.uploads.enqueuePost<UploadBatchResult>(kind, this.taxCode(), `Tài liệu (${group.length} file)`, group.length, url, form,
        out => ({
          status: out.failed === 0 ? 'SUCCESS' : out.succeeded ? 'PARTIAL' : 'ERROR',
          message: `Đã lưu ${out.succeeded}/${out.total} file.`
        })).promise;
      group.forEach((f, i) => {
        const r = res.items[i];
        this.patchFile(f.id, r?.success
          ? { state: r.updatedExisting ? 'REPLACED' : 'SAVED' }
          : { state: 'ERROR', error: r?.error || 'Chưa lưu được file này.' });
      });
    } catch (e: any) {
      const message = e?.error?.message || 'Chưa gửi được. Hãy thử lại.';
      group.forEach(f => this.patchFile(f.id, { state: 'ERROR', error: message }));
    }
  }

  private async classify(months: number[]): Promise<void> {
    const open = months.filter(m => !['APPROVED', 'SUBMITTED'].includes(this.data()?.months.find(x => x.month === m)?.approvalStatus ?? 'DRAFT'));
    if (!open.length) {
      this.notice.set('Tháng này kế toán đã chốt nên web không phân loại lại. Hãy báo kế toán có tài liệu mới.');
      return;
    }
    this.busy.set('CLASSIFY');
    this.error.set('');
    try {
      for (const month of open) {
        await firstValueFrom(this.http.post(this.step5Url('/run'), null, { params: { month, year: this.year(), preserveManualEdits: true } }));
      }
      this.notice.set(`Web đã phân loại xong tháng ${open.join(', ')}.`);
    } catch (e) {
      this.fail(e, 'Web chưa phân loại được. Hãy thử lại.');
    } finally {
      this.busy.set('');
    }
    if (!this.error()) await this.load();
  }

  async loadQuestions(): Promise<void> {
    this.busy.set('QUESTIONS');
    this.error.set('');
    this.notice.set('');
    try {
      const rows = await firstValueFrom(this.http.get<MoneyQuestion[]>(this.url('/questions'), { params: { year: this.year(), month: this.month() } }));
      this.questions.set([...rows.filter(q => !q.answer), ...rows.filter(q => q.answer)]);
      this.questionLimit.set(10);
      this.otherOpen.set({});
      this.view.set('QUESTIONS');
    } catch (e) {
      this.fail(e, 'Không tải được câu hỏi. Hãy thử lại.');
    } finally {
      this.busy.set('');
    }
  }

  money(amount: number): string {
    return new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 0 }).format(amount);
  }

  optionsFor(q: MoneyQuestion): string[] {
    return q.isIncome ? this.inOptions : this.outOptions;
  }

  isOther(q: MoneyQuestion): boolean {
    return !!q.answer && q.answer !== ASK_ACCOUNTANT && !this.optionsFor(q).includes(q.answer);
  }

  toggleOther(q: MoneyQuestion): void {
    this.otherOpen.update(o => {
      const next = { ...o };
      if (q.entryId in next) delete next[q.entryId];
      else next[q.entryId] = this.isOther(q) ? q.answer : '';
      return next;
    });
  }

  setOther(id: string, text: string): void {
    this.otherOpen.update(o => ({ ...o, [id]: text }));
  }

  async answer(q: MoneyQuestion, value: string): Promise<void> {
    const text = value.trim();
    if (text === q.answer || !this.canWrite() || this.savingAnswer()) return;
    this.savingAnswer.set(q.entryId);
    this.error.set('');
    try {
      const saved = await firstValueFrom(this.http.put<MoneyQuestion>(this.url('/answers'), { entryId: q.entryId, answer: text, amount: q.amount }, { params: { year: this.year(), month: this.month() } }));
      this.questions.update(list => list.map(x => x.entryId === q.entryId ? { ...saved, suggestion: x.suggestion } : x));
      this.otherOpen.update(({ [q.entryId]: _, ...rest }) => rest);
    } catch (e) {
      this.fail(e, 'Chưa lưu được câu trả lời. Hãy thử lại.');
    } finally {
      this.savingAnswer.set('');
    }
  }

  async download(months: number[]): Promise<void> {
    this.busy.set('DOWNLOAD');
    this.error.set('');
    try {
      const blob = await firstValueFrom(this.http.get(this.step5Url('/export-amis-zip'), {
        params: { month: months[0], year: this.year(), months: months.join(',') }, responseType: 'blob'
      }));
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = `Bo_File_AMIS_${this.taxCode()}_T${months.map(m => String(m).padStart(2, '0')).join('-')}.${this.year()}.zip`;
      a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 1000);
    } catch (e) {
      this.fail(e, 'Chưa tải được file nhập MISA. Hãy thử lại.');
    } finally {
      this.busy.set('');
    }
  }
}
