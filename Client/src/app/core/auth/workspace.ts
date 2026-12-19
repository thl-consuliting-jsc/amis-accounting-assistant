import { Injectable, inject, signal } from '@angular/core';
import { HttpClient, HttpInterceptorFn } from '@angular/common/http';
import { CanActivateFn, Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../api-base-url';

export interface Workspace {
  orgId: string;
  orgName: string;
  role: string;
  permissions: string[];
  companies: Record<string,string[]>;
}

export interface PendingOrgRequest {
  orgId: string;
  orgName: string;
  status: string;
  requestedAtUtc: string;
}

export interface JoinableOrganization {
  orgId: string;
  orgCode: string;
  orgName: string;
  orgType: string;
}

export const workspaceInterceptor: HttpInterceptorFn = (request,next) => {
  if (!request.url.startsWith(apiBaseUrl() + '/') && !request.url.startsWith(location.origin + '/api/') && !request.url.startsWith('/api/')) return next(request);
  const org = sessionStorage.getItem('thl.org');
  return next(request.clone({withCredentials:true, setHeaders:org ? {'X-Organization-Id':org} : {}}));
};

@Injectable({providedIn:'root'})
export class Access {
  readonly current = signal<Workspace|null>(null);
  readonly list = signal<Workspace[]>([]);
  readonly pendingOrganizations = signal<PendingOrgRequest[]>([]);
  readonly availableOrganizations = signal<JoinableOrganization[]>([]);
  email = '';
  unavailable = false;
  select(w: Workspace|null) {
    if (w) sessionStorage.setItem('thl.org',w.orgId);
    else sessionStorage.removeItem('thl.org');
    this.current.set(w);
  }
}

export const workspaceGuard: CanActivateFn = async route => {
  const access = inject(Access), router = inject(Router), http = inject(HttpClient);
  access.unavailable = false;
  try {
    const data = await firstValueFrom(http.get<{
      email: string;
      workspaces: Workspace[];
      pendingOrganizations?: PendingOrgRequest[];
      availableOrganizations?: JoinableOrganization[];
    }>(apiBaseUrl()+'/identity/workspaces'));
    access.email = data.email;
    access.list.set(data.workspaces);
    access.pendingOrganizations.set(data.pendingOrganizations ?? []);
    access.availableOrganizations.set(data.availableOrganizations ?? []);
    access.select(data.workspaces.find(w=>w.orgId===sessionStorage.getItem('thl.org')) ??
      (data.workspaces.length===1 ? data.workspaces[0] : null));
  } catch (error:any) {
    access.select(null);
    access.list.set([]);
    access.pendingOrganizations.set([]);
    access.availableOrganizations.set([]);
    access.email = '';
    if (error.status===401) return router.parseUrl('/login');
    access.unavailable = true;
  }
  return route.routeConfig?.path !== 'admin/iam' || access.current()?.permissions.includes('IAM:MANAGE')
    ? true : router.parseUrl('/');
};
