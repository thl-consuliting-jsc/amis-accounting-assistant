import { HttpClient } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import * as signalR from '@microsoft/signalr';
import { firstValueFrom } from 'rxjs';
import { apiBaseUrl } from '../api-base-url';

export interface ModuleSummaryDto {
  moduleId: string;
  displayName: string;
  version: string;
  requiredClientSchemaVersion: number;
  capabilities: string[];
}

export interface SystemManifestDto {
  appVersion: string;
  dbSchemaVersion: number;
  ruleVersion: number;
  serverTimeUtc: string;
  modules: ModuleSummaryDto[];
  masterDatabase?: string;
}

export interface ClientSqlMigration {
  version: number;
  moduleId: string;
  name: string;
  postgresSql: string;
  description?: string | null;
  origin?: string;
}

const STORAGE_SCHEMA_KEY = 'thl_local_schema_version';
const STORAGE_RULE_KEY = 'thl_local_rule_version';
const STORAGE_MIGRATION_CACHE_KEY = 'thl_cached_server_migrations_v1';

type SchemaCatalogListener = (migrations: ClientSqlMigration[], serverVersion: number) => void;

@Injectable({ providedIn: 'root' })
export class ArchitectureSyncService {
  private readonly http = inject(HttpClient);
  private hubConnection?: signalR.HubConnection;
  private initialized = false;
  private inFlightFetch: Promise<ClientSqlMigration[]> | null = null;
  private lastFailedFetchAt = 0;
  private readonly listeners = new Set<SchemaCatalogListener>();

  readonly currentManifest = signal<SystemManifestDto | null>(null);
  readonly serverSchemaVersion = signal<number>(Number(localStorage.getItem(STORAGE_SCHEMA_KEY) || '0'));
  readonly localSchemaVersion = signal<number>(Number(localStorage.getItem(STORAGE_SCHEMA_KEY) || '0'));
  readonly localRuleVersion = signal<number>(Number(localStorage.getItem(STORAGE_RULE_KEY) || '0'));
  readonly updatePendingReload = signal<boolean>(false);
  readonly catalogMigrations = signal<ClientSqlMigration[]>(this.loadCachedMigrations());
  readonly pendingMigrations = this.catalogMigrations;

  private initialAppVersion: string | null = null;

