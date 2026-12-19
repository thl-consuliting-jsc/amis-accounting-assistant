import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../../core/api-base-url';
import { AuthService } from '../../core/auth/auth.service';
import { DriveVaultSummaryDto, IamAdminService } from '../../core/auth/iam-admin.service';
import { Access } from '../../core/auth/workspace';
import { ETaxWorkspaceComponent } from '../etax/etax-workspace.component';
import { DrivePanelComponent } from './drive-panel.component';

export function describeDriveCallbackResult(outcome: string | null, detail: string | null): { text: string; isSuccess: boolean; helpUrl?: string } | null {
  if (!outcome) return null;
  if (outcome === 'linked') {
    return { text: 'Đã liên kết kho Google Drive thành công! Hệ thống đã tạo thư mục gốc lưu trữ trên Drive.', isSuccess: true };
  }
  if (outcome === 'consent' || detail === 'no_refresh_token' || detail === 'missing_drive_scope') {
    return {
      text: 'Chưa nhận được quyền truy cập Google Drive. Khi màn hình Google hiện ra, vui lòng tick chọn đủ ô cấp quyền Google Drive rồi bấm Tiếp tục.',
      isSuccess: false
    };
  }
  if (outcome === 'quota') {
    if (detail === 'workspace_unverified') {
      return {
        text: 'Gmail doanh nghiệp (Google Workspace) này dùng bộ nhớ gộp tổ chức nên Google không trả hạn mức riêng để xác minh 10 GB trống. Vui lòng dùng tài khoản Google có hạn mức rõ ràng còn trống từ 10 GB trở lên (VD: Gmail 15 GB / Google One 100 GB).',
        isSuccess: false
      };
    }
    if (detail?.startsWith('under_10gb:')) {
      const gb = detail.split(':')[1] || '0';
      return {
        text: `Gmail vừa chọn chỉ còn trống ${gb} GB (chưa đủ tối thiểu 10 GB trống theo quy định kho lưu trữ). Hãy chọn Gmail khác hoặc giải phóng dung lượng Drive.`,
        isSuccess: false
      };
    }
    return {
      text: 'Kho chưa đủ 10 GB trống hoặc chưa xác minh được dung lượng.',
      isSuccess: false
    };
  }
  if (detail === 'drive_api_disabled') {
    return {
      text: 'Google Cloud Project của hệ thống chưa bật "Google Drive API". Hãy mở Google Cloud Console → bật Google Drive API cho project rồi bấm Liên kết lại.',
      isSuccess: false,
      helpUrl: 'https://console.cloud.google.com/apis/library/drive.googleapis.com'
    };
  }
  if (outcome === 'denied') {
    return {
      text: 'Chỉ Chủ công ty có quyền quản lý kho trên MST này mới được liên kết hoặc đổi Gmail kho.',
      isSuccess: false
    };
  }
  return {
    text: 'Không thể liên kết kho Google Drive. Vui lòng kiểm tra tài khoản Gmail kho và xác nhận đã cấp đủ quyền truy cập Google Drive.',
    isSuccess: false
  };
}

