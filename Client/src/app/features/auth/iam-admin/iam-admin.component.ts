import { Access } from '../../../core/auth/workspace';
import { HttpClient as WorkspaceHttp } from '@angular/common/http';
import { apiBaseUrl } from '../../../core/api-base-url';
import { firstValueFrom } from 'rxjs';
import { CommonModule } from '@angular/common';
import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import {
  CompanyPeriodLockDto,
  DriveVaultSummaryDto,
  IamAdminService,
  IamDashboardDto,
  IdentityAuditLogDto,
  OrganizationDto,
  OrgMemberDto,
  PermissionOverrideDto,
  TeamSummaryDto
} from '../../../core/auth/iam-admin.service';

type AdminTab = 'dashboard' | 'members' | 'teams' | 'drives' | 'audit';

const MATRIX_MODULES = [
  { code: 'EINVOICE', name: 'Hóa đơn điện tử' },
  { code: 'ETAX', name: 'Tờ khai thuế' },
  { code: 'GNT', name: 'Giấy nộp tiền' },
  { code: 'BANK', name: 'Ngân hàng' },
  { code: 'AMIS', name: 'MISA AMIS' },
  { code: 'REPORT', name: 'Báo cáo' },
  { code: 'RISK', name: 'Kiểm soát rủi ro' }
];

const MATRIX_ACTIONS = ['VIEW', 'CREATE', 'EDIT', 'DELETE', 'EXPORT', 'SYNC'];

