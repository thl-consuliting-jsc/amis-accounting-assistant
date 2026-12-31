import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, DestroyRef, ElementRef, HostListener, OnDestroy, OnInit, computed, effect, inject, signal, untracked, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../../core/api-base-url';
import { AuthService } from '../../core/auth/auth.service';
import { DriveVaultSummaryDto, IamAdminService } from '../../core/auth/iam-admin.service';
import { Access } from '../../core/auth/workspace';
import { RunningWork, RunningWorkService } from '../../core/work/running-work.service';
import { DriveUploadManagerService } from '../../core/storage/drive-upload-manager.service';
import { ETaxWorkspaceComponent } from '../etax/etax-workspace.component';
import { MonthHomeComponent } from '../home/month-home.component';
import { MonthTarget, MonthTargetStore } from '../../core/work/month-target';
import { ScreenEntry, ScreenHistory } from '../../core/work/screen-history';
import { TypedDrafts } from '../../core/work/typed-drafts';
import { AssistantWidgetComponent } from './assistant-widget.component';
import { describeDriveCallbackResult } from './drive-callback.util';
import { DrivePanelComponent } from './drive-panel.component';
import { FeedbackModalComponent } from './feedback-widget.component';
import { AdminTab, IamAdminComponent } from './iam-admin/iam-admin.component';
import { OnboardingTourComponent } from './onboarding-tour.component';
import { WhatsNewComponent, releases } from './whats-new.component';

export { describeDriveCallbackResult } from './drive-callback.util';

const ADMIN_TABS: AdminTab[] = ['dashboard', 'members', 'companies', 'teams', 'drives', 'audit'];

