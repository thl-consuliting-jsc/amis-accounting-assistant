import { ScreenHistory } from '../../core/work/screen-history';
import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Observable, firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../../core/api-base-url';
import { DriveUploadManagerService } from '../../core/storage/drive-upload-manager.service';
import { httpErrorMessage } from '../../shared/http-error-message';
import { PaginationBarComponent } from '../../shared/pagination-bar.component';

interface MasterAccountDto {
  accountNumber: string;
  accountName: string;
  nature: string;
  englishName: string;
  description: string;
  status: string;
  syncStatus: string;
  sourceBatch: string;
  updatedAtUtc: string;
}

interface MasterPartnerDto {
  kind: 'CUSTOMER' | 'SUPPLIER' | 'EMPLOYEE';
  amisCode: string;
  name: string;
  taxCodeOrIdentity: string;
  address: string;
  phone: string;
  department: string;
  bankAccount: string;
  bankName: string;
  status: string;
  syncStatus: string;
  sourceBatch: string;
  updatedAtUtc: string;
}

interface MasterProjectDto {
  projectCode: string;
  projectName: string;
  projectType: string;
  status: string;
  startDate: string;
  endDate: string;
  budget: number;
  syncStatus: string;
  sourceBatch: string;
  updatedAtUtc: string;
}

interface MasterBankAccountDto {
  accountNumber: string;
  bankName: string;
  branchName: string;
  accountHolder: string;
  glAccount: string;
  status: string;
  syncStatus: string;
  sourceBatch: string;
  updatedAtUtc: string;
}

interface MasterFixedAssetDto {
  assetCode: string;
  assetName: string;
  assetType: string;
  department: string;
  increaseDate: string;
  depreciationStartDate: string;
  usefulLifeMonths: number;
  syncStatus: string;
  sourceBatch: string;
  updatedAtUtc: string;
}

interface MasterAccountingRuleDto {
  ruleCode: string;
  groupName: string;
  transactionName: string;
  detectionHint: string;
  amisVoucherType: string;
  debitAccount: string;
  creditAccount: string;
  partnerType: string;
  keywords: string;
  notes: string;
  isTemplate: boolean;
  isActive: boolean;
  updatedAtUtc: string;
}

interface MasterLedgerHintDto {
  patternKey: string;
  sampleDescription: string;
  debitAccount: string;
  creditAccount: string;
  occurrences: number;
  totalAmount: number;
  lastSeenDate: string;
}

interface MasterDeltaHistoryDto {
  batchId: string;
  period: string;
  promotedPartners: number;
  promotedProjects: number;
  confirmedBy: string;
  driveFileName?: string | null;
  confirmedAtUtc: string;
}

interface MasterSnapshotDto {
  companyTaxCode: string;
  accounts: MasterAccountDto[];
  partners: MasterPartnerDto[];
  projects: MasterProjectDto[];
  bankAccounts: MasterBankAccountDto[];
  fixedAssets: MasterFixedAssetDto[];
  rules: MasterAccountingRuleDto[];
  ledgerHints: MasterLedgerHintDto[];
  deltaHistory: MasterDeltaHistoryDto[];
  pendingAmisCount: number;
  lastUpdatedAtUtc?: string | null;
}

interface MasterImportResultDto {
  detectedKind: string;
  fileName: string;
  inserted: number;
  updated: number;
  promotedFromPending: number;
  totalAfterImport: number;
  driveArchived: boolean;
  warnings: string[];
}

type MasterTab = 'A1' | 'A2' | 'A3' | 'A4' | 'A5' | 'DELTA';

