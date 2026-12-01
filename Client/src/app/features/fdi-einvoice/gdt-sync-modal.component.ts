import { CommonModule } from '@angular/common';
import { Component, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { DomSanitizer, SafeUrl } from '@angular/platform-browser';
import { FdiEInvoiceService } from './fdi-einvoice.service';
import { FdiSyncRequest } from './fdi-einvoice.models';

@Component({
  selector: 'app-gdt-sync-modal', standalone: true, imports: [CommonModule, FormsModule],
  template: `
    <div class="shade" (click)="closed.emit()">
      <section class="dialog" role="dialog" aria-modal="true" aria-labelledby="sync-title" (click)="$event.stopPropagation()">
        <header><div><span class="eyebrow">CỔNG TỔNG CỤC THUẾ</span><h2 id="sync-title">Đồng bộ hóa đơn</h2><p>Đăng nhập hoặc dùng token, sau đó chọn kỳ dữ liệu cần lấy.</p></div><button class="close" (click)="closed.emit()" aria-label="Đóng">×</button></header>
        <div class="body">
          <div class="fields two"><label>Tên đăng nhập<input [(ngModel)]="username" autocomplete="username" placeholder="Mã số thuế / tài khoản"></label><label>Mật khẩu<input [(ngModel)]="password" type="password" autocomplete="current-password"></label></div>
          <div class="captcha-row"><div class="captcha">@if (captchaUrl()) { <img [src]="captchaUrl()" alt="Mã CAPTCHA" /> } @else { <span>Chưa tải CAPTCHA</span> }</div><button class="subtle" (click)="refreshCaptcha()">Tải mã mới</button><label>Mã CAPTCHA<input [(ngModel)]="captchaValue" placeholder="Nhập mã trên hình"></label></div>
          <button class="secondary" (click)="login()" [disabled]="busy()">Đăng nhập GDT</button>
          <div class="divider">HOẶC DÁN TOKEN</div>
          <label>Token GDT<input [(ngModel)]="token" type="password" placeholder="Bearer token từ phiên đăng nhập hiện tại"></label>
          <div class="fields two"><label>Từ ngày<input [(ngModel)]="dateFrom" type="date"></label><label>Đến ngày<input [(ngModel)]="dateTo" type="date"></label></div>
          <label>Loại hóa đơn<select [(ngModel)]="invoiceType"><option value="ALL">Cả bán ra và mua vào</option><option value="OUT">Bán ra</option><option value="IN">Mua vào</option></select></label>
          <label>Chia khoảng ngày<select [(ngModel)]="windowDays"><option [ngValue]="5">5 ngày</option><option [ngValue]="7">7 ngày</option><option [ngValue]="10">10 ngày</option></select></label>
          <label class="check"><input [(ngModel)]="downloadXml" type="checkbox"> Tải XML gốc khi đồng bộ</label>
          <label class="check"><input [(ngModel)]="forceRefresh" type="checkbox"> Kéo lại cả các khoảng đã hoàn tất</label>
          <p>Đồng bộ chạy nền. Mỗi khoảng được đánh dấu sau khi tải và lưu xong; bạn có thể đóng trang và xem lại tiến độ sau.</p>
          @if (message()) { <p class="message" [class.error]="error()">{{message()}}</p> }
        </div>
        <footer><button class="subtle" (click)="closed.emit()">Đóng</button><button class="primary" (click)="start()" [disabled]="busy() || !token.trim() || !dateFrom || !dateTo">{{busy() ? 'Đang xử lý…' : 'Bắt đầu đồng bộ'}}</button></footer>
      </section>
    </div>`,
  styles: [`
    .shade{position:fixed;inset:0;z-index:1100;background:rgba(12,36,49,.62);display:grid;place-items:center;padding:18px}
    .dialog{width:min(650px,100%);max-height:94vh;overflow:auto;background:#fff;border-radius:20px;box-shadow:0 24px 80px #09212b55;color:#17313c}
    header{display:flex;justify-content:space-between;padding:26px 28px 16px;border-bottom:1px solid #e4edf0}h2{font-size:23px;margin:4px 0}p{margin:0;color:#627983;font-size:13px}.eyebrow{color:#0b827f;letter-spacing:.13em;font-size:11px;font-weight:800}.close{border:0;background:transparent;font-size:28px;color:#6e848b;cursor:pointer}.body{padding:22px 28px;display:grid;gap:17px}label{display:grid;gap:6px;color:#38515c;font-size:12px;font-weight:700}input,select{width:100%;border:1px solid #cddde1;border-radius:9px;padding:10px 12px;background:#fff;color:#17313c;font:inherit}.fields{display:grid;gap:12px}.two{grid-template-columns:1fr 1fr}.captcha-row{display:flex;gap:10px;align-items:end}.captcha{height:48px;min-width:145px;border:1px solid #cddde1;border-radius:9px;display:grid;place-items:center;overflow:hidden}.captcha img{max-width:100%;height:100%}.captcha-row label{flex:1}.divider{text-align:center;color:#8aa0a9;font-size:11px;font-weight:800;letter-spacing:.12em}.check{display:flex;align-items:center;gap:8px}.check input{width:auto}.message{background:#e8f8f4;color:#166c60;padding:10px;border-radius:8px}.message.error{background:#fff0ee;color:#b44335}footer{display:flex;justify-content:flex-end;gap:10px;padding:16px 28px 24px;border-top:1px solid #e4edf0}button{cursor:pointer;font:inherit;font-weight:700}.primary,.secondary{background:#0b7577;color:white;border:0;border-radius:9px;padding:11px 17px}.secondary{justify-self:start}.subtle{border:1px solid #ccdce0;background:#fff;border-radius:9px;padding:10px 14px;color:#42616a}button:disabled{opacity:.55;cursor:wait}@media(max-width:580px){.two{grid-template-columns:1fr}.captcha-row{flex-wrap:wrap}.dialog{max-height:96vh}header,.body,footer{padding-left:18px;padding-right:18px}}
  `]
})
export class GdtSyncModalComponent {
  readonly taxCode = input(''); readonly initialFrom = input(''); readonly initialTo = input('');
  readonly closed = output<void>(); readonly synced = output<FdiSyncRequest>();
  private readonly service = inject(FdiEInvoiceService);
  private readonly sanitizer = inject(DomSanitizer);
  readonly captchaUrl = signal<SafeUrl | null>(null);
  readonly busy = signal(false); readonly message = signal(''); readonly error = signal(false);
  username = ''; password = ''; captchaKey = ''; captchaValue = ''; token = '';
  dateFrom = ''; dateTo = ''; invoiceType: FdiSyncRequest['invoiceType'] = 'ALL'; downloadXml = true;
  windowDays: FdiSyncRequest['windowDays'] = 7; forceRefresh = false;
  ngOnInit() { this.username = this.taxCode(); this.dateFrom = this.initialFrom(); this.dateTo = this.initialTo(); this.refreshCaptcha(); }
  refreshCaptcha() {
    this.service.captcha().subscribe({ next: result => {
      if (result.success && result.svgContent) { this.captchaKey = result.key ?? ''; this.captchaUrl.set(this.sanitizer.bypassSecurityTrustUrl('data:image/svg+xml;charset=utf-8,' + encodeURIComponent(result.svgContent))); }
      else this.show(result.message || 'Không tải được CAPTCHA.', true);
    }, error: () => this.show('Không kết nối được tới cổng GDT.', true) });
  }
  login() {
    if (!this.username || !this.password || !this.captchaValue) { this.show('Nhập tài khoản, mật khẩu và CAPTCHA.', true); return; }
    this.busy.set(true);
    this.service.login(this.username, this.password, this.captchaKey, this.captchaValue).subscribe({ next: result => {
      this.busy.set(false);
      if (result.success && result.token) { this.token = result.token; this.show('Đăng nhập thành công. Chọn ngày và bắt đầu đồng bộ.'); }
      else { this.show(result.message || 'Đăng nhập thất bại.', true); this.refreshCaptcha(); }
    }, error: () => { this.busy.set(false); this.show('Không đăng nhập được GDT.', true); } });
  }
  start() {
    if (!this.token.trim() || this.dateFrom > this.dateTo) { this.show('Kiểm tra token và khoảng ngày.', true); return; }
    this.synced.emit({ token: this.token.trim().replace(/^Bearer\s+/i, ''), invoiceType: this.invoiceType, dateFrom: this.dateFrom, dateTo: this.dateTo, includeLineDetails: true, downloadXml: this.downloadXml, windowDays: this.windowDays, forceRefresh: this.forceRefresh });
  }
  private show(text: string, isError = false) { this.message.set(text); this.error.set(isError); }
}