@Component({
  standalone: true,
  imports: [CommonModule, ETaxWorkspaceComponent, MonthHomeComponent, DrivePanelComponent, IamAdminComponent, OnboardingTourComponent, AssistantWidgetComponent, FeedbackModalComponent, WhatsNewComponent],
  styles: [`
    :host { display: flex; flex-direction: column; height: 100dvh; background: var(--ui-surface-2); color: var(--ui-ink); font: 14px system-ui, -apple-system, sans-serif; overflow: hidden; }
    /* Màu thương hiệu mới chỉ áp cho đầu trang và thanh bên, các màn khác giữ màu cũ. */
    header, .ws-sidebar { --ui-primary: #006b68; --ui-primary-dark: #006b68; --ui-border: #dce5ee; }
    header { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; background: #fff; border-bottom: 1px solid var(--ui-border); padding: 9px 24px 9px 16px; position: sticky; top: 0; z-index: 25; flex-shrink: 0; }
    .brand-left { display: inline-flex; align-items: center; gap: 8px; margin-right: auto; min-width: 0; }
    .sidebar-toggle-btn { width: 38px; height: 38px; padding: 0; display: inline-flex; align-items: center; justify-content: center; border-radius: 8px; border: 1px solid var(--ui-border); background: #fff; color: var(--ui-ink); cursor: pointer; flex-shrink: 0; }
    .sidebar-toggle-btn:hover { background: var(--ui-surface-2); border-color: var(--ui-border-strong); }
    button.brand-btn { border: 0; background: transparent; padding: 5px 8px; border-radius: 8px; color: var(--ui-primary-dark); font-size: 18px; font-weight: 700; cursor: pointer; display: inline-flex; align-items: center; gap: 12px; text-align: left; transition: background .15s ease; }
    button.brand-btn:hover { background: var(--ui-softer); }
    .brand-mark { width: 38px; height: 38px; border-radius: 8px; background: var(--ui-primary-dark); color: #fff; font-size: 15px; font-weight: 800; display: inline-flex; align-items: center; justify-content: center; letter-spacing: .02em; flex-shrink: 0; }
    .ws-body { flex: 1; min-height: 0; display: flex; overflow: hidden; }
    .ws-sidebar { width: 256px; flex-shrink: 0; background: #fff; border-right: 1px solid var(--ui-border); display: flex; flex-direction: column; overflow-y: auto; overflow-x: hidden; padding: 10px 8px 18px; gap: 6px; transition: width .18s ease; }
    @media (min-width: 901px) {
      .ws-sidebar.collapsed { width: 64px; padding: 10px 6px 18px; }
      .ws-sidebar.collapsed .sb-group-toggle { display: none; }
      .ws-sidebar.collapsed .sb-tree { padding-left: 0; }
      .ws-sidebar.collapsed .sb-item { justify-content: center; padding: 10px 0; }
      .ws-sidebar.collapsed .sb-label { display: none; }
    }
    .sb-group { display: flex; flex-direction: column; gap: 2px; }
    .sb-group-toggle { width: 100%; display: flex; align-items: center; justify-content: space-between; gap: 8px; padding: 9px 12px; border-radius: 10px; border: 0; background: transparent; color: var(--ui-ink); font-size: 14px; font-weight: 700; cursor: pointer; text-align: left; }
    .sb-group-toggle:hover { background: var(--ui-surface-2); color: var(--ui-ink); }
    .sb-group-toggle .sb-grp-left { display: inline-flex; align-items: center; gap: 8px; min-width: 0; }
    .sb-group-toggle .sb-grp-ico { width: 18px; text-align: center; font-size: 15px; color: var(--ui-primary); flex-shrink: 0; }
    .sb-group-toggle .sb-grp-text { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
    .sb-group-toggle .sb-chevron { font-size: 12px; color: var(--ui-muted); transition: transform .15s ease; }
    .sb-tree { display: flex; flex-direction: column; gap: 2px; padding-left: 18px; }
    .sb-item { width: 100%; display: flex; align-items: center; gap: 11px; padding: 9px 12px; border-radius: 10px; border: 0; background: transparent; color: #1e293b; font-size: 14px; font-weight: 500; cursor: pointer; text-decoration: none; text-align: left; box-sizing: border-box; transition: background .14s ease, color .14s ease; }
    .sb-item:hover:not(.active) { background: var(--ui-surface-2); color: var(--ui-ink); }
    .sb-item.active { background: #d8f5ea; color: var(--ui-primary-dark); font-weight: 700; }
    .sb-item .sb-ico { width: 18px; text-align: center; font-size: 15px; flex-shrink: 0; color: var(--ui-muted); }
    .sb-item.active .sb-ico { color: var(--ui-primary); }
    .sb-item .sb-label { flex: 1; min-width: 0; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
    .sb-divider { height: 1px; flex-shrink: 0; background: var(--ui-border); margin: 8px 12px; }
    .ws-main { flex: 1; min-width: 0; min-height: 0; overflow: auto; display: flex; flex-direction: column; padding-bottom: 88px; }
    /* Màn thuế tự cuộn và đã tự chừa chỗ cho nút Trợ lý AI. */
    .ws-main:has(> app-etax-workspace) { padding-bottom: 0; }
    .hd-help { display: inline-flex; align-items: center; gap: 8px; min-height: 40px; padding: 0 14px; border-color: var(--ui-border); border-radius: 10px; font-size: 14px; white-space: nowrap; }
    .hd-help svg { width: 20px; height: 20px; }
    .hd-help:hover, .hd-extra button:hover { background: var(--ui-softer); }
    .hd-more-btn { width: 40px; height: 40px; padding: 0; border: 0; border-radius: 50%; background: var(--ui-primary-dark); color: #fff; font-size: 14px; font-weight: 700; flex-shrink: 0; }
    .hd-more-btn:focus-visible, .hd-help:focus-visible { outline: 3px solid var(--ui-line); outline-offset: 2px; }
    /* Tài khoản, phản hồi và đăng xuất gom vào nút tròn ở góc phải. */
    .hd-extra { display: none; }
    .hd-extra.open { display: flex; flex-direction: column; align-items: stretch; gap: 2px; position: absolute; top: calc(100% + 6px); right: 16px; width: min(280px, calc(100vw - 20px)); box-sizing: border-box; max-height: calc(100dvh - 80px); overflow-y: auto; padding: 8px; background: #fff; border: 1px solid var(--ui-border); border-radius: 14px; box-shadow: 0 14px 32px -8px rgba(15, 23, 42, .25); }
    .hd-who { display: grid; justify-items: start; gap: 6px; padding: 8px 10px 12px; margin-bottom: 4px; border-bottom: 1px solid var(--ui-border); }
    .hd-extra button { display: flex; align-items: center; gap: 10px; min-height: 40px; border: 0; padding: 0 10px; color: var(--ui-ink); font-size: 14px; font-weight: 500; text-align: left; }
    .hd-extra button i { width: 18px; text-align: center; color: var(--ui-muted); }
    .hd-version { margin-left: auto; color: var(--ui-muted); font-size: 13px; }
    /* Tên công ty dài thì rút gọn, để các nút không rớt xuống hàng hai. */
    .brand-left { flex: 1 1 0; }
    button.brand-btn { min-width: 0; }
    .brand-name { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .nav-backdrop { display: none; }
    .hd-email { font-size: 14px; font-weight: 600; color: var(--ui-ink); overflow-wrap: anywhere; }
    @keyframes navIn { from { transform: translateX(-100%); } }
    /* Màn hẹp: thanh điều hướng là ngăn kéo mở bằng nút ☰. */
    @media (max-width: 900px) {
      header { gap: 8px; padding: 8px 10px; }
      .ws-sidebar { display: none; position: fixed; inset: 0 auto 0 0; z-index: 1201; width: min(290px, 86vw); box-shadow: 0 0 40px rgba(15, 23, 42, .3); }
      .ws-sidebar.open { display: flex; animation: navIn .18s ease; }
      .ws-sidebar .sb-item { padding: 11px 10px; font-size: 14px; }
      .nav-backdrop { display: block; position: fixed; inset: 0; z-index: 1200; border: 0; border-radius: 0; padding: 0; background: rgba(15, 23, 42, .45); }
      .drive-hub { padding: 12px; }
      article.state-card { padding: 18px 16px; }
    }
    @media (max-width: 640px) {
      .hd-help { width: 40px; padding: 0; justify-content: center; } .hd-help span { display: none; }
      .brand-name, .mst-picker > .mst-picker-sep, .mst-picker > .mst-picker-pin { display: none; }
      header { gap: 6px; }
      button.brand-btn { padding: 4px 2px; }
      .mst-picker-trigger { border-radius: 8px; }
      .pending-wrap { padding: 20px 12px 40px; }
      .onboard-panel { padding: 18px 14px; }
      .onboard-intro h1 { font-size: 24px; }
    }
    @media (max-width: 345px) { .sidebar-toggle-btn + .brand-btn { display: none; } }
    @media (max-width: 420px) { header .mst-word { display: none; } .mst-picker-menu { right: auto; left: 50%; transform: translateX(-50%); } }
    @media (prefers-reduced-motion: reduce) { .ws-sidebar.open { animation: none; } }
    article.state-card { margin: 6vh auto; background: #fff; padding: 24px 28px; border: 1px solid var(--ui-border); border-radius: 12px; max-width: min(640px, 92%); }
    .drive-hub { width: 100%; max-width: 1180px; margin: 0 auto; padding: 20px; box-sizing: border-box; }
    .drive-hub-head { display: flex; align-items: center; justify-content: space-between; gap: 12px; flex-wrap: wrap; margin-bottom: 16px; }
    .drive-hub-head h2 { margin: 0; font-size: 20px; color: var(--ui-ink); }
    .drive-alert { padding: 12px 16px; border-radius: 12px; margin-bottom: 16px; font-size: 14px; line-height: 1.5; border: 1px solid var(--ui-danger-line); background: var(--ui-danger-soft); color: var(--ui-danger); }
    .drive-alert.ok { border-color: var(--ui-ok-line); background: var(--ui-ok-soft); color: var(--ui-ok); }
    .vaults-summary { background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; padding: 16px 18px; margin-top: 16px; }
    .vaults-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(280px, 1fr)); gap: 12px; margin-top: 12px; }
    .vault-item { border: 1px solid var(--ui-border); border-radius: 12px; padding: 12px 14px; background: var(--ui-surface); }
    button, a.top-btn, select.top-sel { border: 1px solid var(--ui-border-strong); border-radius: 8px; background: #fff; padding: 7px 12px; color: var(--ui-primary-dark); font-size: 13px; font-weight: 600; cursor: pointer; text-decoration: none; }
    .mst-picker { position: relative; display: inline-flex; align-items: stretch; height: 40px; box-sizing: border-box; border: 1px solid var(--ui-border); border-radius: 10px; background: #fff; color: var(--ui-primary-dark); box-shadow: 0 1px 2px rgba(15, 23, 42, .04); transition: border-color .15s ease, box-shadow .15s ease; }
    .mst-picker:hover { border-color: #94a3b8; }
    .mst-picker.open { border-color: var(--ui-primary); box-shadow: 0 0 0 3px color-mix(in srgb, var(--ui-primary) 14%, transparent); }
    .mst-picker-trigger { border: 0; outline: none; border-radius: 8px 0 0 8px; background: transparent; padding: 0 12px 0 14px; color: var(--ui-ink); font-size: 14px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; gap: 7px; white-space: nowrap; transition: background .14s ease; }
    .mst-picker-trigger:hover { background: var(--ui-surface); }
    .mst-picker-trigger:focus-visible { outline: none; box-shadow: inset 0 0 0 2px color-mix(in srgb, var(--ui-primary) 35%, transparent); }
    .mst-picker-caret { font-size: 12px; color: var(--ui-muted); transition: transform .16s ease, color .16s ease; }
    .mst-picker.open .mst-picker-caret { transform: rotate(180deg); color: var(--ui-primary); }
    .mst-picker-sep { width: 1px; background: var(--ui-border); margin: 6px 0; flex-shrink: 0; transition: margin .14s ease, background .14s ease; }
    .mst-picker-sep.pinned { margin: 0; background: var(--ui-line); }
    .mst-picker-pin { border: 0; outline: none; border-radius: 0 8px 8px 0; background: transparent; padding: 0 10px; color: var(--ui-muted); font-size: 13px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; gap: 5px; white-space: nowrap; transition: background .14s ease, color .14s ease; }
    .mst-picker-pin:hover { background: var(--ui-surface-2); color: var(--ui-primary); }
    .mst-picker-pin:focus-visible { outline: none; box-shadow: inset 0 0 0 2px color-mix(in srgb, var(--ui-primary) 35%, transparent); }
    .mst-picker-pin.pinned { background: var(--ui-ok-soft); color: var(--ui-primary); font-weight: 600; }
    .mst-picker-pin.pinned:hover { background: var(--ui-ok-chip); color: var(--ui-ok); }
    .mst-picker-pin i { font-size: 12px; transform: rotate(35deg); transition: transform .15s ease; }
    .mst-picker-pin.pinned i { transform: rotate(0deg); }
    .mst-picker-menu { position: absolute; top: calc(100% + 7px); right: 0; width: 266px; background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; box-shadow: 0 14px 32px -8px rgba(15, 23, 42, .16), 0 4px 12px rgba(15, 23, 42, .05); padding: 6px; z-index: 90; display: flex; flex-direction: column; gap: 2px; box-sizing: border-box; }
    .mst-menu-head { padding: 5px 9px 6px; font-size: 12px; font-weight: 700; text-transform: uppercase; letter-spacing: .05em; color: var(--ui-muted); }
    .mst-menu-row { display: flex; align-items: center; gap: 4px; border-radius: 8px; padding: 2px; transition: background .12s ease; }
    .mst-menu-row:hover { background: var(--ui-surface-2); }
    .mst-menu-row.active { background: var(--ui-ok-soft); }
    .mst-menu-select { flex: 1; min-width: 0; border: 0; outline: none; background: transparent; padding: 6px 8px; border-radius: 8px; color: var(--ui-ink); font-size: 13px; font-weight: 600; cursor: pointer; display: inline-flex; align-items: center; gap: 8px; text-align: left; }
    .mst-menu-select:focus-visible { outline: none; box-shadow: inset 0 0 0 2px color-mix(in srgb, var(--ui-primary) 30%, transparent); }
    .mst-menu-row.active .mst-menu-select { color: var(--ui-ok); font-weight: 700; }
    .mst-menu-check { width: 14px; font-size: 12px; color: var(--ui-primary); flex-shrink: 0; text-align: center; }
    .mst-menu-code { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .mst-menu-pin { border: 0; outline: none; background: transparent; width: 28px; height: 28px; padding: 0; border-radius: 8px; color: var(--ui-muted); font-size: 12px; cursor: pointer; display: inline-flex; align-items: center; justify-content: center; flex-shrink: 0; transition: background .12s ease, color .12s ease; }
    .mst-menu-pin:hover { background: var(--ui-border); color: var(--ui-primary); }
    .mst-menu-pin:focus-visible { outline: none; box-shadow: inset 0 0 0 2px color-mix(in srgb, var(--ui-primary) 35%, transparent); }
    .mst-menu-pin.pinned { color: var(--ui-primary); background: var(--ui-soft); }
    .mst-menu-pin.pinned:hover { background: var(--ui-line); color: var(--ui-primary-dark); }
    .mst-menu-pin i { transform: rotate(35deg); transition: transform .14s ease; }
    .mst-menu-pin.pinned i { transform: rotate(0deg); }
    .mst-menu-foot { margin-top: 4px; padding: 7px 9px 3px; border-top: 1px solid var(--ui-border); font-size: 12px; color: var(--ui-muted); display: flex; align-items: center; gap: 6px; }
    button.active-toggle { background: var(--ui-primary); border-color: var(--ui-primary); color: #fff; }
    .role-pill { padding: 3px 9px; border-radius: 999px; background: var(--ui-soft); color: var(--ui-primary-dark); font-size: 12px; font-weight: 700; }
    app-etax-workspace { flex: 1; min-height: 0; overflow: auto; }
    .pending-wrap { flex: 1; background: var(--ui-surface); display: flex; align-items: center; justify-content: center; padding: 32px 24px 48px; box-sizing: border-box; }
    .onboard-shell { width: 100%; max-width: 980px; display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 440px); gap: 56px; align-items: center; }
    .onboard-intro { display: flex; flex-direction: column; gap: 16px; }
    .onboard-eyebrow { font-size: 12px; font-weight: 700; letter-spacing: .08em; text-transform: uppercase; color: var(--ui-primary); }
    .onboard-intro h1 { margin: 0; font-size: 28px; font-weight: 700; color: var(--ui-ink); letter-spacing: -.02em; line-height: 1.25; }
    .onboard-lead { margin: 0; font-size: 16px; color: var(--ui-sub); line-height: 1.6; max-width: 440px; }
    .intro-list { list-style: none; margin: 12px 0 0; padding: 0; display: flex; flex-direction: column; gap: 18px; }
    .intro-list li { display: flex; align-items: flex-start; gap: 12px; }
    .intro-icon { width: 20px; height: 20px; color: var(--ui-primary); flex-shrink: 0; margin-top: 2px; }
    .intro-list strong { display: block; font-size: 14px; font-weight: 600; color: var(--ui-ink); margin-bottom: 2px; }
    .intro-list span { display: block; font-size: 13px; color: var(--ui-muted); line-height: 1.5; }
    .onboard-panel { background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; padding: 26px; box-shadow: 0 1px 3px rgba(15, 23, 42, .05), 0 8px 24px rgba(15, 23, 42, .04); display: flex; flex-direction: column; gap: 16px; }
    .panel-head h2 { margin: 0; font-size: 18px; font-weight: 700; color: var(--ui-ink); }
    .panel-sub { margin: 4px 0 0; font-size: 13px; color: var(--ui-muted); }
    .panel-sub strong { color: var(--ui-body); font-weight: 600; }
    .org-search { width: 100%; box-sizing: border-box; padding: 9px 12px; border: 1px solid var(--ui-border-strong); border-radius: 8px; font-size: 14px; color: var(--ui-ink); outline: none; background: #fff; }
    .org-search:focus { border-color: var(--ui-primary); box-shadow: 0 0 0 2px color-mix(in srgb, var(--ui-primary) 12%, transparent); }
    .org-list { display: flex; flex-direction: column; gap: 8px; }
    .org-row { display: flex; align-items: center; justify-content: space-between; gap: 12px; padding: 12px 14px; border: 1px solid var(--ui-border); border-radius: 12px; background: #fff; transition: border-color .15s ease, background .15s ease; }
    .org-row:hover { border-color: var(--ui-border-strong); background: var(--ui-surface); }
    .org-row.is-pending { border-color: var(--ui-warn-line); background: var(--ui-warn-soft); }
    .org-left { display: flex; align-items: center; gap: 11px; min-width: 0; }
    .org-monogram { width: 36px; height: 36px; border-radius: 8px; background: var(--ui-surface-2); color: var(--ui-primary); font-size: 13px; font-weight: 700; display: inline-flex; align-items: center; justify-content: center; flex-shrink: 0; border: 1px solid var(--ui-border); }
    .org-row.is-pending .org-monogram { background: var(--ui-warn-chip); color: var(--ui-warn); border-color: var(--ui-warn-line); }
    .org-meta { min-width: 0; }
    .org-meta strong { display: block; font-size: 14px; font-weight: 600; color: var(--ui-ink); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
    .org-meta small { display: block; font-size: 12px; color: var(--ui-muted); margin-top: 1px; }
    .pending-chip { font-size: 12px; font-weight: 600; color: var(--ui-warn); background: var(--ui-warn-chip); padding: 4px 10px; border-radius: 8px; white-space: nowrap; }
    .btn-primary-teal { background: var(--ui-primary); border: 1px solid var(--ui-primary); color: #fff; border-radius: 8px; padding: 7px 14px; font-size: 13px; font-weight: 600; text-decoration: none; cursor: pointer; display: inline-flex; align-items: center; justify-content: center; white-space: nowrap; transition: background .15s ease; }
    .btn-primary-teal:hover:not(:disabled) { background: var(--ui-primary-dark); }
    .btn-primary-teal:disabled { opacity: .6; cursor: not-allowed; }
    .btn-subtle { background: #fff; border: 1px solid var(--ui-border-strong); color: var(--ui-body); border-radius: 8px; padding: 7px 12px; font-size: 13px; font-weight: 600; text-decoration: none; cursor: pointer; display: inline-flex; align-items: center; justify-content: center; }
    .btn-subtle:hover { background: var(--ui-surface); border-color: #94a3b8; }
    .btn-link-muted { background: transparent; border: 0; padding: 6px 4px; color: var(--ui-muted); font-size: 13px; font-weight: 500; cursor: pointer; }
    .btn-link-muted:hover { color: var(--ui-ink); text-decoration: underline; }
    .join-alert { padding: 10px 12px; border-radius: 8px; font-size: 13px; background: var(--ui-softer); border: 1px solid var(--ui-line); color: var(--ui-primary); }
    .join-alert.err { background: var(--ui-danger-soft); border-color: var(--ui-danger-line); color: var(--ui-danger); }
    .panel-foot { border-top: 1px solid var(--ui-border); padding-top: 14px; display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; }
    .panel-foot-actions { display: flex; align-items: center; gap: 10px; }
    .empty-note { font-size: 13px; color: var(--ui-muted); padding: 12px; background: var(--ui-surface); border: 1px solid var(--ui-border); border-radius: 8px; line-height: 1.5; }
    .upl-dock { position: fixed; right: 20px; bottom: 76px; z-index: 1940; width: min(390px, calc(100vw - 28px)); display: flex; flex-direction: column; gap: 10px; pointer-events: none; }
    .upl-card { pointer-events: auto; background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; padding: 12px 14px; box-shadow: 0 12px 30px -6px rgba(15, 23, 42, .16), 0 3px 10px rgba(15, 23, 42, .06); font-size: 13px; color: var(--ui-ink); display: flex; flex-direction: column; gap: 8px; }
    .upl-card.err { border-color: var(--ui-danger-line); }
    .upl-card.ok { border-color: var(--ui-ok-line); }
    .upl-card.warn { border-color: var(--ui-warn-line); }
    .upl-row { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
    .upl-head-left { display: flex; align-items: center; gap: 8px; min-width: 0; flex: 1; }
    .upl-ico-box { width: 32px; height: 32px; border-radius: 12px; background: var(--ui-ok-soft); border: 1px solid var(--ui-soft); color: var(--ui-primary); display: inline-flex; align-items: center; justify-content: center; flex-shrink: 0; font-size: 14px; }
    .upl-card.err .upl-ico-box { background: var(--ui-danger-soft); border-color: var(--ui-danger-line); color: var(--ui-danger); }
    .upl-card.warn .upl-ico-box { background: var(--ui-warn-soft); border-color: var(--ui-warn-line); color: #d97706; }
    .upl-title { font-weight: 700; color: var(--ui-ink); font-size: 13px; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .upl-mst-pill { padding: 2px 8px; border-radius: 999px; background: var(--ui-softer); border: 1px solid var(--ui-line); color: var(--ui-primary); font-size: 12px; font-weight: 700; font-family: ui-monospace, SFMono-Regular, Menlo, monospace; flex-shrink: 0; }
    .upl-bar { height: 5px; width: 100%; border-radius: 999px; background: var(--ui-border); overflow: hidden; }
    .upl-bar-fill { height: 100%; border-radius: 999px; background: linear-gradient(90deg, var(--ui-primary), var(--ui-bright)); transition: width .25s ease; }
    .upl-bar-fill.indet { width: 42%; animation: uplSlide 1.15s ease-in-out infinite; }
    .upl-bar-fill.full { width: 100%; background: var(--ui-ok); }
    .upl-bar-fill.err { width: 100%; background: var(--ui-danger); }
    .upl-bar-fill.warn { width: 100%; background: #d97706; }
    @keyframes uplSlide { 0% { transform: translateX(-110%); } 100% { transform: translateX(260%); } }
    .upl-foot { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
    .upl-foot-left { display: flex; align-items: center; gap: 7px; min-width: 0; flex: 1; }
    .upl-count-pill { padding: 2px 8px; border-radius: 999px; background: var(--ui-ok-soft); border: 1px solid var(--ui-ok-line); color: var(--ui-ok); font-size: 12px; font-weight: 700; flex-shrink: 0; }
    .upl-meta { color: var(--ui-sub); font-size: 12px; line-height: 1.35; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .upl-actions { display: inline-flex; align-items: center; gap: 6px; flex-shrink: 0; }
    .upl-btn-detail { height: 26px; padding: 0 10px; border-radius: 8px; border: 1px solid var(--ui-border-strong); background: #fff; color: var(--ui-body); font-size: 12px; font-weight: 600; cursor: pointer; }
    .upl-btn-detail:hover { background: var(--ui-surface); }
    .upl-btn-stop { height: 26px; padding: 0 10px; border-radius: 8px; border: 1px solid var(--ui-danger-line); background: var(--ui-danger-soft); color: var(--ui-danger); font-size: 12px; font-weight: 700; cursor: pointer; }
    .upl-btn-stop:hover { background: var(--ui-danger-chip); }
    .upl-close { border: 0; background: transparent; color: var(--ui-muted); cursor: pointer; padding: 2px 5px; font-size: 16px; line-height: 1; flex-shrink: 0; }
    .upl-close:hover { color: var(--ui-ink); }
    .upl-spin { width: 14px; height: 14px; border: 2px solid var(--ui-line); border-top-color: var(--ui-primary); border-radius: 50%; display: inline-block; animation: uplSpin .75s linear infinite; flex-shrink: 0; }
    @keyframes uplSpin { to { transform: rotate(360deg); } }
    .nav-confirm-backdrop { position: fixed; inset: 0; z-index: 1300; background: rgba(15, 23, 42, .46); backdrop-filter: blur(2px); display: flex; align-items: center; justify-content: center; padding: 16px; }
    .nav-confirm-modal { width: min(460px, 100%); background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; box-shadow: 0 24px 60px rgba(15, 23, 42, .24); overflow: hidden; }
    .nav-confirm-head { display: flex; align-items: center; gap: 10px; padding: 14px 18px; background: var(--ui-warn-soft); border-bottom: 1px solid var(--ui-warn-line); color: var(--ui-warn); font-size: 16px; font-weight: 700; }
    .nav-confirm-body { padding: 16px 18px; font-size: 14px; color: var(--ui-body); line-height: 1.55; display: flex; flex-direction: column; gap: 10px; }
    .nav-confirm-list { margin: 0; padding-left: 18px; font-size: 13px; color: var(--ui-ink); }
    .nav-confirm-foot { display: flex; align-items: center; justify-content: flex-end; gap: 8px; flex-wrap: wrap; padding: 12px 18px; background: var(--ui-surface); border-top: 1px solid var(--ui-border); }
    .btn-danger-soft { background: var(--ui-danger-soft); border: 1px solid var(--ui-danger-line); color: var(--ui-danger); border-radius: 8px; padding: 7px 12px; font-size: 13px; font-weight: 600; cursor: pointer; }
    .btn-danger-soft:hover { background: var(--ui-danger-chip); }
    @media (max-width: 840px) { .pending-wrap { align-items: flex-start; padding-top: 24px; } .onboard-shell { grid-template-columns: 1fr; gap: 28px; } }
  `],
  template: `
    @let w = access.current();
    <header>
      <div class="brand-left">
        @if (w) {
          <button
            type="button"
            class="sidebar-toggle-btn"
            (click)="toggleSidebar()"
            [title]="sidebarCollapsed() ? 'Mở rộng thanh điều hướng' : 'Thu gọn thanh điều hướng'"
            [attr.aria-label]="sidebarCollapsed() ? 'Mở rộng thanh điều hướng' : 'Thu gọn thanh điều hướng'">
            <i class="fa-solid fa-bars" aria-hidden="true"></i>
          </button>
        }
        <button type="button" class="brand-btn" (click)="goHome()" [title]="(w?.orgName || 'THL Consulting') + ' · Quay về trang chủ'" aria-label="Quay về trang chủ">
          <span class="brand-mark" aria-hidden="true">THL</span>
          <span class="brand-name">{{ w?.orgName || 'THL Consulting' }} · Trợ lý kế toán</span>
        </button>
      </div>
      @if (w) {
        @if (codes().length) {
          <div class="mst-picker" [class.open]="mstMenuOpen()" data-tour="mst-selector">
            <button
              type="button"
              class="mst-picker-trigger"
              aria-label="Mã số thuế"
              aria-haspopup="listbox"
              [attr.aria-expanded]="mstMenuOpen()"
              (click)="toggleMstMenu()">
              <span><span class="mst-word">MST: </span>{{ mst() }}</span>
              <i class="fa-solid fa-chevron-down mst-picker-caret" aria-hidden="true"></i>
            </button>
            <span class="mst-picker-sep" [class.pinned]="isCurrentMstPinned()" aria-hidden="true"></span>
            <button
              type="button"
              class="mst-picker-pin"
              [class.pinned]="isCurrentMstPinned()"
              [attr.aria-pressed]="isCurrentMstPinned()"
              [title]="isCurrentMstPinned() ? 'Bỏ ghim MST mặc định khi đăng nhập' : 'Ghim MST này làm công ty mặc định khi đăng nhập'"
              [attr.aria-label]="isCurrentMstPinned() ? 'Đã ghim' : 'Ghim'"
              (click)="togglePinCurrentMst(!isCurrentMstPinned())">
              <i class="fa-solid fa-thumbtack" aria-hidden="true"></i>
            </button>

            @if (mstMenuOpen()) {
              <div class="mst-picker-menu" role="listbox" aria-label="Danh sách mã số thuế">
                <div class="mst-menu-head">Chọn công ty làm việc</div>
                @for (code of codes(); track code) {
                  <div class="mst-menu-row" [class.active]="code === mst()">
                    <button
                      type="button"
                      class="mst-menu-select"
                      role="option"
                      [attr.aria-selected]="code === mst()"
                      (click)="selectMstFromMenu(code)">
                      <span class="mst-menu-check">
                        @if (code === mst()) {
                          <i class="fa-solid fa-check" aria-hidden="true"></i>
                        }
                      </span>
                      <span class="mst-menu-code">MST: {{ code }}</span>
                    </button>
                    <button
                      type="button"
                      class="mst-menu-pin"
                      [class.pinned]="code === pinnedMst()"
                      [title]="code === pinnedMst() ? 'Bỏ ghim MST mặc định' : 'Ghim MST này làm mặc định khi mở lại'"
                      [attr.aria-label]="code === pinnedMst() ? 'Bỏ ghim MST ' + code : 'Ghim MST ' + code"
                      (click)="onMenuPinClick(code, $event)">
                      <i class="fa-solid fa-thumbtack" aria-hidden="true"></i>
                    </button>
                  </div>
                }
                <div class="mst-menu-foot">
                  <i class="fa-solid fa-thumbtack" style="color:var(--ui-primary);" aria-hidden="true"></i>
                  <span>{{ pinnedMst() ? 'Mặc định khi tải lại: ' + pinnedMst() : 'Nhấn biểu tượng ghim để chọn mặc định' }}</span>
                </div>
              </div>
            }
          </div>
        }
      }
      @if (w) {
        <button type="button" class="hd-help" aria-label="Hướng dẫn" (click)="openTour()">
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round" aria-hidden="true"><path d="M12 6.500C10 5 7 4.500 3 4.800v13.700c4-.300 7 .200 9 1.700 2-1.500 5-2 9-1.700V4.800c-4-.300-7 .200-9 1.700Zm0 0v13.700"/></svg>
          <span>Hướng dẫn</span>
        </button>
      }
      <button type="button" class="hd-more-btn" aria-label="Tài khoản" aria-haspopup="true" [title]="access.email" [attr.aria-expanded]="moreOpen()" (click)="moreOpen.set(!moreOpen())">{{ emailInitials(access.email) }}</button>
      <div class="hd-extra" [class.open]="moreOpen()" (click)="moreOpen.set(false)">
        <div class="hd-who">
          <span class="hd-email">{{ access.email }}</span>
          @if (w) { <span class="role-pill">{{ roleNames[w.role] || w.role }}</span> }
        </div>
        @if (access.list().length > 1) {
          <button type="button" (click)="change()"><i class="fa-solid fa-right-left" aria-hidden="true"></i>Đổi tổ chức</button>
        }
        @if (w) {
          <button type="button" (click)="openFeedback()"><i class="fa-regular fa-comment-dots" aria-hidden="true"></i>Phản hồi</button>
        }
        <button type="button" (click)="whatsNew.set(true)"><i class="fa-solid fa-gift" aria-hidden="true"></i>Có gì mới <span class="hd-version">{{ version }}</span></button>
        <button type="button" (click)="logout()"><i class="fa-solid fa-arrow-right-from-bracket" aria-hidden="true"></i>Đăng xuất</button>
      </div>
    </header>
    @if (whatsNew()) { <app-whats-new (closed)="whatsNew.set(false)" /> }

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
        <div class="pending-wrap">
          <main class="onboard-shell">
            <section class="onboard-intro">
              <div class="onboard-eyebrow">THL Consulting</div>
              <h1>Trợ lý Kế toán nội bộ</h1>
              <p class="onboard-lead">
                Hệ thống đồng bộ hóa đơn điện tử, tờ khai thuế và lưu trữ chứng từ tập trung theo từng Mã số thuế.
              </p>

              <ul class="intro-list">
                <li>
                  <svg class="intro-icon" viewBox="0 0 24 24" fill="none" aria-hidden="true"><path d="M6 3h9l5 5v13a1 1 0 0 1-1 1H6a1 1 0 0 1-1-1V4a1 1 0 0 1 1-1z" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"/><path d="M14 3v5h5M8.5 13h7M8.5 17h5" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"/></svg>
                  <div>
                    <strong>Hóa đơn &amp; Tờ khai thuế</strong>
                    <span>Tự động lấy hóa đơn mua vào, bán ra, tờ khai DVC/TĐT và xuất bảng kê Excel, XML, PDF.</span>
                  </div>
                </li>
                <li>
                  <svg class="intro-icon" viewBox="0 0 24 24" fill="none" aria-hidden="true"><path d="M3 7a2 2 0 0 1 2-2h4.5l2 2H19a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7z" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"/></svg>
                  <div>
                    <strong>Kho Google Drive theo MST &amp; Năm</strong>
                    <span>Sắp xếp chứng từ gọn theo từng doanh nghiệp, từng năm và đồng bộ chung cho cả nhóm.</span>
                  </div>
                </li>
                <li>
                  <svg class="intro-icon" viewBox="0 0 24 24" fill="none" aria-hidden="true"><path d="M12 3l7 3v5c0 4.5-3 8.3-7 10-4-1.7-7-5.5-7-10V6l7-3z" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"/><path d="M9.2 12.2l2 2 3.8-4.2" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/></svg>
                  <div>
                    <strong>Phân quyền &amp; Rà soát rủi ro</strong>
                    <span>Tách biệt dữ liệu từng Mã số thuế, cảnh báo sớm nhà cung cấp ngừng hoạt động.</span>
                  </div>
                </li>
              </ul>
            </section>

            <section class="onboard-panel" aria-label="Chọn công ty làm việc">
              <div class="panel-head">
                <h2>{{ access.pendingOrganizations().length > 0 ? 'Đang chờ duyệt truy cập' : 'Chọn công ty làm việc' }}</h2>
                <p class="panel-sub">Tài khoản: <strong>{{ access.email }}</strong></p>
              </div>

              @if (access.availableOrganizations().length > 3) {
                <input aria-label="Tìm theo tên hoặc mã công ty"
                  type="search"
                  class="org-search"
                  placeholder="Tìm theo tên hoặc mã công ty..."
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
                      <div class="org-monogram">{{ orgInitials(p.orgName) }}</div>
                      <div class="org-meta">
                        <strong>{{ p.orgName }}</strong>
                        <small>Chờ Chủ công ty phê duyệt</small>
                      </div>
                    </div>
                    <span class="pending-chip">Chờ duyệt</span>
                  </div>
                }

                @for (org of filteredAvailableOrgs(); track org.orgId) {
                  <div class="org-row">
                    <div class="org-left">
                      <div class="org-monogram">{{ orgInitials(org.orgName) }}</div>
                      <div class="org-meta">
                        <strong>{{ org.orgName }}</strong>
                        <small>Mã: {{ org.orgCode }}</small>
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
                  <div class="empty-note">
                    Chưa có công ty nào phù hợp. Liên hệ Chủ công ty để được mời qua Gmail.
                  </div>
                }
              </div>

              <div class="panel-foot">
                <div class="panel-foot-actions">
                  <a class="btn-subtle" href="/">Kiểm tra lại quyền</a>
                  <button type="button" class="btn-link-muted" (click)="logout()">Đổi tài khoản</button>
                </div>
              </div>
            </section>
          </main>
        </div>
      }
    } @else {
      <div class="ws-body">
        @if (navOpen()) { <button type="button" class="nav-backdrop" aria-label="Đóng thanh điều hướng" (click)="navOpen.set(false)"></button> }
        <aside class="ws-sidebar" [class.collapsed]="sidebarCollapsed()" [class.open]="navOpen()" aria-label="Điều hướng phân hệ" (click)="onNavClick($event)">
          @if (mst()) {
            <button type="button" class="sb-item" title="Màn hình tổng quan" aria-label="Màn hình tổng quan" [class.active]="homeShown()" (click)="openHome()">
              <i class="sb-ico fa-solid fa-house" aria-hidden="true"></i>
              <span class="sb-label">Tổng quan</span>
            </button>
            <div class="sb-group">
              <button type="button" class="sb-group-toggle" (click)="toggleGroup('monthly')" [attr.aria-expanded]="groupOpen().monthly">
                <span class="sb-grp-left">
                  <i class="sb-grp-ico fa-solid fa-layer-group" aria-hidden="true"></i>
                  <span class="sb-grp-text">Quy trình hàng tháng</span>
                </span>
                <i class="sb-chevron fa-solid" [class.fa-chevron-down]="groupOpen().monthly" [class.fa-chevron-up]="!groupOpen().monthly" aria-hidden="true"></i>
              </button>
              @if (groupOpen().monthly || sidebarCollapsed()) {
                <div class="sb-tree">
                  @if (canMst('EINVOICE:VIEW')) {
                    <button
                      type="button"
                      class="sb-item"
                      data-tour="tab-invoices"
                      title="Hóa đơn điện tử"
                      [class.active]="!homeShown() && !drive() && !iamOpen() && (activeSection() === 'INVOICES' || activeSection() === 'SUPPLIERS')"
                      (click)="openSection('INVOICES')">
                      <i class="sb-ico fa-regular fa-file-lines" aria-hidden="true"></i>
                      <span class="sb-label">Hóa đơn điện tử</span>
                    </button>
                  }
                  @if (canMst('ETAX:VIEW') || canMst('GNT:VIEW')) {
                    <button
                      type="button"
                      class="sb-item"
                      data-tour="tab-tax"
                      title="Tờ khai, giấy nộp tiền"
                      [class.active]="!homeShown() && !drive() && !iamOpen() && activeSection() === 'TAX'"
                      (click)="openSection('TAX')">
                      <i class="sb-ico fa-solid fa-landmark" aria-hidden="true"></i>
                      <span class="sb-label">Tờ khai, giấy nộp tiền</span>
                    </button>
                  }
                  @if (canMst('DRIVE:READ') || canMst('DRIVE:WRITE') || canMst('DRIVE:MANAGE') || canMst('EINVOICE:VIEW')) {
                    <button
                      type="button"
                      class="sb-item"
                      data-tour="tab-bank"
                      title="Sao kê ngân hàng"
                      [class.active]="!homeShown() && !drive() && !iamOpen() && activeSection() === 'BANK'"
                      (click)="openSection('BANK')">
                      <i class="sb-ico fa-solid fa-building-columns" aria-hidden="true"></i>
                      <span class="sb-label">Sao kê ngân hàng</span>
                    </button>
                    <button
                      type="button"
                      class="sb-item"
                      title="Bảng lương, BHXH"
                      [class.active]="!homeShown() && !drive() && !iamOpen() && activeSection() === 'STEP3'"
                      (click)="openSection('STEP3')">
                      <i class="sb-ico fa-solid fa-money-check-dollar" aria-hidden="true"></i>
                      <span class="sb-label">Bảng lương, BHXH</span>
                    </button>
                    <button
                      type="button"
                      class="sb-item"
                      title="Hồ sơ hợp đồng, nghiệm thu, quyết toán"
                      [class.active]="!homeShown() && !drive() && !iamOpen() && activeSection() === 'STEP4'"
                      (click)="openSection('STEP4')">
                      <i class="sb-ico fa-solid fa-file-signature" aria-hidden="true"></i>
                      <span class="sb-label">Hợp đồng, NT, QT</span>
                    </button>
                    <button
                      type="button"
                      class="sb-item"
                      title="Phân loại & hạch toán chứng từ"
                      [class.active]="!homeShown() && !drive() && !iamOpen() && activeSection() === 'STEP5'"
                      (click)="openSection('STEP5')">
                      <i class="sb-ico fa-solid fa-layer-group" aria-hidden="true"></i>
                      <span class="sb-label">Phân loại &amp; hạch toán</span>
                    </button>
                    <button
                      type="button"
                      class="sb-item"
                      title="Dữ liệu nền & Đồng bộ AMIS"
                      [class.active]="!homeShown() && !drive() && !iamOpen() && activeSection() === 'MASTER_A'"
                      (click)="openSection('MASTER_A')">
                      <i class="sb-ico fa-solid fa-database" aria-hidden="true"></i>
                      <span class="sb-label">Dữ liệu nền</span>
                    </button>
                  }
                </div>
              }
            </div>

            @if (canCombinedMst()) {
              <div class="sb-divider"></div>
              <div class="sb-group">
                <button type="button" class="sb-group-toggle" (click)="toggleGroup('ops')" [attr.aria-expanded]="groupOpen().ops">
                  <span class="sb-grp-left">
                    <i class="sb-grp-ico fa-solid fa-chart-line" aria-hidden="true"></i>
                    <span class="sb-grp-text">Vận hành &amp; Tổng quan</span>
                  </span>
                  <i class="sb-chevron fa-solid" [class.fa-chevron-down]="groupOpen().ops" [class.fa-chevron-up]="!groupOpen().ops" aria-hidden="true"></i>
                </button>
                @if (groupOpen().ops || sidebarCollapsed()) {
                  <div class="sb-tree">
                    <button
                      type="button"
                      class="sb-item"
                      title="Lịch đồng bộ"
                      [class.active]="!homeShown() && !drive() && !iamOpen() && (activeSection() === 'SCHEDULES' || activeSection() === 'HISTORY')"
                      (click)="openSection('SCHEDULES')">
                      <i class="sb-ico fa-regular fa-calendar" aria-hidden="true"></i>
                      <span class="sb-label">Lịch đồng bộ</span>
                    </button>
                    <button
                      type="button"
                      class="sb-item"
                      title="Tổng quan"
                      [class.active]="!homeShown() && !drive() && !iamOpen() && activeSection() === 'OVERVIEW'"
                      (click)="openSection('OVERVIEW')">
                      <i class="sb-ico fa-solid fa-chart-column" aria-hidden="true"></i>
                      <span class="sb-label">Tổng quan</span>
                    </button>
                  </div>
                }
              </div>
            }
          }

          @if (hasDrive() || w.permissions.includes('IAM:MANAGE')) {
            @if (mst()) { <div class="sb-divider"></div> }
            <div class="sb-group">
              <button type="button" class="sb-group-toggle" (click)="toggleGroup('system')" [attr.aria-expanded]="groupOpen().system">
                <span class="sb-grp-left">
                  <i class="sb-grp-ico fa-solid fa-gear" aria-hidden="true"></i>
                  <span class="sb-grp-text">Kho &amp; Hệ thống</span>
                </span>
                <i class="sb-chevron fa-solid" [class.fa-chevron-down]="groupOpen().system" [class.fa-chevron-up]="!groupOpen().system" aria-hidden="true"></i>
              </button>
              @if (groupOpen().system || sidebarCollapsed()) {
                <div class="sb-tree">
                  @if (hasDrive()) {
                    <button
                      type="button"
                      class="sb-item"
                      data-tour="btn-drive"
                      title="Kho Google Drive"
                      [class.active]="drive()"
                      (click)="openDrive(w.orgId)">
                      <i class="sb-ico fa-brands fa-google-drive" aria-hidden="true"></i>
                      <span class="sb-label">Kho Google Drive</span>
                    </button>
                  }
                  @if (w.permissions.includes('IAM:MANAGE')) {
                    <button
                      type="button"
                      class="sb-item"
                      data-tour="btn-iam"
                      title="Quản trị tài khoản"
                      [class.active]="iamOpen()"
                      (click)="openIam('dashboard')">
                      <i class="sb-ico fa-solid fa-users-gear" aria-hidden="true"></i>
                      <span class="sb-label">Quản trị tài khoản</span>
                    </button>
                  }
                </div>
              }
            </div>
          }
        </aside>

        <div class="ws-main">
          @if (iamOpen() && w.permissions.includes('IAM:MANAGE')) {
            <app-iam-admin [embedded]="true" [initialTab]="iamInitialTab()" />
          } @else if (drive()) {
            <div class="drive-hub">
              <div class="drive-hub-head">
                <div>
                  <h2>Kho lưu trữ chứng từ Google Drive</h2>
                  <div style="font-size:13px;color:var(--ui-muted);margin-top:2px;">
                    Lưu trữ chứng từ gốc theo từng Mã số thuế trên Google Drive công ty
                  </div>
                </div>
                @if (w.permissions.includes('IAM:MANAGE')) {
                  <button type="button" class="top-btn" (click)="openIam('drives')">Quản lý tất cả Kho &amp; Phân quyền →</button>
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

              <app-drive-panel [workspace]="w" [availableVaults]="drives()" (vaultChanged)="reloadDrives(w.orgId)" (openAdmin)="openIam()" />

              @if (w.permissions.includes('DRIVE:MANAGE')) {
                <section class="vaults-summary">
                  <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;">
                    <div>
                      <strong style="font-size:14px;color:var(--ui-ink);">Tổng hợp các Kho Google Drive của tổ chức ({{ drives().length }})</strong>
                      <div style="font-size:12px;color:var(--ui-muted);">Các tài khoản Google đang giữ kho lưu trữ và dung lượng trống thực tế</div>
                    </div>
                    @if (message()) {
                      <span role="status" style="font-size:13px;color:var(--ui-primary);font-weight:600;">{{ message() }}</span>
                    }
                  </div>

                  @if (drives().length === 0) {
                    <p style="margin:12px 0 0;font-size:13px;color:var(--ui-muted);">
                      Tổ chức chưa có kho Google Drive nào được liên kết. Hãy bấm <strong>Liên kết hoặc đổi Gmail kho</strong> ở trên để kết nối kho đầu tiên.
                    </p>
                  } @else {
                    <div class="vaults-grid">
                      @for (d of drives(); track d.vaultId) {
                        <div class="vault-item">
                          <div style="font-weight:700;color:var(--ui-ink);overflow-wrap:anywhere;">{{ d.ownerEmail }}</div>
                          <div style="font-size:13px;color:var(--ui-sub);margin:6px 0;">
                            Còn trống: <strong>{{ d.freeBytes == null ? 'chưa xác minh' : (d.freeBytes / 1073741824).toFixed(2) + ' GB' }}</strong>
                            · Đã dùng: {{ (d.storageQuotaUsageBytes / 1073741824).toFixed(2) }} GB
                            · Đang lưu: <strong>{{ d.assignedCompaniesCount }} MST</strong>
                          </div>
                        </div>
                      }
                    </div>
                  }
                </section>
              }
            </div>
          } @else if (homeShown()) {
            <!-- Đổi công ty thì tạo màn hình mới, để việc đang chạy nền không ghi nhầm sang công ty vừa chọn. -->
            @for (code of [mst()!]; track code) {
              <app-month-home
                [taxCode]="code"
                [canWrite]="canMst('DRIVE:WRITE') || canMst('DRIVE:MANAGE')"
                [canClassify]="canMst('DRIVE:WRITE') || canMst('DRIVE:MANAGE') || canMst('EINVOICE:SYNC') || canMst('ETAX:SYNC')"
                (openSection)="openSection($event.section, $event.target)" />
            }
          } @else if (mst()) {
            @for (code of [mst()]; track code) {
              <app-etax-workspace
                [taxCode]="code"
                [rights]="w.companies[code]"
                [hideTopTabs]="true"
                (sectionChange)="activeSection.set($event)" />
            }
          } @else {
            <article class="state-card">
              <h2 style="margin-top:0;">{{ w.orgName }}</h2>
              @if (w.role === 'OWNER') {
                <p>Tổ chức chưa gắn Mã số thuế doanh nghiệp nào, hoặc chưa cấp quyền xem nghiệp vụ.</p>
                <button type="button" class="top-btn" (click)="openIam()">Vào Quản trị tài khoản để gắn MST →</button>
              } @else if (hasDrive()) {
                <p>Tài khoản của bạn được phân công <strong>Quản lý Kho Google Drive</strong> (không xem chứng từ kế toán). Bấm <strong>Kho Google Drive</strong> ở thanh điều hướng bên trái để kiểm tra dung lượng kho.</p>
                <button type="button" class="active-toggle" (click)="openDrive(w.orgId)">Mở Kho Drive</button>
              } @else {
                <p>Chưa có mã số thuế nào được phân công cho tài khoản của bạn. Vui lòng liên hệ Chủ công ty hoặc Kế toán trưởng.</p>
              }
            </article>
          }
        </div>
      </div>
    }

    @if (w) {
      @if (uploadManager.tasks().length > 0) {
        <aside class="upl-dock" aria-live="polite" aria-label="Các việc đang chạy">
          @for (task of uploadManager.tasks(); track task.id) {
            <div
              class="upl-card"
              [class.ok]="task.status === 'SUCCESS'"
              [class.warn]="task.status === 'PARTIAL' || task.status === 'CANCELLED'"
              [class.err]="task.status === 'ERROR'">
              <div class="upl-row">
                <div class="upl-head-left">
                  <span class="upl-ico-box" aria-hidden="true">
                    @if (task.status === 'UPLOADING') {
                      <span class="upl-spin"></span>
                    } @else if (task.status === 'SUCCESS') {
                      <i class="fa-solid fa-circle-check"></i>
                    } @else if (task.status === 'ERROR') {
                      <i class="fa-solid fa-circle-exclamation"></i>
                    } @else {
                      <i class="fa-solid fa-triangle-exclamation"></i>
                    }
                  </span>
                  <span class="upl-title" [title]="task.label">{{ task.label }}</span>
                  @if (task.taxCode) {
                    <span class="upl-mst-pill">{{ task.taxCode }}</span>
                  }
                </div>
                @if (task.status !== 'UPLOADING') {
                  <button type="button" class="upl-close" aria-label="Đóng thông báo" (click)="uploadManager.dismissTask(task.id)">×</button>
                }
              </div>

              <div class="upl-bar">
                <div
                  class="upl-bar-fill"
                  [class.indet]="task.status === 'UPLOADING'"
                  [class.full]="task.status === 'SUCCESS'"
                  [class.err]="task.status === 'ERROR'"
                  [class.warn]="task.status === 'PARTIAL' || task.status === 'CANCELLED'"></div>
              </div>

              <div class="upl-foot">
                <div class="upl-foot-left">
                  @if (task.fileCount) { <span class="upl-count-pill">{{ task.fileCount }} {{ task.scope === 'STEP5' ? 'việc' : 'tệp' }}</span> }
                  <span class="upl-meta" [title]="task.message">
                    {{ task.message }}@if (task.status === 'UPLOADING' && task.runInBackground) { (chạy nền) }
                  </span>
                </div>
                <div class="upl-actions">
                  @if (task.detail) {
                    <button type="button" class="upl-btn-detail" (click)="inspectTaskDetail(task)">Chi tiết</button>
                  }
                  @if (task.status === 'UPLOADING' && task.cancellable !== false) {
                    <button type="button" class="upl-btn-stop" title="Hủy tác vụ" (click)="uploadManager.cancelTask(task.id)">Dừng</button>
                  }
                </div>
              </div>
            </div>
          }
        </aside>
      }

      @if (taskDetailModal(); as td) {
        <div class="nav-confirm-backdrop" role="dialog" aria-modal="true" aria-labelledby="taskDetailTitle" (click)="taskDetailModal.set(null)">
          <div class="nav-confirm-modal" (click)="$event.stopPropagation()">
            <div class="nav-confirm-head" id="taskDetailTitle">
              <i class="fa-solid fa-circle-info" aria-hidden="true"></i>
              <span>Chi tiết tác vụ: {{ td.label }}</span>
            </div>
            <div class="nav-confirm-body">
              <div style="font-size:13px;font-weight:600;color:var(--ui-ink);">{{ td.message }}</div>
              <pre style="margin:8px 0 0;padding:10px 12px;border-radius:8px;background:var(--ui-surface);border:1px solid var(--ui-border);font-size:13px;white-space:pre-wrap;max-height:260px;overflow:auto;color:var(--ui-body);">{{ td.detail }}</pre>
            </div>
            <div class="nav-confirm-foot">
              <button type="button" class="btn-primary-teal" (click)="taskDetailModal.set(null)">Đóng</button>
            </div>
          </div>
        </div>
      }

      @if (draftConfirmOpen()) {
        <div class="nav-confirm-backdrop" role="dialog" aria-modal="true" aria-labelledby="draftConfirmTitle">
          <div class="nav-confirm-modal">
            <div class="nav-confirm-head" id="draftConfirmTitle">
              <i class="fa-solid fa-triangle-exclamation" aria-hidden="true"></i>
              <span>Bạn đang nhập dở, chưa lưu</span>
            </div>
            <div class="nav-confirm-body">Rời màn này thì phần vừa gõ sẽ mất. Muốn giữ lại thì ở lại và bấm lưu trước.</div>
            <div class="nav-confirm-foot">
              <button type="button" class="btn-danger-soft" (click)="discardDraftAndNavigate()">Bỏ phần đang nhập</button>
              <button type="button" class="btn-primary-teal" (click)="stayOnCurrentTab()">Ở lại trang này</button>
            </div>
          </div>
        </div>
      }

      @if (navConfirmOpen()) {
        <div class="nav-confirm-backdrop" role="dialog" aria-modal="true" aria-labelledby="navConfirmTitle">
          <div class="nav-confirm-modal">
            <div class="nav-confirm-head" id="navConfirmTitle">
              <i class="fa-solid fa-triangle-exclamation" aria-hidden="true"></i>
              <span>{{ leavingApp() ? 'Việc đang chạy sẽ bị ngắt' : 'Còn việc đang chạy dở' }}</span>
            </div>
            <div class="nav-confirm-body">
              <div>
                {{ leavingApp()
                  ? 'Đăng xuất hoặc đổi tổ chức lúc này sẽ ngắt các việc sau:'
                  : 'Bạn muốn để các việc sau chạy nền rồi chuyển, hay hủy?' }}
              </div>
              <ul class="nav-confirm-list">
                @for (t of leaving(); track t.id) {
                  <li><strong>{{ t.label }}</strong>@if (t.taxCode) { (MST: {{ t.taxCode }}) }@if (!t.cancel) { : máy chủ chưa cho hủy, sẽ chạy tới khi xong }</li>
                }
              </ul>
              <div style="font-size:13px;color:var(--ui-primary);">
                {{ leavingApp() ? 'Chờ chạy xong rồi hãy rời đi để không phải làm lại.' : 'Chạy nền thì kết quả vẫn được giữ, web chỉ hỏi một lần cho mỗi việc. Hủy thì phần đã lưu trước đó vẫn còn.' }}
              </div>
            </div>
            <div class="nav-confirm-foot">
              <button type="button" class="btn-danger-soft" [disabled]="!canCancelLeaving()" (click)="cancelWorkAndNavigate()">{{ leavingApp() ? 'Hủy việc và rời đi' : 'Hủy việc và chuyển' }}</button>
              <button type="button" class="btn-subtle" (click)="stayOnCurrentTab()">Ở lại trang này</button>
              @if (!leavingApp()) {
                <button type="button" class="btn-primary-teal" (click)="runInBackgroundAndNavigate()">Chạy nền và chuyển</button>
              }
            </div>
          </div>
        </div>
      }

      <app-onboarding-tour
        [open]="tourOpen()"
        [home]="homeShown()"
        [canManageIam]="w.permissions.includes('IAM:MANAGE')"
        [canUseDrive]="hasDrive()"
        (closed)="onTourClosed($event)" />
      <app-assistant-widget
        [screen]="assistantScreen()"
        [sections]="assistantSections()"
        (openSection)="openFromAssistant($event)"
        (openFeedback)="openFeedback($event)"
        (openTour)="openTour()" />
      <app-feedback-modal
        [open]="feedbackOpen()"
        [draft]="feedbackDraft()"
        [activeTaxCode]="mst() || ''"
        (closed)="feedbackOpen.set(false)" />
    }
  `
})
export class WorkspaceComponent implements OnInit, OnDestroy {
  readonly access = inject(Access);
  readonly uploadManager = inject(DriveUploadManagerService);
  readonly taskDetailModal = signal<{ label: string; message: string; detail: string } | null>(null);

