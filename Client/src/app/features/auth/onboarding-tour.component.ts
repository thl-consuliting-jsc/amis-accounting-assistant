import { Component, computed, input, output, signal } from '@angular/core';

export interface TourStep {
  icon: string;
  badge: string;
  title: string;
  description: string;
  tip: string;
  targetHint: string;
}

@Component({
  selector: 'app-onboarding-tour',
  standalone: true,
  styles: [`
    .tour-backdrop { position: fixed; inset: 0; z-index: 1200; background: rgba(15, 23, 42, .45); backdrop-filter: blur(2px); display: flex; align-items: center; justify-content: center; padding: 20px; }
    .tour-card { width: 100%; max-width: 520px; background: #fff; border-radius: 18px; border: 1px solid #dbe5ee; box-shadow: 0 24px 60px rgba(15, 23, 42, .22); overflow: hidden; display: flex; flex-direction: column; animation: tourIn .18s ease-out; }
    @keyframes tourIn { from { opacity: 0; transform: translateY(10px) scale(.98); } to { opacity: 1; transform: translateY(0) scale(1); } }
    .tour-head { background: linear-gradient(135deg, #064e52 0%, #0f766e 100%); color: #fff; padding: 18px 22px; display: flex; align-items: center; justify-content: space-between; gap: 12px; }
    .tour-badge-row { display: flex; align-items: center; gap: 8px; }
    .tour-step-badge { font-size: 11px; font-weight: 700; text-transform: uppercase; letter-spacing: .04em; background: rgba(255,255,255,.18); padding: 3px 9px; border-radius: 999px; }
    .tour-close { background: rgba(255,255,255,.15); border: 0; color: #fff; width: 30px; height: 30px; border-radius: 8px; font-size: 16px; cursor: pointer; display: inline-flex; align-items: center; justify-content: center; }
    .tour-close:hover { background: rgba(255,255,255,.28); }
    .tour-body { padding: 22px; display: flex; flex-direction: column; gap: 12px; }
    .tour-icon-title { display: flex; align-items: center; gap: 12px; }
    .tour-icon { width: 42px; height: 42px; border-radius: 12px; background: #e6f4f1; color: #0f766e; display: inline-flex; align-items: center; justify-content: center; font-size: 18px; flex-shrink: 0; }
    .tour-icon-title h3 { margin: 0; font-size: 18px; font-weight: 800; color: #0f172a; line-height: 1.25; }
    .tour-target { font-size: 12px; font-weight: 600; color: #0f766e; margin-top: 2px; }
    .tour-desc { margin: 0; font-size: 14px; line-height: 1.6; color: #334155; }
    .tour-tip { background: #f0fdfa; border: 1px solid #99f6e4; border-radius: 10px; padding: 10px 12px; font-size: 12.5px; color: #115e59; line-height: 1.5; }
    .tour-dots { display: flex; align-items: center; justify-content: center; gap: 6px; padding-top: 4px; }
    .tour-dot { width: 8px; height: 8px; border-radius: 999px; background: #cbd5e1; border: 0; padding: 0; cursor: pointer; transition: all .15s ease; }
    .tour-dot.active { width: 22px; background: #0f766e; }
    .tour-foot { border-top: 1px solid #e2e8f0; background: #f8fafc; padding: 14px 22px; display: flex; flex-direction: column; gap: 12px; }
    .tour-dont-show { display: inline-flex; align-items: center; gap: 8px; font-size: 12.5px; color: #475569; cursor: pointer; user-select: none; }
    .tour-dont-show input { width: 15px; height: 15px; accent-color: #0f766e; cursor: pointer; }
    .tour-nav { display: flex; align-items: center; justify-content: space-between; gap: 10px; }
    .btn-tour { border: 1px solid #cbd5e1; background: #fff; color: #334155; border-radius: 9px; padding: 8px 14px; font-size: 13px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; gap: 6px; }
    .btn-tour:hover:not(:disabled) { background: #f1f5f9; }
    .btn-tour:disabled { opacity: .45; cursor: not-allowed; }
    .btn-tour.primary { background: #0f766e; border-color: #0f766e; color: #fff; }
    .btn-tour.primary:hover { background: #0d5f59; }
  `],
  template: `
    @if (open()) {
      <div class="tour-backdrop" role="dialog" aria-modal="true" aria-label="Hướng dẫn sử dụng phần mềm">
        <div class="tour-card">
          <div class="tour-head">
            <div class="tour-badge-row">
              <span class="tour-step-badge">Bước {{ index() + 1 }} / {{ steps().length }}</span>
              <span style="font-size:13px;font-weight:600;opacity:.95;">{{ current().badge }}</span>
            </div>
            <button type="button" class="tour-close" aria-label="Đóng hướng dẫn" (click)="finish()">×</button>
          </div>

          <div class="tour-body">
            <div class="tour-icon-title">
              <span class="tour-icon" aria-hidden="true"><i [class]="current().icon"></i></span>
              <div>
                <h3>{{ current().title }}</h3>
                <div class="tour-target">Vị trí: {{ current().targetHint }}</div>
              </div>
            </div>

            <p class="tour-desc">{{ current().description }}</p>

            <div class="tour-tip">
              <strong>Mẹo nhanh:</strong> {{ current().tip }}
            </div>

            <div class="tour-dots" aria-label="Chuyển bước hướng dẫn">
              @for (s of steps(); track $index) {
                <button
                  type="button"
                  class="tour-dot"
                  [class.active]="$index === index()"
                  [attr.aria-label]="'Bước ' + ($index + 1)"
                  (click)="index.set($index)"></button>
              }
            </div>
          </div>

          <div class="tour-foot">
            <label class="tour-dont-show">
              <input
                type="checkbox"
                [checked]="dontShowAgain()"
                (change)="dontShowAgain.set($any($event.target).checked)" />
              <span>Lần sau đăng nhập không hiện gợi ý này nữa</span>
            </label>

            <div class="tour-nav">
              <button type="button" class="btn-tour" [disabled]="index() === 0" (click)="prev()">
                ‹ Lùi lại
              </button>
              @if (index() < steps().length - 1) {
                <button type="button" class="btn-tour primary" (click)="next()">
                  Tiến ›
                </button>
              } @else {
                <button type="button" class="btn-tour primary" (click)="finish()">
                  Bắt đầu sử dụng ✓
                </button>
              }
            </div>
          </div>
        </div>
      </div>
    }
  `
})
export class OnboardingTourComponent {
  readonly open = input<boolean>(false);
  readonly canManageIam = input<boolean>(false);
  readonly canUseDrive = input<boolean>(false);
  readonly closed = output<{ dontShowAgain: boolean }>();