@Component({
  standalone: true,
  selector: 'app-master-data-panel',
  imports: [CommonModule, FormsModule, PaginationBarComponent],
  styles: [`
    :host { display: block; width: 100%; padding-bottom: 88px; }
    .md-card { background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; padding: 16px 18px; margin-bottom: 14px; box-shadow: 0 1px 2px rgba(15,23,42,.04); }
    .md-input, .md-select { max-width: 100%; box-sizing: border-box; }
    @media (max-width: 640px) { .md-card { padding: 12px 10px; } }
    .md-head { display: flex; align-items: flex-start; justify-content: space-between; gap: 12px; flex-wrap: wrap; }
    .md-head h3 { margin: 0; font-size: 16px; font-weight: 700; color: var(--ui-ink); }
    .md-sub { margin: 4px 0 0; font-size: 13px; color: var(--ui-muted); }
    .md-actions { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
    .md-btn { padding: 8px 13px; border-radius: 8px; border: 1px solid var(--ui-border-strong); background: #fff; color: var(--ui-ink); font-size: 13px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; gap: 6px; }
    .md-btn:hover:not(:disabled) { background: var(--ui-surface-2); }
    .md-btn:disabled { opacity: .55; cursor: not-allowed; }
    .md-btn-primary { background: var(--ui-primary); border-color: var(--ui-primary); color: #fff; }
    .md-btn-primary:hover:not(:disabled) { background: var(--ui-primary-dark); }
    .md-btn-amber { background: var(--ui-warn-chip); border-color: var(--ui-warn-line); color: var(--ui-warn); }
    .md-btn-amber:hover:not(:disabled) { background: var(--ui-warn-line); }
    .md-input, .md-select { padding: 7px 10px; border-radius: 8px; border: 1px solid var(--ui-border-strong); background: #fff; color: var(--ui-ink); font-size: 13px; }
    .md-banner { margin-top: 12px; padding: 10px 14px; border-radius: 12px; font-size: 13px; display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; }
    .md-banner.ok { background: var(--ui-ok-soft); border: 1px solid var(--ui-ok-line); color: var(--ui-ok); }
    .md-banner.err { background: var(--ui-danger-soft); border: 1px solid var(--ui-danger-line); color: var(--ui-danger); }
    .md-banner.delta { background: var(--ui-warn-soft); border: 1px solid var(--ui-warn-line); color: var(--ui-warn); }
    .md-tabs { display: flex; gap: 6px; flex-wrap: wrap; margin-bottom: 12px; }
    .md-tab { padding: 8px 13px; border-radius: 8px; border: 1px solid var(--ui-border); background: var(--ui-surface); color: var(--ui-sub); font-size: 13px; font-weight: 600; cursor: pointer; }
    .md-tab.active { background: var(--ui-primary); border-color: var(--ui-primary); color: #fff; }
    .md-toolbar { display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; margin-bottom: 10px; }
    .md-form { align-items: end; display: grid; grid-template-columns: repeat(auto-fit, minmax(170px, 1fr)); gap: 8px; padding: 12px; border-radius: 12px; background: var(--ui-surface); border: 1px dashed var(--ui-border-strong); margin-bottom: 12px; }
    .md-table-wrap { overflow-x: auto; border: 1px solid var(--ui-border); border-radius: 12px; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    th, td { padding: 9px 11px; border-bottom: 1px solid var(--ui-border); text-align: left; }
    th { background: var(--ui-surface); color: var(--ui-muted); font-weight: 600; white-space: nowrap; }
    tr:last-child td { border-bottom: 0; }
    @media (max-width: 1100px) { .md-table-wrap > table { min-width: 860px; } }
    .mono { font-family: ui-monospace, SFMono-Regular, Menlo, monospace; font-weight: 600; }
    .pill { display: inline-block; padding: 2px 8px; border-radius: 999px; font-size: 12px; font-weight: 600; white-space: nowrap; }
    .pill.synced { background: var(--ui-ok-chip); color: var(--ui-ok); }
    .pill.pending { background: var(--ui-warn-chip); color: var(--ui-warn); }
    .pill.kind { background: var(--ui-info-soft); color: var(--ui-info); }
    .md-empty { text-align: center; color: var(--ui-muted); padding: 24px 12px; font-size: 13px; }
  `],
  template: `
    <div class="md-card">
      <div class="md-head">
        <div>
          <h3>Dữ liệu nền · MST {{ taxCode() }}</h3>
        </div>
        <div class="md-actions">
          @if (canWrite()) {
            <select aria-label="Loại danh mục cần nhập" class="md-select" [(ngModel)]="uploadKind" [disabled]="busy()">
              <option value="AUTO">Tự nhận diện tệp danh mục</option>
              <option value="A1_ACCOUNTS">Hệ thống tài khoản</option>
              <option value="A2_CUSTOMERS">Khách hàng</option>
              <option value="A2_SUPPLIERS">Nhà cung cấp</option>
              <option value="A2_EMPLOYEES">Nhân viên</option>
              <option value="A3_PROJECTS">Công trình / Vụ việc</option>
              <option value="A4_BANKS">Tài khoản ngân hàng</option>
              <option value="A4_FIXED_ASSETS">Sổ TSCĐ</option>
              <option value="A5_RULES">Bảng quy tắc hạch toán</option>
              <option value="A5_LEDGER_HISTORY">Sổ Nhật ký chung</option>
            </select>
            <label class="md-btn md-btn-primary">
              <i class="fa-solid fa-file-excel" aria-hidden="true"></i>
              Nạp tệp Excel AMIS
              <input type="file" accept=".xlsx,.xlsm" multiple hidden [disabled]="busy()" (change)="onFilesSelected($any($event.target))" />
            </label>
          }
          <button type="button" class="md-btn" [disabled]="busy()" (click)="reload()">
            <i class="fa-solid fa-rotate-right" aria-hidden="true"></i> Làm mới
          </button>
        </div>
      </div>

      @if (notice()) {
        <div class="md-banner ok"><span>{{ notice() }}</span></div>
      }
      @if (error()) {
        <div class="md-banner err"><span>{{ error() }}</span></div>
      }

      @if ((snapshot()?.pendingAmisCount ?? 0) > 0) {
        <div class="md-banner delta">
          <div>
            <strong>Có {{ snapshot()!.pendingAmisCount }} mục phát sinh mới đang chờ nhập lên MISA AMIS.</strong>
            Tải file bổ sung để import vào AMIS, sau đó bấm <strong>Xác nhận đã nhập AMIS</strong> để kỳ sau không xuất trùng nữa.
          </div>
          <div class="md-actions">
            <input aria-label="Kỳ" type="text" class="md-input" data-no-draft style="width:110px;" [(ngModel)]="deltaPeriod" placeholder="T10.2026" />
            <button type="button" class="md-btn" [disabled]="busy()" (click)="downloadPendingDeltas()">
              <i class="fa-solid fa-download" aria-hidden="true"></i> Tải file bổ sung AMIS
            </button>
            @if (canWrite()) {
              <button type="button" class="md-btn md-btn-primary" [disabled]="busy()" (click)="confirmAmisDelta()">
                <i class="fa-solid fa-check-double" aria-hidden="true"></i> Xác nhận đã nhập AMIS
              </button>
            }
          </div>
        </div>
      }
    </div>

    <div class="md-card">
      <div class="md-tabs">
        <button type="button" class="md-tab" [class.active]="tab() === 'A1'" (click)="switchTab('A1')">
          Tài khoản ({{ snapshot()?.accounts?.length ?? 0 }})
        </button>
        <button type="button" class="md-tab" [class.active]="tab() === 'A2'" (click)="switchTab('A2')">
          Đối tượng ({{ snapshot()?.partners?.length ?? 0 }})
        </button>
        <button type="button" class="md-tab" [class.active]="tab() === 'A3'" (click)="switchTab('A3')">
          Công trình ({{ snapshot()?.projects?.length ?? 0 }})
        </button>
        <button type="button" class="md-tab" [class.active]="tab() === 'A4'" (click)="switchTab('A4')">
          Ngân hàng &amp; TSCĐ ({{ (snapshot()?.bankAccounts?.length ?? 0) + (snapshot()?.fixedAssets?.length ?? 0) }})
        </button>
        <button type="button" class="md-tab" [class.active]="tab() === 'A5'" (click)="switchTab('A5')">
          Quy tắc hạch toán ({{ snapshot()?.rules?.length ?? 0 }})
        </button>
        <button type="button" class="md-tab" [class.active]="tab() === 'DELTA'" (click)="switchTab('DELTA')">
          Lịch sử đồng bộ AMIS ({{ snapshot()?.deltaHistory?.length ?? 0 }})
        </button>
      </div>

      <div class="md-toolbar">
        <div class="md-actions">
          <input aria-label="Tìm theo mã, tên, MST, tài khoản" type="text" class="md-input" style="min-width:240px;" placeholder="Tìm theo mã, tên, MST, tài khoản..."
                 [ngModel]="query()" (ngModelChange)="query.set($event); page.set(1)" />
          @if (tab() === 'A2') {
            <select aria-label="Lọc theo loại đối tượng" class="md-select" [ngModel]="partnerKindFilter()" (ngModelChange)="partnerKindFilter.set($event); page.set(1)">
              <option value="ALL">Tất cả đối tượng</option>
              <option value="CUSTOMER">Khách hàng</option>
              <option value="SUPPLIER">Nhà cung cấp</option>
              <option value="EMPLOYEE">Nhân viên</option>
            </select>
            <select aria-label="Lọc theo trạng thái AMIS" class="md-select" [ngModel]="syncFilter()" (ngModelChange)="syncFilter.set($event); page.set(1)">
              <option value="ALL">Mọi trạng thái AMIS</option>
              <option value="PENDING_AMIS">Chờ nhập AMIS</option>
              <option value="SYNCED_AMIS">Đã có trên AMIS</option>
            </select>
          }
          @if (tab() === 'A3') {
            <select aria-label="Lọc theo trạng thái AMIS" class="md-select" [ngModel]="syncFilter()" (ngModelChange)="syncFilter.set($event); page.set(1)">
              <option value="ALL">Mọi trạng thái AMIS</option>
              <option value="PENDING_AMIS">Chờ nhập AMIS</option>
              <option value="SYNCED_AMIS">Đã có trên AMIS</option>
            </select>
          }
        </div>
        <div class="md-actions">
          @if (canWrite() && tab() === 'A2') {
            <button type="button" class="md-btn" (click)="showAddForm.set(!showAddForm())">+ Thêm đối tượng mới</button>
          }
          @if (canWrite() && tab() === 'A3') {
            <button type="button" class="md-btn" (click)="showAddForm.set(!showAddForm())">+ Thêm công trình mới</button>
          }
          @if (canWrite() && tab() === 'A5') {
            <button type="button" class="md-btn md-btn-amber" [disabled]="busy()" (click)="seedDefaultRules()">Nạp bộ quy tắc mẫu THL</button>
            <button type="button" class="md-btn" (click)="toggleRuleForm()">+ Thêm quy tắc</button>
          }
        </div>
      </div>

      @if (showAddForm() && canWrite() && tab() === 'A2') {
        <div class="md-form">
          <label class="ui-field">Loại đối tượng<select class="md-select" [(ngModel)]="newPartner.kind">
            <option value="SUPPLIER">Nhà cung cấp</option>
            <option value="CUSTOMER">Khách hàng</option>
            <option value="EMPLOYEE">Nhân viên</option>
          </select></label>
          <label class="ui-field">MST / CCCD<input class="md-input" [(ngModel)]="newPartner.taxCodeOrIdentity" placeholder="Tự dùng làm mã" /></label>
          <label class="ui-field">Mã AMIS<input class="md-input" [(ngModel)]="newPartner.amisCode" placeholder="Để trống tự cấp" /></label>
          <label class="ui-field">Tên đối tượng *<input class="md-input" [(ngModel)]="newPartner.name" /></label>
          <label class="ui-field">Địa chỉ<input class="md-input" [(ngModel)]="newPartner.address" /></label>
          <button type="button" class="md-btn md-btn-primary" [disabled]="busy() || !newPartner.name.trim()" (click)="saveNewPartner()">Lưu (Chờ nhập AMIS)</button>
        </div>
      }

      @if (showAddForm() && canWrite() && tab() === 'A3') {
        <div class="md-form">
          <label class="ui-field">Mã công trình<input class="md-input" [(ngModel)]="newProject.projectCode" placeholder="Để trống tự cấp" /></label>
          <label class="ui-field">Tên công trình / vụ việc *<input class="md-input" [(ngModel)]="newProject.projectName" /></label>
          <label class="ui-field">Loại công trình<input class="md-input" [(ngModel)]="newProject.projectType" /></label>
          <button type="button" class="md-btn md-btn-primary" [disabled]="busy() || !newProject.projectName.trim()" (click)="saveNewProject()">Lưu công trình</button>
        </div>
      }

      @if (showAddForm() && canWrite() && tab() === 'A5') {
        <div class="md-form">
          <label class="ui-field">Mã quy tắc<input class="md-input" [(ngModel)]="newRule.ruleCode" [disabled]="!!editingRule()" placeholder="Để trống tự cấp" /></label>
          <label class="ui-field">Nhóm quy tắc<select class="md-select" [(ngModel)]="newRule.groupName">
            @for (g of ruleGroups(); track g) { <option [value]="g">{{ g }}</option> }
          </select></label>
          <label class="ui-field">Tên nghiệp vụ *<input class="md-input" [(ngModel)]="newRule.transactionName" /></label>
          <label class="ui-field">TK Nợ *<input class="md-input" [(ngModel)]="newRule.debitAccount" placeholder="VD: 154" /></label>
          <label class="ui-field">TK Có *<input class="md-input" [(ngModel)]="newRule.creditAccount" placeholder="VD: 331" /></label>
          <label class="ui-field">Từ khóa nhận diện<input class="md-input" [(ngModel)]="newRule.keywords" /></label>
          <button type="button" class="md-btn md-btn-primary" [disabled]="busy() || !newRule.transactionName.trim() || !newRule.debitAccount.trim() || !newRule.creditAccount.trim()" (click)="saveNewRule()">{{ editingRule() ? 'Lưu thay đổi' : 'Lưu quy tắc' }}</button>
          @if (editingRule()) { <button type="button" class="md-btn" (click)="closeRuleForm()">Bỏ qua</button> }
        </div>
      }

      @if (tab() === 'A1') {
        <div class="md-table-wrap">
          <table>
            <thead><tr><th>Số TK</th><th>Tên tài khoản</th><th>Tính chất</th><th>Trạng thái</th><th>Đồng bộ AMIS</th></tr></thead>
            <tbody>
              @for (a of pagedAccounts(); track a.accountNumber) {
                <tr>
                  <td class="mono">{{ a.accountNumber }}</td>
                  <td>{{ a.accountName }}</td>
                  <td>{{ a.nature }}</td>
                  <td>{{ a.status }}</td>
                  <td><span class="pill" [class.synced]="a.syncStatus === 'SYNCED_AMIS'" [class.pending]="a.syncStatus !== 'SYNCED_AMIS'">{{ syncLabel(a.syncStatus) }}</span></td>
                </tr>
              } @empty {
                <tr><td colspan="5" class="md-empty">Chưa nạp hệ thống tài khoản. Hãy chọn tệp danh mục tài khoản xuất từ AMIS ở góc trên bên phải.</td></tr>
              }
            </tbody>
          </table>
        </div>
      }

      @if (tab() === 'A2') {
        <div class="md-table-wrap">
          <table>
            <thead><tr><th>Loại</th><th>Mã AMIS</th><th>Tên đối tượng</th><th>MST / CCCD</th><th>Địa chỉ / Đơn vị</th><th>Trạng thái AMIS</th></tr></thead>
            <tbody>
              @for (p of pagedPartners(); track p.kind + ':' + p.amisCode) {
                <tr>
                  <td><span class="pill kind">{{ partnerKindLabel(p.kind) }}</span></td>
                  <td class="mono">{{ p.amisCode }}</td>
                  <td><strong>{{ p.name }}</strong></td>
                  <td class="mono">{{ p.taxCodeOrIdentity || '—' }}</td>
                  <td>{{ p.address || p.department || '—' }}</td>
                  <td><span class="pill" [class.synced]="p.syncStatus === 'SYNCED_AMIS'" [class.pending]="p.syncStatus !== 'SYNCED_AMIS'">{{ syncLabel(p.syncStatus) }}</span></td>
                </tr>
              } @empty {
                <tr><td colspan="6" class="md-empty">Chưa có đối tượng phù hợp. Nạp tệp danh mục Khách hàng / Nhà cung cấp / Nhân viên xuất từ AMIS.</td></tr>
              }
            </tbody>
          </table>
        </div>
      }

      @if (tab() === 'A3') {
        <div class="md-table-wrap">
          <table>
            <thead><tr><th>Mã công trình</th><th>Tên công trình / vụ việc</th><th>Tình trạng</th><th>Ngày BĐ / KT</th><th>Trạng thái AMIS</th></tr></thead>
            <tbody>
              @for (pr of pagedProjects(); track pr.projectCode) {
                <tr>
                  <td class="mono">{{ pr.projectCode }}</td>
                  <td><strong>{{ pr.projectName }}</strong></td>
                  <td>{{ pr.status }}</td>
                  <td>{{ pr.startDate || '—' }} @if (pr.endDate) { → {{ pr.endDate }} }</td>
                  <td><span class="pill" [class.synced]="pr.syncStatus === 'SYNCED_AMIS'" [class.pending]="pr.syncStatus !== 'SYNCED_AMIS'">{{ syncLabel(pr.syncStatus) }}</span></td>
                </tr>
              } @empty {
                <tr><td colspan="5" class="md-empty">Chưa có danh mục công trình. Nạp tệp công trình xuất từ AMIS hoặc thêm mới.</td></tr>
              }
            </tbody>
          </table>
        </div>
      }

      @if (tab() === 'A4') {
        <h4 style="margin:4px 0 8px;font-size:14px;color:var(--ui-body);">Tài khoản ngân hàng ({{ snapshot()?.bankAccounts?.length ?? 0 }})</h4>
        <div class="md-table-wrap" style="margin-bottom:14px;">
          <table>
            <thead><tr><th>Số tài khoản</th><th>Ngân hàng</th><th>TK hạch toán</th><th>Trạng thái</th></tr></thead>
            <tbody>
              @for (b of snapshot()?.bankAccounts ?? []; track b.accountNumber) {
                <tr>
                  <td class="mono">{{ b.accountNumber }}</td>
                  <td>{{ b.bankName }}</td>
                  <td class="mono">{{ b.glAccount }}</td>
                  <td><span class="pill synced">{{ b.status }}</span></td>
                </tr>
              } @empty {
                <tr><td colspan="4" class="md-empty">Chưa nạp danh sách tài khoản ngân hàng.</td></tr>
              }
            </tbody>
          </table>
        </div>
        <h4 style="margin:4px 0 8px;font-size:14px;color:var(--ui-body);">Sổ Tài sản cố định ({{ snapshot()?.fixedAssets?.length ?? 0 }})</h4>
        <div class="md-table-wrap">
          <table>
            <thead><tr><th>Mã tài sản</th><th>Tên tài sản</th><th>Loại tài sản</th><th>Ngày ghi tăng</th><th>Thời gian SD (tháng)</th></tr></thead>
            <tbody>
              @for (fa of snapshot()?.fixedAssets ?? []; track fa.assetCode) {
                <tr>
                  <td class="mono">{{ fa.assetCode }}</td>
                  <td><strong>{{ fa.assetName }}</strong></td>
                  <td>{{ fa.assetType }}</td>
                  <td>{{ fa.increaseDate || '—' }}</td>
                  <td>{{ fa.usefulLifeMonths }}</td>
                </tr>
              } @empty {
                <tr><td colspan="5" class="md-empty">Chưa nạp sổ tài sản cố định.</td></tr>
              }
            </tbody>
          </table>
        </div>
      }

      @if (tab() === 'A5') {
        <div class="md-table-wrap">
          <table>
            <thead><tr><th>Mã QT</th><th>Nhóm</th><th>Nghiệp vụ</th><th>TK Nợ</th><th>TK Có</th><th>Chứng từ AMIS</th><th>Dấu hiệu / Từ khóa</th>@if (canWrite()) { <th>Thao tác</th> }</tr></thead>
            <tbody>
              @for (r of pagedRules(); track r.ruleCode) {
                <tr [style.opacity]="r.isActive ? 1 : 0.55">
                  <td class="mono">{{ r.ruleCode }}</td>
                  <td><span class="pill kind">{{ r.groupName }}</span></td>
                  <td><strong>{{ r.transactionName }}</strong> @if (!r.isActive) { <span class="pill pending">Đang tắt</span> }</td>
                  <td class="mono">{{ r.debitAccount }}</td>
                  <td class="mono">{{ r.creditAccount }}</td>
                  <td>{{ r.amisVoucherType || '—' }}</td>
                  <td style="max-width:280px;color:var(--ui-sub);">{{ r.detectionHint || r.keywords || '—' }}</td>
                  @if (canWrite()) {
                    <td style="white-space:nowrap;">
                      <button type="button" class="md-btn" [disabled]="busy()" [attr.aria-label]="'Sửa quy tắc ' + r.ruleCode" (click)="editRule(r)">Sửa</button>
                      <button type="button" class="md-btn" [disabled]="busy()" [attr.aria-label]="(r.isActive ? 'Tắt' : 'Bật') + ' quy tắc ' + r.ruleCode" (click)="toggleRule(r)">{{ r.isActive ? 'Tắt' : 'Bật' }}</button>
                      <button type="button" class="md-btn" [disabled]="busy()" [attr.aria-label]="'Xóa quy tắc ' + r.ruleCode" (click)="deleteRule(r)">Xóa</button>
                    </td>
                  }
                </tr>
              } @empty {
                <tr><td [attr.colspan]="canWrite() ? 8 : 7" class="md-empty">Chưa có quy tắc hạch toán. Bấm "Nạp bộ quy tắc mẫu THL" hoặc tải lên file bảng quy tắc Excel.</td></tr>
              }
            </tbody>
          </table>
        </div>
        @if ((snapshot()?.ledgerHints?.length ?? 0) > 0) {
          <p style="margin:10px 0 0;font-size:13px;color:var(--ui-primary);">
            Đã học <strong>{{ snapshot()!.ledgerHints.length }} mẫu định khoản lịch sử</strong> từ Sổ Nhật ký chung.
          </p>
        }
      }

      @if (tab() === 'DELTA') {
        <div class="md-table-wrap">
          <table>
            <thead><tr><th>Kỳ chốt</th><th>Đối tượng đã gộp</th><th>Công trình đã gộp</th><th>Người xác nhận</th><th>Tệp lưu Drive</th><th>Thời điểm</th></tr></thead>
            <tbody>
              @for (h of snapshot()?.deltaHistory ?? []; track h.batchId) {
                <tr>
                  <td class="mono">{{ h.period }}</td>
                  <td>{{ h.promotedPartners }}</td>
                  <td>{{ h.promotedProjects }}</td>
                  <td>{{ h.confirmedBy }}</td>
                  <td>{{ h.driveFileName || '—' }}</td>
                  <td>{{ h.confirmedAtUtc | date:'dd/MM/yyyy HH:mm' }}</td>
                </tr>
              } @empty {
                <tr><td colspan="6" class="md-empty">Chưa có đợt xác nhận bổ sung AMIS nào.</td></tr>
              }
            </tbody>
          </table>
        </div>
      }

      @if (activeTotal() > 0 && (tab() === 'A1' || tab() === 'A2' || tab() === 'A3' || tab() === 'A5')) {
        <app-pagination-bar
          [total]="activeTotal()"
          [page]="page()"
          [pageSize]="pageSize()"
          [unit]="activeUnit()"
          (pageChange)="page.set($event)"
          (pageSizeChange)="pageSize.set($event); page.set(1)" />
      }
    </div>
  `
})
export class MasterDataPanelComponent {
  readonly taxCode = input.required<string>();
  readonly canWrite = input<boolean>(false);