  private syncDockBodyClass(): void {
    if (typeof document === 'undefined') return;
    document.body.classList.toggle('has-upl-dock', this.uploadManager.tasks().length > 0);
  }

  inspectTaskDetail(task: { label: string; message: string; detail?: string }): void {
    this.taskDetailModal.set({
      label: task.label,
      message: task.message,
      detail: task.detail || task.message
    });
  }
  private readonly auth = inject(AuthService);
  private readonly iam = inject(IamAdminService);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly hostEl = inject(ElementRef<HTMLElement>);
  private readonly etaxView = viewChild(ETaxWorkspaceComponent);

  readonly mstMenuOpen = signal(false);
  /** Chỉ dùng ở màn hẹp: ngăn kéo điều hướng và menu nút phụ. */
  readonly navOpen = signal(false);
  readonly moreOpen = signal(false);
  readonly whatsNew = signal(false);
  readonly version = releases[0].version;

  emailInitials(email: string): string {
    const parts = (email || '').split('@')[0].split(/[._\-\d]+/).filter(Boolean);
    return ((parts.length > 1 ? parts[0][0] + parts[1][0] : parts[0]?.slice(0, 2)) || '?').toUpperCase();
  }

  onNavClick(ev: Event): void {
    if ((ev.target as HTMLElement).closest('.sb-item')) this.navOpen.set(false);
  }