@Component({
  standalone: true,
  imports: [CommonModule, RouterLink, ETaxWorkspaceComponent, DrivePanelComponent],
  styles: [`
    :host { display: flex; flex-direction: column; height: 100dvh; background: #f4f7fa; color: #153249; font: 14px system-ui, -apple-system, sans-serif; overflow: auto; }
    header { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; background: #fff; border-bottom: 1px solid #d8e3eb; padding: 10px 20px; position: sticky; top: 0; z-index: 20; }
    strong.brand { margin-right: auto; color: #075e61; font-size: 15.5px; }
    article.state-card { margin: 6vh auto; background: #fff; padding: 24px 28px; border: 1px solid #d8e3eb; border-radius: 12px; max-width: min(640px, 92%); }
    .drive-hub { width: 100%; max-width: 1180px; margin: 0 auto; padding: 20px; box-sizing: border-box; }
    .drive-hub-head { display: flex; align-items: center; justify-content: space-between; gap: 12px; flex-wrap: wrap; margin-bottom: 16px; }
    .drive-hub-head h2 { margin: 0; font-size: 19px; color: #0f172a; }
    .drive-alert { padding: 12px 16px; border-radius: 10px; margin-bottom: 16px; font-size: 13.5px; line-height: 1.5; border: 1px solid #fecaca; background: #fef2f2; color: #991b1b; }
    .drive-alert.ok { border-color: #86efac; background: #f0fdf4; color: #166534; }
    .vaults-summary { background: #fff; border: 1px solid #dbe5ee; border-radius: 12px; padding: 16px 18px; margin-top: 16px; }
    .vaults-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(280px, 1fr)); gap: 12px; margin-top: 12px; }
    .vault-item { border: 1px solid #e2e8f0; border-radius: 10px; padding: 12px 14px; background: #f8fafc; }
    button, a.top-btn, select.top-sel { border: 1px solid #c9dce3; border-radius: 8px; background: #fff; padding: 7px 12px; color: #075e61; font-size: 13px; font-weight: 600; cursor: pointer; text-decoration: none; }
    button.active-toggle { background: #0f766e; border-color: #0f766e; color: #fff; }
    .role-pill { padding: 3px 9px; border-radius: 999px; background: #e6f4f1; color: #075e61; font-size: 11.5px; font-weight: 700; }
    app-etax-workspace { flex: 1; min-height: 0; overflow: auto; }
    .pending-showcase { width: 100%; max-width: 1120px; margin: 0 auto; padding: 28px 20px 44px; box-sizing: border-box; display: flex; flex-direction: column; gap: 20px; }
    .pending-status-bar { display: flex; align-items: center; justify-content: space-between; gap: 16px; flex-wrap: wrap; background: #fff; border: 1px solid #f5d08a; border-left: 4px solid #d97706; border-radius: 12px; padding: 16px 20px; box-shadow: 0 2px 8px rgba(15, 23, 42, .04); }
    .pending-status-info { display: flex; flex-direction: column; gap: 5px; max-width: 720px; }
    .pending-pill { display: inline-flex; align-items: center; gap: 6px; width: fit-content; padding: 3px 10px; border-radius: 999px; background: #fef3c7; color: #92400e; font-size: 12px; font-weight: 700; }
    .pending-status-info h2 { margin: 2px 0 0; font-size: 17px; color: #0f172a; }
    .pending-status-info p { margin: 0; font-size: 13.5px; color: #475569; line-height: 1.5; }
    .pending-actions { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
    .btn-primary-teal { background: #0f766e; border: 1px solid #0f766e; color: #fff; border-radius: 8px; padding: 8px 14px; font-size: 13px; font-weight: 600; text-decoration: none; cursor: pointer; display: inline-flex; align-items: center; gap: 6px; }
    .btn-primary-teal:hover { background: #0d5f59; }
    .showcase-hero { background: linear-gradient(135deg, #064e52 0%, #0f766e 58%, #115e59 100%); color: #fff; border-radius: 16px; padding: 28px 30px; box-shadow: 0 8px 24px rgba(7, 94, 97, .16); }
    .showcase-hero-tag { display: inline-flex; align-items: center; gap: 6px; padding: 4px 11px; border-radius: 999px; background: rgba(255,255,255,.15); font-size: 12px; font-weight: 600; letter-spacing: .01em; margin-bottom: 12px; }
    .showcase-hero h1 { margin: 0 0 10px; font-size: 24px; line-height: 1.3; font-weight: 700; color: #fff; }
    .showcase-hero p { margin: 0 0 18px; font-size: 14.5px; line-height: 1.6; color: rgba(255,255,255,.9); max-width: 780px; }
    .hero-highlights { display: flex; flex-wrap: wrap; gap: 10px; }
    .hero-chip { display: inline-flex; align-items: center; gap: 7px; padding: 6px 12px; border-radius: 999px; background: rgba(255,255,255,.14); border: 1px solid rgba(255,255,255,.22); font-size: 12.5px; font-weight: 600; color: #f0fdfa; }
    .showcase-section-head { display: flex; align-items: baseline; justify-content: space-between; gap: 12px; flex-wrap: wrap; margin-top: 4px; }
    .showcase-section-head h3 { margin: 0; font-size: 16.5px; color: #0f172a; }
    .showcase-section-head span { font-size: 13px; color: #64748b; }
    .feature-grid { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 16px; }
    .feature-card { background: #fff; border: 1px solid #dce6ee; border-radius: 13px; padding: 18px 20px; display: flex; flex-direction: column; gap: 8px; box-shadow: 0 1px 3px rgba(15, 23, 42, .03); transition: transform .15s ease, box-shadow .15s ease, border-color .15s ease; }
    .feature-card:hover { transform: translateY(-2px); box-shadow: 0 6px 18px rgba(15, 23, 42, .07); border-color: #99d5cf; }
    .feature-icon { width: 38px; height: 38px; border-radius: 10px; background: #e6f4f1; color: #0f766e; display: inline-flex; align-items: center; justify-content: center; font-size: 16px; margin-bottom: 2px; }
    .feature-card h4 { margin: 0; font-size: 15px; font-weight: 700; color: #0f172a; }
    .feature-card p { margin: 0; font-size: 13px; line-height: 1.55; color: #475569; }
    .onboarding-steps { background: #fff; border: 1px solid #dce6ee; border-radius: 13px; padding: 18px 20px; }
    .onboarding-steps h4 { margin: 0 0 12px; font-size: 14.5px; color: #0f172a; }
    .steps-row { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 14px; }
    .step-box { display: flex; align-items: flex-start; gap: 10px; padding: 12px; border-radius: 10px; background: #f8fafc; border: 1px solid #e2e8f0; }
    .step-box.done { background: #f0fdf4; border-color: #bbf7d0; }
    .step-box.current { background: #fffbeb; border-color: #fde68a; }
    .step-num { width: 24px; height: 24px; border-radius: 999px; display: inline-flex; align-items: center; justify-content: center; font-size: 12px; font-weight: 700; flex-shrink: 0; background: #e2e8f0; color: #334155; }
    .step-box.done .step-num { background: #16a34a; color: #fff; }
    .step-box.current .step-num { background: #d97706; color: #fff; }
    .step-box strong { display: block; font-size: 13px; color: #0f172a; margin-bottom: 2px; }
    .step-box span { font-size: 12px; color: #64748b; line-height: 1.4; }
    @media (max-width: 960px) { .feature-grid, .steps-row { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
    @media (max-width: 640px) { .feature-grid, .steps-row { grid-template-columns: 1fr; } .showcase-hero { padding: 22px 20px; } .showcase-hero h1 { font-size: 20px; } }
  `],
  template: `
    @let w = access.current();
    <header>
      <strong class="brand">{{ w?.orgName || 'THL Consulting' }} · Trợ lý kế toán</strong>
      @if (access.list().length > 1) {
        <button type="button" (click)="change()">Đổi tổ chức</button>
      }
      @if (w) {
        @if (codes().length) {
          <select class="top-sel" aria-label="Mã số thuế" [value]="mst()" (change)="chosen.set($any($event.target).value); drive.set(false)">
            @for (code of codes(); track code) {
              <option [value]="code">MST: {{ code }}</option>
            }
          </select>
        }
        @if (w.permissions.includes('IAM:MANAGE')) {
          <a class="top-btn" routerLink="/admin/iam">Quản trị tài khoản</a>
        }
        @if (hasDrive()) {
          <button type="button" [class.active-toggle]="drive()" (click)="toggleDrive(w.orgId)">
            {{ drive() ? 'Quay lại' : 'Kho Drive' }}
          </button>
        }
        <span class="role-pill">{{ roleNames[w.role] || w.role }}</span>
      }
      <span style="font-size:13px;color:#334155;">{{ access.email }}</span>
      <button type="button" (click)="logout()">Đăng xuất</button>
    </header>

    @if (!w) {
      @if (access.unavailable || access.list().length) {
        <article class="state-card">
          @if (access.unavailable) {
            <h2>Chưa tải được quyền truy cập</h2>
            <a class="top-btn" href="/">Thử lại</a>
          } @else {
            <h2 style="margin-top:0;">Chọn tổ chức làm việc</h2>
            <div style="display:flex;gap:10px;flex-wrap:wrap;">
              @for (org of access.list(); track org.orgId) {
                <button type="button" (click)="access.select(org)">{{ org.orgName }}</button>
              }
            </div>
          }
        </article>
      } @else {
        <main class="pending-showcase">
          <section class="pending-status-bar" role="status">
            <div class="pending-status-info">
              <span class="pending-pill">● Tài khoản đang chờ cấp quyền</span>
              <h2>Chào mừng đến với Trợ lý Kế toán THL Consulting</h2>
              <p>
                Yêu cầu cấp quyền cho tài khoản <strong>{{ access.email }}</strong> đã được hệ thống tự động ghi nhận và gửi tới Chủ công ty.
                Ngay sau khi được phê duyệt &amp; gán Mã số thuế, hãy bấm <strong>Kiểm tra lại quyền</strong> để bắt đầu làm việc.
              </p>
            </div>
            <div class="pending-actions">
              <a class="btn-primary-teal" href="/">Kiểm tra lại quyền</a>
              <button type="button" (click)="logout()">Đổi tài khoản</button>
            </div>
          </section>

          <section class="showcase-hero">
            <span class="showcase-hero-tag">Nền tảng kế toán &amp; thuế tập trung cho doanh nghiệp và đại lý thuế</span>
            <h1>Tự động hóa Hóa đơn điện tử, Tờ khai thuế và Kho chứng từ Google Drive</h1>
            <p>
              Trợ lý Kế toán THL giúp đội ngũ kế toán đồng bộ dữ liệu trực tiếp từ cổng Tổng cục Thuế, rà soát rủi ro nhà cung cấp,
              xuất bảng kê chuẩn xác và lưu trữ chứng từ tập trung theo từng Mã số thuế với tốc độ tra cứu tức thì.
            </p>
            <div class="hero-highlights">
              <span class="hero-chip">✓ Đồng bộ tự động Cổng Thuế &amp; HĐĐT</span>
              <span class="hero-chip">✓ Lưu trữ kho Google Drive riêng theo MST</span>
              <span class="hero-chip">✓ Phân quyền chặt chẽ theo vai trò &amp; đội nhóm</span>
            </div>
          </section>

          <div class="showcase-section-head">
            <h3>Các tính năng nổi bật của hệ thống</h3>
            <span>Toàn bộ tính năng sẽ tự động mở ngay sau khi tài khoản được cấp quyền</span>
          </div>

          <section class="feature-grid" aria-label="Giới thiệu tính năng website">
            <article class="feature-card">
              <div class="feature-icon" aria-hidden="true"><i class="fa-solid fa-file-invoice"></i></div>
              <h4>Hóa đơn điện tử Mua vào &amp; Bán ra</h4>
              <p>
                Đồng bộ hóa đơn trực tiếp từ Tổng cục Thuế theo kỳ, tách chi tiết từng dòng hàng hóa dịch vụ,
                theo dõi hóa đơn điều chỉnh/thay thế/hủy và xuất trọn bộ bảng kê Excel, XML, HTML, PDF gộp in hai mặt.
              </p>
            </article>

            <article class="feature-card">
              <div class="feature-icon" aria-hidden="true"><i class="fa-solid fa-landmark"></i></div>
              <h4>Tờ khai thuế &amp; Giấy nộp tiền</h4>
              <p>
                Tập hợp đầy đủ tờ khai từ Dịch vụ công, Thuế điện tử và giấy nộp tiền ngân sách nhà nước;
                quản lý thông báo chấp nhận của cơ quan thuế cùng tệp đính kèm theo từng kỳ kê khai.
              </p>
            </article>

            <article class="feature-card">
              <div class="feature-icon" aria-hidden="true"><i class="fa-solid fa-shield-halved"></i></div>
              <h4>Kiểm tra rủi ro nhà cung cấp</h4>
              <p>
                Tự động tra cứu tình trạng hoạt động của mã số thuế đối tác, cảnh báo sớm doanh nghiệp ngừng hoạt động
                hoặc bỏ địa chỉ kinh doanh để bảo vệ tính hợp lệ của hóa đơn đầu vào.
              </p>
            </article>

            <article class="feature-card">
              <div class="feature-icon" aria-hidden="true"><i class="fa-brands fa-google-drive"></i></div>
              <h4>Kho chứng từ Google Drive theo MST</h4>
              <p>
                Lưu trữ chứng từ gốc và bảng kê tháng tự động trên Google Drive riêng của doanh nghiệp theo 4 thư mục chuẩn kế toán,
                tự kiểm tra dung lượng trống định kỳ và kiểm soát quyền tải lên/tải xuống.
              </p>
            </article>

            <article class="feature-card">
              <div class="feature-icon" aria-hidden="true"><i class="fa-solid fa-bolt"></i></div>
              <h4>Tra cứu tức thì &amp; Đồng bộ nhóm</h4>
              <p>
                Dữ liệu được đồng bộ an toàn về cơ sở dữ liệu cục bộ ngay trên trình duyệt giúp lọc, sắp xếp hàng nghìn hóa đơn không độ trễ;
                thành viên mới trong nhóm tự động nhận đủ dữ liệu ngay khi đăng nhập.
              </p>
            </article>

            <article class="feature-card">
              <div class="feature-icon" aria-hidden="true"><i class="fa-solid fa-users-gear"></i></div>
              <h4>Quản trị tổ chức &amp; Phân quyền chi tiết</h4>
              <p>
                Phân tách rõ vai trò Chủ công ty, Kế toán trưởng, Kế toán viên, Quản lý Drive và Khách hàng theo từng Mã số thuế,
                hỗ trợ khóa kỳ kế toán và ghi nhận nhật ký thao tác minh bạch.
              </p>
            </article>
          </section>

          <section class="onboarding-steps">
            <h4>Quy trình bắt đầu làm việc (3 bước)</h4>
            <div class="steps-row">
              <div class="step-box done">
                <span class="step-num">✓</span>
                <div>
                  <strong>1. Đăng nhập tài khoản Google</strong>
                  <span>Đã xác thực email {{ access.email }} thành công.</span>
                </div>
              </div>
              <div class="step-box current">
                <span class="step-num">2</span>
                <div>
                  <strong>2. Chờ phê duyệt &amp; phân quyền MST</strong>
                  <span>Chủ công ty duyệt tài khoản và gán nhóm doanh nghiệp phụ trách.</span>
                </div>
              </div>
              <div class="step-box">
                <span class="step-num">3</span>
                <div>
                  <strong>3. Tự động đồng bộ &amp; sử dụng</strong>
                  <span>Bấm “Kiểm tra lại quyền” để vào làm việc ngay với toàn bộ dữ liệu đã đồng bộ.</span>
                </div>
              </div>
            </div>
          </section>
        </main>
      }
    } @else if (drive()) {
      <div class="drive-hub">
        <div class="drive-hub-head">
          <div>
            <h2>Kho lưu trữ chứng từ Google Drive</h2>
            <div style="font-size:13px;color:#64748b;margin-top:2px;">
              Lưu trữ chứng từ gốc theo từng Mã số thuế trên Google Drive công ty
            </div>
          </div>
          @if (w.permissions.includes('IAM:MANAGE')) {
            <a class="top-btn" routerLink="/admin/iam" [queryParams]="{tab: 'drives'}">Quản lý tất cả Kho &amp; Phân quyền →</a>
          }
        </div>

        @if (callbackBanner; as banner) {
          <div role="status" class="drive-alert" [class.ok]="banner.isSuccess">
            <div>{{ banner.text }}</div>
            @if (banner.helpUrl) {
              <div style="margin-top:6px;">
                <a [href]="banner.helpUrl" target="_blank" rel="noopener" style="color:inherit;font-weight:700;text-decoration:underline;">
                  Mở Google Cloud Console để bật Google Drive API ↗
                </a>
              </div>
            }
          </div>
        }

        <app-drive-panel [workspace]="w" [availableVaults]="drives()" (vaultChanged)="reloadDrives(w.orgId)" />

        @if (w.permissions.includes('DRIVE:MANAGE')) {
          <section class="vaults-summary">
            <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;">
              <div>
                <strong style="font-size:14.5px;color:#0f172a;">Tổng hợp các Kho Google Drive của tổ chức ({{ drives().length }})</strong>
                <div style="font-size:12px;color:#64748b;">Các tài khoản Google đang giữ kho lưu trữ và dung lượng trống thực tế</div>
              </div>
              @if (message()) {
                <span role="status" style="font-size:12.5px;color:#0f766e;font-weight:600;">{{ message() }}</span>
              }
            </div>

            @if (drives().length === 0) {
              <p style="margin:12px 0 0;font-size:13px;color:#64748b;">
                Tổ chức chưa có kho Google Drive nào được liên kết. Hãy bấm <strong>Liên kết hoặc đổi Gmail kho</strong> ở trên để kết nối kho đầu tiên.
              </p>
            } @else {
              <div class="vaults-grid">
                @for (d of drives(); track d.vaultId) {
                  <div class="vault-item">
                    <div style="font-weight:700;color:#0f172a;overflow-wrap:anywhere;">{{ d.ownerEmail }}</div>
                    <div style="font-size:12.5px;color:#475569;margin:6px 0;">
                      Còn trống: <strong>{{ d.freeBytes == null ? 'chưa xác minh' : (d.freeBytes / 1073741824).toFixed(2) + ' GB' }}</strong>
                      · Đã dùng: {{ (d.storageQuotaUsageBytes / 1073741824).toFixed(2) }} GB
                      · Đang lưu: <strong>{{ d.assignedCompaniesCount }} MST</strong>
                    </div>
                    <button type="button" (click)="refreshQuota(d.vaultId, w.orgId)">Kiểm tra dung lượng</button>
                  </div>
                }
              </div>
            }
          </section>
        }
      </div>
    } @else if (mst()) {
      @for (code of [mst()]; track code) {
        <app-etax-workspace [taxCode]="code" [rights]="w.companies[code]" />
      }
    } @else {
      <article class="state-card">
        <h2 style="margin-top:0;">{{ w.orgName }}</h2>
        @if (w.role === 'OWNER') {
          <p>Tổ chức chưa gắn Mã số thuế doanh nghiệp nào, hoặc chưa cấp quyền xem nghiệp vụ.</p>
          <a class="top-btn" routerLink="/admin/iam">Vào Quản trị tài khoản để gắn MST →</a>
        } @else if (hasDrive()) {
          <p>Tài khoản của bạn được phân công <strong>Quản lý Kho Google Drive</strong> (không xem chứng từ kế toán). Bấm nút <strong>Kho Drive</strong> ở thanh trên cùng để kiểm tra dung lượng kho.</p>
          <button type="button" class="active-toggle" (click)="toggleDrive(w.orgId)">Mở Kho Drive</button>
        } @else {
          <p>Chưa có mã số thuế nào được phân công cho tài khoản của bạn. Vui lòng liên hệ Chủ công ty hoặc Kế toán trưởng.</p>
        }
      </article>
    }
  `
})
export class WorkspaceComponent implements OnInit {
  readonly access = inject(Access);
  private readonly auth = inject(AuthService);
  private readonly iam = inject(IamAdminService);
  private readonly http = inject(HttpClient);

