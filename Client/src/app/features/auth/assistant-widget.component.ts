import { HttpClient } from '@angular/common/http';
import { Component, ElementRef, ViewChild, computed, inject, input, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../../core/api-base-url';

type Mode = 'kb' | 'choose' | 'none' | 'chat' | 'llm';

interface Reply { answer: string; mode: Mode; suggestions: string[]; section: string; }

interface ChatMsg {
  role: 'user' | 'assistant';
  text: string;
  mode?: Mode;
  section?: string;
  /** Câu hỏi đưa ra để bấm khi trợ lý chưa chắc ý. */
  choices?: string[];
  /** Câu người dùng đã hỏi, để gửi cho kỹ thuật khi trả lời chưa đúng. */
  asked?: string;
  rejected?: boolean;
  related?: string[];
}

interface Topic { group: string; question: string; answer: string; section: string; suggestions: string[]; }

const SECTION_NAMES: Record<string, string> = {
  HOME: 'Màn hình tổng quan', INVOICES: 'Hóa đơn điện tử', TAX: 'Tờ khai, giấy nộp tiền', BANK: 'Sao kê ngân hàng', STEP3: 'Bảng lương, BHXH',
  STEP4: 'Hợp đồng, NT, QT', STEP5: 'Phân loại & hạch toán', MASTER_A: 'Dữ liệu nền', SCHEDULES: 'Lịch đồng bộ', DRIVE: 'Kho Google Drive', IAM: 'Quản trị tài khoản'
};
const HELLO = 'Chào bạn! Bạn đang vướng ở đâu? Cứ gõ như đang nói chuyện, không dấu cũng được. Chưa biết hỏi gì thì mở **Câu hỏi thường gặp**.';
const STARTERS = ['Màn này để làm gì?', 'Mới dùng thì làm gì trước?', 'Gửi tài liệu ở đâu, gửi thế nào?', 'Trả lời các khoản tiền web hỏi thế nào?'];

@Component({
  selector: 'app-assistant-widget',
  standalone: true,
  styles: [`
    button { font: inherit; }
    .ai-fab { position: fixed; right: 20px; bottom: 20px; z-index: 1100; border: 0; border-radius: 999px; background: var(--ui-primary); color: #fff; padding: 11px 16px; font-size: 14px; font-weight: 700; cursor: pointer; display: inline-flex; align-items: center; gap: 8px; box-shadow: 0 8px 22px rgba(7, 94, 97, .3); }
    .ai-fab:hover { background: var(--ui-primary-dark); }
    @media (max-width: 640px), (max-height: 480px) { .ai-fab { right: 12px; bottom: 12px; width: 46px; height: 46px; padding: 0; justify-content: center; } .ai-fab .ai-fab-text { display: none; } }
    .ai-panel { position: fixed; right: 20px; bottom: 72px; z-index: 1100; width: min(410px, calc(100vw - 28px)); height: min(600px, calc(100dvh - 96px)); background: #fff; border: 1px solid var(--ui-border-strong); border-radius: 12px; box-shadow: 0 20px 50px rgba(15, 23, 42, .22); display: flex; flex-direction: column; overflow: hidden; }
    .ai-head { background: var(--ui-primary-dark); color: #fff; padding: 12px 14px 0; }
    .ai-title { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
    .ai-title strong { font-size: 16px; }
    .ai-icon-btn { background: rgba(255,255,255,.16); border: 0; color: #fff; border-radius: 8px; padding: 5px 9px; font-size: 13px; font-weight: 600; cursor: pointer; margin-left: 4px; }
    .ai-icon-btn:hover { background: rgba(255,255,255,.28); }
    .ai-tabs { display: flex; gap: 4px; margin-top: 10px; }
    .ai-tabs button { border: 0; background: transparent; color: #d5ebe9; padding: 8px 12px; font-size: 13px; font-weight: 600; border-radius: 8px 8px 0 0; cursor: pointer; }
    .ai-tabs button[aria-pressed="true"] { background: #fff; color: var(--ui-primary-dark); }
    .ai-body { flex: 1; overflow-y: auto; padding: 14px; background: var(--ui-surface); }
    .ai-messages { display: flex; flex-direction: column; gap: 10px; }
    .ai-msg { max-width: 92%; padding: 10px 12px; border-radius: 12px; font-size: 14px; line-height: 1.55; word-break: break-word; }
    .ai-msg.user { align-self: flex-end; background: var(--ui-primary); color: #fff; white-space: pre-wrap; }
    .ai-msg.assistant { align-self: flex-start; background: #fff; color: var(--ui-ink); border: 1px solid var(--ui-border); }
    .ai-answer { white-space: pre-line; }
    .ai-choices { display: flex; flex-direction: column; gap: 6px; margin-top: 10px; }
    .ai-choices button, .faq-q { text-align: left; border: 1px solid #b9d3d6; background: #fff; color: var(--ui-primary-dark); border-radius: 8px; padding: 9px 11px; font-size: 14px; font-weight: 600; cursor: pointer; }
    .ai-choices button:hover, .faq-q:hover { background: var(--ui-softer); }
    .ai-tools { display: flex; flex-wrap: wrap; align-items: center; gap: 6px 12px; margin-top: 10px; }
    .ai-open { border: 0; background: var(--ui-primary); color: #fff; border-radius: 8px; padding: 7px 11px; font-size: 13px; font-weight: 700; cursor: pointer; }
    .ai-link { border: 0; background: none; padding: 4px 0; color: var(--ui-sub); font-size: 13px; text-decoration: underline; cursor: pointer; }
    .ai-mode { font-size: 12px; color: var(--ui-muted); margin-top: 6px; }
    .ai-chips { display: flex; flex-wrap: wrap; gap: 6px; padding: 9px 12px; border-top: 1px solid var(--ui-border); max-height: 116px; overflow-y: auto; }
    .ai-chip { border: 1px solid var(--ui-border-strong); background: var(--ui-softer); color: var(--ui-primary-dark); border-radius: 8px; padding: 5px 10px; font-size: 13px; font-weight: 600; cursor: pointer; text-align: left; }
    .ai-chip:hover { background: var(--ui-soft); }
    .ai-form { display: flex; gap: 8px; padding: 10px 12px; border-top: 1px solid var(--ui-border); }
    .ai-input { flex: 1; min-width: 0; border: 1px solid #94a3b8; border-radius: 8px; padding: 9px 11px; font: inherit; font-size: 14px; color: var(--ui-ink); box-sizing: border-box; }
    .ai-send { border: 0; background: var(--ui-primary); color: #fff; border-radius: 8px; padding: 8px 14px; font-size: 14px; font-weight: 700; cursor: pointer; }
    button:disabled { opacity: .5; cursor: not-allowed; }
    button:focus-visible, input:focus-visible, summary:focus-visible { outline: 2px solid var(--ui-bright); outline-offset: 1px; }
    .faq-find { width: 100%; margin-bottom: 10px; }
    details { background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; margin-bottom: 8px; }
    summary { padding: 11px 12px; font-size: 14px; font-weight: 700; color: var(--ui-ink); cursor: pointer; }
    summary small { font-weight: 500; color: var(--ui-muted); }
    .faq-list { display: flex; flex-direction: column; gap: 6px; padding: 0 10px 10px; }
  `],
  template: `
    @if (open()) {
      <section class="ai-panel" role="dialog" aria-label="Trợ lý AI hướng dẫn sử dụng" (keydown.escape)="open.set(false)">
        <div class="ai-head">
          <div class="ai-title">
            <strong>Trợ lý AI</strong>
            <div>
              <button type="button" class="ai-icon-btn" title="Web chỉ vào từng nút trên màn hình" (click)="open.set(false); openTour.emit()">Chỉ từng nút</button>
              <button type="button" class="ai-icon-btn" aria-label="Thu gọn" (click)="open.set(false)">×</button>
            </div>
          </div>
          <div class="ai-tabs">
            <button type="button" [attr.aria-pressed]="view() === 'CHAT'" (click)="view.set('CHAT'); scrollToEnd()">Hỏi đáp</button>
            <button type="button" [attr.aria-pressed]="view() === 'FAQ'" (click)="showFaq()">Câu hỏi thường gặp</button>
          </div>
        </div>

        @if (view() === 'CHAT') {
          <div class="ai-body" #scrollBox>
            <div class="ai-messages" aria-live="polite">
              @for (m of messages(); track $index) {
                <div class="ai-msg {{ m.role }}">
                  @if (m.role === 'user') { {{ m.text }} } @else {
                    <div class="ai-answer" [innerHTML]="format(m.text)"></div>
                    @if (m.choices?.length) {
                      <div class="ai-choices">
                        @for (c of m.choices; track c) { <button type="button" [disabled]="busy()" (click)="send(c)">{{ c }}</button> }
                      </div>
                    }
                    @if (m.mode === 'llm') { <div class="ai-mode">AI trực tuyến trả lời dựa trên hướng dẫn, bạn nên kiểm tra lại.</div> }
                    @if (m.asked) {
                      <div class="ai-tools">
                        @if (canOpen(m.section)) { <button type="button" class="ai-open" (click)="go(m.section!)">Mở {{ names[m.section!] }}</button> }
                        @if (m.section === 'TOUR') { <button type="button" class="ai-open" (click)="open.set(false); openTour.emit()">Chỉ từng nút</button> }
                        @if (m.section === 'FEEDBACK' || m.mode === 'choose' || m.rejected) {
                          <button type="button" class="ai-link" (click)="report(m.asked)">Gửi câu này cho kỹ thuật</button>
                        } @else {
                          <button type="button" class="ai-link" [disabled]="busy()" (click)="reject($index)">Chưa đúng ý tôi</button>
                        }
                      </div>
                    }
                  }
                </div>
              }
              @if (busy()) { <div class="ai-msg assistant">Đang tìm…</div> }
            </div>
          </div>
          @if (suggestions().length) {
            <div class="ai-chips" aria-label="Câu hỏi liên quan">
              @for (s of suggestions(); track s) { <button type="button" class="ai-chip" [disabled]="busy()" (click)="send(s)">{{ s }}</button> }
            </div>
          }
          <form class="ai-form" (submit)="$event.preventDefault(); send(draft())">
            <input type="text" class="ai-input" maxlength="1000" placeholder="Ví dụ: gửi sao kê ở đâu" aria-label="Câu hỏi của bạn" [value]="draft()" (input)="draft.set($any($event.target).value)" />
            <button type="submit" class="ai-send" [disabled]="busy() || !draft().trim()">Hỏi</button>
          </form>
        } @else {
          <div class="ai-body">
            @if (faqError()) {
              <p role="alert">Chưa tải được danh sách. <button type="button" class="ai-link" (click)="showFaq()">Tải lại</button></p>
            } @else {
              <input type="search" class="ai-input faq-find" placeholder="Tìm trong câu hỏi" aria-label="Tìm trong câu hỏi thường gặp" [value]="find()" (input)="find.set($any($event.target).value)" />
              @for (g of groups(); track g.name) {
                <details [open]="!!find().trim()">
                  <summary>{{ g.name }} <small>{{ g.topics.length }} câu</small></summary>
                  <div class="faq-list">
                    @for (t of g.topics; track t.question) { <button type="button" class="faq-q" (click)="show(t)">{{ t.question }}</button> }
                  </div>
                </details>
              } @empty { <p>{{ topics().length ? 'Không có câu nào khớp. Thử hỏi ở mục Hỏi đáp.' : 'Đang tải…' }}</p> }
            }
          </div>
        }
      </section>
    }

    <button type="button" class="ai-fab" data-tour="btn-assistant" [attr.aria-label]="open() ? 'Ẩn Trợ lý AI' : 'Trợ lý AI'" [attr.aria-expanded]="open()" (click)="open.set(!open())">
      <i class="fa-solid fa-wand-magic-sparkles" aria-hidden="true"></i>
      <span class="ai-fab-text">{{ open() ? 'Ẩn Trợ lý AI' : 'Trợ lý AI' }}</span>
    </button>
  `
})
export class AssistantWidgetComponent {
  private readonly http = inject(HttpClient);
  readonly screen = input<string>('');
  /** Các màn hình tài khoản này mở được. */
  readonly sections = input<string[]>([]);
  readonly openTour = output<void>();
  readonly openSection = output<string>();
  readonly openFeedback = output<string>();

  @ViewChild('scrollBox') private scrollBox?: ElementRef<HTMLDivElement>;

  readonly names = SECTION_NAMES;
  readonly open = signal(false);
  readonly view = signal<'CHAT' | 'FAQ'>('CHAT');
  readonly busy = signal(false);
  readonly draft = signal('');
  readonly suggestions = signal<string[]>(STARTERS);
  readonly messages = signal<ChatMsg[]>([{ role: 'assistant', text: HELLO }]);

  readonly topics = signal<Topic[]>([]);
  readonly faqError = signal(false);
  readonly find = signal('');
  readonly groups = computed(() => {
    const words = plain(this.find()).split(' ').filter(Boolean);
    const groups = new Map<string, Topic[]>();
    for (const t of this.topics()) {
      const text = plain(`${t.question} ${t.answer}`);
      if (words.every(w => text.includes(w))) groups.set(t.group, [...(groups.get(t.group) ?? []), t]);
    }
    return [...groups].map(([name, topics]) => ({ name, topics }));
  });

  canOpen(section?: string): boolean {
    return !!section && section !== this.screen() && this.sections().includes(section);
  }

  go(section: string): void {
    // Trên điện thoại khung trò chuyện che gần hết màn hình vừa mở.
    if (window.innerWidth < 768) this.open.set(false);
    this.openSection.emit(section);
  }

  report(asked: string): void {
    this.open.set(false);
    this.openFeedback.emit(`Tôi hỏi Trợ lý AI nhưng chưa có câu trả lời phù hợp:\n"${asked}"`);
  }

  reject(index: number): void {
    const asked = this.messages()[index].asked!;
    this.messages.update(list => [
      ...list.map((m, i) => i === index ? { ...m, rejected: true } : m),
      { role: 'assistant', text: 'Bạn chọn câu gần ý nhất nhé. Không có câu nào đúng thì gửi cho kỹ thuật.', choices: this.messages()[index].related, asked, mode: 'choose' }
    ]);
    this.suggestions.set([]);
    this.scrollToEnd();
  }

  async showFaq(): Promise<void> {
    this.view.set('FAQ');
    if (this.topics().length) return;
    this.faqError.set(false);
    try {
      this.topics.set(await firstValueFrom(this.http.get<Topic[]>(apiBaseUrl() + '/assistant/topics')));
    } catch {
      this.faqError.set(true);
    }
  }

  show(t: Topic): void {
    this.view.set('CHAT');
    this.messages.update(list => [...list, { role: 'user', text: t.question }]);
    this.receive({ answer: t.answer, mode: 'kb', suggestions: t.suggestions, section: t.section }, t.question);
  }

  async send(raw: string): Promise<void> {
    const question = raw.trim();
    if (!question || this.busy()) return;
    const history = this.messages().slice(-6).map(m => ({ role: m.role, text: m.text.slice(0, 500) }));
    this.draft.set('');
    this.messages.update(list => [...list, { role: 'user', text: question }]);
    this.busy.set(true);
    this.scrollToEnd();
    try {
      this.receive(await firstValueFrom(this.http.post<Reply>(apiBaseUrl() + '/assistant/ask', { question, screen: this.screen(), history })), question);
    } catch (e: any) {
      this.draft.set(question);
      this.messages.update(list => [...list, { role: 'assistant', text: e?.error?.message || 'Chưa kết nối được Trợ lý AI. Câu hỏi vẫn còn trong ô nhập, bạn bấm Hỏi lại.' }]);
    } finally {
      this.busy.set(false);
      this.scrollToEnd();
    }
  }

  private receive(r: Reply, asked: string): void {
    const choose = r.mode === 'choose';
    this.messages.update(list => [...list, { role: 'assistant', text: r.answer, mode: r.mode, section: r.section, choices: choose ? r.suggestions : undefined, related: r.suggestions, asked: r.mode === 'chat' ? undefined : asked }]);
    this.suggestions.set(choose ? [] : r.suggestions);
    this.scrollToEnd();
  }

  format(raw: string): string {
    return raw.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
      .replace(/\*\*([^*\n]+)\*\*/g, '<strong>$1</strong>').replace(/^- /gm, '• ');
  }

  /** Câu trả lời dài thì cho thấy từ đầu, không nhảy xuống cuối. */
  scrollToEnd(): void {
    setTimeout(() => {
      const box = this.scrollBox?.nativeElement;
      const mine = box?.querySelectorAll<HTMLElement>('.ai-msg.user');
      const last = mine?.[mine.length - 1];
      if (box) box.scrollTop += last ? last.getBoundingClientRect().top - box.getBoundingClientRect().top - 8 : 0;
    }, 30);
  }
}

const plain = (s: string) => s.normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/đ/gi, 'd').toLowerCase();