  @HostListener('document:click', ['$event'])
  onDocumentClick(ev: MouseEvent): void {
    if (this.moreOpen() && !(ev.target as HTMLElement).closest?.('.hd-extra, .hd-more-btn')) this.moreOpen.set(false);
    if (!this.mstMenuOpen()) return;
    const target = ev.target as Node | null;
    const picker = this.hostEl.nativeElement.querySelector('.mst-picker');
    if (picker && target && !picker.contains(target)) {
      this.mstMenuOpen.set(false);
    }
  }

  @HostListener('document:keydown.escape')
  onEscapeKey(): void {
    this.navOpen.set(false);
    this.moreOpen.set(false);
    if (this.mstMenuOpen()) {
      this.mstMenuOpen.set(false);
    }
  }

  constructor() {
    effect(() => {
      // Keep pinnedMst in sync whenever active org changes (initial load, reload, or org switch).
      const orgId = this.access.current()?.orgId;
      if (orgId) {
        this.loadPinnedMstFromCache();
      }
    });
    effect(() => {
      const hasDock = this.uploadManager.tasks().length > 0;
      if (typeof document !== 'undefined') {
        document.body.classList.toggle('has-upl-dock', hasDock);
      }
    });
    // Màn hoặc công ty vừa đổi thì ghi thành một bước, để nút Back quay lại được.
    effect(() => {
      if (!this.access.current()) return;
      const screen = this.assistantScreen(), company = this.mst() ?? '';
      untracked(() => {
        if (this.urlRead) this.screens.open(screen, company);
        else this.openFromUrl();
      });
    });
    const stopMoves = this.screens.onMove(entry => this.moveTo(entry));
    inject(DestroyRef).onDestroy(stopMoves);
  }