  readonly roleNames: Record<string, string> = {
    SUPER_ADMIN: 'Super Admin',
    OWNER: 'Chủ công ty',
    CHIEF_ACCOUNTANT: 'Kế toán trưởng',
    ACCOUNTANT: 'Kế toán viên',
    DRIVE_MANAGER: 'Quản lý Drive',
    VIEWER: 'Người xem',
    CLIENT_GUEST: 'Khách hàng'
  };

  readonly chosen = signal('');
  readonly codes = computed(() =>
    Object.entries(this.access.current()?.companies ?? {})
      .filter(([, p]) => p.some(x => ['EINVOICE:VIEW', 'ETAX:VIEW', 'GNT:VIEW'].includes(x)))
      .map(([key]) => key)
  );
  readonly mst = computed(() => (this.codes().includes(this.chosen()) ? this.chosen() : this.codes()[0]));

  private readonly searchParams = new URLSearchParams(location.search);
  private readonly outcome = this.searchParams.get('drive');
  private readonly outcomeDetail = this.searchParams.get('drive_detail');
  readonly callbackBanner = describeDriveCallbackResult(this.outcome, this.outcomeDetail);

  readonly hasDrive = computed(
    () =>
      this.access.current()?.permissions.includes('DRIVE:MANAGE') ||
      Object.values(this.access.current()?.companies ?? {}).some(p => p.some(x => x.startsWith('DRIVE:')))
  );
  readonly drive = signal(false);
  readonly drives = signal<DriveVaultSummaryDto[]>([]);
  readonly message = signal('');

