import { HttpErrorResponse, HttpInterceptorFn, HttpResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, tap } from 'rxjs';
import { TypedDrafts } from './typed-drafts';

export interface TrackedRequest { id: string; label: string; taxCode: string; startedAt: number; cancel: () => void; }

/** Các yêu cầu ghi dữ liệu và xuất tệp đang chờ máy chủ trả lời. */
@Injectable({ providedIn: 'root' })
export class RequestTracker {
  readonly active = new Map<string, TrackedRequest>();
}

// Việc tự chạy ngầm hoặc không gắn với màn hình đang mở thì không hỏi người dùng.
const IGNORED = /assistant|feedback|captcha|\/log(in|out)|sync-lease|client-sync|catch-?up|snapshot|\/cancel$|stop-all|\/auth\//i;
const DOWNLOAD = /export|download|package|zip|backup/i;
const LABELS: [RegExp, string][] = [
  [/inspect|extract|preview/i, 'Đọc tệp vừa chọn'],
  [/import/i, 'Nạp tệp'],
  [DOWNLOAD, 'Xuất tệp'],
  [/supplier/i, 'Kiểm tra nhà cung cấp'],
  [/\/run$/i, 'Phân loại chứng từ'],
  [/drive/i, 'Cập nhật Kho Google Drive']
];
// Các việc này không lưu những gì người dùng đang gõ trên màn hình.
const NOT_SAVING = /inspect|extract|preview|sync|export|\/run$/i;
let seq = 0;

export const requestTrackerInterceptor: HttpInterceptorFn = (req, next) => {
  const url = req.urlWithParams.split('?')[0];
  const matters = req.method === 'GET' ? req.responseType === 'blob' && DOWNLOAD.test(url) && !req.params.has('inline') : true;
  if (!matters || IGNORED.test(url) || !url.includes('/api/')) return next(req);

  const tracker = inject(RequestTracker);
  const drafts = inject(TypedDrafts);
  const saves = req.method !== 'GET' && !NOT_SAVING.test(url);
  const id = `req_${++seq}`;
  const label = req.method === 'DELETE' ? 'Xóa dữ liệu' : LABELS.find(([re]) => re.test(url))?.[1] ?? 'Lưu thay đổi';
  return new Observable(out => {
    const sentAt = Date.now();
    const sub = next(req).pipe(tap(e => { if (saves && e instanceof HttpResponse) drafts.saved(sentAt); })).subscribe(out);
    tracker.active.set(id, {
      id, label, taxCode: /\/(\d{10}(?:-\d{3})?)(?=\/|$)/.exec(url)?.[1] ?? '', startedAt: Date.now(),
      // Báo lỗi thay vì chỉ ngắt, để màn hình đang chờ biết mà bỏ trạng thái "đang chạy".
      cancel: () => {
        sub.unsubscribe();
        out.error(new HttpErrorResponse({ status: 0, url, error: { message: 'Đã dừng theo yêu cầu.' } }));
      }
    });
    return () => {
      tracker.active.delete(id);
      sub.unsubscribe();
    };
  });
};