  private readonly http = inject(HttpClient);
  private readonly uploadManager = inject(DriveUploadManagerService);

  readonly snapshot = signal<MasterSnapshotDto | null>(null);
  readonly tab = signal<MasterTab>('A2');
  readonly query = signal('');
  readonly partnerKindFilter = signal<'ALL' | 'CUSTOMER' | 'SUPPLIER' | 'EMPLOYEE'>('ALL');
  readonly syncFilter = signal<'ALL' | 'PENDING_AMIS' | 'SYNCED_AMIS'>('ALL');
  readonly page = signal(1);
  readonly pageSize = signal(20);
  readonly busy = signal(false);
  readonly notice = signal<string | null>(null);
  readonly error = signal<string | null>(null);
  readonly showAddForm = signal(false);

  uploadKind = 'AUTO';
  deltaPeriod = `T${String(new Date().getMonth() + 1).padStart(2, '0')}.${new Date().getFullYear()}`;
  newPartner = { kind: 'SUPPLIER', amisCode: '', name: '', taxCodeOrIdentity: '', address: '' };
  newProject = { projectCode: '', projectName: '', projectType: '' };
  newRule = { ruleCode: '', groupName: 'Mua hàng', transactionName: '', debitAccount: '', creditAccount: '', keywords: '' };

