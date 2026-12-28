import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, effect, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../../../core/api-base-url';
import {
  AvailableEtaxCompanyDto,
  CompanyPeriodLockDto,
  DriveVaultSummaryDto,
  IamAdminService,
  IamDashboardDto,
  IdentityAuditLogDto,
  OrgCompanySummaryDto,
  OrganizationDto,
  OrgMemberDto,
  PermissionOverrideDto,
  TeamDetailDto,
  TeamSummaryDto
} from '../../../core/auth/iam-admin.service';
import { Access } from '../../../core/auth/workspace';
import { ScreenHistory } from '../../../core/work/screen-history';
import { describeDriveCallbackResult } from '../drive-callback.util';
import { PaginationBarComponent } from '../../../shared/pagination-bar.component';

export type AdminTab = 'dashboard' | 'members' | 'companies' | 'teams' | 'drives' | 'audit';

@Component({
  selector: 'app-iam-admin',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink, PaginationBarComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .iam-shell { min-height: 100vh; background: var(--ui-surface-2); color: var(--ui-ink); font-family: system-ui, -apple-system, sans-serif; }
    .iam-shell.embedded { min-height: auto; background: transparent; }
    .iam-shell * { box-sizing: border-box; }
    .iam-header { background: #fff; border-bottom: 1px solid var(--ui-border); padding: 12px 22px; display: flex; align-items: center; justify-content: space-between; gap: 12px; flex-wrap: wrap; position: sticky; top: 0; z-index: 20; }
    .iam-body { display: grid; grid-template-columns: 235px 1fr; min-height: calc(100vh - 58px); }
    .iam-shell.embedded .iam-body { display: block; min-height: 0; }
    .iam-sidebar { background: #fff; border-right: 1px solid var(--ui-border); padding: 16px 12px; display: flex; flex-direction: column; gap: 5px; }
    .iam-nav-btn { text-align: left; padding: 10px 12px; border-radius: 8px; border: 0; background: transparent; cursor: pointer; font-size: 14px; color: var(--ui-sub); font-weight: 500; display: flex; align-items: center; justify-content: space-between; }
    .iam-nav-btn:hover:not(.active) { background: var(--ui-surface-2); color: var(--ui-ink); }
    .iam-nav-btn.active { background: var(--ui-primary); color: #fff; font-weight: 600; }
    .iam-embedded-bar { display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; padding: 10px 14px; margin-bottom: 14px; }
    .iam-embedded-tabs { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
    .iam-subtab { padding: 7px 12px; border-radius: 8px; border: 1px solid var(--ui-border); background: var(--ui-surface); color: var(--ui-sub); font-size: 13px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; gap: 6px; }
    .iam-subtab:hover:not(.active) { background: var(--ui-surface-2); color: var(--ui-ink); }
    .iam-subtab.active { background: var(--ui-primary); border-color: var(--ui-primary); color: #fff; }
    .iam-main { padding: 22px; max-width: 1220px; min-width: 0; }
    .iam-shell.embedded .iam-main { max-width: 100%; padding: 14px 20px 28px; }
    .card { background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; padding: 16px 18px; overflow-x: auto; box-shadow: 0 1px 2px rgba(15,23,42,.03); }
    .card + .card { margin-top: 14px; }
    .kpi-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(190px, 1fr)); gap: 12px; margin-bottom: 16px; }
    .btn { padding: 8px 14px; border-radius: 8px; border: 1px solid var(--ui-border-strong); background: #fff; color: var(--ui-ink); cursor: pointer; font-size: 13px; font-weight: 600; text-decoration: none; display: inline-flex; align-items: center; gap: 6px; }
    .btn:hover:not(:disabled) { background: var(--ui-surface-2); }
    .btn:disabled { opacity: .55; cursor: not-allowed; }
    .btn-primary { background: var(--ui-primary); color: #fff; border-color: var(--ui-primary); }
    .btn-primary:hover:not(:disabled) { background: var(--ui-primary-dark); }
    .btn-danger { color: var(--ui-danger); border-color: var(--ui-danger-line); background: var(--ui-danger-soft); }
    .btn-sm { padding: 5px 10px; font-size: 12px; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    th, td { padding: 10px 12px; border-bottom: 1px solid var(--ui-border); text-align: left; }
    th { color: var(--ui-muted); font-weight: 600; background: var(--ui-surface); white-space: nowrap; }
    tr:last-child td { border-bottom: 0; }
    .badge { padding: 3px 9px; border-radius: 999px; font-size: 12px; font-weight: 600; white-space: nowrap; }
    .b-active { background: var(--ui-ok-chip); color: var(--ui-ok); }
    .b-pending { background: var(--ui-warn-chip); color: var(--ui-warn); }
    .b-revoked { background: var(--ui-danger-chip); color: var(--ui-danger); }
    input[type="text"], input[type="email"], input[type="date"], select { padding: 8px 10px; border: 1px solid var(--ui-border-strong); border-radius: 8px; font-size: 13px; background: #fff; color: var(--ui-ink); }
    .vault-cards { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 300px), 1fr)); gap: 14px; margin-top: 12px; }
    .vault-card { border: 1px solid var(--ui-border); border-radius: 12px; padding: 14px 16px; background: var(--ui-surface); }
    .bar-track { height: 8px; border-radius: 999px; background: var(--ui-border); overflow: hidden; margin: 8px 0; }
    .bar-fill { height: 100%; background: var(--ui-primary); border-radius: 999px; }
    .bar-fill.warn { background: #d97706; }
    .bar-fill.err { background: var(--ui-danger); }
    .check-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(220px, 1fr)); gap: 8px; margin-top: 8px; max-height: 190px; overflow-y: auto; padding: 4px 2px; }
    .check-item { display: flex; align-items: flex-start; gap: 8px; padding: 8px 10px; border: 1px solid var(--ui-border); border-radius: 8px; background: var(--ui-surface); cursor: pointer; font-size: 13px; }
    .check-item:hover { border-color: #94a3b8; }

    .drawer-backdrop { position: fixed; inset: 0; background: rgba(15, 23, 42, .45); display: flex; justify-content: flex-end; z-index: 50; }
    .drawer { width: min(660px, 100vw); height: 100dvh; background: #fff; display: flex; flex-direction: column; box-shadow: -8px 0 24px rgba(0,0,0,.14); font-size: 14px; color: #172e46; overflow-x: hidden; }
    .drawer-title, .drawer-actions { padding: 16px 22px; display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; border-bottom: 1px solid var(--ui-border); }
    .drawer-title strong { display: block; font-size: 18px; }
    .drawer-title div { min-width: 0; overflow-wrap: anywhere; flex: 1; }
    .drawer small, .hint { color: var(--ui-sub); font-size: 13px; line-height: 1.5; }
    .drawer-actions { border-top: 1px solid var(--ui-border); border-bottom: 0; }
    .drawer-body { flex: 1; min-height: 0; overflow-y: auto; overflow-x: hidden; padding: 18px 22px; overscroll-behavior: contain; }
    .drawer input:not([type=checkbox]), .drawer select { max-width: 100%; min-width: 0; background: white; color: inherit; }
    .drawer label { min-width: 0; font-weight: 500; }
    .drawer .fields > label > input:not([type=checkbox]), .drawer .fields > label > select { display: block; width: 100%; margin-top: 6px; }
    .fields { display: grid; grid-template-columns: 1fr 1fr; gap: 14px; margin-bottom: 14px; }
    .scope { background: #f1f8f8; color: #185b59; border-radius: 8px; padding: 11px 14px; line-height: 1.5; margin-bottom: 12px; font-size: 13px; }
    .permission-heading { display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; margin-top: 18px; }
    .permission-heading strong { font-size: 16px; }
    .group { border: 1px solid var(--ui-border); border-radius: 12px; overflow: hidden; margin: 12px 0; }
    .group summary { background: var(--ui-surface); padding: 11px 14px; cursor: pointer; font-weight: 600; }
    .group summary small { float: right; font-weight: 400; color: #08665f; }
    .perm { display: grid; grid-template-columns: 1fr 285px; align-items: center; gap: 8px; border-top: 1px solid var(--ui-border); padding: 8px 14px; }
    .options { display: grid; grid-template-columns: 1.25fr 1fr .8fr; border: 1px solid var(--ui-border-strong); border-radius: 8px; overflow: hidden; }
    .options button { background: white; color: #486076; border: 0; padding: 8px 2px; font: 500 12px system-ui; cursor: pointer; }
    .options button + button { border-left: 1px solid var(--ui-border); }
    .options button:hover { background: #f2f7fc; }
    .options button[aria-pressed=true] { background: #e1ebf7; color: #204770; font-weight: 650; }
    .options .allow[aria-pressed=true] { background: #08776d; color: white; }
    .options .deny[aria-pressed=true] { background: var(--ui-danger); color: white; }
    .options button:focus-visible { outline: 2px solid #157bbb; outline-offset: -3px; }
    .drawer-actions [role=alert] { width: 100%; color: var(--ui-danger); }
    @media (max-width: 720px) {
      .card > table { min-width: 720px; }
      .iam-body { grid-template-columns: 1fr; }
      .iam-sidebar { flex-direction: row; overflow: auto; white-space: nowrap; min-width: 0; }
      .iam-shell.embedded .iam-main, .iam-main, .drawer-body, .drawer-title, .drawer-actions { padding: 12px; }
      .perm { grid-template-columns: 1fr; padding: 10px; }
      .drawer-actions .btn { padding: 9px; }
      .fields { grid-template-columns: 1fr; }
      .kpi-grid { grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 8px; }
      .kpi-grid + * , .kpi-grid .card + .card { margin-top: 0; }
      .check-grid { grid-template-columns: 1fr; }
    }
  `],
  template: `
    <div class="iam-shell" [class.embedded]="embedded()">
      @if (!embedded()) {
      <header class="iam-header">
        <div>
          <a routerLink="/" title="Quay về trang chủ" style="font-weight:700;font-size:16px;color:var(--ui-primary-dark);text-decoration:none;display:inline-flex;align-items:center;gap:8px;">
            <span>{{ access.current()?.orgName || 'THL Consulting' }} · Trợ lý kế toán</span>
            <span style="font-size:12px;font-weight:600;color:var(--ui-muted);">/ Quản trị tài khoản &amp; Kho Drive</span>
          </a>
          <div style="font-size:12px;color:var(--ui-muted);margin-top:2px;">
            Đang đăng nhập: <strong>{{ access.email }}</strong>
            ({{ roles[access.current()?.role || ''] || access.current()?.role }})
          </div>
        </div>

        <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
          @if (access.current()?.role === 'OWNER') {
            <input aria-label="Nhập nhanh MST" type="text" #mstQuick placeholder="Nhập nhanh MST..." style="width:155px;" />
            <button type="button" class="btn btn-primary" (click)="register(mstQuick.value); mstQuick.value = ''">Gắn MST vào THL</button>
          }
          <select aria-label="Chọn tổ chức" [ngModel]="selectedOrgId()" (ngModelChange)="onSelectOrg($event)">
            @for (org of organizations(); track org.orgId) {
              <option [value]="org.orgId">{{ org.orgName }}</option>
            }
          </select>
          <a routerLink="/etax" class="btn">← Về eTax Pro</a>
        </div>
      </header>
      }

      <div class="iam-body">
        @if (!embedded()) {
        <aside class="iam-sidebar">
          <button type="button" class="iam-nav-btn" [class.active]="activeTab() === 'dashboard'" (click)="activeTab.set('dashboard')">
            <span>Tổng quan</span>
          </button>
          <button type="button" class="iam-nav-btn" [class.active]="activeTab() === 'members'" (click)="activeTab.set('members')">
            <span>Thành viên &amp; Phân quyền</span>
            @if ((dashboard()?.pendingMembersCount ?? 0) > 0) {
              <span class="badge b-pending" style="padding:1px 7px;font-size:12px;">{{ dashboard()!.pendingMembersCount }} chờ</span>
            }
          </button>
          <button type="button" class="iam-nav-btn" [class.active]="activeTab() === 'companies'" (click)="activeTab.set('companies')">
            <span>Doanh nghiệp (MST)</span>
            <span style="font-size:12px;opacity:.8;">{{ orgCompanies().length }}</span>
          </button>
          <button type="button" class="iam-nav-btn" [class.active]="activeTab() === 'teams'" (click)="activeTab.set('teams')">
            <span>Nhóm nhân sự</span>
            <span style="font-size:12px;opacity:.8;">{{ teams().length }}</span>
          </button>
          <button type="button" class="iam-nav-btn" [class.active]="activeTab() === 'drives'" (click)="activeTab.set('drives')">
            <span>Kho Google Drive</span>
            <span style="font-size:12px;opacity:.8;">{{ drives().length }}</span>
          </button>
          <button type="button" class="iam-nav-btn" [class.active]="activeTab() === 'audit'" (click)="activeTab.set('audit')">
            <span>Khóa kỳ &amp; Nhật ký</span>
          </button>
        </aside>
        }

        <main class="iam-main">
          @if (embedded()) {
            <div class="iam-embedded-bar">
              <div class="iam-embedded-tabs">
                <button type="button" class="iam-subtab" [class.active]="activeTab() === 'dashboard'" (click)="activeTab.set('dashboard')">
                  Tổng quan
                </button>
                <button type="button" class="iam-subtab" [class.active]="activeTab() === 'members'" (click)="activeTab.set('members')">
                  Thành viên &amp; Phân quyền
                  @if ((dashboard()?.pendingMembersCount ?? 0) > 0) {
                    <span class="badge b-pending" style="padding:1px 7px;font-size:12px;">{{ dashboard()!.pendingMembersCount }} chờ</span>
                  }
                </button>
                <button type="button" class="iam-subtab" [class.active]="activeTab() === 'companies'" (click)="activeTab.set('companies')">
                  Doanh nghiệp ({{ orgCompanies().length }})
                </button>
                <button type="button" class="iam-subtab" [class.active]="activeTab() === 'teams'" (click)="activeTab.set('teams')">
                  Nhóm nhân sự ({{ teams().length }})
                </button>
                <button type="button" class="iam-subtab" [class.active]="activeTab() === 'drives'" (click)="activeTab.set('drives')">
                  Kho Google Drive ({{ drives().length }})
                </button>
                <button type="button" class="iam-subtab" [class.active]="activeTab() === 'audit'" (click)="activeTab.set('audit')">
                  Khóa kỳ &amp; Nhật ký
                </button>
              </div>
              <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
                @if (access.current()?.role === 'OWNER') {
                  <input aria-label="Nhập nhanh MST" type="text" #mstQuickEmb placeholder="Nhập nhanh MST..." style="width:150px;" />
                  <button type="button" class="btn btn-primary btn-sm" (click)="register(mstQuickEmb.value); mstQuickEmb.value = ''">Gắn MST vào THL</button>
                }
                @if (organizations().length > 1) {
                  <select aria-label="Chọn tổ chức" [ngModel]="selectedOrgId()" (ngModelChange)="onSelectOrg($event)">
                    @for (org of organizations(); track org.orgId) {
                      <option [value]="org.orgId">{{ org.orgName }}</option>
                    }
                  </select>
                }
              </div>
            </div>
          }
          @if (driveCallbackBanner; as banner) {
            <div class="card" [style.border-color]="banner.isSuccess ? '#16a34a' : '#ef4444'"
                 [style.background]="banner.isSuccess ? 'var(--ui-ok-soft)' : 'var(--ui-danger-soft)'"
                 [style.color]="banner.isSuccess ? 'var(--ui-ok)' : 'var(--ui-danger)'"
                 style="margin-bottom:14px;font-size:14px;">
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

          @if (notice()) {
            <div class="card" style="margin-bottom:14px;border-color:var(--ui-primary);background:var(--ui-softer);color:#0f5132;font-size:13px;">
              {{ notice() }}
            </div>
          }
          @if (error()) {
            <div class="card" style="margin-bottom:14px;border-color:#ef4444;background:var(--ui-danger-soft);color:var(--ui-danger);font-size:13px;">
              {{ error() }}
            </div>
          }

          @if (activeTab() === 'dashboard' && dashboard()) {
            <div class="kpi-grid">
              <div class="card" style="cursor:pointer;" (click)="activeTab.set('members')">
                <div style="font-size:12px;color:var(--ui-muted);">Thành viên hoạt động</div>
                <div style="font-size:28px;font-weight:700;margin-top:4px;">{{ dashboard()!.activeMembersCount }}</div>
              </div>
              <div class="card" style="cursor:pointer;" (click)="activeTab.set('members')">
                <div style="font-size:12px;color:var(--ui-muted);">Chờ phê duyệt</div>
                <div style="font-size:28px;font-weight:700;color:var(--ui-warn);margin-top:4px;">{{ dashboard()!.pendingMembersCount }}</div>
              </div>
              <div class="card" style="cursor:pointer;" (click)="activeTab.set('companies')">
                <div style="font-size:12px;color:var(--ui-muted);">Doanh nghiệp (MST)</div>
                <div style="font-size:28px;font-weight:700;margin-top:4px;">{{ dashboard()!.companiesCount }}</div>
              </div>
              <div class="card" style="cursor:pointer;" (click)="activeTab.set('drives')">
                <div style="font-size:12px;color:var(--ui-muted);">Kho Google Drive</div>
                <div style="font-size:28px;font-weight:700;color:var(--ui-primary);margin-top:4px;">{{ drives().length || dashboard()!.driveVaultsCount }}</div>
              </div>
            </div>

            @if (drives().length === 0 && access.current()?.role === 'OWNER') {
              <div class="card" style="margin-bottom:14px;background:var(--ui-warn-soft);border-color:var(--ui-warn-line);">
                <div style="display:flex;justify-content:space-between;align-items:center;gap:12px;flex-wrap:wrap;">
                  <div>
                    <strong style="color:var(--ui-warn);font-size:14px;">Bước tiếp theo: Kết nối Kho Google Drive cho tổ chức</strong>
                    <div style="font-size:13px;color:var(--ui-warn);margin-top:3px;">
                      Tổ chức chưa có Kho Google Drive nào. Hãy liên kết 1 Gmail còn trống ≥ 10 GB để lưu trữ chứng từ cho các doanh nghiệp.
                    </div>
                  </div>
                  <button type="button" class="btn btn-primary" (click)="linkNewOrgDrive()">+ Liên kết Gmail Kho Drive ngay</button>
                </div>
              </div>
            }

            <div class="card">
              <h3 style="margin:0 0 12px;font-size:14px;">Yêu cầu chờ phê duyệt</h3>
              @if (dashboard()!.pendingMembers.length === 0) {
                <div style="font-size:13px;color:var(--ui-muted);">Không có yêu cầu chờ duyệt.</div>
              } @else {
                <table>
                  <thead><tr><th>Họ tên</th><th>Email</th><th>Vai trò đề xuất</th><th>Thao tác</th></tr></thead>
                  <tbody>
                    @for (m of dashboard()!.pendingMembers; track m.memberId) {
                      <tr>
                        <td>{{ m.displayName }}</td>
                        <td>{{ m.email }}</td>
                        <td>{{ roles[m.primaryRoleCode] || m.primaryRoleCode }}</td>
                        <td><button type="button" class="btn btn-primary btn-sm" (click)="openDrawer(m)">Duyệt &amp; Phân quyền</button></td>
                      </tr>
                    }
                  </tbody>
                </table>
              }
            </div>
          }

          @if (activeTab() === 'members') {
            <div class="card">
              <h3 style="margin:0 0 10px;font-size:14px;">Mời thành viên mới</h3>
              <div style="display:flex;flex-wrap:wrap;gap:8px;align-items:flex-start;">
                <label class="ui-field">Email Google *<input type="email" autocomplete="off" [(ngModel)]="inviteEmail" placeholder="ten@gmail.com" style="min-width:210px;" [attr.aria-invalid]="formError()?.field === 'inviteEmail' || null" [attr.aria-describedby]="formError()?.field === 'inviteEmail' ? 'err-inviteEmail' : null" />@if (formError()?.field === 'inviteEmail') { <small class="ui-error" id="err-inviteEmail" role="alert">{{ formError()!.text }}</small> }</label>
                <label class="ui-field">Họ tên hiển thị<input type="text" [(ngModel)]="inviteName" placeholder="Nguyễn Văn A" /></label>
                <label class="ui-field">Vai trò<select [(ngModel)]="inviteRole">
                  <option value="OWNER">Chủ công ty</option>
                  <option value="CHIEF_ACCOUNTANT">Kế toán trưởng</option>
                  <option value="ACCOUNTANT">Kế toán viên</option>
                  <option value="DRIVE_MANAGER">Quản lý Drive</option>
                  <option value="VIEWER">Người xem</option>
                  <option value="CLIENT_GUEST">Khách hàng (1 MST)</option>
                </select></label>
                @if (teams().length > 0) {
                  <label class="ui-field">Nhóm<select [(ngModel)]="inviteTeamId">
                    <option value="">— Không gán nhóm —</option>
                    @for (t of teams(); track t.teamId) {
                      <option [value]="t.teamId">{{ t.teamName }}</option>
                    }
                  </select></label>
                }
                <button type="button" class="btn btn-primary ui-field-btn" (click)="inviteMember()">+ Mời thành viên</button>
              </div>
            </div>

            <div class="card">
              <table>
                <thead>
                  <tr><th>Họ tên &amp; Email</th><th>Vai trò</th><th>Nhóm</th><th>MST riêng</th><th>Trạng thái</th><th>Thao tác</th></tr>
                </thead>
                <tbody>
                  @for (m of pagedMembers(); track m.memberId) {
                    <tr>
                      <td>
                        <div style="font-weight:600;">{{ m.displayName }}</div>
                        @if (m.displayName !== m.email) {
                          <div style="font-size:12px;color:var(--ui-muted);">{{ m.email }}</div>
                        }
                      </td>
                      <td>{{ roles[m.primaryRoleCode] || m.primaryRoleCode }}</td>
                      <td>{{ m.teamNames.join(', ') || '—' }}</td>
                      <td>
                        @if (m.primaryRoleCode === 'OWNER' || m.primaryRoleCode === 'SUPER_ADMIN') {
                          <span style="color:var(--ui-primary);font-weight:600;">Tất cả MST</span>
                        } @else {
                          {{ countAllowedCompanies(m) }} MST
                        }
                      </td>
                      <td>
                        <span class="badge" [class.b-active]="m.status==='ACTIVE'" [class.b-pending]="m.status==='PENDING'" [class.b-revoked]="m.status==='REVOKED'">
                          {{ statuses[m.status] || m.status }}
                        </span>
                      </td>
                      <td>
                        @if (m.primaryRoleCode !== 'SUPER_ADMIN') {
                          <div style="display:flex;gap:6px;flex-wrap:wrap;">
                            <button type="button" class="btn btn-sm" [class.btn-primary]="m.status === 'PENDING'" (click)="openDrawer(m)">
                              {{ m.status === 'PENDING' ? 'Duyệt & Phân quyền ›' : 'Phân quyền ›' }}
                            </button>
                            @if (access.current()?.role === 'OWNER' && m.email.toLowerCase() !== access.email.toLowerCase()) {
                              <button type="button" class="btn btn-danger btn-sm" (click)="deleteMember(m)">Xóa</button>
                            }
                          </div>
                        }
                      </td>
                    </tr>
                  }
                </tbody>
              </table>
              <app-pagination-bar
                [total]="members().length"
                [page]="membersPage()"
                [pageSize]="membersPageSize()"
                unit="thành viên"
                (pageChange)="membersPage.set($event)"
                (pageSizeChange)="membersPageSize.set($event); membersPage.set(1)" />
            </div>
          }

          @if (activeTab() === 'companies') {
            @if (access.current()?.role === 'OWNER') {
              <div class="card">
                <h3 style="margin:0 0 8px;font-size:14px;">Thêm Doanh nghiệp (MST) vào tổ chức</h3>
                <p style="margin:0 0 10px;font-size:13px;color:var(--ui-muted);">
                  Chọn 1 chạm từ danh sách công ty đã có trong eTax Pro hoặc nhập MST + Tên công ty mới.
                </p>
                <div style="display:flex;gap:8px;flex-wrap:wrap;align-items:flex-start;">
                  <label class="ui-field">Mã số thuế *<input type="text" inputmode="numeric" [(ngModel)]="newCompanyTaxCode" placeholder="VD: 0111192875" [attr.aria-invalid]="formError()?.field === 'newCompanyTaxCode' || null" [attr.aria-describedby]="formError()?.field === 'newCompanyTaxCode' ? 'err-newCompanyTaxCode' : null" />@if (formError()?.field === 'newCompanyTaxCode') { <small class="ui-error" id="err-newCompanyTaxCode" role="alert">{{ formError()!.text }}</small> }</label>
                  <label class="ui-field" style="min-width:min(100%, 250px);flex:1;">Tên doanh nghiệp<input type="text" [(ngModel)]="newCompanyName" /></label>
                  <button type="button" class="btn btn-primary ui-field-btn" (click)="registerManualCompany()">+ Gắn doanh nghiệp</button>
                </div>

                @if (unregisteredEtaxCompanies().length > 0) {
                  <div style="margin-top:14px;padding-top:12px;border-top:1px solid var(--ui-border);">
                    <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:8px;">
                      <strong style="font-size:13px;color:var(--ui-body);">Công ty có sẵn trong eTax chưa gắn vào tổ chức ({{ unregisteredEtaxCompanies().length }}):</strong>
                      <button type="button" class="btn btn-sm" (click)="registerAllEtaxCompanies()">+ Gắn tất cả vào THL</button>
                    </div>
                    <div style="display:flex;gap:8px;flex-wrap:wrap;">
                      @for (c of unregisteredEtaxCompanies(); track c.taxCode) {
                        <button type="button" class="btn btn-sm" (click)="register(c.taxCode, c.companyName)">
                          + {{ c.taxCode }} · {{ c.companyName }}
                        </button>
                      }
                    </div>
                  </div>
                }
              </div>
            }

            <div class="card">
              <h3 style="margin:0 0 12px;font-size:14px;">Danh sách Doanh nghiệp đang quản lý ({{ orgCompanies().length }})</h3>
              @if (orgCompanies().length === 0) {
                <div style="font-size:13px;color:var(--ui-muted);">Chưa có doanh nghiệp nào được gắn vào tổ chức.</div>
              } @else {
                <table>
                  <thead>
                    <tr>
                      <th>Mã số thuế</th>
                      <th>Tên doanh nghiệp</th>
                      <th>Nhóm phụ trách</th>
                      <th>Kho Google Drive lưu chứng từ</th>
                      <th>Chứng từ</th>
                      @if (access.current()?.role === 'OWNER') {
                        <th>Thao tác</th>
                      }
                    </tr>
                  </thead>
                  <tbody>
                    @for (c of orgCompanies(); track c.taxCode) {
                      <tr>
                        <td style="font-weight:700;font-family:monospace;">{{ c.taxCode }}</td>
                        <td style="font-weight:500;">{{ c.companyName }}</td>
                        <td>{{ c.teamNames.join(', ') || '—' }}</td>
                        <td>
                          @if (access.current()?.role === 'OWNER' && drives().length > 0) {
                            <select aria-label="Kho Drive của doanh nghiệp" [ngModel]="c.linkedVaultId || ''" (ngModelChange)="assignVaultForCompany(c.taxCode, $event)">
                              <option value="">— Chưa gắn kho Drive —</option>
                              @for (v of drives(); track v.vaultId) {
                                <option [value]="v.vaultId">{{ v.ownerEmail }} (Trống {{ formatGb(v.freeBytes) }})</option>
                              }
                            </select>
                          } @else if (c.linkedOwnerEmail) {
                            <span class="badge b-active">{{ c.linkedOwnerEmail }}</span>
                          } @else {
                            <span class="badge b-pending">Chưa gắn kho</span>
                          }
                        </td>
                        <td>{{ c.documentCount }} tệp</td>
                        @if (access.current()?.role === 'OWNER') {
                          <td>
                            <button type="button" class="btn btn-danger btn-sm" (click)="deleteCompany(c.taxCode, c.companyName)">Xóa MST</button>
                          </td>
                        }
                      </tr>
                    }
                  </tbody>
                </table>
              }
            </div>
          }

          @if (activeTab() === 'teams') {
            <div class="card" style="display:flex;gap:8px;align-items:flex-start;flex-wrap:wrap;">
              <label class="ui-field" style="min-width:min(100%, 260px);">Tên nhóm nhân sự *<input type="text" [(ngModel)]="newTeamName" placeholder="VD: Nhóm kế toán 01" [attr.aria-invalid]="formError()?.field === 'newTeamName' || null" [attr.aria-describedby]="formError()?.field === 'newTeamName' ? 'err-newTeamName' : null" />@if (formError()?.field === 'newTeamName') { <small class="ui-error" id="err-newTeamName" role="alert">{{ formError()!.text }}</small> }</label>
              <button type="button" class="btn btn-primary ui-field-btn" (click)="createTeam()">+ Tạo nhóm mới</button>
              <span style="font-size:13px;color:var(--ui-muted);">Thành viên trong nhóm sẽ tự động được truy cập tất cả MST gắn cho nhóm đó.</span>
            </div>

            <div class="card">
              <table>
                <thead><tr><th>Tên nhóm</th><th>Vai trò mặc định</th><th>Số thành viên</th><th>Số DN (MST)</th><th>Thao tác</th></tr></thead>
                <tbody>
                  @for (t of teams(); track t.teamId) {
                    <tr>
                      <td style="font-weight:600;">{{ t.teamName }}</td>
                      <td>{{ roles[t.defaultRoleCode] || t.defaultRoleCode }}</td>
                      <td>{{ t.memberCount }} người</td>
                      <td>{{ t.companyCount }} MST</td>
                      <td><button type="button" class="btn btn-sm" (click)="openTeamEditor(t)">Gán người &amp; MST ›</button></td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>

            @if (editingTeam(); as td) {
              <div class="card" style="border-color:var(--ui-primary);">
                <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:12px;">
                  <h3 style="margin:0;font-size:16px;">Cấu hình Nhóm: {{ td.teamName }}</h3>
                  <button type="button" class="btn btn-sm" (click)="editingTeam.set(null)">Đóng</button>
                </div>

                <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,280px),1fr));gap:16px;">
                  <div>
                    <strong style="font-size:13px;">1. Chọn thành viên thuộc nhóm:</strong>
                    <div class="check-grid">
                      @for (m of members(); track m.memberId) {
                        @if (m.status === 'ACTIVE') {
                          <label class="check-item">
                            <input type="checkbox" [(ngModel)]="teamMemberChecks[m.memberId]" />
                            <span>
                              <strong style="display:block;">{{ m.displayName }}</strong>
                              <small style="color:var(--ui-muted);">{{ m.email }}</small>
                            </span>
                          </label>
                        }
                      }
                    </div>
                  </div>

                  <div>
                    <strong style="font-size:13px;">2. Chọn Doanh nghiệp (MST) do nhóm phụ trách:</strong>
                    <div class="check-grid">
                      @for (c of orgCompanies(); track c.taxCode) {
                        <label class="check-item">
                          <input type="checkbox" [(ngModel)]="teamCompanyChecks[c.taxCode]" />
                          <span>
                            <strong style="display:block;">{{ c.taxCode }}</strong>
                            <small style="color:var(--ui-muted);">{{ c.companyName }}</small>
                          </span>
                        </label>
                      }
                    </div>
                  </div>
                </div>

                <div style="margin-top:14px;display:flex;justify-content:flex-end;gap:8px;">
                  <button type="button" class="btn" (click)="editingTeam.set(null)">Hủy</button>
                  <button type="button" class="btn btn-primary" (click)="saveTeamDetail()">Lưu cấu hình Nhóm</button>
                </div>
              </div>
            }
          }

          @if (activeTab() === 'drives') {
            <div class="card">
              <div style="display:flex;justify-content:space-between;align-items:flex-start;gap:12px;flex-wrap:wrap;">
                <div>
                  <h3 style="margin:0;font-size:16px;">Kho lưu trữ Google Drive của tổ chức ({{ drives().length }})</h3>
                  <p style="margin:4px 0 0;font-size:13px;color:var(--ui-muted);">
                    Kết nối 1 hoặc nhiều tài khoản Google Drive (còn trống ≥ 10 GB), sau đó gán cho từng doanh nghiệp bên dưới mà không cần đăng nhập lại nhiều lần.
                  </p>
                </div>
                @if (['OWNER', 'DRIVE_MANAGER'].includes(access.current()?.role || '') && access.current()?.permissions?.includes('DRIVE:MANAGE')) {
                  <div style="display:flex;gap:8px;flex-wrap:wrap;align-items:center;">
                    @if (orgCompanies().length > 0) {
                      <select aria-label="Chọn doanh nghiệp gắn kho" [(ngModel)]="linkVaultForMst">
                        <option value="">Chỉ thêm kho vào Tổ chức</option>
                        @for (c of orgCompanies(); track c.taxCode) {
                          <option [value]="c.taxCode">Gắn luôn cho MST {{ c.taxCode }}</option>
                        }
                      </select>
                    }
                    <button type="button" class="btn btn-primary" (click)="linkNewOrgDrive()">
                      + Liên kết Gmail Kho Drive mới
                    </button>
                  </div>
                }
              </div>

              @if (drives().length === 0) {
                <div style="margin-top:14px;padding:18px;border-radius:12px;background:var(--ui-surface);border:1px dashed var(--ui-border-strong);font-size:14px;color:var(--ui-sub);">
                  @if (access.current()?.role === 'OWNER') {
                    Chưa có kho Google Drive nào được liên kết. Bấm nút <strong>+ Liên kết Gmail Kho Drive mới</strong> ở góc phải để ủy quyền tài khoản Gmail lưu trữ (yêu cầu còn trống ít nhất 10 GB).
                  } @else {
                    Bạn chưa được Chủ công ty phân công quản lý kho Google Drive nào, hoặc tổ chức chưa liên kết kho.
                  }
                </div>
              } @else {
                <div class="vault-cards">
                  @for (d of drives(); track d.vaultId) {
                    <div class="vault-card">
                      <div style="display:flex;justify-content:space-between;align-items:flex-start;gap:8px;">
                        <div style="min-width:0;">
                          <div style="font-weight:700;font-size:14px;overflow-wrap:anywhere;">{{ d.ownerEmail }}</div>
                          <div style="font-size:12px;color:var(--ui-muted);margin-top:2px;">
                            Đang lưu trữ: <strong>{{ d.assignedCompaniesCount }} doanh nghiệp</strong>
                          </div>
                        </div>
                        <span class="badge" [class.b-active]="d.quotaStatus === 'SUFFICIENT_10GB'" [class.b-pending]="d.quotaStatus !== 'SUFFICIENT_10GB'">
                          {{ d.quotaStatus === 'SUFFICIENT_10GB' ? 'Đạt ≥ 10 GB' : 'Cần kiểm tra' }}
                        </span>
                      </div>

                      <div class="bar-track">
                        <div class="bar-fill"
                             [class.warn]="vaultUsagePct(d) >= 80 && vaultUsagePct(d) < 90"
                             [class.err]="vaultUsagePct(d) >= 90"
                             [style.width.%]="vaultUsagePct(d)"></div>
                      </div>

                      <div style="display:flex;justify-content:space-between;font-size:12px;color:var(--ui-sub);">
                        <span>Đã dùng: <strong>{{ (d.storageQuotaUsageBytes / 1073741824).toFixed(2) }} GB</strong></span>
                        <span>Còn trống: <strong>{{ formatGb(d.freeBytes) }}</strong></span>
                      </div>

                      <div style="font-size:12px;color:var(--ui-muted);margin-top:8px;">
                        Quản lý kho: <strong>{{ d.managerEmails.join(', ') || 'Chủ công ty' }}</strong>
                      </div>

                      <div style="margin-top:10px;display:flex;gap:8px;flex-wrap:wrap;">
                        @if (access.current()?.role === 'OWNER') {
                          <button type="button" class="btn btn-danger btn-sm" (click)="deleteDriveVault(d)">Xóa kho Drive</button>
                        }
                      </div>
                    </div>
                  }
                </div>
              }
            </div>

            @if (access.current()?.role === 'OWNER' && orgCompanies().length > 0 && drives().length > 0) {
              <div class="card">
                <h3 style="margin:0 0 10px;font-size:14px;">Phân bổ Doanh nghiệp (MST) vào Kho Google Drive (1 chạm)</h3>
                <table>
                  <thead>
                    <tr><th>MST</th><th>Tên doanh nghiệp</th><th>Kho Drive đang gắn</th><th>Số chứng từ</th></tr>
                  </thead>
                  <tbody>
                    @for (c of orgCompanies(); track c.taxCode) {
                      <tr>
                        <td style="font-weight:700;font-family:monospace;">{{ c.taxCode }}</td>
                        <td>{{ c.companyName }}</td>
                        <td>
                          <select aria-label="Kho Drive của doanh nghiệp" [ngModel]="c.linkedVaultId || ''"
                                  [disabled]="savingVaultTaxCodes()[c.taxCode]"
                                  (ngModelChange)="assignVaultForCompany(c.taxCode, $event)">
                            <option value="">— Chọn kho Google Drive —</option>
                            @for (v of drives(); track v.vaultId) {
                              <option [value]="v.vaultId">{{ v.ownerEmail }} (Trống {{ formatGb(v.freeBytes) }})</option>
                            }
                          </select>
                          @if (savingVaultTaxCodes()[c.taxCode]) {
                            <small style="margin-left:6px;color:var(--ui-primary);font-weight:600;">Đang lưu...</small>
                          }
                        </td>
                        <td>{{ c.documentCount }} tệp</td>
                      </tr>
                    }
                  </tbody>
                </table>
              </div>
            }
          }

          @if (activeTab() === 'audit') {
            <div class="card">
              <h3 style="margin:0 0 10px;font-size:14px;">Khóa kỳ kế toán</h3>
              <div style="display:flex;flex-wrap:wrap;gap:8px;align-items:flex-start;">
                <label class="ui-field">Mã số thuế *<input type="text" inputmode="numeric" [(ngModel)]="lockTaxCode" [attr.aria-invalid]="formError()?.field === 'lockTaxCode' || null" [attr.aria-describedby]="formError()?.field === 'lockTaxCode' ? 'err-lockTaxCode' : null" />@if (formError()?.field === 'lockTaxCode') { <small class="ui-error" id="err-lockTaxCode" role="alert">{{ formError()!.text }}</small> }</label>
                <label class="ui-field">Khóa trước ngày *<input type="date" [(ngModel)]="lockDate" [attr.aria-invalid]="formError()?.field === 'lockDate' || null" [attr.aria-describedby]="formError()?.field === 'lockDate' ? 'err-lockDate' : null" />@if (formError()?.field === 'lockDate') { <small class="ui-error" id="err-lockDate" role="alert">{{ formError()!.text }}</small> }</label>
                <label class="ui-field">Lý do<input type="text" [(ngModel)]="lockReason" placeholder="VD: Đã nộp BCTC Q3" /></label>
                <button type="button" class="btn btn-primary ui-field-btn" (click)="savePeriodLock()">Khóa kỳ</button>
              </div>
              @if (periodLocks().length > 0) {
                <table style="margin-top:12px;">
                  <thead><tr><th>MST</th><th>Khóa trước ngày</th><th>Lý do</th><th>Người khóa</th></tr></thead>
                  <tbody>
                    @for (l of periodLocks(); track l.lockId) {
                      <tr><td>{{ l.companyTaxCode }}</td><td>{{ l.lockBeforeDate }}</td><td>{{ l.reason || '—' }}</td><td>{{ l.lockedBySub }}</td></tr>
                    }
                  </tbody>
                </table>
              }
            </div>

            <div class="card">
              <h3 style="margin:0 0 12px;font-size:14px;">Nhật ký phân quyền &amp; Kho Drive</h3>
              <table>
                <thead><tr><th>Thời gian</th><th>Bảng</th><th>Người thực hiện</th><th>Hành động</th><th>Chi tiết</th></tr></thead>
                <tbody>
                  @for (a of pagedAuditLogs(); track a.logId) {
                    <tr>
                      <td>{{ a.createdAtUtc | date:'dd/MM HH:mm' }}</td>
                      <td>{{ a.sourceTable }}</td>
                      <td>{{ a.actorSub }}</td>
                      <td>{{ a.action }}</td>
                      <td>{{ a.detail }}</td>
                    </tr>
                  }
                </tbody>
              </table>
              <app-pagination-bar
                [total]="auditLogs().length"
                [page]="auditPage()"
                [pageSize]="auditPageSize()"
                unit="nhật ký"
                (pageChange)="auditPage.set($event)"
                (pageSizeChange)="auditPageSize.set($event); auditPage.set(1)" />
            </div>
          }
        </main>
      </div>

      @if (editingMember()) {
        <div class="drawer-backdrop" (click)="editingMember.set(null)">
          <div class="drawer" role="dialog" aria-modal="true" aria-label="Phân quyền thành viên" (click)="$event.stopPropagation()" (keydown.escape)="editingMember.set(null)">
            <div class="drawer-title">
              <div>
                <strong>Phân quyền thành viên</strong>
                <small>@if (editingMember()!.displayName !== editingMember()!.email) { {{ editingMember()!.displayName }} · }{{ editingMember()!.email }}</small>
              </div>
              <button type="button" class="btn" aria-label="Đóng" (click)="editingMember.set(null)">✕</button>
            </div>

            <div class="drawer-body">
              <div class="fields">
                <label style="font-size:13px;">Vai trò
                  <select [(ngModel)]="editRole">
                    <option value="OWNER">Chủ công ty</option>
                    <option value="CHIEF_ACCOUNTANT">Kế toán trưởng</option>
                    <option value="ACCOUNTANT">Kế toán viên</option>
                    <option value="DRIVE_MANAGER">Quản lý Drive</option>
                    <option value="VIEWER">Người xem</option>
                    <option value="CLIENT_GUEST">Khách hàng (1 MST)</option>
                  </select>
                </label>
                <label style="font-size:13px;">Trạng thái
                  <select [(ngModel)]="editStatus">
                    <option value="ACTIVE">Hoạt động</option>
                    <option value="PENDING">Chờ duyệt</option>
                    <option value="REVOKED">Thu hồi</option>
                  </select>
                </label>
              </div>

              @if (teams().length > 0) {
                <div class="group" style="padding:10px 12px;">
                  <strong style="font-size:13px;display:block;margin-bottom:6px;">Nhóm nhân sự (tự động kế thừa MST của nhóm)</strong>
                  <div style="display:flex;gap:8px;flex-wrap:wrap;">
                    @for (t of teams(); track t.teamId) {
                      <label style="display:inline-flex;align-items:center;gap:6px;font-size:13px;padding:5px 9px;border:1px solid var(--ui-border);border-radius:8px;background:var(--ui-surface);">
                        <input type="checkbox" [(ngModel)]="editTeams[t.teamId]" />
                        {{ t.teamName }} ({{ t.companyCount }} MST)
                      </label>
                    }
                  </div>
                </div>
              }

              @if (editRole === 'OWNER') {
                <div class="scope">Chủ công ty có quyền truy cập mọi mã số thuế của tổ chức, trừ những mã bị chặn riêng.</div>
              } @else {
                @if (orgCompanies().length > 0) {
                  <div class="group" style="padding:10px 12px;">
                    <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
                      <strong style="font-size:13px;">Chọn nhanh Doanh nghiệp (MST) được truy cập</strong>
                      <div style="display:flex;gap:6px;">
                        <button type="button" class="btn btn-sm" (click)="toggleAllMemberCompanies(true)">Chọn tất cả</button>
                        <button type="button" class="btn btn-sm" (click)="toggleAllMemberCompanies(false)">Bỏ chọn</button>
                      </div>
                    </div>
                    <div class="check-grid">
                      @for (c of orgCompanies(); track c.taxCode) {
                        <label class="check-item">
                          <input type="checkbox" [checked]="isCompanyChecked(c.taxCode)" (change)="onCompanyCheckbox(c.taxCode, $any($event.target).checked)" />
                          <span style="min-width:0;">
                            <strong style="display:block;">{{ c.taxCode }}</strong>
                            <small style="display:block;overflow-wrap:anywhere;">{{ c.companyName }}</small>
                          </span>
                        </label>
                      }
                    </div>
                  </div>
                }

                <div class="fields">
                  <label>Mã số thuế được truy cập
                    <input type="text" [(ngModel)]="editCodes" placeholder="Nhập các MST, cách nhau bằng dấu phẩy" />
                  </label>
                  <label>Ngày hết hạn (giờ Việt Nam)
                    <input type="date" [(ngModel)]="editExpiryDate" />
                  </label>
                </div>
                <small>Để trống ngày hết hạn nếu không giới hạn thời gian.</small>
              }

              @if (access.current()?.role === 'OWNER' && drives().length) {
                <div class="group">
                  <div class="scope" style="margin:0;border-radius:0;">Kho Google Drive được giao quản lý dung lượng</div>
                  @for (d of drives(); track d.vaultId) {
                    <label style="display:block;padding:8px 14px;font-size:13px;">
                      <input type="checkbox" [(ngModel)]="managed[d.vaultId]" /> {{ d.vaultName }} · {{ d.ownerEmail }}
                    </label>
                  }
                </div>
              }

              <div class="permission-heading">
                <strong>Quyền theo chức năng</strong>
                <small>{{ countOverrides(permissionCodes) }} / {{ permissionCodes.length }} quyền tùy chỉnh</small>
              </div>
              <small>Theo vai trò dùng quyền mặc định. Nếu có cả hai thiết lập, quyền chặn được ưu tiên.</small>

              @for (group of permissionGroups; track group.title) {
                <details class="group" open>
                  <summary>{{ group.title }} <small>{{ countOverrides(group.codes) || 'Theo vai trò' }}{{ countOverrides(group.codes) ? ' tùy chỉnh' : '' }}</small></summary>
                  @for (code of group.codes; track code) {
                    <div class="perm">
                      <span>{{ actionName(code) }}</span>
                      @if (access.current()?.role !== 'OWNER' && (code.startsWith('IAM:') || code.startsWith('DRIVE:'))) {
                        <small>Chỉ Chủ công ty mới được sửa mục này</small>
                      } @else if (editRole === 'OWNER' && code === 'IAM:MANAGE') {
                        <small>Luôn được quản trị</small>
                      } @else {
                        <div class="options" role="group" [attr.aria-label]="group.title + ' · ' + actionName(code)">
                          @for (opt of options; track opt.value) {
                            <button type="button"
                                    [class.allow]="opt.value === 'ALLOW'"
                                    [class.deny]="opt.value === 'DENY'"
                                    [attr.aria-pressed]="choices[code] === opt.value"
                                    (click)="choices[code] = opt.value">{{ opt.label }}</button>
                          }
                        </div>
                      }
                    </div>
                  }
                </details>
              }
            </div>

            <div class="drawer-actions">
              @if (access.current()?.role === 'OWNER' && editingMember()?.primaryRoleCode !== 'OWNER') {
                <select #successor (change)="recipient = successor.value" aria-label="Người nhận bàn giao">
                  <option value="">Chọn người nhận bàn giao</option>
                  @for (n of members(); track n.memberId) {
                    @if (n.status === 'ACTIVE' && n.memberId !== editingMember()?.memberId) {
                      <option [value]="n.memberId">{{ n.email }}</option>
                    }
                  }
                </select>
                <button type="button" class="btn" [disabled]="!recipient" (click)="handover(successor.value)">Bàn giao và thu hồi</button>
              }
              @if (error()) {
                <div role="alert">{{ error() }}</div>
              }
              <button type="button" class="btn btn-danger" (click)="quickRevoke()">Thu hồi quyền</button>
              <div style="display:flex;gap:8px;">
                <button type="button" class="btn" (click)="editingMember.set(null)">Hủy</button>
                <button type="button" class="btn btn-primary" (click)="saveMemberPermissions()">Lưu thay đổi</button>
              </div>
            </div>
          </div>
        </div>
      }
    </div>
  `
})
export class IamAdminComponent implements OnInit {
  private readonly iam = inject(IamAdminService);
  private readonly http = inject(HttpClient);
  private readonly route = inject(ActivatedRoute);
  readonly access = inject(Access);

  readonly embedded = input<boolean>(false);
  readonly initialTab = input<AdminTab | null>(null);
  readonly activeTab = signal<AdminTab>('dashboard');

  constructor() {
    effect(() => {
      const t = this.initialTab();
      if (t) this.activeTab.set(t);
    });
    inject(ScreenHistory).bind(s => s === 'IAM',
      () => ({ tab: this.activeTab() === 'dashboard' ? '' : this.activeTab() }),
      v => this.activeTab.set((v['tab'] as AdminTab) || 'dashboard'));
  }
  readonly organizations = signal<OrganizationDto[]>([]);
  readonly selectedOrgId = signal<string>('');
  readonly dashboard = signal<IamDashboardDto | null>(null);
  readonly members = signal<OrgMemberDto[]>([]);
  readonly teams = signal<TeamSummaryDto[]>([]);
  readonly drives = signal<DriveVaultSummaryDto[]>([]);
  readonly orgCompanies = signal<OrgCompanySummaryDto[]>([]);
  readonly etaxCompanies = signal<AvailableEtaxCompanyDto[]>([]);
  readonly periodLocks = signal<CompanyPeriodLockDto[]>([]);
  readonly auditLogs = signal<IdentityAuditLogDto[]>([]);
  readonly membersPage = signal(1);
  readonly membersPageSize = signal(20);
  readonly auditPage = signal(1);
  readonly auditPageSize = signal(20);
  readonly pagedMembers = computed(() => {
    const start = (this.membersPage() - 1) * this.membersPageSize();
    return this.members().slice(start, start + this.membersPageSize());
  });
  readonly pagedAuditLogs = computed(() => {
    const start = (this.auditPage() - 1) * this.auditPageSize();
    return this.auditLogs().slice(start, start + this.auditPageSize());
  });
  readonly notice = signal<string | null>(null);
  readonly error = signal<string | null>(null);

  private readonly searchParams = new URLSearchParams(location.search);
  readonly driveCallbackBanner = describeDriveCallbackResult(
    this.searchParams.get('drive'),
    this.searchParams.get('drive_detail')
  );

  readonly formError = signal<{ field: string; text: string } | null>(null);
  inviteEmail = '';
  inviteName = '';
  inviteRole = 'ACCOUNTANT';
  inviteTeamId = '';
  newTeamName = '';
  newCompanyTaxCode = '';
  newCompanyName = '';
  linkVaultForMst = '';
  lockTaxCode = '';
  lockDate = '';
  lockReason = '';

  readonly editingTeam = signal<TeamDetailDto | null>(null);
  teamMemberChecks: Record<string, boolean> = {};
  teamCompanyChecks: Record<string, boolean> = {};

  readonly editingMember = signal<OrgMemberDto | null>(null);
  editRole = 'ACCOUNTANT';
  editStatus = 'ACTIVE';
  editExpiryDate = '';
  editCodes = '';
  editTeams: Record<string, boolean> = {};
  managed: Record<string, boolean> = {};
  choices: Record<string, 'ALLOW' | 'DENY' | ''> = {};
  recipient = '';

  readonly roles: Record<string, string> = {
    SUPER_ADMIN: 'Super Admin',
    OWNER: 'Chủ công ty',
    CHIEF_ACCOUNTANT: 'Kế toán trưởng',
    ACCOUNTANT: 'Kế toán viên',
    DRIVE_MANAGER: 'Quản lý Drive',
    VIEWER: 'Người xem',
    CLIENT_GUEST: 'Khách hàng'
  };
  readonly statuses: Record<string, string> = {
    ACTIVE: 'Hoạt động',
    PENDING: 'Chờ duyệt',
    REVOKED: 'Đã thu hồi'
  };
  readonly options = [
    { value: '', label: 'Theo vai trò' },
    { value: 'ALLOW', label: 'Cho phép' },
    { value: 'DENY', label: 'Chặn' }
  ] as const;
  readonly permissionGroups = [
    { title: 'Hóa đơn điện tử', codes: ['EINVOICE:VIEW', 'EINVOICE:CREATE', 'EINVOICE:EDIT', 'EINVOICE:EXPORT', 'EINVOICE:SYNC'] },
    { title: 'Tờ khai thuế', codes: ['ETAX:VIEW', 'ETAX:EXPORT', 'ETAX:SYNC'] },
    { title: 'Giấy nộp tiền', codes: ['GNT:VIEW', 'GNT:EXPORT', 'GNT:SYNC'] },
    { title: 'Google Drive', codes: ['DRIVE:MANAGE', 'DRIVE:READ', 'DRIVE:WRITE'] },
    { title: 'Quản trị tổ chức', codes: ['IAM:MANAGE'] }
  ];
  readonly permissionCodes = this.permissionGroups.flatMap(group => group.codes);
  readonly actions: Record<string, string> = {
    VIEW: 'Xem dữ liệu',
    CREATE: 'Thêm mới',
    EDIT: 'Chỉnh sửa',
    EXPORT: 'Xuất dữ liệu',
    SYNC: 'Đồng bộ',
    'DRIVE:READ': 'Xem và tải chứng từ',
    'DRIVE:WRITE': 'Tải chứng từ lên',
    'DRIVE:MANAGE': 'Quản lý kho Drive',
    'IAM:MANAGE': 'Quản lý thành viên và phân quyền'
  };

  actionName(code: string): string {
    return this.actions[code] ?? this.actions[code.split(':')[1]];
  }

  countOverrides(codes: string[]): number {
    return codes.filter(code => !!this.choices[code]).length;
  }

  unregisteredEtaxCompanies(): AvailableEtaxCompanyDto[] {
    return this.etaxCompanies().filter(c => !c.alreadyInThisOrg);
  }

  countAllowedCompanies(m: OrgMemberDto): number {
    return m.companyOverrides.filter(c => c.effect === 'ALLOW').length;
  }

  async ngOnInit(): Promise<void> {
    const requestedTab = this.embedded() ? null : this.route.snapshot.queryParamMap.get('tab') as AdminTab | null;
    if (requestedTab && ['dashboard', 'members', 'companies', 'teams', 'drives', 'audit'].includes(requestedTab)) {
      this.activeTab.set(requestedTab);
    } else if (!this.embedded() && this.searchParams.get('drive')) {
      this.activeTab.set('drives');
    }

    try {
      const orgs = await this.iam.getOrganizations();
      this.organizations.set(orgs);
      if (orgs.length > 0) {
        this.selectedOrgId.set(orgs[0].orgId);
        await this.reloadAll();
      }
    } catch (e: any) {
      this.error.set(e?.error?.message || e?.message || 'Không kết nối được tới máy chủ phân quyền.');
    }
  }

  async onSelectOrg(orgId: string): Promise<void> {
    this.selectedOrgId.set(orgId);
    await this.reloadAll();
  }

  async reloadAll(): Promise<void> {
    const orgId = this.selectedOrgId();
    if (!orgId) return;
    this.error.set(null);
    try {
      const canManageDrive = Boolean(this.access.current()?.permissions.includes('DRIVE:MANAGE'));
      const [dash, mems, tms, drvs, compCat, locks, logs] = await Promise.all([
        this.iam.getDashboard(orgId),
        this.iam.getMembers(orgId),
        this.iam.getTeams(orgId),
        canManageDrive ? this.iam.getDrives(orgId) : Promise.resolve([]),
        this.iam.getCompaniesCatalog(orgId).catch(() => ({ registered: [], availableFromEtax: [] })),
        this.iam.getPeriodLocks(orgId),
        this.iam.getAuditLogs(orgId)
      ]);
      this.dashboard.set(dash);
      this.members.set(mems);
      this.teams.set(tms);
      this.drives.set(drvs);
      this.orgCompanies.set(compCat.registered);
      this.etaxCompanies.set(compCat.availableFromEtax);
      this.periodLocks.set(locks);
      this.auditLogs.set(logs);
    } catch (e: any) {
      this.error.set(e?.error?.message || e?.message || 'Không tải được dữ liệu phân quyền.');
    }
  }

  async register(raw: string, companyName?: string): Promise<void> {
    const mst = raw.trim();
    if (!mst) return;
    this.error.set(null);
    try {
      await this.iam.registerCompany(this.selectedOrgId(), mst, companyName);
      this.notice.set(`Đã gắn MST ${mst} vào tổ chức. Bạn có thể gán Kho Drive và phân quyền cho nhân viên.`);
      await this.reloadAll();
    } catch {
      this.error.set('Không gắn được MST này. Kiểm tra lại định dạng MST (10 hoặc 13 chữ số) hoặc nhập kèm tên doanh nghiệp ở tab Doanh nghiệp.');
    }
  }

  async registerManualCompany(): Promise<void> {
    if (!this.valid(['newCompanyTaxCode', !!this.newCompanyTaxCode.trim(), 'Nhập mã số thuế, 10 hoặc 13 chữ số.'])) return;
    await this.register(this.newCompanyTaxCode.trim(), this.newCompanyName.trim() || this.newCompanyTaxCode.trim());
    if (this.error()) return; // gắn không được thì giữ lại để sửa
    this.newCompanyTaxCode = '';
    this.newCompanyName = '';
  }

  async registerAllEtaxCompanies(): Promise<void> {
    const list = this.unregisteredEtaxCompanies();
    if (!list.length) return;
    let count = 0;
    for (const c of list) {
      try {
        await this.iam.registerCompany(this.selectedOrgId(), c.taxCode, c.companyName);
        count++;
      } catch {}
    }
    this.notice.set(`Đã gắn ${count} doanh nghiệp từ eTax vào tổ chức.`);
    await this.reloadAll();
  }

  async linkNewOrgDrive(): Promise<void> {
    this.error.set(null);
    try {
      const params: Record<string, string> = {
        mode: 'link_vault',
        returnUrl: '/admin/iam'
      };
      if (this.linkVaultForMst) {
        params['taxCode'] = this.linkVaultForMst;
      }
      const res = await firstValueFrom(
        this.http.get<{ authorizationUrl: string }>(apiBaseUrl() + '/identity/auth/google/start', { params })
      );
      location.assign(res.authorizationUrl);
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không khởi tạo được kết nối Google Drive. Chỉ tài khoản có quyền quản lý kho Drive mới thực hiện được.');
    }
  }

  readonly savingVaultTaxCodes = signal<Record<string, boolean>>({});

  async assignVaultForCompany(taxCode: string, vaultId: string): Promise<void> {
    this.error.set(null);
    this.savingVaultTaxCodes.update(m => ({ ...m, [taxCode]: true }));
    try {
      if (!vaultId) {
        await firstValueFrom(this.http.post(apiBaseUrl() + '/identity/drive/' + encodeURIComponent(taxCode) + '/unlink', {}));
        this.notice.set(`Đã ngắt kho Drive của MST ${taxCode}.`);
      } else {
        await this.iam.assignCompanyVault(this.selectedOrgId(), taxCode, vaultId);
        this.notice.set(`Đã gán kho Google Drive cho MST ${taxCode}.`);
      }
      this.orgCompanies.update(list =>
        list.map(c => (c.taxCode === taxCode ? { ...c, linkedVaultId: vaultId || null } : c))
      );
      await this.reloadAll();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không cập nhật được kho Drive cho MST này.');
    } finally {
      this.savingVaultTaxCodes.update(m => {
        const next = { ...m };
        delete next[taxCode];
        return next;
      });
    }
  }

  // Báo lỗi ngay dưới ô sai. Trả về true khi mọi ô đều hợp lệ.
  private valid(...rules: [field: string, ok: boolean, text: string][]): boolean {
    const bad = rules.find(rule => !rule[1]);
    this.formError.set(bad ? { field: bad[0], text: bad[2] } : null);
    return !bad;
  }

  async inviteMember(): Promise<void> {
    const orgId = this.selectedOrgId();
    if (!this.valid(['inviteEmail', /^\S+@\S+\.\S+$/.test(this.inviteEmail.trim()), 'Nhập email đúng dạng ten@gmail.com.']) || !orgId) return;
    try {
      await this.iam.inviteMember(orgId, {
        email: this.inviteEmail.trim(),
        displayName: this.inviteName.trim() || this.inviteEmail.trim(),
        primaryRoleCode: this.inviteRole,
        teamId: this.inviteTeamId || null
      });
      this.inviteEmail = '';
      this.inviteName = '';
      this.inviteTeamId = '';
      this.notice.set('Đã tạo lời mời thành viên.');
      await this.reloadAll();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không thể mời thành viên.');
    }
  }

  async createTeam(): Promise<void> {
    const orgId = this.selectedOrgId();
    if (!this.valid(['newTeamName', !!this.newTeamName.trim(), 'Nhập tên nhóm.']) || !orgId) return;
    try {
      await this.iam.createTeam(orgId, this.newTeamName.trim());
      this.newTeamName = '';
      this.notice.set('Đã tạo nhóm nhân sự mới. Bấm "Gán người & MST" để phân bổ.');
      await this.reloadAll();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không thể tạo nhóm.');
    }
  }

  async openTeamEditor(team: TeamSummaryDto): Promise<void> {
    try {
      const detail = await this.iam.getTeamDetail(this.selectedOrgId(), team.teamId);
      this.teamMemberChecks = Object.fromEntries(detail.memberIds.map(id => [id, true]));
      this.teamCompanyChecks = Object.fromEntries(detail.companyTaxCodes.map(c => [c, true]));
      this.editingTeam.set(detail);
    } catch {
      this.error.set('Không tải được chi tiết nhóm.');
    }
  }

  async saveTeamDetail(): Promise<void> {
    const td = this.editingTeam();
    if (!td) return;
    try {
      const memberIds = Object.keys(this.teamMemberChecks).filter(k => this.teamMemberChecks[k]);
      const companyTaxCodes = Object.keys(this.teamCompanyChecks).filter(k => this.teamCompanyChecks[k]);
      await this.iam.updateTeam(this.selectedOrgId(), td.teamId, { memberIds, companyTaxCodes });
      this.editingTeam.set(null);
      this.notice.set(`Đã cập nhật nhóm "${td.teamName}" (${memberIds.length} thành viên, ${companyTaxCodes.length} MST).`);
      await this.reloadAll();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không thể lưu cấu hình nhóm.');
    }
  }

  async savePeriodLock(): Promise<void> {
    const orgId = this.selectedOrgId();
    if (!this.valid(['lockTaxCode', !!this.lockTaxCode.trim(), 'Nhập mã số thuế cần khóa.'], ['lockDate', !!this.lockDate, 'Chọn ngày khóa.']) || !orgId) return;
    try {
      await this.iam.setPeriodLock(orgId, this.lockTaxCode.trim(), this.lockDate, this.lockReason.trim());
      this.notice.set(`Đã khóa kỳ kế toán cho MST ${this.lockTaxCode.trim()}.`);
      await this.reloadAll();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không thể khóa kỳ kế toán.');
    }
  }

  openDrawer(m: OrgMemberDto): void {
    this.error.set(null);
    this.recipient = '';
    this.editingMember.set(m);
    this.editRole = m.primaryRoleCode;
    this.editStatus = m.status === 'PENDING' ? 'ACTIVE' : m.status;
    this.editExpiryDate = m.expiresAtUtc ? m.expiresAtUtc.slice(0, 10) : '';
    this.editTeams = Object.fromEntries(m.teamIds.map(id => [id, true]));
    this.managed = Object.fromEntries(m.managedVaultIds.map(id => [id, true]));
    this.editCodes = m.companyOverrides.filter(c => c.effect === 'ALLOW').map(c => c.companyTaxCode).join(', ');
    for (const code of this.permissionCodes) {
      this.choices[code] =
        m.permissionOverrides.find(p => !p.companyTaxCode && !p.expiresAtUtc && p.permissionCode === code)?.effect ?? '';
    }
  }

  private parsedEditCodeSet(): Set<string> {
    return new Set(this.editCodes.split(',').map(x => x.trim()).filter(Boolean));
  }

  isCompanyChecked(taxCode: string): boolean {
    return this.parsedEditCodeSet().has(taxCode);
  }

  onCompanyCheckbox(taxCode: string, checked: boolean): void {
    const set = this.parsedEditCodeSet();
    if (checked) set.add(taxCode);
    else set.delete(taxCode);
    this.editCodes = Array.from(set).join(', ');
  }

  toggleAllMemberCompanies(selectAll: boolean): void {
    this.editCodes = selectAll ? this.orgCompanies().map(c => c.taxCode).join(', ') : '';
  }

  async saveMemberPermissions(): Promise<void> {
    const orgId = this.selectedOrgId();
    const m = this.editingMember();
    if (!orgId || !m) return;
    if (this.editRole === 'OWNER' && (this.editExpiryDate || this.choices['IAM:MANAGE'] === 'DENY')) {
      this.error.set('Hãy bỏ ngày hết hạn và quyền chặn quản trị trước khi chọn vai trò chủ công ty.');
      return;
    }
    const overrides: PermissionOverrideDto[] = m.permissionOverrides.filter(
      p => p.companyTaxCode || p.expiresAtUtc || !this.permissionCodes.includes(p.permissionCode)
    );
    for (const permissionCode of this.permissionCodes) {
      const effect = this.choices[permissionCode];
      if (effect) overrides.push({ permissionCode, effect });
    }
    const codes = this.parsedEditCodeSet();
    const companyOverrides = m.companyOverrides.filter(c => c.effect === 'DENY' || codes.has(c.companyTaxCode));
    for (const companyTaxCode of codes) {
      if (!companyOverrides.some(c => c.companyTaxCode === companyTaxCode)) {
        companyOverrides.push({ companyTaxCode, effect: 'ALLOW' });
      }
    }
    const selectedTeamIds = Object.keys(this.editTeams).filter(id => this.editTeams[id]);

    try {
      await this.iam.updateMemberPermissions(orgId, m.memberId, {
        primaryRoleCode: this.editRole,
        status: this.editStatus,
        expectedVersion: m.permissionVersion,
        teamIds: selectedTeamIds,
        permissionOverrides:
          this.access.current()?.role === 'OWNER'
            ? overrides
            : overrides.filter(o => !o.permissionCode.startsWith('IAM:') && !o.permissionCode.startsWith('DRIVE:')),
        companyOverrides,
        managedVaultIds:
          this.access.current()?.role === 'OWNER' && this.access.current()?.permissions.includes('DRIVE:MANAGE')
            ? Object.keys(this.managed).filter(id => this.managed[id])
            : undefined,
        expiresAtUtc: this.editExpiryDate ? `${this.editExpiryDate}T16:59:59Z` : null
      });
      this.editingMember.set(null);
      this.notice.set(`Đã lưu phân quyền cho ${m.displayName}.`);
      await this.reloadAll();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không thể lưu phân quyền.');
    }
  }

  async handover(id: string): Promise<void> {
    const m = this.editingMember();
    if (!m || !id || !confirm('Chuyển MST và kho được giao, sau đó thu hồi quyền thành viên này?')) return;
    try {
      await this.iam.offboardMember(this.selectedOrgId(), m.memberId, id);
      this.editingMember.set(null);
      await this.reloadAll();
    } catch {
      this.error.set('Không bàn giao được. Kiểm tra trạng thái người nhận.');
    }
  }

  async quickRevoke(): Promise<void> {
    if (!confirm('Thu hồi quyền truy cập của ' + this.editingMember()?.email + '?')) return;
    this.editStatus = 'REVOKED';
    await this.saveMemberPermissions();
  }

  async deleteMember(m: OrgMemberDto): Promise<void> {
    const orgId = this.selectedOrgId();
    if (!orgId) return;
    if (!confirm(`Xóa vĩnh viễn tài khoản Gmail "${m.email}" (${m.displayName}) khỏi tổ chức? Mọi phân quyền MST và nhóm của tài khoản này sẽ bị gỡ bỏ.`)) {
      return;
    }
    this.error.set(null);
    this.notice.set(null);
    try {
      await this.iam.deleteMember(orgId, m.memberId);
      if (this.editingMember()?.memberId === m.memberId) {
        this.editingMember.set(null);
      }
      this.notice.set(`Đã xóa tài khoản "${m.email}" khỏi tổ chức.`);
      await this.reloadAll();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không thể xóa tài khoản thành viên.');
    }
  }

  async deleteCompany(taxCode: string, companyName: string): Promise<void> {
    const orgId = this.selectedOrgId();
    if (!orgId) return;
    if (!confirm(`Xóa doanh nghiệp MST ${taxCode} (${companyName}) khỏi tổ chức? Liên kết kho Drive và phân quyền nhân sự cho MST này sẽ bị gỡ (tệp gốc trên Google Drive vẫn được giữ nguyên).`)) {
      return;
    }
    this.error.set(null);
    this.notice.set(null);
    try {
      await this.iam.deleteCompany(orgId, taxCode);
      this.notice.set(`Đã xóa doanh nghiệp MST ${taxCode} khỏi tổ chức.`);
      await this.reloadAll();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không thể xóa doanh nghiệp này.');
    }
  }

  async deleteDriveVault(d: DriveVaultSummaryDto): Promise<void> {
    const orgId = this.selectedOrgId();
    if (!orgId) return;
    if (!confirm(`Xóa tài khoản Kho Google Drive "${d.ownerEmail}" khỏi hệ thống? Token lưu trữ và liên kết với ${d.assignedCompaniesCount} doanh nghiệp sẽ bị gỡ (các tệp đã tải lên trên Google Drive của bạn vẫn an toàn).`)) {
      return;
    }
    this.error.set(null);
    this.notice.set(null);
    try {
      await this.iam.deleteDriveVault(orgId, d.vaultId);
      this.notice.set(`Đã xóa tài khoản kho Google Drive "${d.ownerEmail}".`);
      await this.reloadAll();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không thể xóa kho Google Drive.');
    }
  }

  vaultUsagePct(d: DriveVaultSummaryDto): number {
    if (!d.storageQuotaLimitBytes || d.storageQuotaLimitBytes <= 0) return 15;
    return Math.min(100, Math.max(2, Math.round((d.storageQuotaUsageBytes / d.storageQuotaLimitBytes) * 100)));
  }

  formatGb(bytes?: number | null): string {
    if (bytes == null) return 'chưa xác minh';
    return (bytes / 1073741824).toFixed(2) + ' GB';
  }
}
