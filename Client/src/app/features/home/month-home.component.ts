import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, output, signal, untracked, viewChild, ElementRef } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { httpErrorMessage } from '../../shared/http-error-message';
import { apiBaseUrl } from '../../core/api-base-url';
import { NgTemplateOutlet } from '@angular/common';
import { HomeArt, HomeArtComponent } from './home-art.component';
import { MonthPickerComponent } from './month-picker.component';
import { MoneyQuestionsComponent } from './money-questions.component';
import { Access } from '../../core/auth/workspace';
import { ETaxApiService, FdiScheduleView } from '../etax/etax-api.service';
import { LoginAlertComponent } from '../etax/login-alert.component';
import { LoginPortal, scheduleLoginProblem } from '../etax/login-problem';
import { DraftStore } from '../../core/work/draft-store';
import { ScreenHistory } from '../../core/work/screen-history';
import { DriveUploadManagerService, ManagedBatchContext } from '../../core/storage/drive-upload-manager.service';
import { PgliteVaultService } from '../../core/storage/pglite-vault.service';
import { MonthTarget, MonthTargetAction, MonthTargetSection } from '../../core/work/month-target';

type CellStatus = 'OK' | 'TODO' | 'WAIT' | 'NONE';
interface MonthCell { status: CellStatus; text: string; detail: string; }
interface MonthTask { row: string; action: 'UPLOAD' | 'ANSWER' | 'CLASSIFY'; title: string; detail: string; canSkip: boolean; }
/** Việc của máy chủ, viết gọn lại cho dễ đọc. */
interface TaskCard { task: MonthTask; art: HomeArt; title: string; detail: string; button: string; }
/** Lời dặn chung của máy chủ. Dòng việc ghi gọn thì để ở chú thích khi rê chuột. */
const COMMON_HINT = /^(Tải bản Excel từ ngân hàng|Gửi file Excel để web)/;
interface MonthState { kind: 'FUTURE' | 'PROCESS' | 'REVIEW' | 'DONE' | 'EMPTY'; art: HomeArt; title: string; detail: string; }
interface MonthOverview { month: number; ended: boolean; cells: Record<string, MonthCell>; tasks: MonthTask[]; approvalStatus: string; }
interface YearOverview { taxCode: string; companyName: string; year: number; focusMonth: number; months: MonthOverview[]; }
type DocKind = 'BANK' | 'STEP3' | 'STEP4' | 'UNKNOWN';
interface IntakeResult {
  fileName: string; kind: DocKind; docType: string; bankCode: string; accountNumber: string;
  partner: string; year: number; month: number; monthFound: boolean; note: string;
  readable?: boolean;
}
interface UploadItemResult { success: boolean; error?: string | null; updatedExisting: boolean; }
interface UploadBatchResult { total: number; succeeded: number; failed: number; items: UploadItemResult[]; }
interface IntakeFile extends IntakeResult {
  id: number; file: File; choice: string; askAccount: boolean; state: 'READY' | 'SENDING' | 'SAVED' | 'REPLACED' | 'ERROR'; error: string;
}