  private readonly screens = inject(ScreenHistory);
  private readonly drafts = inject(TypedDrafts);
  private urlRead = false;
  readonly draftConfirmOpen = signal(false);

  /** Mở trang, F5 hoặc vào bằng liên kết: hiện đúng màn ghi trên địa chỉ. */
  private openFromUrl(): void {
    this.urlRead = true;
    const entry = this.screens.start();
    if (this.codes().includes(entry.company)) this.chosen.set(entry.company);
    if (this.outcome && !entry.screen && this.hasDrive()) this.showScreen('DRIVE', entry);
    else if (entry.screen) this.showScreen(entry.screen, entry);
  }

  /** Người dùng bấm Back hoặc Tiến trên trình duyệt. */
  private moveTo(entry: ScreenEntry): void {
    if (!this.access.current()) return;
    if (this.screens.isCurrent(entry)) {
      this.draftConfirmOpen.set(false);
      this.navConfirmOpen.set(false);
      this.pendingNavigation = null;
      return;
    }
    this.guardNavigation(() => {
      const sameCompany = !entry.company || entry.company === this.mst();
      this.screens.accept(entry);
      if (this.codes().includes(entry.company)) this.chosen.set(entry.company);
      if (sameCompany) this.screens.restore();
      this.showScreen(entry.screen || 'HOME', entry);
    });
  }

