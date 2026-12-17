import { HttpClient } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import * as signalR from '@microsoft/signalr';
import { firstValueFrom } from 'rxjs';
import { environment } from '../../../environments/environment';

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
}

export interface ClientSqlMigration {
  version: number;
  moduleId: string;
  name: string;
  postgresSql: string;
}

const STORAGE_SCHEMA_KEY = 'thl_local_schema_version';
const STORAGE_RULE_KEY = 'thl_local_rule_version';

@Injectable({ providedIn: 'root' })
export class ArchitectureSyncService {
  private readonly http = inject(HttpClient);
  private hubConnection?: signalR.HubConnection;
  private initialized = false;
  private upgrading = false;

  readonly currentManifest = signal<SystemManifestDto | null>(null);
  readonly localSchemaVersion = signal<number>(Number(localStorage.getItem(STORAGE_SCHEMA_KEY) || '0'));
  readonly localRuleVersion = signal<number>(Number(localStorage.getItem(STORAGE_RULE_KEY) || '0'));
  readonly updatePendingReload = signal<boolean>(false);
  readonly pendingMigrations = signal<ClientSqlMigration[]>([]);

  private initialAppVersion: string | null = null;

  async start(): Promise<void> {
    if (this.initialized) return;
    this.initialized = true;

    try {
      const manifest = await firstValueFrom(
        this.http.get<SystemManifestDto>(`${environment.apiUrl}/system/architecture/manifest`)
      );
      await this.applyServerManifest(manifest);
    } catch {
      // Offline or server restarting; header interceptor will reconcile on next API response.
    }

    this.connectSignalR();
  }

  observeResponseHeaders(appVersion: string | null, schemaVersionRaw: string | null, ruleVersionRaw: string | null): void {
    const schemaVersion = schemaVersionRaw ? Number(schemaVersionRaw) : 0;
    const ruleVersion = ruleVersionRaw ? Number(ruleVersionRaw) : 0;

    if (appVersion && this.initialAppVersion && appVersion !== this.initialAppVersion) {
      this.updatePendingReload.set(true);
    }

    if (schemaVersion > this.localSchemaVersion() && !this.upgrading) {
      void this.fetchPendingMigrations();
    }

    if (ruleVersion > this.localRuleVersion()) {
      localStorage.setItem(STORAGE_RULE_KEY, String(ruleVersion));
      this.localRuleVersion.set(ruleVersion);
    }
  }

  private async applyServerManifest(manifest: SystemManifestDto): Promise<void> {
    if (!this.initialAppVersion) {
      this.initialAppVersion = manifest.appVersion;
    } else if (manifest.appVersion !== this.initialAppVersion) {
      this.updatePendingReload.set(true);
    }

    this.currentManifest.set(manifest);

    if (manifest.dbSchemaVersion > this.localSchemaVersion()) {
      await this.fetchPendingMigrations(manifest.dbSchemaVersion);
    }

    if (manifest.ruleVersion > this.localRuleVersion()) {
      localStorage.setItem(STORAGE_RULE_KEY, String(manifest.ruleVersion));
      this.localRuleVersion.set(manifest.ruleVersion);
    }
  }

  private async fetchPendingMigrations(targetVersion?: number): Promise<void> {
    if (this.upgrading) return;
    this.upgrading = true;
    try {
      const migrations = await firstValueFrom(
        this.http.get<ClientSqlMigration[]>(
          `${environment.apiUrl}/system/architecture/client-migrations?fromVersion=${this.localSchemaVersion()}`
        )
      );
      if (migrations.length > 0) {
        this.pendingMigrations.set(migrations);
        const latest = targetVersion ?? migrations[migrations.length - 1].version;
        localStorage.setItem(STORAGE_SCHEMA_KEY, String(latest));
        this.localSchemaVersion.set(latest);
      }
    } catch {
      // Retry on next manifest or HTTP header check.
    } finally {
      this.upgrading = false;
    }
  }

  private connectSignalR(): void {
    const hubUrl = `${environment.domainApi}/hubs/system-architecture`;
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
      // Automatic reconnect or header interceptor handles fallback.
    });
  }
}
