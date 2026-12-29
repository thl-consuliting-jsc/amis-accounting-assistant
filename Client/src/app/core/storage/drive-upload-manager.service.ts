import { HttpClient } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Observable, Subject, Subscription, firstValueFrom, map, merge } from 'rxjs';

export type DriveUploadScope = 'BANK' | 'STEP3' | 'STEP4' | 'MASTER_A' | 'STEP5' | 'DRIVE' | 'SYNC' | 'DOWNLOAD';

export type DriveUploadTaskStatus = 'UPLOADING' | 'SUCCESS' | 'PARTIAL' | 'ERROR' | 'CANCELLED';

export interface DriveUploadTask {
  id: string;
  scope: DriveUploadScope;
  taxCode: string;
  label: string;
  fileCount: number;
  status: DriveUploadTaskStatus;
  message: string;
  detail?: string;
  startedAt: number;
  finishedAt?: number;
  runInBackground: boolean;
  /** false: máy chủ chưa hỗ trợ dừng việc này. */
  cancellable?: boolean;
}

export interface ManagedBatchContext {
  isCancelled: () => boolean;
  updateMessage: (msg: string) => void;
  /** Gửi một yêu cầu, bấm Dừng thì ngắt luôn yêu cầu đang chờ. */
  run: <T>(request: Observable<T>) => Promise<T>;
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
    summarize?: (res: T) => { status: 'SUCCESS' | 'PARTIAL' | 'ERROR'; message: string; detail?: string }
  ): ManagedUploadHandle<T> {
    const id = `upl_${Date.now()}_${Math.random().toString(36).slice(2, 8)}`;
    const task: DriveUploadTask = {
      id,
      scope,
      taxCode: (taxCode || '').trim(),
      label,
      fileCount,
      status: 'UPLOADING',
      message: `Đang tải và xử lý ${fileCount} tệp…`,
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
            : { status: 'SUCCESS' as const, message: `Đã xử lý xong ${fileCount} tệp.` };
          this.updateTask(id, {
            status: summary.status,
            message: summary.message,
            detail: summary.detail,
            finishedAt: Date.now()
          });
          this.notifyReload(scope, task.taxCode, summary.status);
          this.scheduleAutoDismiss(id, summary.status === 'SUCCESS' ? 7000 : 10000);
          resolve(res);
        },
        error: err => {
          this.subscriptions.delete(id);
          this.rejecters.delete(id);
          const msg = err?.error?.message || 'Xử lý tệp thất bại. Bấm Chi tiết để xem.';
          const detail = [
            err?.status ? `HTTP ${err.status}` : '',
            err?.error?.message || '',
            err?.message || ''
          ].filter(Boolean).join('\n');
          this.updateTask(id, {
            status: 'ERROR',
            message: msg,
            detail,
            finishedAt: Date.now()
          });
          this.scheduleAutoDismiss(id, 10000);
          reject(err);
        }
      });
      this.subscriptions.set(id, sub);
    });

    return { taskId: id, promise };
  }

  /**
   * Registers a multi-step async task (e.g. importing multiple Excel files sequentially)
   * with the shared taskbar/toast dock, cancel support, and tab-switch confirmation.
   */
  runManagedBatch(
    scope: DriveUploadScope,
    taxCode: string,
    label: string,
    fileCount: number,
    runner: (ctx: ManagedBatchContext) => Promise<{ status: 'SUCCESS' | 'PARTIAL' | 'ERROR'; message: string; detail?: string }>,
    options: { cancellable?: boolean } = {}
  ): string {
    const id = `upl_${Date.now()}_${Math.random().toString(36).slice(2, 8)}`;
    let cancelled = false;
    const stop = new Subject<void>();
    const task: DriveUploadTask = {
      id,
      scope,
      taxCode: (taxCode || '').trim(),
      label,
      fileCount,
      status: 'UPLOADING',
      message: `Đang xử lý 0/${fileCount} tệp…`,
      startedAt: Date.now(),
      runInBackground: false,
      cancellable: options.cancellable
    };
    this.tasks.update(list => [task, ...list].slice(0, 12));

    this.rejecters.set(id, () => {
      cancelled = true;
      stop.next();
    });

    void runner({
      isCancelled: () => cancelled,
      updateMessage: msg => {
        if (!cancelled) this.updateTask(id, { message: msg });
      },
      run: request => firstValueFrom(merge(request, stop.pipe(map(() => {
        throw { cancelled: true, error: { message: 'Đã dừng theo yêu cầu.' } };
      }))))
    })
      .then(result => {
        this.rejecters.delete(id);
        if (cancelled) return;
        this.updateTask(id, {
          status: result.status,
          message: result.message,
          detail: result.detail,
          finishedAt: Date.now()
        });
        this.notifyReload(scope, task.taxCode, result.status);
        this.scheduleAutoDismiss(id, result.status === 'SUCCESS' ? 7000 : 10000);
      })
      .catch(err => {
        this.rejecters.delete(id);
        if (cancelled) return;
        this.updateTask(id, {
          status: 'ERROR',
          message: err?.error?.message || 'Có lỗi khi xử lý tệp. Bấm Chi tiết để xem.',
          detail: err?.error?.message || err?.message || String(err),
          finishedAt: Date.now()
        });
        this.scheduleAutoDismiss(id, 10000);
      });

    return id;
  }

  pushToast(
    scope: DriveUploadScope,
    taxCode: string,
    label: string,
    status: 'SUCCESS' | 'PARTIAL' | 'ERROR',
    message: string,
    detail?: string
  ): void {
    const id = `tst_${Date.now()}_${Math.random().toString(36).slice(2, 8)}`;
    this.tasks.update(list => [
      {
        id,
        scope,
        taxCode: (taxCode || '').trim(),
        label,
        fileCount: 1,
        status,
        message,
        detail,
        startedAt: Date.now(),
        finishedAt: Date.now(),
        runInBackground: false
      },
      ...list
    ].slice(0, 12));
    this.scheduleAutoDismiss(id, status === 'SUCCESS' ? 7000 : 10000);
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
      reject({ cancelled: true, error: { message: 'Đã dừng theo yêu cầu.' } });
    }
    this.updateTask(id, {
      status: 'CANCELLED',
      message: 'Đã dừng theo yêu cầu.',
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
    if (scope === 'DOWNLOAD') return; // Tải về máy không đổi dữ liệu, các màn hình không cần nạp lại.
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
