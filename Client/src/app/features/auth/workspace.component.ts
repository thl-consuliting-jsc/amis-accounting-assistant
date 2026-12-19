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
import { AssistantWidgetComponent } from './assistant-widget.component';
import { DrivePanelComponent } from './drive-panel.component';
import { FeedbackModalComponent } from './feedback-widget.component';
import { OnboardingTourComponent } from './onboarding-tour.component';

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
  imports: [CommonModule, RouterLink, ETaxWorkspaceComponent, DrivePanelComponent, OnboardingTourComponent, AssistantWidgetComponent, FeedbackModalComponent],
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
    .pending-showcase { width: 100%; max-width: 1040px; margin: 0 auto; padding: 32px 20px 48px; box-sizing: border-box; display: flex; flex-direction: column; gap: 22px; }
    .onboard-hero { text-align: center; display: flex; flex-direction: column; align-items: center; gap: 10px; }
    .onboard-avatar { width: 52px; height: 52px; border-radius: 16px; background: linear-gradient(135deg, #064e52, #0f766e); color: #fff; font-size: 20px; font-weight: 800; display: inline-flex; align-items: center; justify-content: center; box-shadow: 0 8px 20px rgba(15, 118, 110, .2); }
    .onboard-hero h1 { margin: 0; font-size: 24px; font-weight: 800; color: #0f172a; letter-spacing: -.015em; }
    .onboard-hero p { margin: 0; font-size: 14px; color: #475569; max-width: 560px; line-height: 1.5; }
    .onboard-email-chip { display: inline-flex; align-items: center; gap: 6px; padding: 4px 12px; border-radius: 999px; background: #e6f4f1; color: #075e61; font-size: 12.5px; font-weight: 600; }
    .stepper { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 10px; width: 100%; background: #fff; border: 1px solid #dbe5ee; border-radius: 14px; padding: 10px; box-sizing: border-box; }
    .step-item { display: flex; align-items: center; gap: 10px; padding: 9px 12px; border-radius: 10px; background: #f8fafc; }
    .step-item.done { background: #f0fdf4; }
    .step-item.current { background: #fffbeb; box-shadow: inset 0 0 0 1px #fde68a; }
    .step-dot { width: 26px; height: 26px; border-radius: 999px; background: #e2e8f0; color: #475569; font-size: 12px; font-weight: 700; display: inline-flex; align-items: center; justify-content: center; flex-shrink: 0; }
    .step-item.done .step-dot { background: #16a34a; color: #fff; }
    .step-item.current .step-dot { background: #d97706; color: #fff; }
    .step-item strong { display: block; font-size: 12.5px; color: #0f172a; line-height: 1.25; }
    .step-item span { display: block; font-size: 11.5px; color: #64748b; }
    .onboard-grid { display: grid; grid-template-columns: minmax(0, 1.65fr) minmax(0, 1fr); gap: 18px; align-items: start; }
    .onboard-card { background: #fff; border: 1px solid #dbe5ee; border-radius: 16px; padding: 22px; box-shadow: 0 4px 16px rgba(15, 23, 42, .04); display: flex; flex-direction: column; gap: 14px; }
    .onboard-card-head { display: flex; align-items: flex-start; justify-content: space-between; gap: 12px; }
    .onboard-card-head h2 { margin: 0; font-size: 16.5px; font-weight: 700; color: #0f172a; }
    .onboard-card-head p { margin: 4px 0 0; font-size: 13px; color: #64748b; line-height: 1.45; }
    .way-badge { font-size: 11px; font-weight: 700; text-transform: uppercase; letter-spacing: .04em; padding: 3px 9px; border-radius: 999px; background: #e6f4f1; color: #075e61; white-space: nowrap; }
    .way-badge.secondary { background: #f1f5f9; color: #475569; }
    .org-search { width: 100%; box-sizing: border-box; padding: 9px 12px; border: 1px solid #cbd5e1; border-radius: 10px; font-size: 13.5px; color: #0f172a; outline: none; background: #f8fafc; transition: border-color .15s ease, background .15s ease; }
    .org-search:focus { border-color: #0f766e; background: #fff; box-shadow: 0 0 0 3px rgba(15, 118, 110, .12); }
    .org-list { display: flex; flex-direction: column; gap: 10px; }
    .org-row { display: flex; align-items: center; justify-content: space-between; gap: 12px; padding: 12px 14px; border: 1px solid #e2e8f0; border-radius: 12px; background: #f8fafc; transition: border-color .15s ease, background .15s ease, box-shadow .15s ease; }
    .org-row:hover { border-color: #99d5cf; background: #fff; box-shadow: 0 4px 12px rgba(15, 118, 110, .07); }
    .org-row.is-pending { border-color: #fde68a; background: #fffbeb; }
    .org-left { display: flex; align-items: center; gap: 12px; min-width: 0; }
    .org-monogram { width: 40px; height: 40px; border-radius: 11px; background: linear-gradient(135deg, #0f766e, #14b8a6); color: #fff; font-size: 14px; font-weight: 800; display: inline-flex; align-items: center; justify-content: center; flex-shrink: 0; }
    .org-row.is-pending .org-monogram { background: linear-gradient(135deg, #d97706, #f59e0b); }
    .org-meta { min-width: 0; }
    .org-meta strong { display: block; font-size: 14px; color: #0f172a; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
    .org-meta span { display: block; font-size: 12px; color: #64748b; margin-top: 1px; }
    .pending-chip { display: inline-flex; align-items: center; gap: 5px; padding: 5px 11px; border-radius: 999px; background: #fef3c7; color: #92400e; font-size: 12px; font-weight: 700; white-space: nowrap; }
    .btn-primary-teal { background: #0f766e; border: 1px solid #0f766e; color: #fff; border-radius: 9px; padding: 8px 14px; font-size: 13px; font-weight: 600; text-decoration: none; cursor: pointer; display: inline-flex; align-items: center; justify-content: center; gap: 6px; white-space: nowrap; }
    .btn-primary-teal:hover:not(:disabled) { background: #0d5f59; }
    .btn-primary-teal:disabled { opacity: .6; cursor: not-allowed; }
    .btn-ghost-slate { background: #fff; border: 1px solid #cbd5e1; color: #334155; border-radius: 9px; padding: 8px 14px; font-size: 13px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; justify-content: center; gap: 6px; }
    .btn-ghost-slate:hover { background: #f8fafc; border-color: #94a3b8; }
    .join-alert { padding: 10px 12px; border-radius: 10px; font-size: 13px; font-weight: 600; background: #f0fdfa; border: 1px solid #99f6e4; color: #0f766e; }
    .join-alert.err { background: #fef2f2; border-color: #fecaca; color: #991b1b; }
    .invite-box { background: linear-gradient(180deg, #f8fafc 0%, #f1f5f9 100%); border: 1px solid #e2e8f0; border-radius: 12px; padding: 14px; font-size: 12.5px; color: #475569; line-height: 1.5; }
    .invite-box strong { color: #0f172a; }
    .invite-actions { display: flex; flex-direction: column; gap: 8px; }
    .feature-strip { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 12px; }
    .feature-mini { display: flex; align-items: flex-start; gap: 10px; background: #fff; border: 1px solid #e2e8f0; border-radius: 12px; padding: 14px; }
    .feature-mini-icon { width: 34px; height: 34px; border-radius: 9px; background: #e6f4f1; color: #0f766e; display: inline-flex; align-items: center; justify-content: center; font-size: 14px; flex-shrink: 0; }
    .feature-mini strong { display: block; font-size: 13px; color: #0f172a; margin-bottom: 2px; }
    .feature-mini span { display: block; font-size: 12px; color: #64748b; line-height: 1.4; }
    @media (max-width: 820px) { .onboard-grid { grid-template-columns: 1fr; } .stepper, .feature-strip { grid-template-columns: 1fr; } }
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
          <select class="top-sel" data-tour="mst-selector" aria-label="Mã số thuế" [value]="mst()" (change)="chosen.set($any($event.target).value); drive.set(false)">
            @for (code of codes(); track code) {
              <option [value]="code">MST: {{ code }}</option>
            }
          </select>
        }
        @if (w.permissions.includes('IAM:MANAGE')) {
          <a class="top-btn" data-tour="btn-iam" routerLink="/admin/iam">Quản trị tài khoản</a>
        }
        @if (hasDrive()) {
          <button type="button" data-tour="btn-drive" [class.active-toggle]="drive()" (click)="toggleDrive(w.orgId)">
            {{ drive() ? 'Quay lại' : 'Kho Drive' }}
          </button>
        }
        <button type="button" (click)="feedbackOpen.set(true)">Phản hồi</button>
        <button type="button" (click)="tourOpen.set(true)">Hướng dẫn</button>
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
          <section class="onboard-hero">
            <div class="onboard-avatar" aria-hidden="true">{{ userInitial() }}</div>
            <h1>Chào mừng bạn đến với Trợ lý Kế toán</h1>
            <p>Tài khoản của bạn đã xác thực Google thành công. Chỉ cần chọn đúng công ty để Chủ công ty duyệt và phân quyền truy cập.</p>
            <span class="onboard-email-chip">● {{ access.email }}</span>
          </section>

          <section class="stepper" aria-label="Tiến trình kích hoạt tài khoản">
            <div class="step-item done">
              <span class="step-dot">✓</span>
              <div>
                <strong>1. Đăng nhập Google</strong>
                <span>Đã xác thực email</span>
              </div>
            </div>
            <div class="step-item current">
              <span class="step-dot">2</span>
              <div>
                <strong>{{ access.pendingOrganizations().length > 0 ? '2. Chờ Chủ công ty duyệt' : '2. Chọn công ty của bạn' }}</strong>
                <span>{{ access.pendingOrganizations().length > 0 ? 'Đã gửi yêu cầu gia nhập' : 'Gửi yêu cầu phân quyền' }}</span>
              </div>
            </div>
            <div class="step-item">
              <span class="step-dot">3</span>
              <div>
                <strong>3. Bắt đầu làm việc</strong>
                <span>Mở HĐĐT, Tờ khai &amp; Drive</span>
              </div>
            </div>
          </section>

          <div class="onboard-grid">
            <section class="onboard-card" aria-label="Chọn công ty hoặc tổ chức">
              <div class="onboard-card-head">
                <div>
                  <h2>{{ access.pendingOrganizations().length > 0 ? 'Công ty bạn đã yêu cầu' : 'Bạn thuộc công ty nào?' }}</h2>
                  <p>Chọn đúng tổ chức làm việc để gửi yêu cầu tới Chủ công ty phân quyền nhóm &amp; Mã số thuế phụ trách.</p>
                </div>
                <span class="way-badge">Cách 1</span>
              </div>

              @if (access.availableOrganizations().length > 3) {
                <input
                  type="search"
                  class="org-search"
                  placeholder="Tìm theo tên hoặc mã công ty (VD: THL, AMA)..."
                  [value]="orgQuery()"
                  (input)="orgQuery.set($any($event.target).value)" />
              }

              @if (joinMessage()) {
                <div role="status" class="join-alert" [class.err]="joinError()">{{ joinMessage() }}</div>
              }

              <div class="org-list">
                @for (p of access.pendingOrganizations(); track p.orgId) {
                  <div class="org-row is-pending">
                    <div class="org-left">
                      <span class="org-monogram">{{ orgInitials(p.orgName) }}</span>
                      <div class="org-meta">
                        <strong>{{ p.orgName }}</strong>
                        <span>Yêu cầu đang chờ Chủ công ty duyệt &amp; phân quyền</span>
                      </div>
                    </div>
                    <span class="pending-chip">● Chờ duyệt</span>
                  </div>
                }

                @for (org of filteredAvailableOrgs(); track org.orgId) {
                  <div class="org-row">
                    <div class="org-left">
                      <span class="org-monogram">{{ orgInitials(org.orgName) }}</span>
                      <div class="org-meta">
                        <strong>{{ org.orgName }}</strong>
                        <span>Mã: {{ org.orgCode }} · {{ org.orgType === 'ACCOUNTING_FIRM' ? 'Đại lý thuế / Dịch vụ kế toán' : 'Doanh nghiệp' }}</span>
                      </div>
                    </div>
                    <button
                      type="button"
                      class="btn-primary-teal"
                      [disabled]="joinBusy()"
                      (click)="requestJoin(org.orgId, org.orgName)">
                      {{ joinBusy() && joiningOrgId() === org.orgId ? 'Đang gửi...' : 'Gửi yêu cầu' }}
                    </button>
                  </div>
                }

                @if (access.pendingOrganizations().length === 0 && filteredAvailableOrgs().length === 0) {
                  <div class="invite-box">
                    Chưa tìm thấy công ty phù hợp. Nếu công ty của bạn chưa hiển thị, hãy liên hệ Chủ công ty gửi lời mời qua Gmail.
                  </div>
                }
              </div>
            </section>

            <aside class="onboard-card" aria-label="Đã được mời qua Gmail">
              <div class="onboard-card-head">
                <div>
                  <h2>Đã được mời qua Gmail?</h2>
                  <p>Chủ công ty có thể mời trực tiếp email của bạn trong mục Quản trị tài khoản.</p>
                </div>
                <span class="way-badge secondary">Cách 2</span>
              </div>

              <div class="invite-box">
                Nếu quản trị viên đã thêm <strong>{{ access.email }}</strong> vào hệ thống hoặc vừa duyệt yêu cầu của bạn, hãy bấm nút kiểm tra bên dưới để vào làm việc ngay.
              </div>

              <div class="invite-actions">
                <a class="btn-primary-teal" href="/">Kiểm tra lại quyền</a>
                <button type="button" class="btn-ghost-slate" (click)="logout()">Đổi tài khoản Google</button>
              </div>
            </aside>
          </div>

          <section class="feature-strip" aria-label="Tính năng sẽ mở sau khi được duyệt">
            <div class="feature-mini">
              <span class="feature-mini-icon" aria-hidden="true"><i class="fa-solid fa-file-invoice"></i></span>
              <div>
                <strong>Hóa đơn &amp; Tờ khai thuế</strong>
                <span>Đồng bộ tự động từ Tổng cục Thuế, xuất bảng kê Excel/PDF.</span>
              </div>
            </div>
            <div class="feature-mini">
              <span class="feature-mini-icon" aria-hidden="true"><i class="fa-brands fa-google-drive"></i></span>
              <div>
                <strong>Kho Google Drive theo MST</strong>
                <span>Tập trung chứng từ gốc, phân quyền chặt chẽ theo nhóm.</span>
              </div>
            </div>
            <div class="feature-mini">
              <span class="feature-mini-icon" aria-hidden="true"><i class="fa-solid fa-shield-halved"></i></span>
              <div>
                <strong>Kiểm tra rủi ro &amp; Phân quyền</strong>
                <span>Cảnh báo nhà cung cấp rủi ro và tách bạch dữ liệu từng công ty.</span>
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

    @if (w) {
      <app-onboarding-tour
        [open]="tourOpen()"
        [canManageIam]="w.permissions.includes('IAM:MANAGE')"
        [canUseDrive]="hasDrive()"
        (closed)="onTourClosed($event)" />
      <app-assistant-widget
        [activeTaxCode]="mst() || ''"
        (openTour)="tourOpen.set(true)" />
      <app-feedback-modal
        [open]="feedbackOpen()"
        [activeTaxCode]="mst() || ''"
        (closed)="feedbackOpen.set(false)" />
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
  readonly tourOpen = signal(false);
  readonly feedbackOpen = signal(false);

  private tourStorageKey(): string {
    const email = (this.access.email || 'anon').trim().toLowerCase();
    return `thl.tour.hidden.${email}`;
  }

  onTourClosed(ev: { dontShowAgain: boolean }): void {
    this.tourOpen.set(false);
    if (ev.dontShowAgain) {
      try {
        localStorage.setItem(this.tourStorageKey(), '1');
      } catch {}
    }
  }
  readonly joinBusy = signal(false);
  readonly joiningOrgId = signal('');
  readonly joinMessage = signal('');
  readonly joinError = signal(false);
  readonly orgQuery = signal('');

  readonly userInitial = computed(() => (this.access.email || 'U').trim().charAt(0).toUpperCase());

  readonly filteredAvailableOrgs = computed(() => {
    const pendingIds = new Set(this.access.pendingOrganizations().map(o => o.orgId));
    const q = this.orgQuery().trim().toLowerCase();
    return this.access.availableOrganizations().filter(o => {
      if (pendingIds.has(o.orgId)) return false;
      if (!q) return true;
      return o.orgName.toLowerCase().includes(q) || o.orgCode.toLowerCase().includes(q);
    });
  });

  orgInitials(name: string): string {
    const parts = (name || '').trim().split(/\s+/).filter(Boolean);
    if (parts.length === 0) return 'CT';
    if (parts.length === 1) return parts[0].slice(0, 2).toUpperCase();
    return (parts[0][0] + parts[1][0]).toUpperCase();
  }

  async requestJoin(orgId: string, orgName: string): Promise<void> {
    this.joinBusy.set(true);
    this.joiningOrgId.set(orgId);
    this.joinError.set(false);
    this.joinMessage.set('');
    try {
      const res = await firstValueFrom(
        this.http.post<{
          success: boolean;
          pendingOrganizations?: { orgId: string; orgName: string; status: string; requestedAtUtc: string }[];
          availableOrganizations?: { orgId: string; orgCode: string; orgName: string; orgType: string }[];
        }>(apiBaseUrl() + '/identity/workspaces/request-join', { orgId })
      );
      if (res.pendingOrganizations) this.access.pendingOrganizations.set(res.pendingOrganizations);
      if (res.availableOrganizations) this.access.availableOrganizations.set(res.availableOrganizations);
      this.joinMessage.set(`Đã gửi yêu cầu tham gia "${orgName}". Vui lòng chờ Chủ công ty duyệt & phân quyền.`);
    } catch (e: any) {
      this.joinError.set(true);
      this.joinMessage.set(e?.error?.message || 'Không gửi được yêu cầu tham gia. Vui lòng thử lại.');
    } finally {
      this.joinBusy.set(false);
      this.joiningOrgId.set('');
    }
  }

  ngOnInit(): void {
    const w = this.access.current();
    if (this.outcome && w && this.hasDrive()) {
      void this.toggleDrive(w.orgId);
    }
    if (w) {
      try {
        if (localStorage.getItem(this.tourStorageKey()) !== '1') {
          this.tourOpen.set(true);
        }
      } catch {
        this.tourOpen.set(true);
      }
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
