import { DatePipe } from '@angular/common';
import { Component, input, output } from '@angular/core';
import { LoginPortal, LoginProblem } from './login-problem';

/** Báo web không vào được cổng thuế. Hiện tới khi đăng nhập lại được, không tự tắt. */
@Component({
  selector: 'app-login-alert',
  standalone: true,
  imports: [DatePipe],
  template: `
    <div class="login-alert" role="alert">
      <i class="fa-solid fa-triangle-exclamation" aria-hidden="true"></i>
      <div class="text">
        <b>{{ problem().missing ? 'Chưa đồng bộ được: chưa có mật khẩu cổng thuế' : 'Chưa đồng bộ được: web không đăng nhập được cổng thuế' }} (MST {{ taxCode() }})</b>
        @for (r of problem().reasons; track r) { <span>{{ r }}</span> }
        <span class="sub">
          @if (problem().at) { Lần chạy {{ problem().at | date:'HH:mm dd/MM/yyyy' }}. }
          Dữ liệu mới từ cổng thuế có thể đang thiếu.
          @if (!canFixGdt() && !canFixTax()) { Nhờ người có quyền đồng bộ nhập lại mật khẩu. }
          @else if (!canStore()) { Nhờ chủ công ty lưu lại mật khẩu để lịch tự động chạy được. }
        </span>
      </div>
      <div class="acts">
        @if (canFixGdt() && problem().portals.includes('GDT')) { <button type="button" (click)="fix.emit('GDT')">Đăng nhập cổng hóa đơn</button> }
        @if (canFixTax() && problem().portals.includes('TAX')) { <button type="button" (click)="fix.emit('TAX')">Đăng nhập cổng thuế</button> }
      </div>
    </div>`,
  styles: `
    .login-alert { display: flex; align-items: flex-start; flex-wrap: wrap; gap: 12px; margin-bottom: 12px; padding: 12px 16px; border: 1px solid var(--ui-danger-line); border-left: 4px solid var(--ui-danger); border-radius: 10px; background: var(--ui-danger-soft); color: #7f1d1d; font-size: 14px; line-height: 1.45; }
    i { margin-top: 3px; color: var(--ui-danger); }
    .text { flex: 1 1 260px; min-width: 0; display: grid; gap: 2px; overflow-wrap: anywhere; }
    .sub { font-size: 13px; }
    .acts { display: flex; flex-wrap: wrap; gap: 8px; }
    button { min-height: 36px; padding: 0 14px; border: 0; border-radius: 8px; background: var(--ui-danger); color: #fff; font: inherit; font-weight: 600; cursor: pointer; }
    button:focus-visible { outline: 3px solid var(--ui-danger-line); outline-offset: 2px; }
  `
})
export class LoginAlertComponent {
  readonly problem = input.required<LoginProblem>();
  readonly taxCode = input.required<string>();
  readonly canFixGdt = input(false);
  readonly canFixTax = input(false);
  readonly canStore = input(true);
  readonly fix = output<LoginPortal>();
}