  readonly editingRule = signal<MasterAccountingRuleDto | null>(null);
  readonly ruleGroups = computed(() => [...new Set(['Mua hàng', 'Bán hàng', 'Ngân hàng', 'Lương & BHXH', 'Khóa sổ', 'Thuế',
    ...(this.snapshot()?.rules ?? []).map(r => r.groupName)])]);

  readonly filteredAccounts = computed(() => {
    const q = this.query().trim().toLowerCase();
    return (this.snapshot()?.accounts ?? []).filter(a =>
      !q || a.accountNumber.toLowerCase().includes(q) || a.accountName.toLowerCase().includes(q)
    );
  });

  readonly filteredPartners = computed(() => {
    const q = this.query().trim().toLowerCase();
    const kf = this.partnerKindFilter();
    const sf = this.syncFilter();
    return (this.snapshot()?.partners ?? []).filter(p => {
      if (kf !== 'ALL' && p.kind !== kf) return false;
      if (sf !== 'ALL' && p.syncStatus !== sf) return false;
      if (!q) return true;
      return p.amisCode.toLowerCase().includes(q) || p.name.toLowerCase().includes(q) || p.taxCodeOrIdentity.toLowerCase().includes(q);
    });
  });

  readonly filteredProjects = computed(() => {
    const q = this.query().trim().toLowerCase();
    const sf = this.syncFilter();
    return (this.snapshot()?.projects ?? []).filter(pr => {
      if (sf !== 'ALL' && pr.syncStatus !== sf) return false;
      if (!q) return true;
      return pr.projectCode.toLowerCase().includes(q) || pr.projectName.toLowerCase().includes(q);
    });
  });

