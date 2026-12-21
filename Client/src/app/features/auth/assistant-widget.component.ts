import { Component, ElementRef, ViewChild, inject, input, output, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../../core/api-base-url';

interface ChatMsg {
  role: 'user' | 'assistant';
  text: string;
  mode?: string;
}

@Component({
  selector: 'app-assistant-widget',
  standalone: true,
  styles: [`
    .ai-fab { position: fixed; right: 20px; bottom: 20px; z-index: 1100; border: 0; border-radius: 999px; background: linear-gradient(135deg, #064e52, #0f766e); color: #fff; padding: 11px 16px; font-size: 13.5px; font-weight: 700; cursor: pointer; display: inline-flex; align-items: center; gap: 8px; box-shadow: 0 10px 26px rgba(7, 94, 97, .32); transition: transform .15s ease, box-shadow .15s ease; }
    .ai-fab:hover { transform: translateY(-2px); box-shadow: 0 14px 30px rgba(7, 94, 97, .4); }
    .ai-panel { position: fixed; right: 20px; bottom: 72px; z-index: 1100; width: min(390px, calc(100vw - 28px)); height: min(540px, calc(100vh - 110px)); background: #fff; border: 1px solid #cbd5e1; border-radius: 16px; box-shadow: 0 20px 50px rgba(15, 23, 42, .22); display: flex; flex-direction: column; overflow: hidden; animation: aiIn .16s ease-out; }
    @keyframes aiIn { from { opacity: 0; transform: translateY(10px) scale(.98); } to { opacity: 1; transform: translateY(0) scale(1); } }
    .ai-head { background: linear-gradient(135deg, #064e52, #0f766e); color: #fff; padding: 13px 16px; display: flex; align-items: center; justify-content: space-between; gap: 8px; }
    .ai-head-left { display: flex; align-items: center; gap: 9px; }
    .ai-head strong { display: block; font-size: 14px; line-height: 1.2; }
    .ai-head span { display: block; font-size: 11px; opacity: .85; }
    .ai-head-actions { display: flex; gap: 4px; }
    .ai-icon-btn { background: rgba(255,255,255,.16); border: 0; color: #fff; border-radius: 8px; padding: 5px 8px; font-size: 12px; font-weight: 600; cursor: pointer; }
    .ai-icon-btn:hover { background: rgba(255,255,255,.28); }
    .ai-messages { flex: 1; overflow-y: auto; padding: 14px; display: flex; flex-direction: column; gap: 10px; background: #f8fafc; }
    .ai-msg { max-width: 88%; padding: 9px 12px; border-radius: 12px; font-size: 13px; line-height: 1.5; white-space: pre-wrap; word-break: break-word; }
    .ai-msg.user { align-self: flex-end; background: #0f766e; color: #fff; border-bottom-right-radius: 4px; }
    .ai-msg.assistant { align-self: flex-start; background: #fff; color: #1e293b; border: 1px solid #e2e8f0; border-bottom-left-radius: 4px; }
    .ai-msg code { background: #f1f5f9; color: #0f766e; padding: 1px 5px; border-radius: 5px; font-size: 12px; font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace; }
    .ai-chips { display: flex; flex-wrap: wrap; gap: 6px; padding: 8px 12px; border-top: 1px solid #e2e8f0; background: #fff; }
    .ai-chip { border: 1px solid #c9dce3; background: #f0fdfa; color: #075e61; border-radius: 999px; padding: 4px 10px; font-size: 11.5px; font-weight: 600; cursor: pointer; }
    .ai-chip:hover { background: #ccfbf1; }
    .ai-form { display: flex; align-items: center; gap: 8px; padding: 10px 12px; border-top: 1px solid #e2e8f0; background: #fff; }
    .ai-input { flex: 1; border: 1px solid #cbd5e1; border-radius: 10px; padding: 8px 11px; font-size: 13px; outline: none; color: #0f172a; }
    .ai-input:focus { border-color: #0f766e; box-shadow: 0 0 0 2px rgba(15, 118, 110, .14); }
    .ai-send { border: 0; background: #0f766e; color: #fff; border-radius: 10px; padding: 8px 13px; font-size: 13px; font-weight: 700; cursor: pointer; }
    .ai-send:disabled { opacity: .5; cursor: not-allowed; }
    .ai-mode { font-size: 10.5px; color: #64748b; margin-top: 4px; }
  `],
  template: `
    @if (open()) {
      <section class="ai-panel" role="dialog" aria-label="Trợ lý AI hướng dẫn sử dụng">
        <div class="ai-head">
          <div class="ai-head-left">
            <i class="fa-solid fa-wand-magic-sparkles" aria-hidden="true"></i>
            <div>
              <strong>Trợ lý AI THL</strong>
              <span>Hỏi mọi thao tác trong website</span>
            </div>
          </div>
          <div class="ai-head-actions">
            <button type="button" class="ai-icon-btn" title="Xem hướng dẫn từng bước" (click)="openTour.emit()">Hướng dẫn</button>
            <button type="button" class="ai-icon-btn" title="Xóa hội thoại" (click)="clear()">Xóa</button>
            <button type="button" class="ai-icon-btn" aria-label="Thu gọn" (click)="open.set(false)">×</button>
          </div>
        </div>

        <div class="ai-messages" #scrollBox>
          @for (m of messages(); track $index) {
            <div class="ai-msg" [class.user]="m.role === 'user'" [class.assistant]="m.role === 'assistant'">
              @if (m.role === 'assistant') {
                <div [innerHTML]="formatMessage(m.text)"></div>
              } @else {
                <div>{{ m.text }}</div>
              }
              @if (m.role === 'assistant' && m.mode === 'llm') {
                <div class="ai-mode">Trả lời bằng AI trực tuyến</div>
              }
            </div>
          }
          @if (busy()) {
            <div class="ai-msg assistant" style="opacity:.7;">Đang trả lời...</div>
          }
        </div>

        <div class="ai-chips">
          @for (s of suggestions(); track s) {
            <button type="button" class="ai-chip" [disabled]="busy()" (click)="send(s)">{{ s }}</button>
          }
        </div>

        <form class="ai-form" (submit)="$event.preventDefault(); send(draft())">
          <input
            type="text"
            class="ai-input"
            placeholder="Nhập câu hỏi của bạn..."
            [value]="draft()"
            [disabled]="busy()"
            (input)="draft.set($any($event.target).value)" />
          <button type="submit" class="ai-send" [disabled]="busy() || !draft().trim()">Gửi</button>
        </form>
      </section>
    }

    <button type="button" class="ai-fab" data-tour="btn-assistant" (click)="open.set(!open())">
      <i class="fa-solid fa-wand-magic-sparkles" aria-hidden="true"></i>
      <span>{{ open() ? 'Ẩn Trợ lý AI' : 'Trợ lý AI' }}</span>
    </button>
  `
})
export class AssistantWidgetComponent {
  private readonly http = inject(HttpClient);
  readonly activeTaxCode = input<string>('');
  readonly openTour = output<void>();

  @ViewChild('scrollBox') private scrollBox?: ElementRef<HTMLDivElement>;

  readonly open = signal(false);
  readonly busy = signal(false);
  readonly draft = signal('');
  readonly suggestions = signal<string[]>([
    'Cách tải sao kê ngân hàng & xem trước tệp?',
    'Tải tệp lên Drive chạy nền hoạt động sao?',
    'Cấu trúc thư mục Google Drive theo năm?',
    'Cách đồng bộ hóa đơn điện tử?'
  ]);
  readonly messages = signal<ChatMsg[]>([
    {
      role: 'assistant',
      text: 'Xin chào! Bạn muốn hỏi gì về cách sử dụng website (Hóa đơn, Tờ khai, Sao kê ngân hàng, Bảng lương/BHXH, Hợp đồng, Xem trước tệp, Kho Google Drive, Tải chạy nền, Phân quyền…)? Cứ gõ tự nhiên, mình sẵn sàng hỗ trợ.'
    }
  ]);

  clear(): void {
    this.messages.set([
      {
        role: 'assistant',
        text: 'Đã làm mới cuộc trò chuyện. Bạn cần hỗ trợ gì tiếp theo?'
      }
    ]);
  }

  formatMessage(raw: string): string {
    const escaped = (raw || '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;');
    return escaped
      .replace(/\*\*([^*\n]+)\*\*/g, '<strong>$1</strong>')
      .replace(/`([^`\n]+)`/g, '<code>$1</code>')
      .replace(/\*([^*\n]+)\*/g, '<em>$1</em>');
  }

  async send(raw: string): Promise<void> {
    const question = (raw || '').trim();
    if (!question || this.busy()) return;
    const history = this.messages()
      .slice(-6)
      .map(m => ({ role: m.role, text: m.text }));
    this.draft.set('');
    this.messages.update(list => [...list, { role: 'user', text: question }]);
    this.scrollToBottom();
    this.busy.set(true);
    try {
      const res = await firstValueFrom(
        this.http.post<{ answer: string; mode: string; suggestions?: string[] }>(
          apiBaseUrl() + '/assistant/ask',
          {
            question,
            currentPage: location.pathname,
            activeTaxCode: this.activeTaxCode(),
            history
          }
        )
      );
      if (res.suggestions?.length) this.suggestions.set(res.suggestions);
      this.messages.update(list => [
        ...list,
        { role: 'assistant', text: res.answer || '', mode: res.mode }
      ]);
    } catch (e: any) {
      this.messages.update(list => [
        ...list,
        {
          role: 'assistant',
          text: e?.error?.message || 'Chưa kết nối được Trợ lý AI. Vui lòng thử lại sau.'
        }
      ]);
    } finally {
      this.busy.set(false);
      this.scrollToBottom();
    }
  }

  private scrollToBottom(): void {
    setTimeout(() => {
      const el = this.scrollBox?.nativeElement;
      if (el) el.scrollTop = el.scrollHeight;
    }, 30);
  }
}
