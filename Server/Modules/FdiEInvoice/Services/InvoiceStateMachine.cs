using System;
using System.Collections.Generic;
using System.Linq;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public static class InvoiceStateMachine
    {
        public static int ParseInvoiceNumber(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0;
            string trimmed = raw.Trim();
            return int.TryParse(trimmed, out int num) ? num : 0;
        }

        public static string GetStatusText(int tthai) => tthai switch
        {
            2 => "Hóa đơn thay thế",
            3 => "Hóa đơn điều chỉnh",
            4 => "Đã bị thay thế",
            5 => "Đã bị điều chỉnh",
            6 => "Đã bị hủy",
            _ => "Hóa đơn mới"
        };

        /// <summary>
        /// Áp dụng quy tắc trạng thái chuẩn FDI trước khi lưu:
        /// - tthai 4 (Bị thay thế) hoặc 6 (Bị hủy) => IsNotForDeclaration = true.
        /// - Khi nhận hóa đơn Thay thế (tthai = 2) hoặc Điều chỉnh (tthai = 3) có tham chiếu shdgoc,
        ///   liên kết nhóm RelativeInvoiceGroup và cập nhật trạng thái hóa đơn gốc trong tập bộ nhớ.
        /// </summary>
        public static void ApplyInMemoryStateTransitions(IList<FdiInvoiceEntity> allInvoices, FdiInvoiceEntity incoming)
        {
            if (incoming.Tthai == 4 || incoming.Tthai == 6)
            {
                incoming.IsNotForDeclaration = true;
            }

            if (incoming.Shdgoc is > 0 && (incoming.Tthai == 2 || incoming.Tthai == 3))
            {
                string groupId = !string.IsNullOrWhiteSpace(incoming.RelativeInvoiceGroupId)
                    ? incoming.RelativeInvoiceGroupId
                    : ($"{incoming.CompanyTaxCode}|{incoming.InvoiceType}|{incoming.Nbmst}|" +
                       $"{incoming.Khmshdgoc ?? incoming.Khmshdon.ToString()}|{incoming.Khhdgoc}|{incoming.Shdgoc}").ToUpperInvariant();

                incoming.RelativeInvoiceGroupId = groupId;

                var original = allInvoices.FirstOrDefault(o =>
                    !string.Equals(o.Id, incoming.Id, StringComparison.Ordinal) &&
                    string.Equals(o.CompanyTaxCode, incoming.CompanyTaxCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(o.InvoiceType, incoming.InvoiceType, StringComparison.OrdinalIgnoreCase) &&
                    o.Shdon == incoming.Shdgoc.Value &&
                    string.Equals(o.Nbmst, incoming.Nbmst, StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrWhiteSpace(incoming.Khmshdgoc) ||
                     o.Khmshdon.ToString() == incoming.Khmshdgoc) &&
                    (string.IsNullOrWhiteSpace(incoming.Khhdgoc) ||
                     string.Equals(o.Khhdon, incoming.Khhdgoc, StringComparison.OrdinalIgnoreCase)));

                if (original != null)
                {
                    original.RelativeInvoiceGroupId = groupId;
                    if (incoming.Tthai == 2)
                    {
                        original.Tthai = 4;
                        original.IsNotForDeclaration = true;
                    }
                    else if (incoming.Tthai == 3)
                    {
                        original.Tthai = 5;
                    }
                }
            }
        }
    }
}