  ngOnInit(): void {
    const w = this.access.current();
    if (this.outcome && w && this.hasDrive()) {
      void this.toggleDrive(w.orgId);
    }
  }

  change(): void {
    this.drive.set(false);
    this.drives.set([]);
    this.chosen.set('');
    this.access.select(null);
  }

  async reloadDrives(orgId: string): Promise<void> {
    if (!this.access.current()?.permissions.includes('DRIVE:MANAGE')) return;
    try {
      const rows = await this.iam.getDrives(orgId);
      if (this.access.current()?.orgId === orgId) {
        this.drives.set(rows);
      }
    } catch {}
  }

  async refreshQuota(vault: string, org: string): Promise<void> {
    this.message.set('Đang kiểm tra dung lượng từ Google Drive…');
    try {
      const res = await firstValueFrom(
        this.http.post<{ message: string }>(apiBaseUrl() + '/identity/drive/vaults/' + vault + '/quota', {})
      );
      const rows = await this.iam.getDrives(org);
      if (this.access.current()?.orgId === org) {
        this.drives.set(rows);
        this.message.set(res.message);
      }
    } catch (e: any) {
      this.message.set(
        e?.error?.message || 'Không kiểm tra được dung lượng. Vui lòng kiểm tra kết nối Gmail kho.'
      );
    }
  }

  async toggleDrive(id: string): Promise<void> {
    this.drive.update(x => !x);
    if (!this.drive() || !this.access.current()?.permissions.includes('DRIVE:MANAGE')) return;
    this.drives.set([]);
    this.message.set('Đang tải danh sách kho…');
    try {
      const rows = await this.iam.getDrives(id);
      if (this.access.current()?.orgId === id) this.drives.set(rows);
      this.message.set(rows.length ? '' : 'Chưa có kho Drive.');
    } catch {
      this.message.set('Không tải được kho Drive.');
    }
  }

  async logout(): Promise<void> {
    await this.auth.logout();
    this.change();
    location.assign('/login');
  }
}