  readonly filteredRules = computed(() => {
    const q = this.query().trim().toLowerCase();
    return (this.snapshot()?.rules ?? []).filter(r =>
      !q ||
      r.ruleCode.toLowerCase().includes(q) ||
      r.groupName.toLowerCase().includes(q) ||
      r.transactionName.toLowerCase().includes(q) ||
      r.debitAccount.toLowerCase().includes(q) ||
      r.creditAccount.toLowerCase().includes(q)
    );
  });

  readonly pagedAccounts = computed(() => this.slice(this.filteredAccounts()));
  readonly pagedPartners = computed(() => this.slice(this.filteredPartners()));
  readonly pagedProjects = computed(() => this.slice(this.filteredProjects()));
  readonly pagedRules = computed(() => this.slice(this.filteredRules()));

  readonly activeTotal = computed(() => {
    switch (this.tab()) {
      case 'A1': return this.filteredAccounts().length;
      case 'A2': return this.filteredPartners().length;
      case 'A3': return this.filteredProjects().length;
      case 'A5': return this.filteredRules().length;
      default: return 0;
    }
  });

  readonly activeUnit = computed(() => {
    switch (this.tab()) {
      case 'A1': return 'tài khoản';
      case 'A2': return 'đối tượng';
      case 'A3': return 'công trình';
      case 'A5': return 'quy tắc';
      default: return 'dòng';
    }
  });

