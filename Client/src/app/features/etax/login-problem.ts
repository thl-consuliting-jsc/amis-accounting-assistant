import type { FdiScheduleView, FdiSuiteSyncJob } from './etax-api.service';

/** GDT: cổng hóa đơn điện tử. TAX: cổng tờ khai, giấy nộp tiền. */
export type LoginPortal = 'GDT' | 'TAX';
export interface LoginProblem { portals: LoginPortal[]; missing: boolean; reasons: string[]; at?: string; }

const LOGIN_ERROR = /HTTP 401|Thiếu token|mật khẩu|đăng nhập|hết hạn/i;
const TAX_ERROR = /Dịch vụ công|Thuế điện tử|Thuế cá nhân|tài khoản thuế/i;
const GDT_ERROR = /GDT|HĐĐT|HTTP 401|hóa đơn/i;

export const isLoginError = (text?: string) => LOGIN_ERROR.test(text || '');

/** Lịch tự động lần gần nhất không đăng nhập được, hoặc công ty chưa lưu tài khoản. */
export function scheduleLoginProblem(s: FdiScheduleView | null | undefined): LoginProblem | null {
  if (!s?.enabled || (s.connectionState !== 'NEED_REAUTH' && s.connectionState !== 'SKIPPED_NO_ACCOUNT')) return null;
  // Phần sau dấu gạch là lời khuyên chung của máy chủ, phần trước mới là lý do của từng cổng.
  const reasons = [...new Set((s.lastError || '').split(' — ')[0].split(/ \| | · /)
    .map(r => r.replace(/^HTTP 401\s*-?\s*/i, '').trim()).filter(Boolean))];
  const text = s.lastError?.split(' — ')[0] || '';
  const invoices = s.targetGroup !== 'TAX' && (s.purchaseRegular || s.purchaseSco || s.soldRegular || s.soldSco);
  const taxes = s.targetGroup !== 'INVOICE' && (s.taxToKhaiDvc || s.taxToKhaiTdt || s.taxGiayNopTien);
  let portals: LoginPortal[] = [...(GDT_ERROR.test(text) ? ['GDT' as const] : []), ...(TAX_ERROR.test(text) ? ['TAX' as const] : [])];
  if (!portals.length || s.connectionState === 'SKIPPED_NO_ACCOUNT') {
    portals = [...(invoices ? ['GDT' as const] : []), ...(taxes && !/HĐĐT/.test(text) ? ['TAX' as const] : [])];
  }
  return { portals, missing: s.connectionState === 'SKIPPED_NO_ACCOUNT', reasons, at: s.lastRunAt };
}

export function jobLoginProblem(job: FdiSuiteSyncJob | null | undefined): LoginProblem | null {
  return job?.status === 'FAILED' && isLoginError(job.error)
    ? { portals: ['GDT'], missing: /chưa lưu|Thiếu token/i.test(job.error!), reasons: [job.error!], at: job.createdAt } : null;
}

const STATUS: Record<string, string> = {
  PENDING: 'Đang chờ', RUNNING: 'Đang chạy', COMPLETED: 'Đã xong', SUCCESS: 'Đã xong', PARTIAL: 'Mới được một phần', FAILED: 'Bị lỗi',
  NEED_REAUTH: 'Không đăng nhập được', SKIPPED: 'Bỏ qua, chưa có tài khoản', CANCELLED: 'Đã dừng'
};
export const syncStatusLabel = (status?: string) => STATUS[(status || '').toUpperCase()] ?? status ?? '';
