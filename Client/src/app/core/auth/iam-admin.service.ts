import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../api-base-url';

export interface OrganizationDto {
  orgId: string;
  orgCode: string;
  orgName: string;
  orgType: 'ACCOUNTING_FIRM' | 'ENTERPRISE';
  maxSeats: number;
  isActive: boolean;
  createdAtUtc: string;
}

export interface PermissionOverrideDto {
  permissionCode: string;
  effect: 'ALLOW' | 'DENY';
  companyTaxCode?: string | null;
  expiresAtUtc?: string | null;
}

export interface MemberCompanyAccessDto {
  companyTaxCode: string;
  effect: 'ALLOW' | 'DENY';
  expiresAtUtc?: string | null;
}

export interface OrgMemberDto {
  memberId: string;
  orgId: string;
  googleSub: string;
  email: string;
  displayName: string;
  primaryRoleCode: string;
  status: 'PENDING' | 'ACTIVE' | 'REVOKED';
  permissionVersion: number;
  expiresAtUtc?: string | null;
  approvedBySub?: string | null;
  requestedAtUtc: string;
  reviewedAtUtc?: string | null;
  teamIds: string[];
  teamNames: string[];
  managedVaultIds: string[];
  permissionOverrides: PermissionOverrideDto[];
  companyOverrides: MemberCompanyAccessDto[];
}

export interface TeamSummaryDto {
  teamId: string;
  orgId: string;
  teamName: string;
  leadMemberId?: string | null;
  defaultRoleCode: string;
  memberCount: number;
  companyCount: number;
}

export interface DriveVaultSummaryDto {
  vaultId: string;
  orgId: string;
  driveAccountId: string;
  vaultName: string;
  ownerEmail: string;
  driveRootFolderId: string;
  storageQuotaLimitBytes?: number | null;
  storageQuotaUsageBytes: number;
  freeBytes?: number | null;
  quotaStatus: string;
  assignedCompaniesCount: number;
  managerEmails: string[];
  updatedAtUtc: string;
}

export interface CompanyPeriodLockDto {
  lockId: string;
  orgId: string;
  companyTaxCode: string;
  lockBeforeDate: string;
  reason?: string | null;
  lockedBySub: string;
  lockedAtUtc: string;
}

export interface IdentityAuditLogDto {
  logId: string;
  sourceTable: string;
  companyTaxCode?: string | null;
  actorSub: string;
  action: string;
  targetSub?: string | null;
  detail?: string | null;
  createdAtUtc: string;
}

export interface IamDashboardDto {
  organization: OrganizationDto;
  activeMembersCount: number;
  pendingMembersCount: number;
  companiesCount: number;
  driveVaultsCount: number;
  driveVaults: DriveVaultSummaryDto[];
  pendingMembers: OrgMemberDto[];
}

export interface OrgCompanySummaryDto {
  companyId: string;
  orgId: string;
  taxCode: string;
  companyName: string;
  linkedVaultId?: string | null;
  linkedVaultName?: string | null;
  linkedOwnerEmail?: string | null;
  quotaStatus?: string | null;
  freeBytes?: number | null;
  documentCount: number;
  totalDocumentBytes: number;
  teamNames: string[];
}

export interface AvailableEtaxCompanyDto {
  taxCode: string;
  companyName: string;
  alreadyInThisOrg: boolean;
}

export interface OrgCompaniesCatalogDto {
  registered: OrgCompanySummaryDto[];
  availableFromEtax: AvailableEtaxCompanyDto[];
}

export interface TeamDetailDto {
  teamId: string;
  orgId: string;
  teamName: string;
  leadMemberId?: string | null;
  defaultRoleCode: string;
  memberIds: string[];
  companyTaxCodes: string[];
}

export interface CompanyDriveStatusDto {
  taxCode: string;
  isLinked: boolean;
  vaultId?: string | null;
  vaultName?: string | null;
  ownerEmail?: string | null;
  limitBytes?: number | null;
  usageBytes: number;
  freeBytes?: number | null;
  quotaStatus?: string | null;
  documentCount: number;
  totalDocumentBytes: number;
  updatedAtUtc?: string | null;
  needsRelink?: boolean;
  refreshWarning?: string | null;
}

