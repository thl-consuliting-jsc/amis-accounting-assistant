import { DatePipe } from '@angular/common';
import { Component, computed, input, output } from '@angular/core';
import { LoginPortal, LoginProblem, groupReasons } from './login-problem';

/** Báo web không vào được cổng thuế. Hiện tới khi đăng nhập lại được, không tự tắt. */
@Component({
  selector: 'app-login-alert',
  standalone: true,
  imports: [DatePipe],
  template: `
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
    </div>`,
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
    button:focus-visible { outline: 3px solid var(--ui-danger-line); outline-offset: 2px; }
  `
})
export class LoginAlertComponent {
  readonly problem = input.required<LoginProblem>();
  readonly canFixGdt = input(false);
  readonly canFixTax = input(false);
  readonly canStore = input(true);
  readonly fix = output<LoginPortal>();
  readonly reasons = computed(() => groupReasons(this.problem().reasons));
}
