import { HttpClient } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../api-base-url';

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

export type DriveVaultCategory =
  | '01_DuLieuRaw'
  | '02_ChungTuGoc_ETax'
  | '03_FileTongHop'
  | '04_GoiDongBo_PGlite';

export interface DriveVaultFile {
  fileId: string;
  name: string;
  mimeType: string;
  sizeBytes: number;
  folderCategory: DriveVaultCategory;
  modifiedTimeUtc?: string | null;
  webViewLink?: string | null;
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
  readonly driveFiles = signal<DriveVaultFile[]>([]);
  readonly driveCategory = signal<DriveVaultCategory>('01_DuLieuRaw');
  readonly driveLoading = signal<boolean>(false);
  readonly driveError = signal<string | null>(null);
  readonly loading = signal<boolean>(false);

  private base(taxCode: string): string {
    return `${apiBaseUrl()}/identity/companies/${encodeURIComponent(taxCode)}`;
  }

  async loadVault(taxCode: string): Promise<void> {
    this.loading.set(true);
    try {
      const status = await firstValueFrom(
        this.http.get<CompanyVaultStatus>(`${this.base(taxCode)}/vault`)
      );
      this.vaultStatus.set(status);
      if (status.isConnected) {
        await Promise.all([
          this.loadMembers(taxCode),
          this.loadAuditLogs(taxCode),
          this.loadDriveFiles(taxCode, this.driveCategory())
        ]);
      } else {
        this.members.set([]);
        this.auditLogs.set([]);
        this.driveFiles.set([]);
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

  async loadDriveFiles(taxCode: string, category: DriveVaultCategory): Promise<void> {
    this.driveCategory.set(category);
    this.driveLoading.set(true);
    this.driveError.set(null);
    try {
      const files = await firstValueFrom(
        this.http.get<DriveVaultFile[]>(`${this.base(taxCode)}/drive/files`, {
          params: { category }
        })
      );
      this.driveFiles.set(files);
    } catch (err: unknown) {
      this.driveFiles.set([]);
      const msg = (err as { error?: { message?: string }; message?: string })?.error?.message
        || (err as { message?: string })?.message
        || 'Không đọc được danh sách tệp từ Google Drive.';
      this.driveError.set(msg);
    } finally {
      this.driveLoading.set(false);
    }
  }

  async uploadDriveFile(taxCode: string, category: DriveVaultCategory, file: File | Blob, fileName?: string): Promise<DriveVaultFile> {
    this.driveLoading.set(true);
    this.driveError.set(null);
    try {
      const form = new FormData();
      const resolvedName = fileName || (file instanceof File ? file.name : `upload_${Date.now()}.bin`);
      form.append('file', file, resolvedName);
      const res = await firstValueFrom(
        this.http.post<{ companyTaxCode: string; file: DriveVaultFile }>(
          `${this.base(taxCode)}/drive/files`,
          form,
          { params: { category } }
        )
      );
      await this.loadDriveFiles(taxCode, category);
      return res.file;
    } catch (err: unknown) {
      const msg = (err as { error?: { message?: string }; message?: string })?.error?.message
        || (err as { message?: string })?.message
        || 'Tải tệp lên Google Drive thất bại.';
      this.driveError.set(msg);
      throw err;
    } finally {
      this.driveLoading.set(false);
    }
  }

  downloadDriveFileBlob(taxCode: string, fileId: string) {
    return this.http.get(`${this.base(taxCode)}/drive/files/${encodeURIComponent(fileId)}/download`, {
      responseType: 'blob'
    });
  }
}
