using System.Globalization;

namespace FdiEInvoice.Core.Models;

/// <summary>One failed portal operation, with a snapshot of the invoice needed for manual verification.</summary>
public sealed record GdtInvoiceSyncIssue(
    string Operation,
    string Reason,
    string InvoiceType,
    string CompanyTaxCode,
    int InvoiceModel,
    string InvoiceSymbol,
    int InvoiceNumber,
    DateTime? InvoiceDate,
    string SellerTaxCode,
    string SellerName,
    string BuyerTaxCode,
    string BuyerName,
    string Endpoint)
{
    public static GdtInvoiceSyncIssue FromInvoice(FdiInvoiceEntity invoice, string operation,
        string reason, string endpoint) => new(
        operation, reason, invoice.InvoiceType, invoice.CompanyTaxCode,
        invoice.Khmshdon, invoice.Khhdon, invoice.Shdon, invoice.Tdlap,
        invoice.Nbmst ?? "", invoice.Nbten ?? "", invoice.Nmmst ?? "", invoice.Nmten ?? "", endpoint);

    public string DisplayName =>
        $"{(InvoiceType == "SOLD" ? "Bán ra" : "Mua vào")} · {InvoiceSymbol}/{InvoiceNumber} · {Operation}";

    public string ManualTestGuide
    {
        get
        {
            string date = InvoiceDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "(xem khoảng ngày đồng bộ)";
            string direction = InvoiceType == "SOLD" ? "bán ra" : "mua vào";
            string operation = Operation switch
            {
                "XML gốc" => "tải XML gốc của hóa đơn",
                "Chi tiết dòng hàng" => "mở hóa đơn và xem các dòng hàng/dịch vụ",
                _ => "mở hóa đơn và kiểm tra hóa đơn gốc, thay thế hoặc điều chỉnh liên quan"
            };
            return $"1. Mở https://hoadondientu.gdt.gov.vn/ và đăng nhập tài khoản của MST {CompanyTaxCode}.\n" +
                   $"2. Vào phần tra cứu hóa đơn {direction}; lọc ngày lập {date}.\n" +
                   $"3. Tìm hóa đơn theo mẫu số {InvoiceModel}, ký hiệu {InvoiceSymbol}, số {InvoiceNumber}; " +
                   $"đối chiếu MST người bán {SellerTaxCode} và MST người mua {BuyerTaxCode}.\n" +
                   $"4. Chọn đúng hóa đơn rồi thử {operation}.\n" +
                   "5. Ghi lại kết quả trên web (có tìm thấy hóa đơn không, có mở/tải được không, thông báo lỗi nếu có). " +
                   "Nếu web làm được nhưng ứng dụng lỗi, lưu ảnh màn hình và chi tiết bên dưới để đối chiếu.";
        }
    }

    public string FullDetails =>
        $"Thao tác lỗi: {Operation}\n" +
        $"Loại hóa đơn: {(InvoiceType == "SOLD" ? "Bán ra" : "Mua vào")}\n" +
        $"MST tài khoản: {CompanyTaxCode}\n" +
        $"Mẫu số: {InvoiceModel}\nKý hiệu: {InvoiceSymbol}\nSố hóa đơn: {InvoiceNumber}\n" +
        $"Ngày lập: {InvoiceDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "Chưa có"}\n" +
        $"Người bán: {SellerName} · MST {SellerTaxCode}\n" +
        $"Người mua: {BuyerName} · MST {BuyerTaxCode}\n" +
        $"Đường dẫn API: {Endpoint}\nLỗi: {Reason}\n\n" +
        $"HƯỚNG DẪN KIỂM TRA THỦ CÔNG\n{ManualTestGuide}";
}