  private mayOpen(screen: string): boolean {
    const allowed = this.assistantSections();
    if (screen === 'SUPPLIERS') return allowed.includes('INVOICES');
    if (screen === 'HISTORY' || screen === 'OVERVIEW') return allowed.includes('SCHEDULES');
    return allowed.includes(screen);
  }

  private showScreen(screen: string, entry: ScreenEntry): void {
    const known = this.mayOpen(screen) ? screen : 'HOME';
    const inEtax = !this.homeShown() && !this.drive() && !this.iamOpen();
    this.iamOpen.set(known === 'IAM');
    if (known === 'IAM') {
      const tab = entry.values['tab'] as AdminTab;
      this.iamInitialTab.set(ADMIN_TABS.includes(tab) ? tab : this.outcome && !this.navigated ? 'drives' : 'dashboard');
    }
    this.navigated = true;
    if (known !== 'DRIVE') this.drive.set(false);
    else if (!this.drive()) void this.toggleDrive(this.access.current()!.orgId);
    if (known === 'IAM' || known === 'DRIVE') return;
    this.homeMode.set(known === 'HOME');
    if (known === 'HOME') return;
    this.activeSection.set(known);
    this.showEtaxSection(known, !inEtax);
  }
  private navigated = false;

  private showEtaxSection(section: string, justOpened: boolean): void {
    const go = () => this.etaxView()?.navigateFromSidebar(section as Parameters<ETaxWorkspaceComponent['navigateFromSidebar']>[0]);
    if (justOpened) window.setTimeout(go, 0);
    else go();
  }

