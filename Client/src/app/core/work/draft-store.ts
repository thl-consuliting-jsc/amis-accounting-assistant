import { Injectable } from '@angular/core';

/**
 * Giữ kết quả đang làm dở (tệp vừa đọc, chưa lưu) theo từng công ty.
 * Màn hình bị đóng khi chuyển tab, nên những gì cần còn lại lúc quay về phải nằm ở đây.
 */
@Injectable({ providedIn: 'root' })
export class DraftStore {
  private readonly drafts = new Map<string, unknown>();

  get<T>(key: string, create: () => T): T {
    if (!this.drafts.has(key)) this.drafts.set(key, create());
    return this.drafts.get(key) as T;
  }
}
