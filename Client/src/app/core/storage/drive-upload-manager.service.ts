import { HttpClient } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Subscription } from 'rxjs';

export type DriveUploadScope = 'BANK' | 'STEP3' | 'STEP4' | 'DRIVE';

export type DriveUploadTaskStatus = 'UPLOADING' | 'SUCCESS' | 'PARTIAL' | 'ERROR' | 'CANCELLED';

export interface DriveUploadTask {
  id: string;
  scope: DriveUploadScope;
  taxCode: string;
  label: string;
  fileCount: number;
  status: DriveUploadTaskStatus;
  message: string;
  startedAt: number;
  finishedAt?: number;
  runInBackground: boolean;
}

export interface ManagedUploadHandle<T> {
  taskId: string;
  promise: Promise<T>;
}

/**
 * Root-level manager for Google Drive uploads so in-flight HTTP requests survive
 * Angular tab switches and component destruction. Components subscribe to reload
 * version signals to automatically refresh lists when uploads finish.
 */
@Injectable({ providedIn: 'root' })
export class DriveUploadManagerService {
  private readonly http = inject(HttpClient);
  private readonly subscriptions = new Map<string, Subscription>();
  private readonly rejecters = new Map<string, (err: any) => void>();

  readonly tasks = signal<DriveUploadTask[]>([]);
  readonly activeTasks = computed(() => this.tasks().filter(t => t.status === 'UPLOADING'));
  readonly hasActiveUploads = computed(() => this.activeTasks().length > 0);
  readonly backgroundActiveTasks = computed(() =>
    this.tasks().filter(t => t.status === 'UPLOADING' && t.runInBackground)
  );
  readonly recentFinishedTasks = computed(() =>
    this.tasks().filter(t => t.status !== 'UPLOADING')
  );

  // Incremented whenever an upload completes for a given (scope, taxCode).
  readonly reloadTick = signal(0);
  readonly lastCompleted = signal<{ scope: DriveUploadScope; taxCode: string; tick: number; status: DriveUploadTaskStatus } | null>(null);

  enqueuePost<T>(
    scope: DriveUploadScope,
    taxCode: string,
    label: string,
    fileCount: number,
    url: string,
    body: FormData,
    summarize?: (res: T) => { status: 'SUCCESS' | 'PARTIAL' | 'ERROR'; message: string }
  ): ManagedUploadHandle<T> {
    const id = `upl_${Date.now()}_${Math.random().toString(36).slice(2, 8)}`;
    const task: DriveUploadTask = {
      id,
      scope,
      taxCode: (taxCode || '').trim(),
      label,
      fileCount,
      status: 'UPLOADING',
      message: `Đang tải ${fileCount} tệp lên Google Drive…`,
      startedAt: Date.now(),
      runInBackground: false
    };
    this.tasks.update(list => [task, ...list].slice(0, 12));

    const promise = new Promise<T>((resolve, reject) => {
      this.rejecters.set(id, reject);
      const sub = this.http.post<T>(url, body).subscribe({
        next: res => {
          this.subscriptions.delete(id);
          this.rejecters.delete(id);
          const summary = summarize
            ? summarize(res)
            : { status: 'SUCCESS' as const, message: `Đã tải xong ${fileCount} tệp lên Google Drive.` };
          this.updateTask(id, {
            status: summary.status,
            message: summary.message,
            finishedAt: Date.now()
          });
          this.notifyReload(scope, task.taxCode, summary.status);
          this.scheduleAutoDismiss(id, 9000);
          resolve(res);
        },
        error: err => {
          this.subscriptions.delete(id);
          this.rejecters.delete(id);
          const msg = err?.error?.message || 'Tải tệp lên Google Drive thất bại. Vui lòng thử lại.';
          this.updateTask(id, {
            status: 'ERROR',
            message: msg,
            finishedAt: Date.now()
          });
          this.scheduleAutoDismiss(id, 12000);
          reject(err);
        }
      });
      this.subscriptions.set(id, sub);
    });

    return { taskId: id, promise };
  }

  markActiveAsBackground(): void {
    this.tasks.update(list =>
      list.map(t => (t.status === 'UPLOADING' ? { ...t, runInBackground: true } : t))
    );
  }

  cancelAllActive(): void {
    const active = this.activeTasks();
    for (const t of active) {
      this.cancelTask(t.id);
    }
  }

  cancelTask(id: string): void {
    const sub = this.subscriptions.get(id);
    if (sub) {
      sub.unsubscribe();
      this.subscriptions.delete(id);
    }
    const reject = this.rejecters.get(id);
    if (reject) {
      this.rejecters.delete(id);
      reject({ cancelled: true, error: { message: 'Đã hủy tải tệp lên Google Drive.' } });
    }
    this.updateTask(id, {
      status: 'CANCELLED',
      message: 'Đã hủy tải tệp lên Google Drive.',
      finishedAt: Date.now()
    });
    this.scheduleAutoDismiss(id, 4000);
  }

  dismissTask(id: string): void {
    this.tasks.update(list => list.filter(t => t.id !== id));
  }

  isScopeUploading(scope: DriveUploadScope, taxCode: string): boolean {
    const code = (taxCode || '').trim();
    return this.tasks().some(
      t => t.status === 'UPLOADING' && t.scope === scope && (!code || t.taxCode === code)
    );
  }

  private notifyReload(scope: DriveUploadScope, taxCode: string, status: DriveUploadTaskStatus): void {
    const next = this.reloadTick() + 1;
    this.reloadTick.set(next);
    this.lastCompleted.set({ scope, taxCode, tick: next, status });
  }

  private updateTask(id: string, patch: Partial<DriveUploadTask>): void {
    this.tasks.update(list => list.map(t => (t.id === id ? { ...t, ...patch } : t)));
  }

  private scheduleAutoDismiss(id: string, delayMs: number): void {
    window.setTimeout(() => {
      const current = this.tasks().find(t => t.id === id);
      if (current && current.status !== 'UPLOADING') {
        this.dismissTask(id);
      }
    }, delayMs);
  }
}
