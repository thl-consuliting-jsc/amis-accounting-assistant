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
      text: 'Chưa nhận được quyền truy cập Google Drive (drive.file / offline). Khi màn hình Google hiện ra, vui lòng tick chọn đủ ô cấp quyền Google Drive rồi bấm Tiếp tục.',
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
      text: 'Chỉ Chủ công ty (OWNER) có quyền DRIVE:MANAGE trên MST này mới được liên kết hoặc đổi Gmail kho.',
      isSuccess: false
    };
  }
  return {
    text: 'Không thể liên kết kho Google Drive. Hãy kiểm tra: (1) Đã bật Google Drive API trên Google Cloud Console, (2) Gmail kho đã nằm trong danh sách Test Users (nếu app ở chế độ Testing), và (3) Đã tick cấp quyền Drive.',
    isSuccess: false,
    helpUrl: 'https://console.cloud.google.com/apis/library/drive.googleapis.com'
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
      <article class="state-card">
        @if (access.unavailable) {
          <h2>Chưa tải được quyền truy cập</h2>
          <a class="top-btn" href="/">Thử lại</a>
        } @else if (access.list().length) {
          <h2 style="margin-top:0;">Chọn tổ chức làm việc</h2>
          <div style="display:flex;gap:10px;flex-wrap:wrap;">
            @for (org of access.list(); track org.orgId) {
              <button type="button" (click)="access.select(org)">{{ org.orgName }}</button>
            }
          </div>
        } @else {
          <h2 style="margin-top:0;">Tài khoản đang chờ cấp quyền</h2>
          <p>Gmail <strong>{{ access.email }}</strong> chưa được phê duyệt hoặc chưa được gán vào tổ chức. Vui lòng liên hệ Chủ công ty để duyệt quyền truy cập.</p>
          <a class="top-btn" href="/">Kiểm tra lại</a>
        }
      </article>
    } @else if (drive()) {
      <div class="drive-hub">
        <div class="drive-hub-head">
          <div>
            <h2>Kho lưu trữ chứng từ Google Drive</h2>
            <div style="font-size:13px;color:#64748b;margin-top:2px;">
              Lưu trữ chứng từ gốc theo từng Mã số thuế trên Google Drive công ty (phân quyền qua SQL Server HUNG_DB3)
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
    } catch {
      // Keep current list on transient error.
    }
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
    } catch {
      this.drives.set([]);
      this.message.set('Không kiểm tra được dung lượng. Vui lòng kiểm tra kết nối Gmail kho.');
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
