import { Component, OnDestroy, computed, effect, input, output, signal } from '@angular/core';

export interface TourStep {
  icon: string;
  badge: string;
  title: string;
  description: string;
  tip: string;
  targetHint: string;
  targetSelector: string;
}

interface SpotlightRect {
  top: number;
  left: number;
  width: number;
  height: number;
}

interface CardPosition {
  top: number;
  left: number;
  width: number;
  placement: 'bottom' | 'top' | 'center';
  arrowLeft: number;
}

const ASSISTANT_STEP: TourStep = {
  icon: 'fa-solid fa-wand-magic-sparkles',
  badge: 'Khi cần giúp',
  title: 'Không hiểu chỗ nào thì hỏi Trợ lý AI',
  targetHint: 'Nút “Trợ lý AI” ở góc dưới bên phải',
  targetSelector: '[data-tour="btn-assistant"], .ai-fab',
  description: 'Gõ như đang nói chuyện, không dấu cũng được. Trợ lý chỉ từng bước và có nút mở đúng màn hình. Không biết hỏi gì thì mở “Câu hỏi thường gặp”.',
  tip: 'Thử hỏi “màn này để làm gì?” ở bất kỳ màn hình nào.'
};

const HOME_STEPS: TourStep[] = [
  {
    icon: 'fa-solid fa-building', badge: 'Khởi đầu', title: 'Chọn đúng công ty',
    targetHint: 'Ô MST trên thanh trên cùng', targetSelector: '[data-tour="mst-selector"]',
    description: 'Mọi tài liệu và số liệu bên dưới thuộc về công ty đang chọn ở đây. Làm nhiều công ty thì đổi ở ô này.',
    tip: 'Bấm biểu tượng ghim để lần sau web tự mở công ty đó.'
  },
  {
    icon: 'fa-solid fa-list-check', badge: 'Việc cần làm', title: 'Web nói bạn còn thiếu gì',
    targetHint: 'Ô việc cần làm', targetSelector: 'app-month-home .tasks',
    description: 'Làm lần lượt từng dòng: gửi file còn thiếu, chạy phân loại, trả lời các khoản tiền web chưa rõ. Hết dòng là xong phần của bạn.',
    tip: 'Tháng không trả lương hoặc không có sao kê thì bấm “Tháng này không có”.'
  },
  {
    icon: 'fa-solid fa-arrow-up-from-bracket', badge: 'Gửi tài liệu', title: 'Thả tất cả file vào một chỗ',
    targetHint: 'Ô “Thả tất cả tài liệu vào đây”', targetSelector: 'app-month-home .drop',
    description: 'Sao kê, bảng lương, hợp đồng gửi lẫn lộn cũng được. Web đoán loại và tháng, bạn xem lại rồi mới lưu.',
    tip: 'Chuyển màn hình khi đang gửi, web sẽ hỏi bạn ở lại, chạy nền hay hủy.'
  },
  {
    icon: 'fa-solid fa-circle-question', badge: 'Khoản tiền chưa rõ', title: 'Trả lời nhiều khoản một lần',
    targetHint: 'Nút “Trả lời” trong ô việc cần làm', targetSelector: 'app-month-home .tasks',
    description: 'Các khoản web chưa rõ hiện thành bảng. Đánh dấu nhiều dòng rồi chọn một câu trả lời, hoặc nhận gợi ý của web. Chọn xong là lưu ngay.',
    tip: 'Chọn nhầm thì bấm “Hoàn tác”. Không biết thì chọn “Nhờ kế toán xem giúp”.'
  },
  {
    icon: 'fa-solid fa-table-cells', badge: 'Cả năm', title: 'Xem tình trạng 12 tháng',
    targetHint: 'Bảng “Cả năm nhìn một lần”', targetSelector: 'app-month-home .grid',
    description: 'Dấu ✓ là đã đủ, dấu ! là cần bạn làm, dấu … là web hoặc kế toán đang làm. Bấm vào một ô để sang đúng chỗ làm việc đó, đúng tháng.',
    tip: 'Bấm tên tháng ở hàng đầu để xem việc của tháng đó.'
  },
  {
    icon: 'fa-solid fa-file-export', badge: 'Kết quả', title: 'Tải file nhập MISA',
    targetHint: 'Ô “File nhập MISA”', targetSelector: 'app-month-home .out',
    description: 'Kế toán duyệt tháng nào thì tải được file của tháng đó. Có nhiều tháng đã duyệt thì tải chung một lần.',
    tip: 'Nút bị mờ nghĩa là tháng đó chưa được duyệt.'
  },
  {
    icon: 'fa-solid fa-table-columns', badge: 'Dành cho kế toán', title: 'Mở từng bước nghiệp vụ',
    targetHint: 'Thanh bên trái, mở và thu bằng nút ☰', targetSelector: '.sidebar-toggle-btn',
    description: 'Hóa đơn, tờ khai, sao kê, hợp đồng, phân loại và duyệt nằm ở thanh bên trái. Bấm “Màn hình tổng quan” trên cùng để quay lại đây.',
    tip: 'Mở một bước rồi bấm “Hướng dẫn” để xem hướng dẫn riêng của các bước đó.'
  },
  ASSISTANT_STEP
];