  private readonly work = inject(RunningWorkService);
  readonly navConfirmOpen = signal(false);
  readonly leaving = signal<RunningWork[]>([]);
  readonly leavingApp = signal(false);
  readonly canCancelLeaving = computed(() => this.leaving().some(x => x.cancel));
  private pendingNavigation: (() => void) | null = null;
  private readonly onBeforeUnload = (ev: BeforeUnloadEvent): void => {
    if (this.drafts.any() || this.work.items().some(x => x.inBrowser)) {
      ev.preventDefault();
      ev.returnValue = '';
    }
  };

  readonly sidebarCollapsed = signal(this.readSidebarPref());
  readonly groupOpen = signal<{ monthly: boolean; ops: boolean; system: boolean }>({
    monthly: true,
    ops: true,
    system: true
  });
  readonly activeSection = signal<string>('INVOICES');

  toggleGroup(key: 'monthly' | 'ops' | 'system'): void {
    this.groupOpen.update(prev => ({ ...prev, [key]: !prev[key] }));
  }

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
  readonly pinnedMst = signal('');
  readonly codes = computed(() =>
    Object.entries(this.access.current()?.companies ?? {})
      .filter(([, p]) => p.some(x => ['EINVOICE:VIEW', 'ETAX:VIEW', 'GNT:VIEW'].includes(x)))
      .map(([key]) => key)
  );
  readonly mst = computed(() => {
    const list = this.codes();
    if (list.includes(this.chosen())) return this.chosen();
    if (list.includes(this.pinnedMst())) return this.pinnedMst();
    return list[0];
  });
  private readonly monthTargets = inject(MonthTargetStore);
  private readonly homeMode = signal(true);
  /** Màn hình chính: mở web là vào đây, các bước chi tiết mở từ thanh bên. */
  readonly homeShown = computed(() => this.homeMode() && !this.drive() && !this.iamOpen() && !!this.mst());
  readonly isCurrentMstPinned = computed(() => {
    const cur = this.mst();
    return Boolean(cur && cur === this.pinnedMst());
  });