  registerUpgradeListener(listener: SchemaCatalogListener): () => void {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  async start(): Promise<void> {
    if (this.initialized) return;
    this.initialized = true;

    try {
      const manifest = await firstValueFrom(
        this.http.get<SystemManifestDto>(`${apiBaseUrl()}/system/architecture/manifest`)
      );
      await this.applyServerManifest(manifest);
    } catch {
      // Ngoại tuyến hoặc chưa đăng nhập phiên đầu: interceptor X-Schema-Version sẽ tự bắt kịp ở API kế tiếp.
    }

    this.connectSignalR();
  }

  observeResponseHeaders(appVersion: string | null, schemaVersionRaw: string | null, ruleVersionRaw: string | null): void {
    const schemaVersion = schemaVersionRaw ? Number(schemaVersionRaw) : 0;
    const ruleVersion = ruleVersionRaw ? Number(ruleVersionRaw) : 0;

    if (appVersion && this.initialAppVersion && appVersion !== this.initialAppVersion) {
      this.updatePendingReload.set(true);
    }

    if (schemaVersion > 0) {
      this.notifyObservedServerSchemaVersion(schemaVersion);
    }

    if (ruleVersion > this.localRuleVersion()) {
      localStorage.setItem(STORAGE_RULE_KEY, String(ruleVersion));
      this.localRuleVersion.set(ruleVersion);
    }
  }

  notifyObservedServerSchemaVersion(schemaVersion: number): void {
    if (!schemaVersion || Number.isNaN(schemaVersion)) return;
    if (schemaVersion > this.serverSchemaVersion()) {
      this.serverSchemaVersion.set(schemaVersion);
    }
    const maxCached = this.highestCachedVersion();
    if (schemaVersion > maxCached) {
      void this.ensureMigrationsUpTo(schemaVersion);
    }
  }

  async ensureMigrationsUpTo(targetVersion?: number): Promise<ClientSqlMigration[]> {
    const maxCached = this.highestCachedVersion();
    const desired = Math.max(targetVersion ?? 0, this.serverSchemaVersion());
    if (maxCached > 0 && desired > 0 && maxCached >= desired) {
      return this.catalogMigrations();
    }

    if (this.inFlightFetch) {
      return this.inFlightFetch;
    }

    if (Date.now() - this.lastFailedFetchAt < 30_000) {
      return this.catalogMigrations();
    }

    const fromVersion = maxCached > 0 ? maxCached : 0;
    this.inFlightFetch = this.pullMigrationsFromServer(fromVersion, desired).finally(() => {
      this.inFlightFetch = null;
    });
    return this.inFlightFetch;
  }

  private async applyServerManifest(manifest: SystemManifestDto): Promise<void> {
    if (!this.initialAppVersion) {
      this.initialAppVersion = manifest.appVersion;
    } else if (manifest.appVersion !== this.initialAppVersion) {
      this.updatePendingReload.set(true);
    }

    this.currentManifest.set(manifest);
    if (manifest.dbSchemaVersion > this.serverSchemaVersion()) {
      this.serverSchemaVersion.set(manifest.dbSchemaVersion);
    }

    if (manifest.dbSchemaVersion > this.highestCachedVersion() || this.catalogMigrations().length === 0) {
      await this.ensureMigrationsUpTo(manifest.dbSchemaVersion);
    } else {
      this.notifyListeners();
    }

    if (manifest.ruleVersion > this.localRuleVersion()) {
      localStorage.setItem(STORAGE_RULE_KEY, String(manifest.ruleVersion));
      this.localRuleVersion.set(manifest.ruleVersion);
    }
  }

  private async pullMigrationsFromServer(fromVersion: number, targetVersion?: number): Promise<ClientSqlMigration[]> {
    try {
      const fetched = await firstValueFrom(
        this.http.get<ClientSqlMigration[]>(
          `${apiBaseUrl()}/system/architecture/client-migrations?fromVersion=${Math.max(0, fromVersion)}`
        )
      );
      this.lastFailedFetchAt = 0;

      if (fetched.length > 0) {
        const byVer = new Map<number, ClientSqlMigration>();
        for (const m of this.catalogMigrations()) {
          byVer.set(m.version, m);
        }
        for (const m of fetched) {
          byVer.set(m.version, m);
        }
        const merged = Array.from(byVer.values()).sort((a, b) => a.version - b.version);
        this.catalogMigrations.set(merged);
        this.saveCachedMigrations(merged);

        const latest = Math.max(targetVersion ?? 0, merged[merged.length - 1].version);
        localStorage.setItem(STORAGE_SCHEMA_KEY, String(latest));
        this.localSchemaVersion.set(latest);
        this.serverSchemaVersion.set(latest);
        this.notifyListeners();
      }
    } catch {
      this.lastFailedFetchAt = Date.now();
      // Sẽ thử lại sau 30 giây ở lần nhận X-Schema-Version hoặc SignalR kế tiếp.
    }
    return this.catalogMigrations();
  }

  private highestCachedVersion(): number {
    const list = this.catalogMigrations();
    return list.length === 0 ? 0 : list[list.length - 1].version;
  }

  private notifyListeners(): void {
    const list = this.catalogMigrations();
    const ver = Math.max(this.serverSchemaVersion(), this.highestCachedVersion());
    for (const fn of this.listeners) {
      try {
        fn(list, ver);
      } catch {
        // Không để lỗi của 1 listener chặn các listener khác.
      }
    }
  }

  private loadCachedMigrations(): ClientSqlMigration[] {
    try {
      const raw = localStorage.getItem(STORAGE_MIGRATION_CACHE_KEY);
      if (!raw) return [];
      const parsed = JSON.parse(raw);
      if (!Array.isArray(parsed)) return [];
      return parsed
        .filter((x) => x && typeof x.version === 'number' && typeof x.postgresSql === 'string')
        .sort((a, b) => a.version - b.version);
    } catch {
      return [];
    }
  }

  private saveCachedMigrations(list: ClientSqlMigration[]): void {
    try {
      localStorage.setItem(STORAGE_MIGRATION_CACHE_KEY, JSON.stringify(list));
    } catch {
      // Bỏ qua nếu bộ nhớ localStorage đầy (PGlite vẫn chạy qua IndexedDB/OPFS).
    }
  }

  private connectSignalR(): void {
    const hubUrl = `${apiBaseUrl().replace(/\/api$/, '')}/hubs/system-architecture`;
    this.hubConnection = new signalR.HubConnectionBuilder()
      .withUrl(hubUrl)
      .withAutomaticReconnect()
      .build();

    this.hubConnection.on('ArchitectureManifest', (manifest: SystemManifestDto) => {
      void this.applyServerManifest(manifest);
    });

    this.hubConnection.on('ArchitectureUpdated', (manifest: SystemManifestDto) => {
      void this.applyServerManifest(manifest);
    });

    void this.hubConnection.start().catch(() => {
      // Automatic reconnect hoặc HTTP header X-Schema-Version đảm nhận dự phòng.
    });
  }
}
