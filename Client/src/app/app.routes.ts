import { inject } from '@angular/core';
import { RedirectFunction, Router, Routes } from "@angular/router";
import { WorkspaceComponent } from './features/auth/workspace.component';
import { workspaceGuard } from './core/auth/workspace';

// Mọi màn hình chung một đường dẫn, phân biệt bằng ?man=. Đường dẫn cũ vẫn mở được.
const toScreen = (man?: string): RedirectFunction => ({ queryParams }) =>
  inject(Router).createUrlTree(['/'], { queryParams: { ...(man ? { man } : {}), ...queryParams } });

export const routes: Routes = [
  { path: '', component: WorkspaceComponent, canActivate:[workspaceGuard] },
  {
    path: 'login',
    loadComponent: () =>
      import('./features/auth/login/login.component').then((m) => m.LoginComponent),
    title: 'Đăng nhập — Trợ lý kế toán THL'
  },
  { path: 'admin/iam', redirectTo: toScreen('quan-tri'), pathMatch: 'full' },
  { path: 'etax', redirectTo: toScreen(), pathMatch: 'full' },
  { path: 'fdi-einvoice', redirectTo: toScreen(), pathMatch: 'full' },
  { path: '**', redirectTo: '' }
];