  private pinnedMstStorageKey(): string {
    const email = (this.access.email || 'anon').trim().toLowerCase();
    const orgId = this.access.current()?.orgId || 'default';
    return `thl.pinned_mst.${email}.${orgId}`;
  }

  private loadPinnedMstFromCache(): void {
    try {
      const saved = (localStorage.getItem(this.pinnedMstStorageKey()) || '').trim();
      this.pinnedMst.set(saved);
    } catch {
      this.pinnedMst.set('');
    }
  }

  toggleMstMenu(): void {
    this.mstMenuOpen.update(v => !v);
  }

  selectMstFromMenu(code: string): void {
    this.mstMenuOpen.set(false);
    this.onTaxCodeChange(code);
  }

  onMenuPinClick(code: string, ev: MouseEvent): void {
    ev.stopPropagation();
    this.togglePinMst(code, code !== this.pinnedMst());
  }

  togglePinCurrentMst(pin: boolean): void {
    const cur = this.mst();
    if (!cur) return;
    this.togglePinMst(cur, pin);
  }

  togglePinMst(code: string, pin: boolean): void {
    if (!code) return;
    try {
      if (pin) {
        localStorage.setItem(this.pinnedMstStorageKey(), code);
        this.pinnedMst.set(code);
        this.uploadManager.pushToast('DRIVE', code, 'Ghim công ty mặc định', 'SUCCESS', `Đã ghim MST ${code} làm mặc định khi đăng nhập.`);
      } else {
        if (this.pinnedMst() === code) {
          localStorage.removeItem(this.pinnedMstStorageKey());
          this.pinnedMst.set('');
          this.uploadManager.pushToast('DRIVE', code, 'Ghim công ty mặc định', 'SUCCESS', `Đã bỏ ghim MST ${code}.`);
        }
      }
    } catch {}
  }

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
  readonly iamOpen = signal(false);
  readonly iamInitialTab = signal<AdminTab>('dashboard');
  readonly drives = signal<DriveVaultSummaryDto[]>([]);
  readonly message = signal('');
  readonly tourOpen = signal(false);
  readonly feedbackOpen = signal(false);
  readonly feedbackDraft = signal('');

  /** Hai màn hình có hướng dẫn riêng nên nhớ riêng. */
  private tourStorageKey(): string {
    const email = (this.access.email || 'anon').trim().toLowerCase();
    return `thl.tour.${this.homeShown() ? 'home.' : ''}hidden.${email}`;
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
    window.addEventListener('beforeunload', this.onBeforeUnload);
    this.loadPinnedMstFromCache();
    this.syncDockBodyClass();
    const w = this.access.current();
    if (w) this.openFromUrl();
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

  ngOnDestroy(): void {
    window.removeEventListener('beforeunload', this.onBeforeUnload);
  }

  /** Mọi lệnh chuyển màn hình phải đi qua đây để không ngắt việc đang chạy. `exit`: việc trong trình duyệt không chạy nền được nữa. */
  private guardNavigation(action: () => void, exit = false, dropDraft = false): void {
    if (!dropDraft && this.drafts.any()) {
      // Chỉ quên phần đang gõ khi thật sự rời màn, vì sau đây còn có thể hỏi về việc đang chạy.
      this.pendingNavigation = () => this.guardNavigation(() => {
        this.drafts.clear();
        action();
      }, exit, true);
      this.draftConfirmOpen.set(true);
      return;
    }
    const running = exit ? this.work.items().filter(x => x.inBrowser) : this.work.toAsk();
    if (running.length) {
      this.leaving.set(running);
      this.leavingApp.set(exit);
      this.pendingNavigation = action;
      this.navConfirmOpen.set(true);
      return;
    }
    action();
  }

  stayOnCurrentTab(): void {
    this.navConfirmOpen.set(false);
    this.draftConfirmOpen.set(false);
    this.pendingNavigation = null;
    this.screens.stay();
  }

  discardDraftAndNavigate(): void {
    const action = this.pendingNavigation;
    this.draftConfirmOpen.set(false);
    this.pendingNavigation = null;
    action?.();
  }

  runInBackgroundAndNavigate(): void {
    this.work.runInBackground(this.leaving());
    const action = this.pendingNavigation;
    this.navConfirmOpen.set(false);
    this.pendingNavigation = null;
    if (action) action();
  }

  cancelWorkAndNavigate(): void {
    this.work.cancel(this.leaving());
    const action = this.pendingNavigation;
    this.navConfirmOpen.set(false);
    this.pendingNavigation = null;
    if (action) action();
  }

  onTaxCodeChange(code: string): void {
    if (code === this.mst()) return;
    this.guardNavigation(() => {
      this.chosen.set(code);
      this.drive.set(false);
      this.iamOpen.set(false);
    });
  }

  change(): void {
    this.guardNavigation(() => {
      this.drive.set(false);
      this.iamOpen.set(false);
      this.drives.set([]);
      this.chosen.set('');
      this.access.select(null);
    }, true);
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

  private readSidebarPref(): boolean {
    try {
      return localStorage.getItem('thl.sidebar.collapsed') === '1';
    } catch {
      return false;
    }
  }

  openHome(): void {
    if (this.homeShown()) return;
    this.guardNavigation(() => {
      this.drive.set(false);
      this.iamOpen.set(false);
      this.homeMode.set(true);
    });
  }

  openTour(): void {
    this.tourOpen.set(true);
  }

  openFeedback(draft = ''): void {
    this.feedbackDraft.set(draft);
    this.feedbackOpen.set(true);
  }

  /** Màn hình đang mở, để trợ lý hiểu "màn này". */
  readonly assistantScreen = computed(() =>
    this.iamOpen() ? 'IAM' : this.drive() ? 'DRIVE' : this.homeShown() ? 'HOME' : this.activeSection() as string);

  /** Chỉ đưa nút mở những màn hình tài khoản này vào được. */
  readonly assistantSections = computed(() => {
    const invoices = this.canMst('EINVOICE:VIEW');
    const files = invoices || ['DRIVE:READ', 'DRIVE:WRITE', 'DRIVE:MANAGE'].some(p => this.canMst(p));
    return [
      ...(this.mst() ? ['HOME'] : []),
      ...(invoices ? ['INVOICES'] : []),
      ...(this.canMst('ETAX:VIEW') || this.canMst('GNT:VIEW') ? ['TAX'] : []),
      ...(files ? ['BANK', 'STEP3', 'STEP4', 'STEP5', 'MASTER_A'] : []),
      ...(this.canCombinedMst() ? ['SCHEDULES'] : []),
      ...(this.hasDrive() ? ['DRIVE'] : []),
      ...(this.access.current()?.permissions.includes('IAM:MANAGE') ? ['IAM'] : [])
    ];
  });

  openFromAssistant(section: string): void {
    if (section === 'HOME') this.openHome();
    else if (section === 'DRIVE') void this.openDrive(this.access.current()!.orgId);
    else if (section === 'IAM') this.openIam();
    else this.openFromHome(section);
  }

  openFromHome(section: string): void {
    this.openSection(section as Parameters<WorkspaceComponent['openSection']>[0]);
  }

  toggleSidebar(): void {
    if (window.matchMedia('(max-width: 900px)').matches) {
      this.navOpen.update(open => !open);
      return;
    }
    const next = !this.sidebarCollapsed();
    this.sidebarCollapsed.set(next);
    try {
      localStorage.setItem('thl.sidebar.collapsed', next ? '1' : '0');
    } catch {}
  }

  canMst(permission: string): boolean {
    const code = this.mst();
    if (!code) return false;
    const assigned = this.access.current()?.companies[code] ?? [];
    return assigned.includes(permission);
  }

  canCombinedMst(): boolean {
    return this.canMst('EINVOICE:VIEW') && this.canMst('ETAX:VIEW') && this.canMst('GNT:VIEW');
  }

  openSection(target: 'INVOICES' | 'TAX' | 'BANK' | 'STEP3' | 'STEP4' | 'STEP5' | 'MASTER_A' | 'SCHEDULES' | 'OVERVIEW', month?: MonthTarget): void {
    if (!this.homeShown() && !this.drive() && !this.iamOpen() && this.activeSection() === target) return;
    this.guardNavigation(() => {
      const wasOther = this.homeShown() || this.drive() || this.iamOpen();
      this.monthTargets.set(this.mst()!, month ?? null);
      this.homeMode.set(false);
      this.drive.set(false);
      this.iamOpen.set(false);
      this.activeSection.set(target);
      this.showEtaxSection(target, wasOther);
    });
  }

  openIam(tab: AdminTab = 'dashboard'): void {
    if (this.iamOpen() && this.iamInitialTab() === tab) return;
    this.guardNavigation(() => {
      this.drive.set(false);
      this.iamInitialTab.set(tab);
      this.iamOpen.set(true);
    });
  }

  async openDrive(id: string): Promise<void> {
    if (this.drive()) return;
    this.guardNavigation(() => {
      this.iamOpen.set(false);
      void this.toggleDrive(id);
    });
  }

  goHome(): void {
    const w = this.access.current();
    if (!w) {
      void this.router.navigateByUrl('/');
      return;
    }
    this.guardNavigation(() => {
      this.drive.set(false);
      this.iamOpen.set(false);
      this.homeMode.set(true);
      document.querySelector('.ws-main')?.scrollTo({ top: 0, behavior: 'smooth' });
    });
  }

  logout(): void {
    this.guardNavigation(() => {
      void this.auth.logout().then(() => {
        this.access.select(null);
        location.assign('/login');
      });
    }, true);
  }
}
