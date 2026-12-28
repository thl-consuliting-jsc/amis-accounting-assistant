import { Injectable } from '@angular/core';

export type MonthTargetSection = 'INVOICES' | 'TAX' | 'BANK' | 'STEP3' | 'STEP4' | 'STEP5';
/** VIEW: chỉ xem. RUN: web tự chạy. UPLOAD: mở chỗ gửi tệp. REVIEW, APPROVE, EXPORT: các bước của kế toán. */
export type MonthTargetAction = 'VIEW' | 'RUN' | 'UPLOAD' | 'REVIEW' | 'APPROVE' | 'EXPORT';
export interface MonthTarget { section: MonthTargetSection; year: number; month: number; action: MonthTargetAction; }

/** Tháng và việc người dùng vừa bấm ở Màn hình tổng quan. Màn hình đích lấy đúng một lần, nên mở lại sau đó không tự chạy lần nữa. */
@Injectable({ providedIn: 'root' })
export class MonthTargetStore {
  private pending: (MonthTarget & { taxCode: string }) | null = null;

  set(taxCode: string, target: MonthTarget | null): void {
    this.pending = target && { ...target, taxCode };
  }

  take(taxCode: string, ...sections: MonthTargetSection[]): MonthTarget | null {
    const t = this.pending;
    if (!t || t.taxCode !== taxCode || !sections.includes(t.section)) return null;
    this.pending = null;
    return t;
  }
}

export const periodSuffix = (t: { year: number; month: number }) => `_${t.year}${String(t.month).padStart(2, '0')}.`;
/** Máy chủ tạm dùng tháng hiện tại khi tệp không ghi tháng, và báo bằng cảnh báo này. */
export const monthUnknown = (warnings: string[]) => warnings.some(w => w.includes('tháng/năm'));
