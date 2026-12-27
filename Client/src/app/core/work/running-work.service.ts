import { Injectable, inject } from '@angular/core';
import { Observable, firstValueFrom } from 'rxjs';
import { DriveUploadManagerService } from '../storage/drive-upload-manager.service';
import { RequestTracker } from './request-tracker';

export interface RunningWork {
  id: string;
  label: string;
  taxCode: string;
  /** Trình duyệt phải còn mở thì việc mới chạy tiếp. Việc trên máy chủ thì không cần. */
  inBrowser: boolean;
  cancel?: () => void;
}

export interface ServerWorkState { running: boolean; failed?: boolean; message?: string; }

/** Việc máy chủ đang làm, màn hình chỉ theo dõi. Không có `cancel` nghĩa là máy chủ chưa hỗ trợ dừng. */
export interface ServerWork {
  id: string;
  label: string;
  taxCode: string;
  cancel?: () => Observable<unknown>;
  poll: () => Observable<ServerWorkState>;
}

// Lưu nhanh thì xong trước khi người dùng kịp để ý, không đáng hỏi.
const QUICK_MS = 700;
const POLL_MS = 3000;

/**
 * Nơi duy nhất biết việc gì đang chạy dở, để khung trang hỏi trước khi chuyển tab.
 * Mỗi việc chỉ hỏi một lần: đã chọn chạy nền thì các lần chuyển sau không hỏi lại.
 */
@Injectable({ providedIn: 'root' })
export class RunningWorkService {
  private readonly uploads = inject(DriveUploadManagerService);
  private readonly requests = inject(RequestTracker);

  private server: ServerWork[] = [];
  private readonly accepted = new Set<string>();
  private readonly stopped = new Set<string>();
  /** Việc máy chủ đang được theo dõi ở thanh tiến trình chung, sau khi màn hình của nó đã đóng. */
  private readonly followed = new Map<string, { taskId: string; stop: () => void }>();

  items(): RunningWork[] {
    const followedTasks = new Set([...this.followed.values()].map(f => f.taskId));
    const uploads = this.uploads.activeTasks().filter(t => !followedTasks.has(t.id));
    const list: RunningWork[] = uploads.map(t => ({
      id: t.id, label: t.label, taxCode: t.taxCode, inBrowser: true, cancel: () => this.uploads.cancelTask(t.id)
    }));
    // Tác vụ nhiều bước đã đại diện cho các yêu cầu lẻ bên trong nó.
    if (!uploads.length) {
      for (const r of this.requests.active.values()) {
        if (Date.now() - r.startedAt >= QUICK_MS) list.push({ id: r.id, label: r.label, taxCode: r.taxCode, inBrowser: true, cancel: r.cancel });
      }
    }
    for (const s of this.server) {
      if (!this.stopped.has(s.id)) list.push({ id: s.id, label: s.label, taxCode: s.taxCode, inBrowser: false, cancel: s.cancel && (() => this.stopServer(s)) });
    }
    return list;
  }

  toAsk(): RunningWork[] {
    return this.items().filter(x => !this.accepted.has(x.id));
  }

  runInBackground(items: RunningWork[]): void {
    items.forEach(x => this.accepted.add(x.id));
    this.uploads.markActiveAsBackground();
  }

  cancel(items: RunningWork[]): void {
    const alive = new Set(this.items().map(x => x.id));
    for (const x of items) if (alive.has(x.id)) x.cancel?.();
  }

  /** Màn hình thuế báo các việc máy chủ đang làm cho công ty đang mở. */
  setServerWork(list: ServerWork[]): void {
    this.server = list;
    // Màn hình của việc này đã mở lại và tự hiện tiến trình.
    for (const s of list) this.followed.get(s.id)?.stop();
  }

  /** Màn hình thuế đóng lại: chuyển các việc còn chạy sang thanh tiến trình chung. */
  followServerWork(): void {
    const list = this.server.filter(s => !this.stopped.has(s.id) && !this.followed.has(s.id));
    this.server = [];
    list.forEach(s => this.follow(s));
  }

  private stopServer(s: ServerWork): void {
    if (!s.cancel) return;
    this.stopped.add(s.id);
    s.cancel().subscribe({
      error: e => {
        this.stopped.delete(s.id);
        this.uploads.pushToast('SYNC', s.taxCode, s.label, 'ERROR', e?.error?.message || 'Chưa dừng được, máy chủ vẫn đang chạy.');
      }
    });
  }

  private follow(s: ServerWork): void {
    let detached = false;
    const taskId = this.uploads.runManagedBatch('SYNC', s.taxCode, s.label, 0, async ctx => {
      ctx.updateMessage('Đang chạy trên máy chủ…');
      for (let misses = 0; ;) {
        await new Promise(resolve => setTimeout(resolve, POLL_MS));
        if (detached) return { status: 'SUCCESS', message: '' };
        if (ctx.isCancelled()) {
          this.followed.delete(s.id);
          this.stopServer(s);
          return { status: 'PARTIAL', message: 'Đã dừng theo yêu cầu.' };
        }
        try {
          const st = await firstValueFrom(s.poll());
          misses = 0;
          if (st.running) {
            if (st.message) ctx.updateMessage(st.message);
            continue;
          }
          this.followed.delete(s.id);
          return { status: st.failed ? 'ERROR' : 'SUCCESS', message: st.message || (st.failed ? 'Chưa chạy xong, xem ở Lịch đồng bộ.' : 'Đã chạy xong.') };
        } catch {
          if (++misses < 10) continue;
          this.followed.delete(s.id);
          return { status: 'ERROR', message: 'Mất kết nối nên không theo dõi được. Máy chủ có thể vẫn đang chạy.' };
        }
      }
    }, { cancellable: !!s.cancel });
    this.uploads.markActiveAsBackground();
    this.followed.set(s.id, {
      taskId,
      stop: () => {
        detached = true;
        this.followed.delete(s.id);
        this.uploads.dismissTask(taskId);
      }
    });
  }
}