@Injectable({ providedIn: 'root' })
export class IamAdminService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = `${apiBaseUrl()}/identity/iam`;

  getOrganizations(): Promise<OrganizationDto[]> {
    return firstValueFrom(
      this.http.get<OrganizationDto[]>(`${this.baseUrl}/organizations`, { withCredentials: true })
    );
  }

  getDashboard(orgId: string): Promise<IamDashboardDto> {
    return firstValueFrom(
      this.http.get<IamDashboardDto>(`${this.baseUrl}/orgs/${orgId}/dashboard`, { withCredentials: true })
    );
  }

  getMembers(orgId: string, status?: string): Promise<OrgMemberDto[]> {
    const params: Record<string, string> = {};
    if (status) params['status'] = status;
    return firstValueFrom(
      this.http.get<OrgMemberDto[]>(`${this.baseUrl}/orgs/${orgId}/members`, {
        params,
        withCredentials: true
      })
    );
  }

  inviteMember(
    orgId: string,
    payload: { email: string; displayName: string; primaryRoleCode: string; teamId?: string | null; expiresAtUtc?: string | null }
  ): Promise<OrgMemberDto> {
    return firstValueFrom(
      this.http.post<OrgMemberDto>(`${this.baseUrl}/orgs/${orgId}/members/invite`, payload, { withCredentials: true })
    );
  }

  updateMemberPermissions(
    orgId: string,
    memberId: string,
    payload: {
      primaryRoleCode: string;
      status: string;
      expectedVersion?: number;
      teamIds?: string[];
      managedVaultIds?: string[];
      permissionOverrides?: PermissionOverrideDto[];
      companyOverrides?: MemberCompanyAccessDto[];
      expiresAtUtc?: string | null;
    }
  ): Promise<OrgMemberDto> {
    return firstValueFrom(
      this.http.put<OrgMemberDto>(`${this.baseUrl}/orgs/${orgId}/members/${memberId}/permissions`, payload, {
        withCredentials: true
      })
    );
  }

  offboardMember(orgId: string, memberId: string, handoverToMemberId: string, reason?: string): Promise<{ success: boolean }> {
    return firstValueFrom(
      this.http.post<{ success: boolean }>(
        `${this.baseUrl}/orgs/${orgId}/members/${memberId}/offboard`,
        { handoverToMemberId, reason },
        { withCredentials: true }
      )
    );
  }

  getTeams(orgId: string): Promise<TeamSummaryDto[]> {
    return firstValueFrom(
      this.http.get<TeamSummaryDto[]>(`${this.baseUrl}/orgs/${orgId}/teams`, { withCredentials: true })
    );
  }

  createTeam(orgId: string, teamName: string, defaultRoleCode = 'ACCOUNTANT'): Promise<TeamSummaryDto> {
    return firstValueFrom(
      this.http.post<TeamSummaryDto>(
        `${this.baseUrl}/orgs/${orgId}/teams`,
        { teamName, defaultRoleCode },
        { withCredentials: true }
      )
    );
  }

  getDrives(orgId: string): Promise<DriveVaultSummaryDto[]> {
    return firstValueFrom(
      this.http.get<DriveVaultSummaryDto[]>(`${this.baseUrl}/orgs/${orgId}/drives`, { withCredentials: true })
    );
  }

  getCompaniesCatalog(orgId: string): Promise<OrgCompaniesCatalogDto> {
    return firstValueFrom(
      this.http.get<OrgCompaniesCatalogDto>(`${this.baseUrl}/orgs/${orgId}/companies`, { withCredentials: true })
    );
  }

  registerCompany(orgId: string, taxCode: string, companyName?: string): Promise<void> {
    const params: Record<string, string> = {};
    if (companyName?.trim()) params['companyName'] = companyName.trim();
    return firstValueFrom(
      this.http.post<void>(`${this.baseUrl}/orgs/${orgId}/companies/${encodeURIComponent(taxCode)}`, {}, {
        params,
        withCredentials: true
      })
    );
  }

  assignCompanyVault(orgId: string, taxCode: string, vaultId: string): Promise<{ success: boolean }> {
    return firstValueFrom(
      this.http.post<{ success: boolean }>(
        `${this.baseUrl}/orgs/${orgId}/companies/${encodeURIComponent(taxCode)}/vault`,
        { vaultId },
        { withCredentials: true }
      )
    );
  }

  getTeamDetail(orgId: string, teamId: string): Promise<TeamDetailDto> {
    return firstValueFrom(
      this.http.get<TeamDetailDto>(`${this.baseUrl}/orgs/${orgId}/teams/${teamId}`, { withCredentials: true })
    );
  }

  updateTeam(
    orgId: string,
    teamId: string,
    payload: { teamName?: string; defaultRoleCode?: string; memberIds?: string[]; companyTaxCodes?: string[] }
  ): Promise<TeamDetailDto> {
    return firstValueFrom(
      this.http.put<TeamDetailDto>(`${this.baseUrl}/orgs/${orgId}/teams/${teamId}`, payload, {
        withCredentials: true
      })
    );
  }

  getPeriodLocks(orgId: string): Promise<CompanyPeriodLockDto[]> {
    return firstValueFrom(
      this.http.get<CompanyPeriodLockDto[]>(`${this.baseUrl}/orgs/${orgId}/period-locks`, { withCredentials: true })
    );
  }

  setPeriodLock(orgId: string, companyTaxCode: string, lockBeforeDate: string, reason?: string): Promise<{ success: boolean }> {
    return firstValueFrom(
      this.http.post<{ success: boolean }>(
        `${this.baseUrl}/orgs/${orgId}/period-locks`,
        { companyTaxCode, lockBeforeDate, reason },
        { withCredentials: true }
      )
    );
  }

  getAuditLogs(orgId: string, source?: string): Promise<IdentityAuditLogDto[]> {
    const params: Record<string, string> = {};
    if (source) params['source'] = source;
    return firstValueFrom(
      this.http.get<IdentityAuditLogDto[]>(`${this.baseUrl}/orgs/${orgId}/audit-logs`, {
        params,
        withCredentials: true
      })
    );
  }

  deleteMember(orgId: string, memberId: string): Promise<{ success: boolean }> {
    return firstValueFrom(
      this.http.delete<{ success: boolean }>(`${this.baseUrl}/orgs/${orgId}/members/${memberId}`, {
        withCredentials: true
      })
    );
  }

  deleteCompany(orgId: string, taxCode: string): Promise<{ success: boolean }> {
    return firstValueFrom(
      this.http.delete<{ success: boolean }>(
        `${this.baseUrl}/orgs/${orgId}/companies/${encodeURIComponent(taxCode)}`,
        { withCredentials: true }
      )
    );
  }

  deleteDriveVault(orgId: string, vaultId: string): Promise<{ success: boolean }> {
    return firstValueFrom(
      this.http.delete<{ success: boolean }>(`${this.baseUrl}/orgs/${orgId}/drives/${vaultId}`, {
        withCredentials: true
      })
    );
  }
}
