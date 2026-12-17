import { Routes } from "@angular/router";
import { WorkspaceComponent } from './features/auth/workspace.component';
import { workspaceGuard } from './core/auth/workspace';

export const routes: Routes = [
  { path: '', component: WorkspaceComponent, canActivate:[workspaceGuard] },
  {
    path: 'login',
    loadComponent: () =>
      import('./features/auth/login/login.component').then((m) => m.LoginComponent),
    title: 'Đăng nhập — Trợ lý kế toán THL'
  },
  {
    path: 'admin/iam', canActivate:[workspaceGuard],
    loadComponent: () =>
      import('./features/auth/iam-admin/iam-admin.component').then((m) => m.IamAdminComponent),
    title: 'Quản trị phân quyền & Kho Drive — Trợ lý kế toán THL'
  },
  { path: 'etax', component: WorkspaceComponent, canActivate:[workspaceGuard] },
  { path: 'fdi-einvoice', redirectTo: 'etax', pathMatch: 'full' },
  { path: '**', redirectTo: '' }
];