const ROWS: { key: string; label: string; who: string; section: MonthTargetSection }[] = [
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


@Component({
  selector: 'app-month-home',
  standalone: true,
  imports: [NgTemplateOutlet, FormsModule, HomeArtComponent, MonthPickerComponent, MoneyQuestionsComponent, LoginAlertComponent],
  styleUrl: './month-home.component.css',
  templateUrl: './month-home.component.html'
})
export class MonthHomeComponent {
  private readonly drafts = inject(DraftStore);
  readonly taxCode = input.required<string>();
  readonly canWrite = input(false);
  /** Kế toán không có quyền gửi tệp vẫn chạy phân loại và rà soát được. */
  readonly canClassify = input(false);
  readonly openSection = output<{ section: MonthTargetSection; target?: MonthTarget }>();

  private readonly http = inject(HttpClient);
  private readonly uploads = inject(DriveUploadManagerService);
  private readonly vault = inject(PgliteVaultService);
  private readonly fileInput = viewChild<ElementRef<HTMLInputElement>>('fileInput');

  readonly rows = ROWS;
  readonly docChoices = DOC_CHOICES;
  readonly banks = signal<{ code: string; shortName: string }[]>([]);
  readonly thisYear = new Date().getFullYear();
  readonly years = [this.thisYear, this.thisYear - 1, this.thisYear - 2];

  readonly year = signal(new Date().getMonth() === 0 ? this.thisYear - 1 : this.thisYear);
  readonly month = signal(0);
  readonly data = signal<YearOverview | null>(null);
  readonly loading = signal(false);
  readonly error = signal('');
  readonly notice = signal('');
  /** File đang đọc hoặc gửi dở, còn nguyên khi chuyển tab rồi quay lại. */
  private readonly draft = computed(() => this.drafts.get(`HOME|${this.taxCode()}`, () => ({
    files: signal<IntakeFile[]>([]), busy: signal(''), year: 0, month: 0
  })));
  get files() { return this.draft().files; }
  get busy() { return this.draft().busy; }
  readonly dragging = signal(false);
  readonly view = signal<'OVERVIEW' | 'FILES' | 'QUESTIONS'>('OVERVIEW');

  readonly current = computed(() => this.data()?.months.find(m => m.month === this.month()) ?? null);
  readonly approvedMonths = computed(() => this.data()?.months.filter(m => m.approvalStatus === 'APPROVED').map(m => m.month) ?? []);
  readonly taskCards = computed<TaskCard[]>(() => {
    const tasks = this.current()?.tasks ?? [];
    return tasks.map(task => this.taskCard(task, tasks.length === 1));
  });
  readonly tasksTitle = computed(() => `${this.canWrite() ? 'Còn' : 'Còn thiếu'} ${this.taskCards().length} việc${this.canWrite() ? ' cần làm' : ''}`);
  /** Tháng gần nhất phía trước, cùng năm, còn việc chưa làm. */
  readonly earlierMonth = computed(() => {
    const now = this.month();
    return this.data()?.months.filter(m => m.month < now && m.tasks.length).at(-1)?.month ?? 0;
  });
  /** Tháng không còn việc nào thì đang ở bước nào. Chỉ dựa trên trạng thái máy chủ trả về. */
  readonly state = computed<MonthState | null>(() => {
    const m = this.current();
    if (!m || m.tasks.length) return null;
    const label = `Tháng ${m.month}`;
    if (!m.ended) return {
      kind: 'FUTURE', art: 'CALENDAR', title: `${label} chưa kết thúc`,
      detail: `Hiện chưa có việc cần làm.${this.canWrite() ? ' Bạn có thể gửi trước tài liệu tháng này.' : ''}`
    };
    if (m.approvalStatus === 'APPROVED') return { kind: 'DONE', art: 'DONE', title: `Đã hoàn thành hồ sơ tháng ${m.month}`, detail: 'Kế toán đã duyệt. Bạn tải được file nhập MISA.' };
    if (this.waitingForWeb()) return this.loginProblem()
      ? { kind: 'PROCESS', art: 'EMPTY', title: `${label} chưa lấy đủ dữ liệu`, detail: 'Web chưa vào được cổng thuế. Đăng nhập lại để web lấy tiếp.' }
      : { kind: 'PROCESS', art: 'PROCESS', title: 'Hệ thống đang xử lý', detail: 'Web đang lấy dữ liệu từ cổng thuế, chưa đủ đến ngày cuối tháng.' };
    if (this.blank()) return { kind: 'EMPTY', art: 'EMPTY', title: `${label} chưa có dữ liệu`, detail: 'Web chưa có tài liệu nào của tháng này.' };
    // Kỳ có thể đã chốt khi còn thiếu tài liệu, lúc đó không nói là đủ.
    const full = ['INVOICE', 'TAX', 'BANK', 'PAYROLL'].every(k => m.cells[k].status === 'OK');
    return { kind: 'REVIEW', art: 'REVIEW', title: 'Đang chờ kế toán duyệt', detail: `${full ? 'Web đã nhận đủ hồ sơ tháng này. ' : ''}${m.cells['AMIS'].detail}.` };
  });
  /** Hai nguồn web tự lấy, để biết còn chờ phần nào. */
  readonly fetching = computed(() => {
    const m = this.current();
    return m ? ROWS.filter(r => r.key === 'INVOICE' || r.key === 'TAX').map(r => ({ label: r.label, done: m.cells[r.key].status === 'OK' })) : [];
  });

  private taskCard(task: MonthTask, alone: boolean): TaskCard {
    const when = `Tháng ${this.month()}/${this.year()}`;
    if (task.row === 'BANK') {
      const [, name, tail] = task.title.match(/^(Gửi sao kê .+?) tháng \d+(?: \(số tài khoản cuối (\d{4})\))?$/) ?? [];
      if (!name) return { task, art: 'BANK', title: task.title, detail: task.detail, button: 'Chọn file' };
      const note = COMMON_HINT.test(task.detail) ? '' : task.detail.replace(/\.$/, '');
      const account = tail ? `Tài khoản •••• ${tail}` : '';
      return { task, art: 'BANK', title: name, button: alone ? 'Chọn file sao kê' : 'Chọn file', detail: [alone || !note ? when : '', account, note].filter(Boolean).join(' · ') };
    }
    if (task.action === 'ANSWER') {
      const count = task.title.match(/\d+/)?.[0];
      return { task, art: 'ANSWER', title: count ? `Làm rõ ${count} khoản thu, chi` : task.title, detail: 'Cho biết mục đích từng khoản tiền.', button: 'Trả lời' };
    }
    if (task.action === 'CLASSIFY') return { task, art: 'CLASSIFY', title: task.title, detail: task.detail, button: 'Phân loại' };
    return { task, art: 'PAYROLL', title: task.title, detail: !alone && COMMON_HINT.test(task.detail) ? '' : task.detail, button: alone ? 'Chọn file bảng lương' : 'Chọn file' };
  }
  readonly waitingForWeb = computed(() => {
    const c = this.current()?.cells;
    return c?.['INVOICE'].status === 'WAIT' || c?.['TAX'].status === 'WAIT';
  });
  private readonly blank = computed(() => Object.values(this.current()?.cells ?? {}).every(c => c.status === 'NONE'));

  readonly pendingFiles = computed(() => this.files().filter(f => f.state === 'READY' || f.state === 'ERROR'));
  /** Sao kê không đọc được giao dịch thì không lưu, vì lưu vào tháng sẽ tưởng là đủ. */
  blocked(f: IntakeFile): boolean { return f.choice === 'BANK|' && f.readable === false; }
  readonly sendable = computed(() => this.pendingFiles().filter(f => !this.blocked(f)));
  readonly unresolved = computed(() => this.sendable().filter(f => !f.choice || (f.choice === 'BANK|' && (!f.bankCode || !f.accountNumber.trim()))).length);
  /** Hồ sơ vừa lưu mà kế toán còn phải đọc số tiền và duyệt. */
  readonly contractsToRead = computed(() => this.files().filter(f => ['STEP4|HDKT', 'STEP4|BBNT', 'STEP4|DNTT', 'STEP4|QT'].includes(f.choice)
    && (f.state === 'SAVED' || f.state === 'REPLACED') && /\.(pdf|png|jpe?g|webp)$/i.test(f.fileName)).length);
  readonly duplicateIds = computed(() => {
    const seen = new Map<string, number>();
    const dup = new Set<number>();
    for (const f of this.files()) {
      if (!f.choice || f.state === 'ERROR' || this.blocked(f)) continue;
      const extra = f.choice === 'BANK|' ? `${f.bankCode}|${f.accountNumber.trim()}` : f.partner;
      const key = [f.choice, f.year, f.month, extra].join('|');
      if (seen.has(key)) dup.add(f.id); else seen.set(key, f.id);
    }
    return dup;
  });

  private nextId = Date.now();
  private opened = false;
  private request = 0;
  private readonly screens = inject(ScreenHistory);
  private readonly access = inject(Access);
  private readonly etax = inject(ETaxApiService);
  private readonly schedule = signal<FdiScheduleView | null>(null);
  readonly loginProblem = computed(() => scheduleLoginProblem(this.schedule()));

  can(...rights: string[]): boolean {
    const mine = this.access.current()?.companies[this.taxCode()] ?? [];
    return rights.every(r => mine.includes(r));
  }

  get canStoreLogin(): boolean { return this.access.current()?.role === 'OWNER' && this.can('SECRET:MANAGE'); }

  fixLogin(portal: LoginPortal): void {
    this.openSection.emit({ section: portal === 'GDT' ? 'INVOICES' : 'TAX' });
  }

  private loadSchedule(code: string): void {
    this.schedule.set(null);
    if (!this.can('EINVOICE:VIEW', 'ETAX:VIEW', 'GNT:VIEW')) return;
    // Không xem được lịch thì thôi, màn tổng quan vẫn dùng bình thường.
    this.etax.companySchedules(code).subscribe({
      next: list => { if (code === this.taxCode()) this.schedule.set(list?.find(s => s.enabled) ?? null); },
      error: () => {}
    });
  }
  private wanted: Record<string, string> | null = null;

  /** Back hoặc Tiến giữa các tháng, các phần của chính màn này. */
  private moveTo(v: Record<string, string>): void {
    if (v['nam'] && Number(v['nam']) !== this.year()) {
      this.wanted = v;
      this.year.set(Number(v['nam']));
      return;
    }
    const month = Number(v['thang']) || this.data()?.focusMonth || 0;
    this.month.set(month);
    const leavingWork = this.view() !== 'OVERVIEW';
    if (v['tab'] === 'QUESTIONS') this.openQuestions();
    else this.view.set(v['tab'] === 'FILES' && this.files().length ? 'FILES' : 'OVERVIEW');
    if (leavingWork && this.view() === 'OVERVIEW') void this.load();
  }

  constructor() {
    effect(() => {
      this.taxCode();
      this.year();
      untracked(() => {
        const draft = this.draft();
        const first = !this.opened;
        const saved = this.wanted ?? (first ? this.screens.initial('HOME') : {});
        this.wanted = null;
        // Đổi năm thì effect này chạy lại, nên giữ phần còn phải làm cho lần sau.
        const year = this.years.find(y => y === Number(saved['nam'])) ?? (first && !saved['nam'] && draft.year || this.year());
        if (year !== this.year()) {
          this.wanted = { ...saved, nam: String(year) };
          this.year.set(year);
          return;
        }
        const resume = first && (!!draft.busy() || draft.files().some(f => f.state === 'READY' || f.state === 'ERROR'));
        this.opened = true;
        this.data.set(null);
        // Làm xong ở tab khác quay về thì vẫn đứng ở tháng vừa bấm.
        this.month.set(Number(saved['thang']) || (first && draft.year === year ? draft.month : 0));
        if (!resume && !draft.busy()) this.files.set([]);
        this.view.set(resume && draft.files().length ? 'FILES' : saved['tab'] === 'QUESTIONS' ? 'QUESTIONS' : 'OVERVIEW');
        void this.load();
      });
    });
    effect(() => {
      const code = this.taxCode();
      untracked(() => this.loadSchedule(code));
    });
    this.screens.bind(s => s === 'HOME',
      () => ({ thang: this.month(), nam: this.year(), tab: this.view() === 'OVERVIEW' ? '' : this.view() }),
      v => this.moveTo(v));
    // Việc chạy nền từ màn hình khác vừa xong thì cập nhật lại bảng tháng.
    let seen = this.uploads.lastCompleted()?.tick ?? 0;
    effect(() => {
      const done = this.uploads.lastCompleted();
      if (!done || done.tick === seen || done.taxCode !== this.taxCode()) return;
      seen = done.tick;
      untracked(() => { if (!this.busy() && this.view() === 'OVERVIEW') void this.load(); });
    });
  }

  url(path = ''): string {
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

  /** Chọn từ ô tháng/năm. Khác năm thì tải lại rồi đứng đúng tháng vừa chọn. */
  pickMonth({ year, month }: { year: number; month: number }): void {
    this.selectMonth(month);
    if (year === this.year()) return;
    this.wanted = { nam: String(year), thang: String(month) };
    this.year.set(year);
  }

  onDragLeave(e: DragEvent): void {
    if (!(e.currentTarget as Node).contains(e.relatedTarget as Node | null)) this.dragging.set(false);
  }

  /** Bấm một ô là sang đúng chỗ làm việc đó, đúng tháng. Trả về null thì chỉ chọn tháng. */
  private cellAction(row: string, m: MonthOverview): MonthTargetAction | 'QUESTIONS' | null {
    const cell = m.cells[row];
    if (!m.ended || cell.text === 'Không có') return null;
    const closed = m.approvalStatus === 'APPROVED' || m.approvalStatus === 'SUBMITTED';
    switch (row) {
      case 'INVOICE':
      case 'TAX':
        return cell.status === 'WAIT' ? 'RUN' : cell.status === 'OK' ? 'VIEW' : null;
      case 'BANK':
      case 'PAYROLL':
        return cell.status === 'TODO' ? 'UPLOAD' : cell.status === 'NONE' ? null : 'VIEW';
      case 'CONTRACT':
        return cell.status === 'NONE' && !closed ? 'UPLOAD' : 'VIEW';
      case 'CLASSIFY':
        if (cell.status === 'NONE') return null;
        if (cell.status === 'OK') return 'VIEW';
        if (m.tasks.some(t => t.action === 'CLASSIFY')) return 'RUN';
        return this.canWrite() && m.tasks.some(t => t.action === 'ANSWER') ? 'QUESTIONS' : 'REVIEW';
      default:
        return cell.status === 'OK' ? 'EXPORT' : cell.status === 'WAIT' ? 'APPROVE' : null;
    }
  }

  cellHint(row: string, m: MonthOverview): string {
    const next: Record<string, string> = {
      RUN: row === 'TAX' ? 'Bấm để mở phần lấy tờ khai' : 'Bấm để web chạy ngay', UPLOAD: 'Bấm để gửi tài liệu', QUESTIONS: 'Bấm để trả lời',
      REVIEW: 'Bấm để xem các dòng cần kiểm tra', APPROVE: 'Bấm để sang phần duyệt', EXPORT: 'Bấm để sang phần xuất file', VIEW: 'Bấm để xem'
    };
    const action = this.cellAction(row, m);
    return action ? `${m.cells[row].detail}. ${next[action]}.` : m.cells[row].detail;
  }

  openCell(row: string, m: MonthOverview): void {
    this.selectMonth(m.month);
    const action = this.cellAction(row, m);
    if (!action) return;
    if (action === 'QUESTIONS') { this.openQuestions(); return; }
    // Đang đọc hoặc gửi tệp dở thì tháng của việc đó phải giữ nguyên.
    if (!this.busy()) {
      this.draft().year = this.year();
      this.draft().month = m.month;
    }
    // Back từ màn sắp mở phải về đúng tháng vừa bấm.
    this.screens.save('HOME', { thang: m.month, nam: this.year() });
    const section = ROWS.find(r => r.key === row)!.section;
    this.openSection.emit({ section, target: { section, year: this.year(), month: m.month, action } });
  }

  showOverview(): void {
    this.view.set('OVERVIEW');
    this.files.set([]);
    void this.load();
  }

  async runTask(task: MonthTask): Promise<void> {
    if (task.action === 'UPLOAD') this.fileInput()?.nativeElement.click();
    else if (task.action === 'ANSWER') this.openQuestions();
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
    this.draft().year = this.year();
    this.draft().month = this.month();
    try {
      const taxCode = this.taxCode();
      // Gửi từng nhóm nhỏ để không vượt giới hạn 100 MB mỗi lần.
      for (const group of this.chunks(picked)) {
        const form = new FormData();
        group.forEach(f => form.append('files', f, f.name));
        const results = await firstValueFrom(this.http.post<IntakeResult[]>(this.url('/inspect'), form, { params: { year: this.year(), month: this.month() } }));
        if (taxCode !== this.taxCode()) return;
        if (!this.banks().length) {
          this.banks.set(await firstValueFrom(this.http.get<{ code: string; shortName: string }[]>(`${apiBaseUrl()}/bank/catalog`)).catch(() => []));
        }
        this.files.update(list => [...list, ...results.map((r, i): IntakeFile => ({
          ...r, bankCode: r.bankCode === 'KHAC' ? '' : r.bankCode, accountNumber: r.accountNumber ?? '', askAccount: !r.accountNumber, id: this.nextId++, file: group[i],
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
    const batch = this.sendable();
    if (!batch.length) return;
    this.busy.set('SEND');
    this.error.set('');
    const bankMonths = new Set<string>();
    const payrollMonths = new Set<string>();
    let stopped = false;
    try {
      ({ stopped } = await this.managed('DRIVE', `Tài liệu (${batch.length} file)`, batch.length, async ctx => {
        for (const kind of ['BANK', 'STEP3', 'STEP4'] as const) {
          for (const group of this.chunks(batch.filter(f => f.choice.startsWith(kind)))) {
            if (!ctx.isCancelled()) await this.sendGroup(ctx, kind, group);
          }
        }
        const saved = this.files().filter(f => batch.some(b => b.id === f.id) && (f.state === 'SAVED' || f.state === 'REPLACED')).length;
        return { status: saved === batch.length ? 'SUCCESS' : saved ? 'PARTIAL' : 'ERROR', message: `Đã lưu ${saved}/${batch.length} file.` };
      }));
      for (const f of this.files()) {
        if (batch.some(b => b.id === f.id) && f.choice === 'BANK|' && (f.state === 'SAVED' || f.state === 'REPLACED')) bankMonths.add(`${f.year}-${f.month}`);
        if (batch.some(b => b.id === f.id) && f.choice.startsWith('STEP3') && (f.state === 'SAVED' || f.state === 'REPLACED')) payrollMonths.add(`${f.year}-${f.month}`);
      }
    } finally {
      this.busy.set('');
    }
    // Có sao kê hoặc bảng lương mới thì phân loại lại ngay để ra câu hỏi, khỏi bắt người dùng bấm thêm bước.
    const months = [...new Set([...bankMonths, ...payrollMonths])].map(k => k.split('-').map(Number)).filter(([y]) => y === this.year()).map(([, m]) => m);
    // Sao kê vừa lưu đã vào gói đồng bộ trên Drive, kéo về kho dữ liệu trên máy này.
    if (bankMonths.size) void this.vault.checkAndSyncBankFromDrive(this.taxCode()).catch(() => undefined);
    await this.load();
    if (months.length && !stopped) await this.classify(months);
  }

  /** Chạy qua thanh tiến trình chung để chuyển tab vẫn chạy tiếp và dừng được. */
  private managed(scope: 'DRIVE' | 'STEP5', label: string, count: number, job: (ctx: ManagedBatchContext) => Promise<{ status: 'SUCCESS' | 'PARTIAL' | 'ERROR'; message: string }>): Promise<{ stopped: boolean }> {
    return new Promise(resolve => this.uploads.runManagedBatch(scope, this.taxCode(), label, count, ctx => job(ctx).finally(() => resolve({ stopped: ctx.isCancelled() }))));
  }

  private async sendGroup(ctx: ManagedBatchContext, kind: 'BANK' | 'STEP3' | 'STEP4', group: IntakeFile[]): Promise<void> {
    const ids = new Set(group.map(f => f.id));
    this.files.update(list => list.map(f => ids.has(f.id) ? { ...f, state: 'SENDING', error: '' } : f));
    const form = new FormData();
    group.forEach(f => form.append('files', f.file, f.file.name));
    form.append('overridesJson', JSON.stringify(group.map(f => kind === 'BANK'
      ? { originalFileName: f.fileName, bankCode: f.bankCode, accountNumber: f.accountNumber.trim(), year: f.year, month: f.month }
      : { docType: f.choice.split('|')[1], partner: kind === 'STEP4' ? f.partner || f.fileName.replace(/\.[^.]+$/, '') : undefined, year: f.year, month: f.month })));
    const code = encodeURIComponent(this.taxCode());
    const url = kind === 'BANK'
      ? `${apiBaseUrl()}/bank/${code}/statements/upload`
      : `${apiBaseUrl()}/identity/drive/${code}/step-documents/${kind}/upload`;
    try {
      const res = await ctx.run(this.http.post<UploadBatchResult>(url, form));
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
      await this.managed('STEP5', `Phân loại tháng ${open.join(', ')}`, open.length, async ctx => {
        try {
          for (const month of open) {
            await ctx.run(this.http.post(this.step5Url('/run'), null, { params: { month, year: this.year(), preserveManualEdits: true } }));
          }
          this.notice.set(`Web đã phân loại xong tháng ${open.join(', ')}.`);
          return { status: 'SUCCESS', message: `Đã phân loại xong tháng ${open.join(', ')}.` };
        } catch (e) {
          this.fail(e, 'Web chưa phân loại được. Hãy thử lại.');
          return { status: 'ERROR', message: this.error() };
        }
      });
    } finally {
      this.busy.set('');
    }
    if (!this.error()) await this.load();
  }

  openQuestions(): void {
    this.error.set('');
    this.notice.set('');
    this.view.set('QUESTIONS');
  }

  async download(months: number[], allowBlocked = false): Promise<void> {
    this.busy.set('DOWNLOAD');
    this.error.set('');
    try {
      const blob = await firstValueFrom(this.http.get(this.step5Url('/export-amis-zip'), {
        params: { month: months[0], year: this.year(), months: months.join(','), allowBlocked }, responseType: 'blob'
      }));
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = `Bo_File_AMIS_${this.taxCode()}_T${months.map(m => String(m).padStart(2, '0')).join('-')}.${this.year()}.zip`;
      a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 1000);
    } catch (e: any) {
      const message = await httpErrorMessage(e, 'Chưa tải được file nhập MISA. Hãy thử lại.');
      if (e?.status === 409 && !allowBlocked) {
        if (confirm(`${message}\n\nVẫn tải file để xem?`)) await this.download(months, true);
        return;
      }
      this.error.set(message);
    } finally {
      this.busy.set('');
    }
  }
}
