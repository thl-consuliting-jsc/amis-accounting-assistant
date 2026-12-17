// Planned web storage boundary; OAuth, Drive and PGlite adapters are not wired yet.
export type CompanyVaultMemberStatus = 'PENDING' | 'APPROVED' | 'REVOKED';
export type CompanyVaultRole = 'OWNER' | 'ADMINISTRATOR' | 'ACCOUNTANT' | 'VIEWER';
export type CompanyVaultAction = 'READ' | 'UPLOAD' | 'MANAGE_MEMBERS' | 'MANAGE_STORAGE';

export interface CompanyVaultMember {
  companyId: string;
  googleSubject: string;
  role: CompanyVaultRole;
  status: CompanyVaultMemberStatus;
  approvedAt?: string;
  approvedByGoogleSubject?: string;
}

export interface CompanyVaultStorage {
  companyId: string;
  ownerGoogleSubject: string;
  driveFolderId: string;
  connectedAt: string;
}

export interface CompanyVaultPackageManifest {
  companyId: string;
  packageId: string;
  driveFileId: string;
  sha256: string;
  sizeBytes: number;
  schemaVersion: number;
  createdAt: string;
}