@Component({
  selector: 'app-onboarding-tour',
  standalone: true,
  styles: [`
    .tour-layer { position: fixed; inset: 0; z-index: 1200; pointer-events: none; }
    .tour-click-shield { position: fixed; inset: 0; z-index: 1200; background: transparent; pointer-events: auto; }
    .tour-fallback-dim { position: fixed; inset: 0; z-index: 1201; background: rgba(15, 23, 42, .48); backdrop-filter: blur(2px); transition: opacity .3s ease; pointer-events: none; }
    .tour-spotlight {
      position: fixed; z-index: 1202; border-radius: 12px; pointer-events: none;
      border: 2px solid var(--ui-bright);
      box-shadow: 0 0 0 9999px rgba(15, 23, 42, .52), 0 0 0 5px rgba(20, 184, 166, .28), 0 8px 28px color-mix(in srgb, var(--ui-primary) 35%, transparent);
      transition: top .38s cubic-bezier(.22, 1, .36, 1), left .38s cubic-bezier(.22, 1, .36, 1),
                  width .38s cubic-bezier(.22, 1, .36, 1), height .38s cubic-bezier(.22, 1, .36, 1);
      animation: spotlightPulse 1.9s ease-in-out infinite;
    }
    @keyframes spotlightPulse {
      0%, 100% { box-shadow: 0 0 0 9999px rgba(15, 23, 42, .52), 0 0 0 4px rgba(20, 184, 166, .26), 0 6px 24px color-mix(in srgb, var(--ui-primary) 30%, transparent); }
      50% { box-shadow: 0 0 0 9999px rgba(15, 23, 42, .52), 0 0 0 9px rgba(20, 184, 166, .42), 0 10px 32px rgba(20, 184, 166, .45); }
    }
    .tour-card {
      position: fixed; z-index: 1205; pointer-events: auto;
      background: #fff; border-radius: 16px; border: 1px solid var(--ui-border);
      box-shadow: 0 22px 54px rgba(15, 23, 42, .26);
      display: flex; flex-direction: column;
      transition: top .38s cubic-bezier(.22, 1, .36, 1), left .38s cubic-bezier(.22, 1, .36, 1),
                  width .38s cubic-bezier(.22, 1, .36, 1);
      animation: tourCardEnter .24s cubic-bezier(.22, 1, .36, 1);
    }
    @keyframes tourCardEnter {
      from { opacity: 0; transform: scale(.96) translateY(8px); }
      to { opacity: 1; transform: scale(1) translateY(0); }
    }
    .tour-arrow {
      position: absolute; width: 14px; height: 14px; transform: translateX(-50%) rotate(45deg);
      pointer-events: none; transition: left .38s cubic-bezier(.22, 1, .36, 1);
    }
    .tour-arrow.top {
      top: -7px; background: var(--ui-primary-dark); border-left: 1px solid rgba(255,255,255,.15); border-top: 1px solid rgba(255,255,255,.15);
    }
    .tour-arrow.bottom {
      bottom: -7px; background: var(--ui-surface); border-right: 1px solid var(--ui-border); border-bottom: 1px solid var(--ui-border);
    }
    .tour-head { background: linear-gradient(135deg, var(--ui-primary-dark) 0%, var(--ui-primary) 100%); color: #fff; padding: 15px 18px; border-radius: 16px 16px 0 0; display: flex; align-items: center; justify-content: space-between; gap: 12px; }
    .tour-badge-row { display: flex; align-items: center; gap: 8px; }
    .tour-step-badge { font-size: 12px; font-weight: 700; text-transform: uppercase; letter-spacing: .04em; background: rgba(255,255,255,.18); padding: 3px 9px; border-radius: 999px; }
    .tour-close { background: rgba(255,255,255,.15); border: 0; color: #fff; width: 28px; height: 28px; border-radius: 8px; font-size: 16px; cursor: pointer; display: inline-flex; align-items: center; justify-content: center; }
    .tour-close:hover { background: rgba(255,255,255,.28); }
    .tour-body { padding: 18px 20px; display: flex; flex-direction: column; gap: 11px; animation: tourFade .22s ease-out; }
    @keyframes tourFade { from { opacity: .45; transform: translateY(4px); } to { opacity: 1; transform: translateY(0); } }
    .tour-icon-title { display: flex; align-items: center; gap: 12px; }
    .tour-icon { width: 40px; height: 40px; border-radius: 12px; background: var(--ui-soft); color: var(--ui-primary); display: inline-flex; align-items: center; justify-content: center; font-size: 18px; flex-shrink: 0; }
    .tour-icon-title h3 { margin: 0; font-size: 16px; font-weight: 800; color: var(--ui-ink); line-height: 1.25; }
    .tour-target { font-size: 12px; font-weight: 600; color: var(--ui-primary); margin-top: 2px; }
    .tour-desc { margin: 0; font-size: 14px; line-height: 1.58; color: var(--ui-body); }
    .tour-tip { background: var(--ui-softer); border: 1px solid var(--ui-line); border-radius: 12px; padding: 9px 12px; font-size: 13px; color: var(--ui-primary-dark); line-height: 1.48; }
    .tour-dots { display: flex; align-items: center; justify-content: center; gap: 6px; padding-top: 2px; }
    .tour-dot { width: 8px; height: 8px; border-radius: 999px; background: var(--ui-border-strong); border: 0; padding: 0; cursor: pointer; transition: all .2s ease; }
    .tour-dot.active { width: 22px; background: var(--ui-primary); }
    .tour-foot { border-top: 1px solid var(--ui-border); background: var(--ui-surface); padding: 12px 18px; border-radius: 0 0 16px 16px; display: flex; flex-direction: column; gap: 10px; }
    .tour-dont-show { display: inline-flex; align-items: center; gap: 8px; font-size: 13px; color: var(--ui-sub); cursor: pointer; user-select: none; }
    .tour-dont-show input { width: 15px; height: 15px; accent-color: var(--ui-primary); cursor: pointer; }
    .tour-nav { display: flex; align-items: center; justify-content: space-between; gap: 10px; }
    .btn-tour { border: 1px solid var(--ui-border-strong); background: #fff; color: var(--ui-body); border-radius: 8px; padding: 7px 13px; font-size: 13px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; gap: 6px; }
    .btn-tour:hover:not(:disabled) { background: var(--ui-surface-2); }
    .btn-tour:disabled { opacity: .45; cursor: not-allowed; }
    .btn-tour.primary { background: var(--ui-primary); border-color: var(--ui-primary); color: #fff; }
    .btn-tour.primary:hover { background: var(--ui-primary-dark); }
  `],
  template: `
    @if (open()) {
      <div class="tour-layer" role="dialog" aria-modal="true" aria-label="Hướng dẫn sử dụng phần mềm">
        <div class="tour-click-shield"></div>

        @if (spotlight(); as sp) {
          <div
            class="tour-spotlight"
            [style.top.px]="sp.top"
            [style.left.px]="sp.left"
            [style.width.px]="sp.width"
            [style.height.px]="sp.height"></div>
        } @else {
          <div class="tour-fallback-dim"></div>
        }

        <div
          class="tour-card"
          [style.top.px]="cardPos().top"
          [style.left.px]="cardPos().left"
          [style.width.px]="cardPos().width">

          @if (cardPos().placement === 'bottom') {
            <span class="tour-arrow top" [style.left.px]="cardPos().arrowLeft" aria-hidden="true"></span>
          } @else if (cardPos().placement === 'top') {
            <span class="tour-arrow bottom" [style.left.px]="cardPos().arrowLeft" aria-hidden="true"></span>
          }

          <div class="tour-head">
            <div class="tour-badge-row">
              <span class="tour-step-badge">Bước {{ index() + 1 }} / {{ steps().length }}</span>
              <span style="font-size:13px;font-weight:600;opacity:.95;">{{ current().badge }}</span>
            </div>
            <button type="button" class="tour-close" aria-label="Đóng hướng dẫn" (click)="finish()">×</button>
          </div>

          @for (step of [current()]; track index()) {
            <div class="tour-body">
              <div class="tour-icon-title">
                <span class="tour-icon" aria-hidden="true"><i [class]="step.icon"></i></span>
                <div>
                  <h3>{{ step.title }}</h3>
                  <div class="tour-target">Vị trí: {{ step.targetHint }}</div>
                </div>
              </div>

              <p class="tour-desc">{{ step.description }}</p>

              <div class="tour-tip">
                <strong>Mẹo nhanh:</strong> {{ step.tip }}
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
          }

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
export class OnboardingTourComponent implements OnDestroy {
  readonly open = input<boolean>(false);
  /** Đang ở Màn hình tổng quan thì chỉ các phần của màn hình đó. */
  readonly home = input<boolean>(false);
  readonly canManageIam = input<boolean>(false);
  readonly canUseDrive = input<boolean>(false);
  readonly closed = output<{ dontShowAgain: boolean }>();

  readonly index = signal(0);
  readonly dontShowAgain = signal(false);
  readonly spotlight = signal<SpotlightRect | null>(null);
  readonly cardPos = signal<CardPosition>({
    top: 120,
    left: 120,
    width: 440,
    placement: 'center',
    arrowLeft: 220
  });

  private repositionTimer?: ReturnType<typeof setTimeout>;
  private readonly onViewportChange = () => this.measureAndPosition();

  readonly steps = computed<TourStep[]>(() => {
    if (this.home()) return HOME_STEPS;
    const list: TourStep[] = [
      {
        icon: 'fa-solid fa-building',
        badge: 'Khởi đầu',
        title: 'Chọn Mã số thuế & Tổ chức',
        targetHint: 'Thanh công cụ trên cùng (Header)',
        targetSelector: '[data-tour="mst-selector"], select.top-sel',
        description: 'Mỗi doanh nghiệp khách hàng được quản lý tách biệt theo Mã số thuế (MST). Chọn đúng MST ở thanh trên cùng trước khi xem hoặc đồng bộ hóa đơn, tờ khai và chứng từ.',
        tip: 'Nếu bạn thuộc nhiều tổ chức (VD: THL, AMA…), bấm nút “Đổi tổ chức” để chuyển nhanh.'
      },
      {
        icon: 'fa-solid fa-file-invoice',
        badge: 'Nghiệp vụ chính',
        title: 'Hóa đơn điện tử Mua vào & Bán ra',
        targetHint: 'Tab “Hóa đơn điện tử”',
        targetSelector: '[data-tour="tab-invoices"]',
        description: 'Đồng bộ trực tiếp hóa đơn từ Tổng cục Thuế theo kỳ, xem chi tiết từng dòng hàng hóa/dịch vụ, nhận diện hóa đơn điều chỉnh/thay thế/hủy và xuất bảng kê Excel, XML, PDF gộp in.',
        tip: 'Dữ liệu sau khi đồng bộ được lưu cục bộ trên trình duyệt để lọc và tìm kiếm tức thì.'
      },
      {
        icon: 'fa-solid fa-landmark',
        badge: 'Thuế điện tử',
        title: 'Tờ khai thuế & Giấy nộp tiền',
        targetHint: 'Tab “Tờ khai, giấy nộp tiền”',
        targetSelector: '[data-tour="tab-tax"]',
        description: 'Hệ thống lấy song song cả cổng Dịch vụ công (DVC) và Thuế điện tử (TĐT). Tiến độ hiển thị ở góc dưới màn hình cho đến khi hoàn tất toàn bộ các luồng.',
        tip: 'Nếu thấy thông báo cảnh báo, bạn chỉ cần mở xem chi tiết hoặc bấm đồng bộ lại riêng kỳ đó.'
      }
    ];

    if (this.canUseDrive()) {
      list.push(
        {
          icon: 'fa-solid fa-building-columns',
          badge: 'Ngân hàng',
          title: 'Sao kê ngân hàng & Bóc tách giao dịch',
          targetHint: 'Mục “Sao kê ngân hàng” ở thanh bên trái',
          targetSelector: '[data-tour="tab-bank"]',
          description: 'Kéo thả sao kê (.xlsx, .xls, .csv, .pdf) — hệ thống tự nhận diện ngân hàng, số tài khoản, kỳ và đổi tên chuẩn vào thư mục Năm YYYY, đồng thời bóc tách sổ chi tiết giao dịch và đối chiếu số dư.',
          tip: 'Đang chạy dở mà chuyển màn hình, web sẽ hỏi bạn ở lại, chạy nền hay hủy.'
        },
        {
          icon: 'fa-solid fa-money-check-dollar',
          badge: 'Hồ sơ & Hợp đồng',
          title: 'Bảng lương, BHXH & Hợp đồng, NT, QT',
          targetHint: 'Mục “Bảng lương, BHXH” và “Hợp đồng, NT, QT”',
          targetSelector: '[title="Hồ sơ hợp đồng, nghiệm thu, quyết toán"]',
          description: 'Chọn cùng lúc hợp đồng, phụ lục, nghiệm thu, đề nghị thanh toán. Web đọc PDF, điền sẵn số hợp đồng, đối tác, số tiền để bạn so với bản gốc rồi duyệt cả bộ.',
          tip: 'Đang đọc PDF mà cần sang màn hình khác thì chọn “Chạy nền và chuyển”, quay lại vẫn còn kết quả.'
        },
        {
          icon: 'fa-solid fa-layer-group',
          badge: 'Hạch toán',
          title: 'Phân loại, kiểm tra, duyệt và xuất MISA',
          targetHint: 'Mục “Phân loại & hạch toán”',
          targetSelector: '[title="Phân loại & hạch toán chứng từ"]',
          description: 'Chọn một hoặc nhiều tháng rồi bấm “Chạy phân loại”. Sửa các dòng cần rà soát, xử lý hết lỗi chặn, trình duyệt, sau đó tải file nhập MISA và bảng kê thuế.',
          tip: 'Lọc “Khách đã trả lời, chờ xử lý” để xem câu trả lời của khách. Sửa xong đánh dấu “Lưu thành quy tắc cho kỳ sau” để web tự làm lần tới.'
        },
        {
          icon: 'fa-solid fa-database',
          badge: 'Danh mục',
          title: 'Dữ liệu nền lấy từ AMIS',
          targetHint: 'Mục “Dữ liệu nền”',
          targetSelector: '[title="Dữ liệu nền & Đồng bộ AMIS"]',
          description: 'Nạp danh mục khách hàng, nhà cung cấp, công trình, tài khoản xuất từ AMIS để web điền đúng mã. Đối tượng mới phát sinh được gom thành file bổ sung để nhập ngược lên AMIS.',
          tip: 'Nhập xong trên AMIS thì bấm “Xác nhận đã nhập AMIS” để kỳ sau không xuất trùng.'
        },
        {
          icon: 'fa-brands fa-google-drive',
          badge: 'Lưu trữ',
          title: 'Kho chứng từ Google Drive theo Năm',
          targetHint: 'Mục “Kho Google Drive” ở thanh bên trái',
          targetSelector: '[data-tour="btn-drive"]',
          description: 'Mỗi công ty lưu chứng từ gốc và bảng kê tháng theo từng thư mục Năm YYYY trên Google Drive riêng (thư mục gốc chuẩn MST-Tên công ty), kiểm tra dung lượng trống ≥ 10 GB.',
          tip: 'Hệ thống tự chuẩn hóa tên thư mục Drive. Chứng từ được lưu theo đúng MST và thư mục tương ứng.'
        }
      );
    }

    if (this.canManageIam()) {
      list.push({
        icon: 'fa-solid fa-users-gear',
        badge: 'Quản trị',
        title: 'Duyệt thành viên & Phân quyền nhóm',
        targetHint: 'Nút “Quản trị tài khoản”',
        targetSelector: '[data-tour="btn-iam"]',
        description: 'Duyệt các tài khoản vừa đăng nhập chọn công ty của bạn, hoặc chủ động mời Gmail. Gán vai trò, chia nhóm kế toán (Teams) và chọn đúng các MST từng nhân viên được phép xem.',
        tip: 'Có thể thu hồi hoặc tạm khóa quyền bất cứ lúc nào — hiệu lực ngay lập tức.'
      });
    }

    list.push({
      ...ASSISTANT_STEP
    });

    return list;
  });

  readonly current = computed(() => {
    const arr = this.steps();
    return arr[Math.min(this.index(), Math.max(0, arr.length - 1))];
  });

  constructor() {
    effect(() => {
      const isOpen = this.open();
      this.index(); // track step changes
      this.steps(); // track dynamic step list
      if (isOpen) {
        this.bindViewportListeners();
        this.scheduleMeasure();
      } else {
        this.unbindViewportListeners();
        this.spotlight.set(null);
      }
    });
  }

  ngOnDestroy(): void {
    this.unbindViewportListeners();
    if (this.repositionTimer) clearTimeout(this.repositionTimer);
  }

  private bindViewportListeners(): void {
    if (typeof window === 'undefined') return;
    window.addEventListener('resize', this.onViewportChange);
    window.addEventListener('scroll', this.onViewportChange, true);
  }

  private unbindViewportListeners(): void {
    if (typeof window === 'undefined') return;
    window.removeEventListener('resize', this.onViewportChange);
    window.removeEventListener('scroll', this.onViewportChange, true);
  }

  private scheduleMeasure(): void {
    if (this.repositionTimer) clearTimeout(this.repositionTimer);
    this.repositionTimer = setTimeout(() => {
      const el = document.querySelector(this.current().targetSelector);
      const box = el?.getBoundingClientRect();
      if (box && (box.top < 0 || box.bottom > window.innerHeight)) el!.scrollIntoView({ block: 'center' });
      this.measureAndPosition();
    }, 20);
  }

  private measureAndPosition(): void {
    if (typeof window === 'undefined' || typeof document === 'undefined' || !this.open()) return;
    const vw = window.innerWidth;
    const vh = window.innerHeight;
    const cardW = Math.min(440, Math.max(290, vw - 24));
    const renderedCardH = document.querySelector('.tour-card')?.getBoundingClientRect().height ?? 0;
    const estCardH = renderedCardH > 120 ? Math.round(renderedCardH) : 345;
    const margin = 12;
    const gap = 16;

    const step = this.current();
    const el = step?.targetSelector ? (document.querySelector(step.targetSelector) as HTMLElement | null) : null;
    const rect = el ? el.getBoundingClientRect() : null;

    if (!rect || rect.width <= 0 || rect.height <= 0) {
      this.spotlight.set(null);
      this.cardPos.set({
        top: Math.max(margin, Math.round((vh - estCardH) / 2)),
        left: Math.max(margin, Math.round((vw - cardW) / 2)),
        width: cardW,
        placement: 'center',
        arrowLeft: Math.round(cardW / 2)
      });
      return;
    }

    const pad = 6;
    const sp: SpotlightRect = {
      top: Math.max(2, rect.top - pad),
      left: Math.max(2, rect.left - pad),
      width: rect.width + pad * 2,
      height: rect.height + pad * 2
    };
    this.spotlight.set(sp);

    const targetCenterX = rect.left + rect.width / 2;
    const spaceBelow = vh - (sp.top + sp.height) - margin;
    const spaceAbove = sp.top - margin;

    let placement: 'bottom' | 'top' | 'center' = 'bottom';
    let top = sp.top + sp.height + gap;

    if (spaceBelow >= estCardH) {
      placement = 'bottom';
      top = sp.top + sp.height + gap;
    } else if (spaceAbove >= estCardH) {
      placement = 'top';
      top = sp.top - gap - estCardH;
    } else if (spaceBelow >= spaceAbove) {
      placement = 'bottom';
      top = Math.min(vh - estCardH - margin, sp.top + sp.height + gap);
    } else {
      placement = 'top';
      top = Math.max(margin, sp.top - gap - estCardH);
    }

    const rawLeft = targetCenterX - cardW / 2;
    const left = Math.max(margin, Math.min(vw - cardW - margin, Math.round(rawLeft)));
    const arrowLeft = Math.max(26, Math.min(cardW - 26, Math.round(targetCenterX - left)));

    this.cardPos.set({
      top: Math.max(margin, Math.round(top)),
      left,
      width: cardW,
      placement,
      arrowLeft
    });
  }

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
