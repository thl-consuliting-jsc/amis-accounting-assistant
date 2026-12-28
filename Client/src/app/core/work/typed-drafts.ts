import { Injectable, NgZone, inject } from '@angular/core';

type Field = HTMLInputElement | HTMLTextAreaElement;
const NOT_TYPED = new Set(['search', 'checkbox', 'radio', 'file', 'hidden', 'range', 'button', 'submit']);

/**
 * Biết người dùng đang gõ dở ô nào trong vùng làm việc, để hỏi trước khi rời màn.
 * Ô tìm kiếm, bộ lọc không tính. Ô mà nội dung vẫn được giữ khi chuyển màn thì đặt trong `data-no-draft`.
 */
@Injectable({ providedIn: 'root' })
export class TypedDrafts {
  private readonly typed = new Map<Field, { before: string; at: number }>();
  private readonly before = new WeakMap<Field, string>();

  constructor() {
    inject(NgZone).runOutsideAngular(() => {
      document.addEventListener('focusin', e => {
        const field = e.target as Field;
        if (this.counts(field) && !this.typed.has(field)) this.before.set(field, field.value);
      }, true);
      document.addEventListener('input', e => {
        const field = e.target as Field;
        if (this.counts(field)) this.typed.set(field, { before: this.typed.get(field)?.before ?? this.before.get(field) ?? '', at: Date.now() });
      }, true);
    });
  }

  any(): boolean {
    for (const [field, { before }] of this.typed) {
      if (!field.isConnected) { this.typed.delete(field); continue; }
      if (field.checkVisibility() && field.value.trim() !== before.trim()) return true;
    }
    return false;
  }

  /** Máy chủ đã nhận: những gì gõ trước lúc gửi không còn là dở. */
  saved(sentAt: number): void {
    for (const [field, { at }] of this.typed) if (at <= sentAt) this.typed.delete(field);
  }

  clear(): void {
    this.typed.clear();
  }

  private counts(field: Field): boolean {
    return !!field?.matches?.('input, textarea') && !NOT_TYPED.has(field.type)
      && !!field.closest('.ws-main') && !field.closest('[data-no-draft]')
      && !(field.closest('.filter-grid') && !field.closest('[role=dialog]'))
      && !/^(Tìm|Nhập nhanh)/.test(field.getAttribute('aria-label') || field.placeholder || '');
  }
}