  constructor() {
    const screens = inject(ScreenHistory);
    const tabs: MasterTab[] = ['A1', 'A2', 'A3', 'A4', 'A5', 'DELTA'];
    const tabOf = (v: Record<string, string>) => tabs.find(t => t === v['tab']) ?? 'A2';
    this.tab.set(tabOf(screens.initial('MASTER_A')));
    screens.bind(s => s === 'MASTER_A', () => ({ tab: this.tab() === 'A2' ? '' : this.tab() }), v => {
      if (tabOf(v) !== this.tab()) this.switchTab(tabOf(v));
    });
    effect(() => {
      const code = this.taxCode();
      untracked(() => {
        if (code) void this.reload();
      });
    });
    effect(() => {
      const done = this.uploadManager.lastCompleted();
      if (done && done.scope === 'MASTER_A' && done.taxCode === this.taxCode()) {
        untracked(() => void this.reload());
      }
    });
  }

  private slice<T>(list: T[]): T[] {
    const start = (this.page() - 1) * this.pageSize();
    return list.slice(start, start + this.pageSize());
  }

  private endpoint(suffix = ''): string {
    return `${apiBaseUrl()}/master/${encodeURIComponent(this.taxCode())}${suffix}`;
  }

  switchTab(t: MasterTab): void {
    this.tab.set(t);
    this.page.set(1);
    this.closeRuleForm();
  }

