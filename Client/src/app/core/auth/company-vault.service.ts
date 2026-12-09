import { HttpClient } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { environment } from '../../../environments/environment';

export interface CompanyVaultStatus {
  companyTaxCode: string;
  companyName?: string;
  ownerGoogleSub?: string;
  ownerEmail?: string;
  driveRootFolderId?: string;
  storageQuotaLimitBytes?: number | null;
  storageQuotaUsageBytes?: number;
  freeBytes?: number | null;
  quotaStatus?: 'SUFFICIENT_10GB' | 'INSUFFICIENT_UNDER_10GB' | 'SHARED_OR_UNLIMITED_UNVERIFIED';
  maxSeats?: number;
  approvedSeats?: number;
  isConnected: boolean;
  updatedAtUtc?: string;
}

export interface CompanyMember {
  memberId: string;
  companyTaxCode: string;
  googleSub: string;
  email: string;
  displayName: string;
  role: 'OWNER' | 'ADMIN' | 'ACCOUNTANT' | 'VIEWER';
  status: 'PENDING' | 'APPROVED' | 'REVOKED';
  approvedBySub?: string | null;
  requestedAtUtc: string;
  reviewedAtUtc?: string | null;
}

export interface VaultAuditLog {
  logId: string;
  companyTaxCode: string;
  actorSub: string;
  action: string;
  targetSub: string;
  detail: string;
  createdAtUtc: string;
}

@Injectable({ providedIn: 'root' })
export class CompanyVaultService {
  private readonly http = inject(HttpClient);

  readonly vaultStatus = signal<CompanyVaultStatus | null>(null);
  readonly members = signal<CompanyMember[]>([]);
  readonly auditLogs = signal<VaultAuditLog[]>([]);
  readonly loading = signal<boolean>(false);

  private base(taxCode: string): string {
    return `${environment.apiUrl}/identity/companies/${encodeURIComponent(taxCode)}`;
  }

  async loadVault(taxCode: string): Promise<void> {
    this.loading.set(true);
    try {
      const status = await firstValueFrom(
        this.http.get<CompanyVaultStatus>(`${this.base(taxCode)}/vault`)
      );
      this.vaultStatus.set(status);
      if (status.isConnected) {
        await Promise.all([this.loadMembers(taxCode), this.loadAuditLogs(taxCode)]);
      } else {
        this.members.set([]);
        this.auditLogs.set([]);
      }
    } finally {
      this.loading.set(false);
    }
  }

  async loadMembers(taxCode: string): Promise<void> {
    const list = await firstValueFrom(
      this.http.get<CompanyMember[]>(`${this.base(taxCode)}/members`)
    );
    this.members.set(list);
  }

  async loadAuditLogs(taxCode: string): Promise<void> {
    const logs = await firstValueFrom(
      this.http.get<VaultAuditLog[]>(`${this.base(taxCode)}/audit-logs`)
    );
    this.auditLogs.set(logs);
  }

  async approveMember(
    taxCode: string,
    memberId: string,
    actorGoogleSub: string,
    role: 'ADMIN' | 'ACCOUNTANT' | 'VIEWER'
  ): Promise<CompanyMember> {
    const updated = await firstValueFrom(
      this.http.post<CompanyMember>(`${this.base(taxCode)}/members/${encodeURIComponent(memberId)}/approve`, {
        actorGoogleSub,
        role
      })
    );
    await Promise.all([this.loadVault(taxCode)]);
    return updated;
  }

  async revokeMember(taxCode: string, memberId: string, actorGoogleSub: string): Promise<CompanyMember> {
    const updated = await firstValueFrom(
      this.http.post<CompanyMember>(`${this.base(taxCode)}/members/${encodeURIComponent(memberId)}/revoke`, {
        actorGoogleSub
      })
    );
    await Promise.all([this.loadVault(taxCode)]);
    return updated;
  }
}
