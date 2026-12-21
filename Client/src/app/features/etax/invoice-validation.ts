import { FdiSuiteInvoice } from './etax-api.service';

export type InvoiceCheckSeverity = 'ok' | 'warn' | 'error';

export interface InvoiceCheckItem {
  code: string;
  group: 'IDENTITY' | 'COMPLETENESS' | 'MATH' | 'LEGAL' | 'PARTNER';
  label: string;
  detail: string;
  severity: InvoiceCheckSeverity;
}

export interface InvoiceValidationResult {
  status: InvoiceCheckSeverity;
  errorCount: number;
  warnCount: number;
  okCount: number;
  summary: string;
  checks: InvoiceCheckItem[];
}

const TAX_CODE_PATTERN = /^\d{10}(-\d{3})?$/;
const RISKY_STATUS_PATTERN = /(ngung|khong hoat dong|tam nghi|dong ma|bo dia chi|giai the|thu hoi|cuong che)/i;

function normalizeText(value?: string | null): string {
  return (value || '')
    .normalize('NFD')
    .replace(/[\u0300-\u036f]/g, '')
    .replace(/đ/g, 'd')
    .replace(/Đ/g, 'D')
    .replace(/[^a-z0-9]+/gi, ' ')
    .trim()
    .toLowerCase();
}

function normalizeTaxCode(value?: string | null): string {
  return (value || '').replace(/\s+/g, '').trim();
}

function companyNamesRoughlyMatch(invoiceName?: string | null, registeredName?: string | null): boolean {
  const a = normalizeText(invoiceName);
  const b = normalizeText(registeredName);
  if (!a || !b) return true;
  if (a === b || a.includes(b) || b.includes(a)) return true;

  const stopWords = new Set(['cong', 'ty', 'tnhh', 'co', 'phan', 'mtv', 'mot', 'thanh', 'vien', 'cty', 'cp', 'thuong', 'mai', 'dich', 'vu', 'va']);
  const tokensA = a.split(' ').filter(t => t.length > 1 && !stopWords.has(t));
  const tokensB = b.split(' ').filter(t => t.length > 1 && !stopWords.has(t));
  if (!tokensA.length || !tokensB.length) return a === b;

  const setB = new Set(tokensB);
  const matched = tokensA.filter(t => setB.has(t)).length;
  const ratio = matched / Math.max(tokensA.length, tokensB.length);
  return ratio >= 0.6;
}

/**
 * Kiểm tra tính đầy đủ thông tin, độ khớp thông tin doanh nghiệp/khách hàng,
 * cân đối toán học và trạng thái pháp lý của hóa đơn điện tử theo NĐ 123/2020 & TT 78/2021.
 */