  toggleRuleForm(): void {
    const open = !this.showAddForm() || !!this.editingRule();
    this.closeRuleForm();
    this.showAddForm.set(open);
  }

  closeRuleForm(): void {
    if (this.editingRule()) this.newRule = { ruleCode: '', groupName: 'Mua hàng', transactionName: '', debitAccount: '', creditAccount: '', keywords: '' };
    this.editingRule.set(null);
    this.showAddForm.set(false);
  }

  editRule(r: MasterAccountingRuleDto): void {
    this.editingRule.set(r);
    this.newRule = { ruleCode: r.ruleCode, groupName: r.groupName, transactionName: r.transactionName, debitAccount: r.debitAccount, creditAccount: r.creditAccount, keywords: r.keywords };
    this.showAddForm.set(true);
  }

  async toggleRule(r: MasterAccountingRuleDto): Promise<void> {
    await this.changeRule(() => this.http.put(this.ruleUrl(r), { ...r, isActive: !r.isActive }),
      `Đã ${r.isActive ? 'tắt' : 'bật'} quy tắc ${r.ruleCode}. Chạy phân loại lại để áp dụng.`);
  }

  async deleteRule(r: MasterAccountingRuleDto): Promise<void> {
    if (!confirm(`Xóa hẳn quy tắc ${r.ruleCode} · ${r.transactionName}?\n\nMuốn tạm ngưng thì bấm Tắt.`)) return;
    await this.changeRule(() => this.http.delete(this.ruleUrl(r)), `Đã xóa quy tắc ${r.ruleCode}. Chạy phân loại lại để áp dụng.`);
  }

  private ruleUrl(r: MasterAccountingRuleDto): string {
    return this.endpoint(`/rules/${encodeURIComponent(r.ruleCode)}`);
  }