@Component({
  selector: 'app-iam-admin',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .iam-shell { min-height: 100vh; background: #f8fafc; color: #0f172a; font-family: system-ui, -apple-system, sans-serif; }
    .iam-header { background: #fff; border-bottom: 1px solid #e2e8f0; padding: 12px 24px; display: flex; align-items: center; justify-content: space-between; gap: 16px; }
    .iam-body { display: grid; grid-template-columns: 230px 1fr; min-height: calc(100vh - 57px); }
    .iam-sidebar { background: #fff; border-right: 1px solid #e2e8f0; padding: 16px 12px; display: flex; flex-direction: column; gap: 6px; }
    .iam-nav-btn { text-align: left; padding: 9px 12px; border-radius: 8px; border: 0; background: transparent; cursor: pointer; font-size: 13px; color: #475569; font-weight: 500; }
    .iam-nav-btn.active { background: #0f766e; color: #fff; font-weight: 600; }
    .iam-main { padding: 24px; max-width: 1200px; }
    .card { background: #fff; border: 1px solid #e2e8f0; border-radius: 12px; padding: 16px; }
    .kpi-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(180px, 1fr)); gap: 12px; margin-bottom: 16px; }
    .btn { padding: 8px 14px; border-radius: 8px; border: 1px solid #cbd5e1; background: #fff; cursor: pointer; font-size: 13px; font-weight: 500; }
    .btn-primary { background: #0f766e; color: #fff; border-color: #0f766e; }
    .btn-danger { color: #dc2626; border-color: #fecaca; background: #fef2f2; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    th, td { padding: 10px 12px; border-bottom: 1px solid #e2e8f0; text-align: left; }
    th { color: #64748b; font-weight: 600; background: #f8fafc; }
    .drawer-backdrop { position: fixed; inset: 0; background: rgba(15, 23, 42, .45); display: flex; justify-content: flex-end; z-index: 50; }
    .drawer { width: min(680px, 100vw); background: #fff; height: 100%; display: flex; flex-direction: column; box-shadow: -8px 0 24px rgba(0,0,0,.12); }
    .drawer-body { flex: 1; overflow-y: auto; padding: 16px; }
    .badge { padding: 2px 8px; border-radius: 999px; font-size: 12px; font-weight: 600; }
    .b-active { background: #dcfce7; color: #15803d; }
    .b-pending { background: #fef3c7; color: #b45309; }
    .b-revoked { background: #fee2e2; color: #b91c1c; }
    input[type="text"], input[type="email"], input[type="date"], select { padding: 7px 10px; border: 1px solid #cbd5e1; border-radius: 8px; font-size: 13px; }
    .iam-shell * {box-sizing:border-box}
    .iam-header,.register,.drawer-actions,.group-head,.drawer-title,.permission-heading{display:flex;align-items:center;gap:10px;flex-wrap:wrap}
    .register{order:1;margin-left:auto}
    .iam-header>div:last-child{order:2}
    .iam-main{min-width:0}
    .card{overflow-x:auto}
    .drawer{width:min(660px,100vw);height:100dvh;font-size:14px;color:#172e46}
    .drawer-title,.drawer-actions{padding:16px 22px;justify-content:space-between;border-bottom:1px solid #dae3ed}
    .drawer-title strong{display:block;font-size:18px}
    .drawer-title div{min-width:0;overflow-wrap:anywhere;flex:1}
    .drawer small,.hint{color:#52677c;font-size:13px;line-height:1.5}
    .drawer-actions{border-top:1px solid #dae3ed;border-bottom:0}
    .drawer-body{min-height:0;padding:20px 22px;overscroll-behavior:contain}
    .drawer input,.drawer select{max-width:100%;min-width:0;background:white;color:inherit}
    .drawer label{min-width:0;font-weight:500}
    .drawer label>input:not([type=checkbox]),.drawer select{display:block;width:100%;margin-top:6px}
    .fields{display:grid;grid-template-columns:1fr 1fr;gap:14px;margin-bottom:14px}
    .scope{background:#f1f8f8;color:#185b59;border-radius:9px;padding:12px 14px;line-height:1.5;margin-bottom:14px}
    .permission-heading{justify-content:space-between;margin-top:20px}
    .permission-heading strong{font-size:16px}
    .group{border:1px solid #dae3ed;border-radius:10px;overflow:hidden;margin:12px 0}
    .group summary{background:#f5f8fb;padding:12px 14px;cursor:pointer;font-weight:600}
    .group summary small{float:right;font-weight:400;color:#08665f}
    .perm{display:grid;grid-template-columns:1fr 285px;align-items:center;gap:8px;border-top:1px solid #e7edf2;padding:8px 14px}
    .options{display:grid;grid-template-columns:1.25fr 1fr .8fr;border:1px solid #ccd8e3;border-radius:7px;overflow:hidden}
    .options button{background:white;color:#486076;border:0;padding:8px 2px;font:500 12px system-ui;cursor:pointer}
    .options button+button{border-left:1px solid #dbe4ee}
    .options button:hover{background:#f2f7fc}
    .options button[aria-pressed=true]{background:#e1ebf7;color:#204770;font-weight:650}
    .options .allow[aria-pressed=true]{background:#08776d;color:white}
    .options .deny[aria-pressed=true]{background:#ba373e;color:white}
    .options button:focus-visible{outline:2px solid #157bbb;outline-offset:-3px}
    .drawer-actions [role=alert]{width:100%;color:#a41d2e}
    @media(max-width:720px){
      .iam-body{grid-template-columns:1fr}
      .iam-sidebar{flex-direction:row;overflow:auto;white-space:nowrap;min-width:0}
      .iam-main,.drawer-body,.drawer-title,.drawer-actions{padding:12px}
      .perm{grid-template-columns:1fr;padding:10px}
      .drawer-actions .btn{padding:9px}
      .register{margin:0}
      .iam-header>div{max-width:100%;flex-wrap:wrap}
      .fields{grid-template-columns:1fr}
    }
  `],
  template: `
    <div class="iam-shell">
      <header class="iam-header">
        @if(access.current()?.role === "OWNER"){<div class="register"><input type="text" #mst placeholder="MST khách hàng" /><button class="btn btn-primary" (click)="register(mst.value)">Gắn MST vào THL</button></div>}
        <div>
          <div style="font-weight:700;font-size:15px;">Quản trị tài khoản</div>
          <div style="font-size:12px;color:#64748b;">Thành viên, quyền truy cập và kho Google Drive</div>
        </div>
        <div style="display:flex;align-items:center;gap:10px;">
          <select [ngModel]="selectedOrgId()" (ngModelChange)="onSelectOrg($event)">
            @for (org of organizations(); track org.orgId) {
              <option [value]="org.orgId">{{ org.orgName }}</option>
            }
          </select>
          <a routerLink="/etax" class="btn" style="text-decoration:none;color:#0f172a;">← Về eTax Pro</a>
        </div>
      </header>

      <div class="iam-body">
        <aside class="iam-sidebar">
          <button class="iam-nav-btn" [class.active]="activeTab() === 'dashboard'" (click)="activeTab.set('dashboard')">Tổng quan</button>
          <button class="iam-nav-btn" [class.active]="activeTab() === 'members'" (click)="activeTab.set('members')">Thành viên &amp; Phân quyền</button>
          <button class="iam-nav-btn" [class.active]="activeTab() === 'teams'" (click)="activeTab.set('teams')">Nhóm nhân sự</button>
          <button class="iam-nav-btn" [class.active]="activeTab() === 'drives'" (click)="activeTab.set('drives')">Kho Google Drive</button>
          <button class="iam-nav-btn" [class.active]="activeTab() === 'audit'" (click)="activeTab.set('audit')">Khóa kỳ &amp; Nhật ký</button>
        </aside>

        <main class="iam-main">
          @if (notice()) {
            <div class="card" style="margin-bottom:14px;border-color:#0f766e;background:#f0fdfa;font-size:13px;">
              {{ notice() }}
            </div>
          }
          @if (error()) {
            <div class="card" style="margin-bottom:14px;border-color:#ef4444;background:#fef2f2;color:#b91c1c;font-size:13px;">
              {{ error() }}
            </div>
          }

          @if (activeTab() === 'dashboard' && dashboard()) {
            <div class="kpi-grid">
              <div class="card"><div style="font-size:12px;color:#64748b;">Thành viên hoạt động</div><div style="font-size:24px;font-weight:700;">{{ dashboard()!.activeMembersCount }}</div></div>
              <div class="card"><div style="font-size:12px;color:#64748b;">Chờ phê duyệt</div><div style="font-size:24px;font-weight:700;color:#b45309;">{{ dashboard()!.pendingMembersCount }}</div></div>
              <div class="card"><div style="font-size:12px;color:#64748b;">Doanh nghiệp (MST)</div><div style="font-size:24px;font-weight:700;">{{ dashboard()!.companiesCount }}</div></div>
              <div class="card"><div style="font-size:12px;color:#64748b;">Kho Google Drive</div><div style="font-size:24px;font-weight:700;">{{ dashboard()!.driveVaultsCount }}</div></div>
            </div>
            <div class="card">
              <h3 style="margin:0 0 12px;font-size:14px;">Yêu cầu chờ phê duyệt</h3>
              @if (dashboard()!.pendingMembers.length === 0) {
                <div style="font-size:13px;color:#64748b;">Không có yêu cầu chờ duyệt.</div>
              } @else {
                <table>
                  <thead><tr><th>Họ tên</th><th>Email</th><th>Vai trò</th><th>Thao tác</th></tr></thead>
                  <tbody>
                    @for (m of dashboard()!.pendingMembers; track m.memberId) {
                      <tr>
                        <td>{{ m.displayName }}</td>
                        <td>{{ m.email }}</td>
                        <td>{{ roles[m.primaryRoleCode] || m.primaryRoleCode }}</td>
                        <td><button class="btn btn-primary" (click)="openDrawer(m)">Duyệt &amp; Phân quyền</button></td>
                      </tr>
                    }
                  </tbody>
                </table>
              }
            </div>
          }

          @if (activeTab() === 'members') {
            <div class="card" style="margin-bottom:14px;">
              <h3 style="margin:0 0 10px;font-size:14px;">Mời thành viên mới</h3>
              <div style="display:flex;flex-wrap:wrap;gap:8px;align-items:center;">
                <input type="email" [(ngModel)]="inviteEmail" placeholder="Email Google..." />
                <input type="text" [(ngModel)]="inviteName" placeholder="Họ tên..." />
                <select [(ngModel)]="inviteRole">
                  <option value="OWNER">Chủ công ty</option>
                  <option value="CHIEF_ACCOUNTANT">Kế toán trưởng</option>
                  <option value="ACCOUNTANT">Kế toán viên</option>
                  <option value="DRIVE_MANAGER">Quản lý Drive</option>
                  <option value="VIEWER">Người xem</option>
                  <option value="CLIENT_GUEST">Khách hàng (1 MST)</option>
                </select>
                <button class="btn btn-primary" (click)="inviteMember()">+ Mời thành viên</button>
              </div>
            </div>

            <div class="card">
              <table>
                <thead>
                  <tr><th>Họ tên &amp; Email</th><th>Vai trò</th><th>Nhóm</th><th>Trạng thái</th><th>Thao tác</th></tr>
                </thead>
                <tbody>
                  @for (m of members(); track m.memberId) {
                    <tr>
                      <td>
                        <div style="font-weight:600;">{{ m.displayName }}</div>
                        @if(m.displayName!==m.email){<div style="font-size:12px;color:#64748b;">{{ m.email }}</div>}
                      </td>
                      <td>{{ roles[m.primaryRoleCode] || m.primaryRoleCode }}</td>
                      <td>{{ m.teamNames.join(', ') || '—' }}</td>
                      <td>
                        <span class="badge" [class.b-active]="m.status==='ACTIVE'" [class.b-pending]="m.status==='PENDING'" [class.b-revoked]="m.status==='REVOKED'">
                          {{ statuses[m.status] || m.status }}
                        </span>
                      </td>
                      <td>@if(m.primaryRoleCode!=='SUPER_ADMIN'){<button class="btn" (click)="openDrawer(m)">Phân quyền ›</button>}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }

          @if (activeTab() === 'teams') {
            <div class="card" style="margin-bottom:14px;display:flex;gap:8px;align-items:center;">
              <input type="text" [(ngModel)]="newTeamName" placeholder="Tên nhóm nhân sự (VD: Nhóm kế toán 01)..." />
              <button class="btn btn-primary" (click)="createTeam()">+ Tạo nhóm</button>
            </div>
            <div class="card">
              <table>
                <thead><tr><th>Tên nhóm</th><th>Vai trò mặc định</th><th>Số thành viên</th><th>Số DN (MST)</th></tr></thead>
                <tbody>
                  @for (t of teams(); track t.teamId) {
                    <tr>
                      <td style="font-weight:600;">{{ t.teamName }}</td>
                      <td>{{ t.defaultRoleCode }}</td>
                      <td>{{ t.memberCount }}</td>
                      <td>{{ t.companyCount }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }

          @if (activeTab() === 'drives') {
            <div class="card">
              <h3 style="margin:0 0 12px;font-size:14px;">Danh sách Kho Google Drive (storage.DriveVaults)</h3>
              @if (drives().length === 0) {
                <div style="font-size:13px;color:#64748b;">Chưa có kho Drive nào được liên kết.</div>
              } @else {
                <table>
                  <thead><tr><th>Tên kho</th><th>Tài khoản Google</th><th>Quản lý Drive</th><th>Số DN</th><th>Trạng thái Quota</th></tr></thead>
                  <tbody>
                    @for (d of drives(); track d.vaultId) {
                      <tr>
                        <td style="font-weight:600;">{{ d.vaultName }}</td>
                        <td>{{ d.ownerEmail }}</td>
                        <td>{{ d.managerEmails.join(', ') || 'Chưa phân công' }}</td>
                        <td>{{ d.assignedCompaniesCount }}</td>
                        <td>{{ d.quotaStatus }}</td>
                      </tr>
                    }
                  </tbody>
                </table>
              }
            </div>
          }

          @if (activeTab() === 'audit') {
            <div class="card" style="margin-bottom:14px;">
              <h3 style="margin:0 0 10px;font-size:14px;">Khóa kỳ kế toán (core.CompanyPeriodLocks)</h3>
              <div style="display:flex;flex-wrap:wrap;gap:8px;align-items:center;">
                <input type="text" [(ngModel)]="lockTaxCode" placeholder="Mã số thuế..." />
                <input type="date" [(ngModel)]="lockDate" />
                <input type="text" [(ngModel)]="lockReason" placeholder="Lý do (VD: Đã nộp BCTC Q3)..." />
                <button class="btn btn-primary" (click)="savePeriodLock()">Khóa kỳ</button>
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
              <h3 style="margin:0 0 12px;font-size:14px;">Nhật ký phân quyền &amp; Kho Drive (audit.*)</h3>
              <table>
                <thead><tr><th>Thời gian</th><th>Bảng</th><th>Người thực hiện</th><th>Hành động</th><th>Chi tiết</th></tr></thead>
                <tbody>
                  @for (a of auditLogs(); track a.logId) {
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
            </div>
          }
        </main>
      </div>

      @if (editingMember()) {
        <div class="drawer-backdrop" (click)="editingMember.set(null)">
          <div class="drawer" role="dialog" aria-modal="true" aria-label="Phân quyền thành viên" (click)="$event.stopPropagation()" (keydown.escape)="editingMember.set(null)">
            <div class="drawer-title">
              <div><strong>Phân quyền thành viên</strong>
                <small>@if(editingMember()!.displayName!==editingMember()!.email){ {{editingMember()!.displayName}} · }{{editingMember()!.email}}</small>
              </div>
              <button class="btn" aria-label="Đóng" (click)="editingMember.set(null)">✕</button>
            </div>
            <div class="drawer-body">
              <div class="fields">
                <label style="font-size:12px;">Vai trò
                  <select style="width:100%;margin-top:4px;" [(ngModel)]="editRole">
                    <option value="OWNER">Chủ công ty</option>
                    <option value="CHIEF_ACCOUNTANT">Kế toán trưởng</option>
                    <option value="ACCOUNTANT">Kế toán viên</option>
                    <option value="DRIVE_MANAGER">Quản lý Drive</option>
                    <option value="VIEWER">Người xem</option>
                    <option value="CLIENT_GUEST">Khách hàng (1 MST)</option>
                  </select>
                </label>
                <label style="font-size:12px;">Trạng thái
                  <select style="width:100%;margin-top:4px;" [(ngModel)]="editStatus">
                    <option value="ACTIVE">Hoạt động</option>
                    <option value="PENDING">Chờ duyệt</option>
                    <option value="REVOKED">Thu hồi</option>
                  </select>
                </label>
              </div>

              @if(editRole==='OWNER'){
                <div class="scope">Chủ công ty có quyền truy cập mọi mã số thuế của tổ chức, trừ những mã bị chặn riêng.</div>
              } @else {
                <div class="fields">
                  <label>Mã số thuế được truy cập
                    <input type="text" [(ngModel)]="editCodes" placeholder="Nhập các MST, cách nhau bằng dấu phẩy" />
                  </label>
                  <label>Ngày hết hạn (giờ Việt Nam)
                    <input type="date" [(ngModel)]="editExpiryDate" />
                  </label>
                </div>
                <small>Chỉ nhập mã số thuế đã gắn với tổ chức. Để trống ngày nếu không giới hạn thời gian.</small>
              }
              @if(access.current()?.role==='OWNER' && drives().length){
                <div class="group"><div class="scope">Kho Google Drive được giao</div>
                  @for(d of drives();track d.vaultId){
                    <label style="display:block;padding:8px 14px"><input type="checkbox" [(ngModel)]="managed[d.vaultId]" /> {{d.vaultName}} · {{d.ownerEmail}}</label>
                  }
                </div>
              }
              <div class="permission-heading">
                <strong>Quyền theo chức năng</strong>
                <small>{{countOverrides(permissionCodes)}} / {{permissionCodes.length}} quyền tùy chỉnh</small>
              </div>
              <small>Theo vai trò dùng quyền mặc định. Nếu có cả hai thiết lập, quyền chặn được ưu tiên.</small>
              @for(group of permissionGroups;track group.title){
                <details class="group" open>
                  <summary>{{group.title}} <small>{{countOverrides(group.codes) || 'Theo vai trò'}}{{countOverrides(group.codes) ? ' tùy chỉnh' : ''}}</small></summary>
                  @for(code of group.codes;track code){
                    <div class="perm">
                      <span>{{actionName(code)}}</span>
                      @if(access.current()?.role!=='OWNER' && (code.startsWith('IAM:') || code.startsWith('DRIVE:'))){<small>Chỉ chủ tổ chức được sửa</small>} @else if(editRole==='OWNER' && code==='IAM:MANAGE'){
                        <small>Luôn được quản trị</small>
                      } @else {
                        <div class="options" role="group" [attr.aria-label]="group.title+' · '+actionName(code)">
                          @for(opt of options;track opt.value){
                            <button type="button" [class.allow]="opt.value==='ALLOW'" [class.deny]="opt.value==='DENY'"
                              [attr.aria-pressed]="choices[code]===opt.value" (click)="choices[code]=opt.value">{{opt.label}}</button>
                          }
                        </div>
                      }
                    </div>
                  }
                </details>
              }
            </div>
              <div class="drawer-actions">
              @if(access.current()?.role==='OWNER' && editingMember()?.primaryRoleCode!=='OWNER'){
                <select #successor (change)="recipient=successor.value" aria-label="Người nhận bàn giao">
                  <option value="">Chọn người nhận bàn giao</option>
                  @for(n of members();track n.memberId){
                    @if(n.status==='ACTIVE' && n.memberId!==editingMember()?.memberId){<option [value]="n.memberId">{{n.email}}</option>}
                  }
                </select>
                <button class="btn" [disabled]="!recipient" (click)="handover(successor.value)">Bàn giao và thu hồi</button>
              }
              @if(error()){<div role="alert">{{error()}}</div>}
              <button class="btn btn-danger" (click)="quickRevoke()">Thu hồi quyền</button>
              <div style="display:flex;gap:8px;">
                <button class="btn" (click)="editingMember.set(null)">Hủy</button>
                <button class="btn btn-primary" (click)="saveMemberPermissions()">Lưu thay đổi</button>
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

  readonly matrixModules = MATRIX_MODULES;
  readonly matrixActions = MATRIX_ACTIONS;

  readonly activeTab = signal<AdminTab>('dashboard');
  readonly organizations = signal<OrganizationDto[]>([]);
  readonly selectedOrgId = signal<string>('');
  readonly dashboard = signal<IamDashboardDto | null>(null);
  readonly members = signal<OrgMemberDto[]>([]);
  readonly teams = signal<TeamSummaryDto[]>([]);
  readonly drives = signal<DriveVaultSummaryDto[]>([]);
  readonly periodLocks = signal<CompanyPeriodLockDto[]>([]);
  readonly auditLogs = signal<IdentityAuditLogDto[]>([]);
  readonly notice = signal<string | null>(null);
  readonly error = signal<string | null>(null);

  inviteEmail = '';
  inviteName = '';
  inviteRole = 'ACCOUNTANT';
  newTeamName = '';
  lockTaxCode = '';
  lockDate = '';
  lockReason = '';

  readonly editingMember = signal<OrgMemberDto | null>(null);
  editRole = 'ACCOUNTANT';
  editStatus = 'ACTIVE';
  editExpiryDate = '';
  readonly access = inject(Access);
  private workspaceHttp = inject(WorkspaceHttp);
  async register(raw:string) {
    const mst = raw.trim();
    if(!mst) return;
    try {
      await firstValueFrom(this.workspaceHttp.post(apiBaseUrl()+'/identity/iam/orgs/'+this.selectedOrgId()+'/companies/'+encodeURIComponent(mst),{}));
      this.notice.set('Đã gắn MST '+mst+'. Bạn có thể phân quyền cho thành viên.');
      await this.reloadAll();
    } catch { this.error.set('Kiểm tra định dạng MST và đảm bảo MST chưa được gắn với tổ chức nào.'); }
  }
  managed:Record<string,boolean> = {};
  editCodes = '';
  choices:Record<string,'ALLOW'|'DENY'|''> = {};
  readonly roles:Record<string,string> = {SUPER_ADMIN:'Super Admin',OWNER:'Chủ công ty',CHIEF_ACCOUNTANT:'Kế toán trưởng',ACCOUNTANT:'Kế toán viên',DRIVE_MANAGER:'Quản lý Drive',VIEWER:'Người xem',CLIENT_GUEST:'Khách hàng'};
  readonly statuses:Record<string,string> = {ACTIVE:'Hoạt động',PENDING:'Chờ duyệt',REVOKED:'Đã thu hồi'};
  readonly options = [{value:'',label:'Theo vai trò'},{value:'ALLOW',label:'Cho phép'},{value:'DENY',label:'Chặn'}] as const;
  readonly permissionGroups = [
    {title:'Hóa đơn điện tử',codes:['EINVOICE:VIEW','EINVOICE:CREATE','EINVOICE:EDIT','EINVOICE:EXPORT','EINVOICE:SYNC']},
    {title:'Tờ khai thuế',codes:['ETAX:VIEW','ETAX:EXPORT','ETAX:SYNC']},
    {title:'Giấy nộp tiền',codes:['GNT:VIEW','GNT:EXPORT','GNT:SYNC']},
    {title:'Google Drive',codes:['DRIVE:MANAGE','DRIVE:READ','DRIVE:WRITE']},
    {title:'Quản trị tổ chức',codes:['IAM:MANAGE']}
  ];
  readonly permissionCodes = this.permissionGroups.flatMap(group=>group.codes);
  readonly actions:Record<string,string> = {VIEW:'Xem dữ liệu',CREATE:'Thêm mới',EDIT:'Chỉnh sửa',EXPORT:'Xuất dữ liệu',SYNC:'Đồng bộ', 'DRIVE:READ':'Xem và tải chứng từ','DRIVE:WRITE':'Tải chứng từ lên','DRIVE:MANAGE':'Quản lý kho Drive','IAM:MANAGE':'Quản lý thành viên và phân quyền'};
  actionName(code:string){return this.actions[code] ?? this.actions[code.split(':')[1]];}
  countOverrides(codes:string[]){return codes.filter(code=>!!this.choices[code]).length;}

  async ngOnInit(): Promise<void> {
    try {
      const orgs = await this.iam.getOrganizations();
      this.organizations.set(orgs);
      if (orgs.length > 0) {
        this.selectedOrgId.set(orgs[0].orgId);
        await this.reloadAll();
      }
    } catch (e: any) {
      this.error.set(e?.error?.message || e?.message || 'Không kết nối được tới API HUNG_DB3.');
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
      const [dash, mems, tms, drvs, locks, logs] = await Promise.all([
        this.iam.getDashboard(orgId),
        this.iam.getMembers(orgId),
        this.iam.getTeams(orgId),
        this.access.current()?.permissions.includes('DRIVE:MANAGE') ? this.iam.getDrives(orgId) : Promise.resolve([]),
        this.iam.getPeriodLocks(orgId),
        this.iam.getAuditLogs(orgId)
      ]);
      this.dashboard.set(dash);
      this.members.set(mems);
      this.teams.set(tms);
      this.drives.set(drvs);
      this.periodLocks.set(locks);
      this.auditLogs.set(logs);
    } catch (e: any) {
      this.error.set(e?.error?.message || e?.message || 'Lỗi tải dữ liệu phân quyền từ HUNG_DB3.');
    }
  }

  async inviteMember(): Promise<void> {
    const orgId = this.selectedOrgId();
    if (!orgId || !this.inviteEmail.trim()) return;
    try {
      await this.iam.inviteMember(orgId, {
        email: this.inviteEmail.trim(),
        displayName: this.inviteName.trim() || this.inviteEmail.trim(),
        primaryRoleCode: this.inviteRole
      });
      this.inviteEmail = '';
      this.inviteName = '';
      this.notice.set('Đã tạo lời mời thành viên.');
      await this.reloadAll();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không thể mời thành viên.');
    }
  }

  async createTeam(): Promise<void> {
    const orgId = this.selectedOrgId();
    if (!orgId || !this.newTeamName.trim()) return;
    try {
      await this.iam.createTeam(orgId, this.newTeamName.trim());
      this.newTeamName = '';
      this.notice.set('Đã tạo nhóm nhân sự mới.');
      await this.reloadAll();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không thể tạo nhóm.');
    }
  }

  async savePeriodLock(): Promise<void> {
    const orgId = this.selectedOrgId();
    if (!orgId || !this.lockTaxCode.trim() || !this.lockDate) return;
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
    this.recipient="";
    this.editingMember.set(m);
    this.editRole = m.primaryRoleCode;
    this.editStatus = m.status;
    this.editExpiryDate = m.expiresAtUtc ? m.expiresAtUtc.slice(0, 10) : '';
    this.managed = Object.fromEntries(m.managedVaultIds.map(id=>[id,true]));
    this.editCodes = m.companyOverrides.filter(c=>c.effect==='ALLOW').map(c=>c.companyTaxCode).join(', ');
    for(const code of this.permissionCodes) this.choices[code] = m.permissionOverrides.find(p=>!p.companyTaxCode && !p.expiresAtUtc && p.permissionCode===code)?.effect ?? '';
  }

  async saveMemberPermissions(): Promise<void> {
    const orgId = this.selectedOrgId();
    const m = this.editingMember();
    if (!orgId || !m) return;
    if(this.editRole==='OWNER' && (this.editExpiryDate || this.choices['IAM:MANAGE']==='DENY')) { this.error.set('Hãy bỏ ngày hết hạn và quyền chặn quản trị trước khi chọn vai trò chủ công ty.'); return; }
    const overrides: PermissionOverrideDto[] = m.permissionOverrides.filter(p=>p.companyTaxCode || p.expiresAtUtc || !this.permissionCodes.includes(p.permissionCode));
    for(const permissionCode of this.permissionCodes){
      const effect = this.choices[permissionCode];
      if(effect) overrides.push({permissionCode,effect});
    }
    const codes = new Set(this.editCodes.split(',').map(x=>x.trim()).filter(Boolean));
    const companyOverrides = m.companyOverrides.filter(c=>c.effect==='DENY'||codes.has(c.companyTaxCode));
    for(const companyTaxCode of codes) {
      if(!companyOverrides.some(c=>c.companyTaxCode===companyTaxCode)) companyOverrides.push({companyTaxCode,effect:'ALLOW'});
    }
    try {
      await this.iam.updateMemberPermissions(orgId, m.memberId, {
        primaryRoleCode: this.editRole,
        status: this.editStatus, expectedVersion:m.permissionVersion,
        permissionOverrides: this.access.current()?.role==='OWNER' ? overrides : overrides.filter(o=>!o.permissionCode.startsWith('IAM:') && !o.permissionCode.startsWith('DRIVE:')), companyOverrides,
        managedVaultIds: this.access.current()?.role==='OWNER' && this.access.current()?.permissions.includes('DRIVE:MANAGE') ? Object.keys(this.managed).filter(id=>this.managed[id]) : undefined,
        expiresAtUtc: this.editExpiryDate ? `${this.editExpiryDate}T16:59:59Z` : null
      });
      this.editingMember.set(null);
      this.notice.set(`Đã lưu phân quyền cho ${m.displayName}.`);
      await this.reloadAll();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không thể lưu phân quyền.');
    }
  }

  recipient='';
  async handover(id:string){
    const m=this.editingMember();
    if(!m || !id || !confirm('Chuyển MST và kho được giao, sau đó thu hồi quyền thành viên này?'))return;
    try{
      await this.iam.offboardMember(this.selectedOrgId(),m.memberId,id);
      this.editingMember.set(null);
      await this.reloadAll();
    }catch{this.error.set('Không bàn giao được. Kiểm tra trạng thái người nhận.');}
  }

  async quickRevoke(): Promise<void> {
    if (!confirm('Thu hồi quyền truy cập của '+this.editingMember()?.email+'?')) return;
    this.editStatus = 'REVOKED';
    await this.saveMemberPermissions();
  }
}
