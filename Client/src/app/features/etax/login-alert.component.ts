import { DatePipe } from '@angular/common';
import { Component, booleanAttribute, computed, input, output } from '@angular/core';
import { LoginPortal, LoginProblem, groupReasons } from './login-problem';

/** Báo web không vào được cổng thuế. Hiện tới khi đăng nhập lại được, không tự tắt. */
@Component({
  selector: 'app-login-alert',
  standalone: true,
  imports: [DatePipe],
  template: `
    @if (compact()) {
      <div class="bar" role="alert">
        <svg viewBox="0 0 24 24" fill="currentColor" aria-hidden="true"><path fill-rule="evenodd" d="M7 9V7a5 5 0 0 1 10 0v2h.500A2.500 2.500 0 0 1 20 11.500v8a2.500 2.500 0 0 1-2.500 2.500h-11A2.500 2.500 0 0 1 4 19.500v-8A2.500 2.500 0 0 1 6.500 9H7Zm2.500 0h5V7a2.500 2.500 0 0 0-5 0v2Zm2.500 4a1.600 1.600 0 0 0-.900 2.900V18h1.800v-2.100A1.600 1.600 0 0 0 12 13Z"/></svg>
        <p><b>{{ problem().missing ? 'Chưa kết nối cổng thuế' : 'Mất kết nối cổng thuế' }}</b><span>Dữ liệu mới chưa được cập nhật.</span></p>
        <details>
          <summary>Xem chi tiết</summary>
          <div class="more">
            @for (r of reasons(); track r) { <span>{{ r }}</span> }
            @if (problem().missing) { <span>Web chưa có mật khẩu cổng thuế của công ty này.</span> }
            @if (problem().at) { <span>Lần thử gần nhất: {{ problem().at | date:'HH:mm, dd/MM/yyyy' }}.</span> }
            @if (!canFixGdt() && !canFixTax()) { <span>Nhờ người có quyền đồng bộ nhập lại mật khẩu.</span> }
            @else if (!canStore()) { <span>Để lịch tự động chạy lại, nhờ chủ công ty lưu mật khẩu mới.</span> }
          </div>
        </details>
        <div class="acts">
          @if (fixable().length === 1) { <button type="button" (click)="fix.emit(fixable()[0])">{{ problem().missing ? 'Đăng nhập' : 'Đăng nhập lại' }}</button> }
          @else { @for (p of fixable(); track p) { <button type="button" (click)="fix.emit(p)">{{ p === 'GDT' ? 'Đăng nhập cổng hóa đơn' : 'Đăng nhập cổng thuế' }}</button> } }
        </div>
      </div>
    } @else {
    <div class="login-alert" role="alert">
      <span class="icon"><i class="fa-solid fa-lock" aria-hidden="true"></i></span>
      <div class="text">
        <b>{{ problem().missing ? 'Chưa có mật khẩu cổng thuế nên web chưa lấy được dữ liệu mới' : 'Web không đăng nhập được cổng thuế nên chưa lấy được dữ liệu mới' }}</b>
        @for (r of reasons(); track r) { <span>{{ r }}</span> }
        <span class="sub">
          @if (problem().at) { Lần thử gần nhất: {{ problem().at | date:'HH:mm, dd/MM/yyyy' }}. }
          @if (!canFixGdt() && !canFixTax()) { Nhờ người có quyền đồng bộ nhập lại mật khẩu. }
          @else if (!canStore()) { Để lịch tự động chạy lại, nhờ chủ công ty lưu mật khẩu mới. }
        </span>
      </div>
      <div class="acts">
        @if (canFixGdt() && problem().portals.includes('GDT')) { <button type="button" (click)="fix.emit('GDT')">Đăng nhập cổng hóa đơn</button> }
        @if (canFixTax() && problem().portals.includes('TAX')) { <button type="button" (click)="fix.emit('TAX')">Đăng nhập cổng thuế</button> }
      </div>
    </div>
    }`,
  styles: `
    :host { display: block; margin-bottom: 20px; }
    .login-alert { display: flex; align-items: center; flex-wrap: wrap; gap: 12px 14px; padding: 14px 18px; border: 1px solid var(--ui-danger-line); border-radius: 12px; background: #fff; color: var(--ui-body); font-size: 14px; line-height: 1.5; }
    .icon { flex: none; display: grid; place-items: center; width: 38px; height: 38px; border-radius: 10px; background: var(--ui-danger-soft); color: var(--ui-danger); font-size: 15px; }
    .text { flex: 1 1 280px; min-width: 0; display: grid; gap: 1px; overflow-wrap: anywhere; }
    b { font-size: 15px; font-weight: 700; color: var(--ui-ink); }
    .sub { color: var(--ui-sub); font-size: 13px; }
    .acts { display: flex; flex-wrap: wrap; gap: 8px; }
    button { min-height: 38px; padding: 0 16px; border: 1px solid var(--ui-danger); border-radius: 8px; background: #fff; color: var(--ui-danger); font: inherit; font-weight: 600; cursor: pointer; }
    button:hover { background: var(--ui-danger-soft); }
    .bar { display: flex; align-items: center; flex-wrap: wrap; gap: 8px 14px; padding: 9px 16px 9px 20px; border: 1px solid #f8b4b4; border-radius: 14px; background: #fff0f0; color: var(--ui-body); font-size: 15px; line-height: 1.45; }
    .bar svg { flex: none; width: 24px; height: 24px; color: var(--ui-danger); }
    .bar p { display: flex; flex-wrap: wrap; align-items: center; gap: 2px 14px; margin: 0; }
    .bar b { font-size: 16px; color: var(--ui-danger); }
    .bar p span { padding-left: 14px; border-left: 1px solid #e3a3a3; }
    .bar .acts { margin-left: auto; }
    .bar button { min-height: 40px; }
    details[open] { order: 9; flex-basis: 100%; }
    summary { display: inline-block; padding: 6px 2px; color: var(--ui-body); font-size: 14px; text-decoration: underline; text-underline-offset: 3px; cursor: pointer; list-style: none; }
    summary::-webkit-details-marker { display: none; }
    summary:focus-visible { outline: 3px solid var(--ui-danger-line); outline-offset: 2px; }
    .more { display: grid; gap: 2px; padding: 4px 0 6px; font-size: 14px; overflow-wrap: anywhere; }
    @media (max-width: 560px) { .bar p span { padding-left: 0; border-left: 0; } .bar .acts, .bar .acts button { width: 100%; } }
    button:focus-visible { outline: 3px solid var(--ui-danger-line); outline-offset: 2px; }
  `
})
export class LoginAlertComponent {
  readonly problem = input.required<LoginProblem>();
  /** Thanh một dòng cho Màn hình tổng quan, lý do nằm trong phần xem chi tiết. */
  readonly compact = input(false, { transform: booleanAttribute });
  readonly canFixGdt = input(false);
  readonly canFixTax = input(false);
  readonly canStore = input(true);
  readonly fix = output<LoginPortal>();
  readonly fixable = computed(() => this.problem().portals.filter(p => p === 'GDT' ? this.canFixGdt() : this.canFixTax()));
  readonly reasons = computed(() => groupReasons(this.problem().reasons));
}