  private async changeRule(request: () => Observable<unknown>, done: string): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      await firstValueFrom(request(), { defaultValue: null });
      this.closeRuleForm();
      this.notice.set(done);
      await this.reload();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không lưu được quy tắc.');
    } finally {
      this.busy.set(false);
    }
  }

  async reload(): Promise<void> {
    if (!this.taxCode()) return;
    this.busy.set(true);
    this.error.set(null);
    try {
      const snap = await firstValueFrom(this.http.get<MasterSnapshotDto>(this.endpoint()));
      this.snapshot.set(snap);
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không tải được dữ liệu nền.');
    } finally {
      this.busy.set(false);
    }
  }

  async onFilesSelected(inputEl: HTMLInputElement): Promise<void> {
    const fileList = inputEl.files;
    if (!fileList?.length) return;
    const files = Array.from(fileList);
    const kind = this.uploadKind;
    const code = this.taxCode();
    const url = this.endpoint('/import');
    inputEl.value = '';
    this.notice.set(null);
    this.error.set(null);

    this.uploadManager.runManagedBatch('MASTER_A', code, `Nạp dữ liệu nền (${files.length} tệp)`, files.length, async ctx => {
      const details: string[] = [];
      let okCount = 0;
      let errCount = 0;
      let warnings = 0;
      for (let i = 0; i < files.length; i++) {
        if (ctx.isCancelled()) {
          return { status: 'PARTIAL', message: `Đã hủy tại tệp ${i + 1}/${files.length}.`, detail: details.join('\n') };
        }
        const file = files[i];
        ctx.updateMessage(`Đang nạp ${i + 1}/${files.length}: ${file.name}…`);
        const form = new FormData();
        form.append('file', file);
        form.append('kind', kind);
        try {
          const res = await firstValueFrom(this.http.post<MasterImportResultDto>(url, form));
          okCount++;
          details.push(`✓ ${file.name} (${res.detectedKind}): +${res.inserted} mới, ${res.updated} cập nhật${res.promotedFromPending > 0 ? `, ${res.promotedFromPending} chốt AMIS` : ''}${res.warnings?.length ? `\n  Lưu ý: ${res.warnings.join('; ')}` : ''}`);
          warnings += res.warnings?.length ?? 0;
        } catch (e: any) {
          errCount++;
          details.push(`✕ ${file.name}: ${e?.error?.message || 'Lỗi đọc tệp Excel.'}`);
        }
      }

      if (errCount === 0) {
        return {
          status: warnings > 0 ? 'PARTIAL' : 'SUCCESS',
          message: `Đã nạp thành công ${okCount}/${files.length} tệp danh mục${warnings > 0 ? ', có mã cần xem lại (bấm Chi tiết)' : ''}.`,
          detail: details.join('\n')
        };
      }
      return {
        status: okCount > 0 ? 'PARTIAL' : 'ERROR',
        message: `Hoàn tất ${okCount}/${files.length} tệp (${errCount} tệp lỗi — bấm Chi tiết để xem).`,
        detail: details.join('\n')
      };
    });
  }

  async saveNewPartner(): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      const created = await firstValueFrom(this.http.post<MasterPartnerDto>(this.endpoint('/partners'), this.newPartner));
      this.notice.set(`Đã thêm ${created.name} (mã ${created.amisCode} · Chờ nhập AMIS).`);
      this.newPartner = { kind: this.newPartner.kind, amisCode: '', name: '', taxCodeOrIdentity: '', address: '' };
      this.showAddForm.set(false);
      await this.reload();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không thêm được đối tượng.');
    } finally {
      this.busy.set(false);
    }
  }

  async saveNewProject(): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      const created = await firstValueFrom(this.http.post<MasterProjectDto>(this.endpoint('/projects'), this.newProject));
      this.notice.set(`Đã thêm công trình ${created.projectCode} · ${created.projectName}.`);
      this.newProject = { projectCode: '', projectName: '', projectType: '' };
      this.showAddForm.set(false);
      await this.reload();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không thêm được công trình.');
    } finally {
      this.busy.set(false);
    }
  }

  async saveNewRule(): Promise<void> {
    const editing = this.editingRule();
    if (editing) {
      await this.changeRule(() => this.http.put(this.ruleUrl(editing), { ...editing, ...this.newRule }),
        `Đã sửa quy tắc ${editing.ruleCode}. Chạy phân loại lại để áp dụng.`);
      return;
    }
    this.busy.set(true);
    this.error.set(null);
    try {
      const created = await firstValueFrom(this.http.post<MasterAccountingRuleDto>(this.endpoint('/rules'), this.newRule));
      this.notice.set(`Đã lưu quy tắc ${created.ruleCode} (Nợ ${created.debitAccount} / Có ${created.creditAccount}).`);
      this.newRule = { ruleCode: '', groupName: this.newRule.groupName, transactionName: '', debitAccount: '', creditAccount: '', keywords: '' };
      this.showAddForm.set(false);
      await this.reload();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không lưu được quy tắc.');
    } finally {
      this.busy.set(false);
    }
  }

  async seedDefaultRules(): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      const res = await firstValueFrom(this.http.post<{ added: number }>(this.endpoint('/rules/seed-template'), {}));
      this.notice.set(res.added > 0 ? `Đã nạp ${res.added} quy tắc mẫu chuẩn THL (TT133).` : 'Các quy tắc mẫu THL đã có sẵn.');
      await this.reload();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không nạp được bộ quy tắc mẫu.');
    } finally {
      this.busy.set(false);
    }
  }

  async downloadPendingDeltas(): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      // Chốt mốc theo số liệu mới nhất. Mục thêm sau mốc này không có trong tệp nên lúc xác nhận vẫn phải chờ.
      await this.reload();
      this.busy.set(true);
      const before = this.snapshot()?.lastUpdatedAtUtc ?? '';
      const blob = await firstValueFrom(
        this.http.get(this.endpoint('/deltas/export'), {
          params: { period: this.deltaPeriod, before },
          responseType: 'blob'
        })
      );
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = `${this.deltaPeriod}_DanhMuc_BoSung_AMIS_${this.taxCode()}.xlsx`;
      a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 1000);
      localStorage.setItem(this.deltaKey(), before);
    } catch (e: any) {
      this.error.set(await httpErrorMessage(e, 'Không tải được file danh mục bổ sung AMIS.'));
    } finally {
      this.busy.set(false);
    }
  }

  private deltaKey(): string {
    return `thl.delta.downloaded.${this.taxCode()}`;
  }

  async confirmAmisDelta(): Promise<void> {
    const downloaded = localStorage.getItem(this.deltaKey());
    const before = downloaded || this.snapshot()?.lastUpdatedAtUtc || null;
    const isIn = (x: { syncStatus: string; updatedAtUtc: string }) =>
      x.syncStatus === 'PENDING_AMIS' && (!before || Date.parse(x.updatedAtUtc) <= Date.parse(before));
    const total = this.snapshot()?.pendingAmisCount ?? 0;
    const count = (this.snapshot()?.partners ?? []).filter(isIn).length + (this.snapshot()?.projects ?? []).filter(isIn).length;
    if (count === 0) {
      this.error.set('Các mục đang chờ đều được thêm sau lần tải file gần nhất. Hãy tải lại file bổ sung rồi nhập AMIS trước.');
      return;
    }
    const later = total - count;
    const question = downloaded
      ? `Xác nhận ${count} mục trong file bổ sung tải gần nhất đã nhập xong lên MISA AMIS?${later > 0 ? `\n\n${later} mục thêm sau lúc tải vẫn để chờ.` : ''}`
      : `Máy này chưa tải file bổ sung. Xác nhận cả ${count} mục đang hiện đã có trên MISA AMIS?`;
    if (!confirm(question)) return;
    this.busy.set(true);
    this.error.set(null);
    try {
      const res = await firstValueFrom(
        this.http.post<{ promotedPartners: number; promotedProjects: number; driveArchived: boolean }>(
          this.endpoint('/deltas/confirm-amis'),
          { period: this.deltaPeriod, before }
        )
      );
      localStorage.removeItem(this.deltaKey());
      this.notice.set(
        `Đã chốt AMIS kỳ ${this.deltaPeriod}: gộp ${res.promotedPartners} đối tượng và ${res.promotedProjects} công trình vào dữ liệu nền${res.driveArchived ? ' (đã lưu bản Delta lên Google Drive)' : ''}.`
      );
      await this.reload();
    } catch (e: any) {
      this.error.set(e?.error?.message || 'Không xác nhận được đợt bổ sung AMIS.');
    } finally {
      this.busy.set(false);
    }
  }

  syncLabel(s: string): string {
    return s === 'SYNCED_AMIS' ? 'Đã có trên AMIS' : 'Chờ nhập AMIS';
  }

  partnerKindLabel(k: string): string {
    return k === 'CUSTOMER' ? 'Khách hàng' : k === 'SUPPLIER' ? 'Nhà cung cấp' : 'Nhân viên';
  }
}