export function validateInvoice(
  invoice: FdiSuiteInvoice,
  companyTaxCode?: string | null,
  companyName?: string | null
): InvoiceValidationResult {
  const checks: InvoiceCheckItem[] = [];
  const myMst = normalizeTaxCode(companyTaxCode || invoice.companyTaxCode);
  const sellerMst = normalizeTaxCode(invoice.nbmst);
  const buyerMst = normalizeTaxCode(invoice.nmmst);
  const isPurchase = invoice.invoiceType === 'PURCHASE';

  // 1. ĐỐI CHIẾU THÔNG TIN DOANH NGHIỆP / KHÁCH HÀNG (IDENTITY)
  if (myMst) {
    const expectedMyMst = isPurchase ? buyerMst : sellerMst;
    const roleLabel = isPurchase ? 'MST bên mua' : 'MST bên bán';
    if (!expectedMyMst) {
      checks.push({
        code: 'MY_MST_MISSING',
        group: 'IDENTITY',
        label: `Thiếu ${roleLabel}`,
        detail: `Hóa đơn ${isPurchase ? 'mua vào' : 'bán ra'} chưa có ${roleLabel} để đối chiếu với doanh nghiệp (${myMst}).`,
        severity: 'error'
      });
    } else if (expectedMyMst !== myMst) {
      checks.push({
        code: 'MY_MST_MISMATCH',
        group: 'IDENTITY',
        label: `Sai lệch ${roleLabel}`,
        detail: `${roleLabel} trên hóa đơn là "${expectedMyMst}", không khớp MST công ty đang chọn (${myMst}).`,
        severity: 'error'
      });
    } else {
      checks.push({
        code: 'MY_MST_OK',
        group: 'IDENTITY',
        label: `Khớp ${roleLabel}`,
        detail: `${roleLabel} (${expectedMyMst}) khớp chính xác với MST doanh nghiệp.`,
        severity: 'ok'
      });
    }
  }

  const myInvoiceName = isPurchase ? invoice.nmten : invoice.nbten;
  if (companyName && !/^mst\s*\d+/i.test(companyName.trim())) {
    if (!myInvoiceName?.trim()) {
      checks.push({
        code: 'MY_NAME_MISSING',
        group: 'IDENTITY',
        label: isPurchase ? 'Thiếu tên đơn vị mua' : 'Thiếu tên đơn vị bán',
        detail: `Chưa có tên doanh nghiệp trên hóa đơn để đối chiếu với "${companyName}".`,
        severity: 'warn'
      });
    } else if (!companyNamesRoughlyMatch(myInvoiceName, companyName)) {
      checks.push({
        code: 'MY_NAME_MISMATCH',
        group: 'IDENTITY',
        label: isPurchase ? 'Tên bên mua lệch hồ sơ' : 'Tên bên bán lệch hồ sơ',
        detail: `Trên hóa đơn ghi "${myInvoiceName}", khác với tên đăng ký "${companyName}".`,
        severity: 'warn'
      });
    } else {
      checks.push({
        code: 'MY_NAME_OK',
        group: 'IDENTITY',
        label: isPurchase ? 'Khớp tên bên mua' : 'Khớp tên bên bán',
        detail: `Tên doanh nghiệp trên hóa đơn khớp với hồ sơ công ty.`,
        severity: 'ok'
      });
    }
  }

  // Kiểm tra định dạng MST đối tác
  const partnerMst = isPurchase ? sellerMst : buyerMst;
  const partnerName = isPurchase ? invoice.nbten : (invoice.nmten || invoice.nmtnmua);
  if (isPurchase) {
    if (!partnerMst) {
      checks.push({
        code: 'PARTNER_MST_MISSING',
        group: 'IDENTITY',
        label: 'Thiếu MST người bán',
        detail: 'Hóa đơn mua vào bắt buộc có MST người bán.',
        severity: 'error'
      });
    } else if (!TAX_CODE_PATTERN.test(partnerMst)) {
      checks.push({
        code: 'PARTNER_MST_FORMAT',
        group: 'IDENTITY',
        label: 'MST người bán sai định dạng',
        detail: `MST "${partnerMst}" không đúng chuẩn 10 số hoặc 13 số (10-3).`,
        severity: 'error'
      });
    }
    if (!partnerName?.trim()) {
      checks.push({
        code: 'PARTNER_NAME_MISSING',
        group: 'IDENTITY',
        label: 'Thiếu tên người bán',
        detail: 'Hóa đơn mua vào bị thiếu tên đơn vị bán.',
        severity: 'error'
      });
    }
  } else {
    if (partnerMst && !TAX_CODE_PATTERN.test(partnerMst)) {
      checks.push({
        code: 'BUYER_MST_FORMAT',
        group: 'IDENTITY',
        label: 'MST người mua sai định dạng',
        detail: `MST người mua "${partnerMst}" không đúng chuẩn 10 hoặc 13 chữ số.`,
        severity: 'warn'
      });
    }
    if (!partnerName?.trim()) {
      checks.push({
        code: 'BUYER_NAME_MISSING',
        group: 'IDENTITY',
        label: 'Thiếu tên người mua',
        detail: 'Hóa đơn bán ra chưa có tên đơn vị mua hoặc họ tên người mua.',
        severity: 'warn'
      });
    }
  }

  // 2. TÍNH ĐẦY ĐỦ THÔNG TIN BẮT BUỘC (COMPLETENESS)
  const missingCore: string[] = [];
  if (!invoice.khhdon?.trim()) missingCore.push('Ký hiệu hóa đơn');
  if (!invoice.shdon || invoice.shdon <= 0) missingCore.push('Số hóa đơn');
  if (!invoice.tdlap?.trim()) missingCore.push('Ngày lập');
  if (missingCore.length > 0) {
    checks.push({
      code: 'CORE_FIELDS_MISSING',
      group: 'COMPLETENESS',
      label: 'Thiếu thông tin định danh HĐ',
      detail: `Thiếu: ${missingCore.join(', ')}.`,
      severity: 'error'
    });
  } else {
    checks.push({
      code: 'CORE_FIELDS_OK',
      group: 'COMPLETENESS',
      label: 'Đủ ký hiệu, số & ngày lập',
      detail: `Ký hiệu ${invoice.khhdon}, số ${invoice.shdon}, lập ngày ${invoice.tdlap?.slice(0, 10)}.`,
      severity: 'ok'
    });
  }

  const missingAddress: string[] = [];
  if (!invoice.nbdchi?.trim()) missingAddress.push('Địa chỉ bên bán');
  if (isPurchase && !invoice.nmdchi?.trim()) missingAddress.push('Địa chỉ bên mua');
  if (missingAddress.length > 0) {
    checks.push({
      code: 'ADDRESS_MISSING',
      group: 'COMPLETENESS',
      label: 'Thiếu địa chỉ trên hóa đơn',
      detail: `Thiếu: ${missingAddress.join(', ')}.`,
      severity: 'warn'
    });
  }

  // 3. ĐỐI CHIẾU TOÁN HỌC (MATH)
  const preTax = Number(invoice.tgtcthue ?? 0);
  const tax = Number(invoice.tgtthue ?? 0);
  const discount = Number(invoice.ttcktmai ?? 0);
  const fee = Number(invoice.tgtphi ?? 0);
  const total = Number(invoice.tgtttbso ?? 0);

  if (invoice.tgtttbso == null) {
    checks.push({
      code: 'TOTAL_MISSING',
      group: 'MATH',
      label: 'Thiếu tổng tiền thanh toán',
      detail: 'Không có giá trị tổng tiền thanh toán (tgtttbso).',
      severity: 'error'
    });
  } else {
    // Một số hóa đơn đã trừ chiết khấu vào tgtcthue hoặc chưa trừ, kiểm tra cả 2 quy ước chuẩn GDT
    const expectedA = preTax + tax + fee;
    const expectedB = preTax + tax - discount + fee;
    const diffA = Math.abs(expectedA - total);
    const diffB = Math.abs(expectedB - total);
    const minDiff = Math.min(diffA, diffB);
    if (minDiff > 5 && invoice.tthai !== 3) {
      checks.push({
        code: 'MATH_MISMATCH',
        group: 'MATH',
        label: 'Lệch cộng tiền hóa đơn',
        detail: `Tổng thanh toán (${total.toLocaleString('vi-VN')}) lệch ${Math.round(minDiff).toLocaleString('vi-VN')} đ so với Chưa thuế + Thuế.`,
        severity: 'warn'
      });
    } else {
      checks.push({
        code: 'MATH_OK',
        group: 'MATH',
        label: 'Khớp cộng tiền & thuế',
        detail: `Tổng tiền chưa thuế, thuế GTGT và tổng thanh toán cân khớp.`,
        severity: 'ok'
      });
    }
  }

  // 4. PHÁP LÝ, CHỮ KÝ SỐ & TRẠNG THÁI (LEGAL)
  if (invoice.tthai === 6) {
    checks.push({
      code: 'STATUS_CANCELLED',
      group: 'LEGAL',
      label: 'Hóa đơn đã bị hủy',
      detail: 'Hóa đơn ở trạng thái Đã bị hủy — không được dùng để kê khai doanh thu/khấu trừ.',
      severity: 'error'
    });
  } else if (invoice.tthai === 4) {
    checks.push({
      code: 'STATUS_REPLACED',
      group: 'LEGAL',
      label: 'Hóa đơn đã bị thay thế',
      detail: 'Hóa đơn gốc đã bị thay thế bởi hóa đơn mới, cần kiểm tra cờ Không kê khai.',
      severity: 'warn'
    });
  } else if (invoice.tthai === 5) {
    checks.push({
      code: 'STATUS_ADJUSTED',
      group: 'LEGAL',
      label: 'Hóa đơn đã bị điều chỉnh',
      detail: 'Hóa đơn có hóa đơn điều chỉnh liên quan, cần đối chiếu số liệu sau điều chỉnh.',
      severity: 'warn'
    });
  } else if (invoice.isErrorInvoice) {
    checks.push({
      code: 'FLAG_ERROR',
      group: 'LEGAL',
      label: 'Hóa đơn được đánh dấu lỗi',
      detail: 'Cờ hóa đơn lỗi đang bật, cần rà soát lại trước khi hạch toán.',
      severity: 'error'
    });
  }

  if (invoice.nky) {
    checks.push({
      code: 'SIGNED_OK',
      group: 'LEGAL',
      label: 'Có thông tin ngày ký số',
      detail: `Ngày ký: ${invoice.nky.slice(0, 10)}.`,
      severity: 'ok'
    });
  }

  // 5. TRẠNG THÁI HOẠT ĐỘNG MST ĐỐI TÁC (PARTNER)
  if (isPurchase && invoice.trangThaiHoatDongNNT) {
    const normStatus = normalizeText(invoice.trangThaiHoatDongNNT);
    if (RISKY_STATUS_PATTERN.test(normStatus)) {
      checks.push({
        code: 'SUPPLIER_RISKY',
        group: 'PARTNER',
        label: 'Nhà cung cấp rủi ro thuế',
        detail: `Trạng thái NNT: ${invoice.trangThaiHoatDongNNT}.`,
        severity: 'error'
      });
    } else {
      checks.push({
        code: 'SUPPLIER_OK',
        group: 'PARTNER',
        label: 'Nhà cung cấp đang hoạt động',
        detail: `Trạng thái NNT: ${invoice.trangThaiHoatDongNNT}.`,
        severity: 'ok'
      });
    }
  }

  const errorCount = checks.filter(c => c.severity === 'error').length;
  const warnCount = checks.filter(c => c.severity === 'warn').length;
  const okCount = checks.filter(c => c.severity === 'ok').length;
  const status: InvoiceCheckSeverity = errorCount > 0 ? 'error' : (warnCount > 0 ? 'warn' : 'ok');

  let summary = 'Đạt';
  if (errorCount > 0) {
    summary = `${errorCount} lỗi${warnCount > 0 ? `, ${warnCount} cảnh báo` : ''}`;
  } else if (warnCount > 0) {
    summary = `${warnCount} cảnh báo`;
  }

  return { status, errorCount, warnCount, okCount, summary, checks };
}