  readonly index = signal(0);
  readonly dontShowAgain = signal(false);

  readonly steps = computed<TourStep[]>(() => {
    const list: TourStep[] = [
      {
        icon: 'fa-solid fa-building',
        badge: 'Khởi đầu',
        title: 'Chọn Mã số thuế & Tổ chức',
        targetHint: 'Thanh công cụ trên cùng (Header)',
        description: 'Mỗi doanh nghiệp khách hàng được quản lý tách biệt theo Mã số thuế (MST). Chọn đúng MST ở thanh trên cùng trước khi xem hoặc đồng bộ hóa đơn, tờ khai và chứng từ.',
        tip: 'Nếu bạn thuộc nhiều tổ chức (VD: THL, AMA…), bấm nút “Đổi tổ chức” để chuyển nhanh.'
      },
      {
        icon: 'fa-solid fa-file-invoice',
        badge: 'Nghiệp vụ chính',
        title: 'Hóa đơn điện tử Mua vào & Bán ra',
        targetHint: 'Màn hình làm việc eTax → Hóa đơn',
        description: 'Đồng bộ trực tiếp hóa đơn từ Tổng cục Thuế theo kỳ, xem chi tiết từng dòng hàng hóa/dịch vụ, nhận diện hóa đơn điều chỉnh/thay thế/hủy và xuất bảng kê Excel, XML, PDF gộp in.',
        tip: 'Dữ liệu sau khi đồng bộ được lưu cục bộ trên trình duyệt để lọc và tìm kiếm tức thì.'
      },
      {
        icon: 'fa-solid fa-landmark',
        badge: 'Thuế điện tử',
        title: 'Tờ khai thuế & Giấy nộp tiền',
        targetHint: 'Màn hình làm việc eTax → Tờ khai / GNT',
        description: 'Hệ thống lấy song song cả cổng Dịch vụ công (DVC) và Thuế điện tử (TĐT). Tiến độ hiển thị ở góc dưới màn hình cho đến khi hoàn tất toàn bộ các luồng.',
        tip: 'Nếu thấy thông báo cảnh báo, bạn chỉ cần mở xem chi tiết hoặc bấm đồng bộ lại riêng kỳ đó.'
      }
    ];

    if (this.canUseDrive()) {
      list.push({
        icon: 'fa-brands fa-google-drive',
        badge: 'Lưu trữ',
        title: 'Kho chứng từ Google Drive',
        targetHint: 'Nút “Kho Drive” trên thanh công cụ',
        description: 'Mỗi công ty lưu chứng từ gốc và bảng kê tháng trên Google Drive riêng (thư mục gốc dạng MST-Tên công ty), tự động kiểm tra dung lượng trống tối thiểu 10 GB.',
        tip: 'Bạn có thể tải lên, tải về và phân loại chứng từ ngay trong ứng dụng mà không cần mở Drive.'
      });
    }

    if (this.canManageIam()) {
      list.push({
        icon: 'fa-solid fa-users-gear',
        badge: 'Quản trị',
        title: 'Duyệt thành viên & Phân quyền nhóm',
        targetHint: 'Nút “Quản trị tài khoản” (/admin/iam)',
        description: 'Duyệt các tài khoản vừa đăng nhập chọn công ty của bạn, hoặc chủ động mời Gmail. Gán vai trò, chia nhóm kế toán (Teams) và chọn đúng các MST từng nhân viên được phép xem.',
        tip: 'Có thể thu hồi hoặc tạm khóa quyền bất cứ lúc nào — hiệu lực ngay lập tức.'
      });
    }

    list.push({
      icon: 'fa-solid fa-wand-magic-sparkles',
      badge: 'Hỗ trợ 24/7',
      title: 'Hỏi đáp nhanh với Trợ lý AI',
      targetHint: 'Nút “Trợ lý AI” ở góc dưới bên phải',
      description: 'Bất cứ lúc nào quên cách dùng hoặc gặp thắc mắc trong website, mở khung Trợ lý AI để hỏi trực tiếp. Bạn cũng có thể bấm nút “Hướng dẫn” trên thanh công cụ để xem lại các bước này.',
      tip: 'Thử hỏi: “Cách liên kết Google Drive?” hoặc “Cách phân quyền nhân viên?”.'
    });

    return list;
  });

  readonly current = computed(() => {
    const arr = this.steps();
    return arr[Math.min(this.index(), Math.max(0, arr.length - 1))];
  });

  prev(): void {
    this.index.update(i => Math.max(0, i - 1));
  }

  next(): void {
    this.index.update(i => Math.min(this.steps().length - 1, i + 1));
  }

  finish(): void {
    const hide = this.dontShowAgain();
    this.index.set(0);
    this.closed.emit({ dontShowAgain: hide });
  }
}
