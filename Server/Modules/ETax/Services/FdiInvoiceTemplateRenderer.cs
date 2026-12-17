using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services;

/// <summary>Fills the invoice layout extracted from FDI with invoice-specific values.</summary>
public static class FdiInvoiceTemplateRenderer
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private static readonly Regex UnfilledToken = new(@"\{\{[A-Z_]+\}\}", RegexOptions.Compiled);

    public static string Render(FdiInvoiceDto inv)
    {
        string template = ReadTemplate("FdiInvoiceTemplate.html");
        string itemTemplate = ReadTemplate("FdiInvoiceItemRow.html");
        string taxTemplate = ReadTemplate("FdiInvoiceTaxRow.html");
        XDocument? xml = null;
        if (!string.IsNullOrWhiteSpace(inv.SourceXmlPath) && File.Exists(inv.SourceXmlPath))
            xml = XDocument.Load(inv.SourceXmlPath);

        static string? X(XContainer? parent, string name) => parent?.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value;
        static XElement? Child(XContainer? parent, string name) => parent?.Descendants().FirstOrDefault(e => e.Name.LocalName == name);
        static string DateText(DateTime? value) => value.HasValue ? FdiInvoiceAuditEngine.SafeDate(value) : "";
        static string Number(double? value) => value.HasValue ? value.Value.ToString("#,##0.##", Vi) : "";
        var general = Child(xml, "TTChung");
        var seller = Child(xml, "NBan");
        var buyer = Child(xml, "NMua");
        var totals = Child(xml, "TToan");
        string totalWords = X(totals, "TgTTTBChu") ?? inv.Tgtttbchu ?? "";
        string signSubject = X(Child(Child(xml, "DSCKS"), "NBan"), "X509SubjectName") ?? inv.Nbten ?? "";
        string signTime = X(Child(Child(xml, "DSCKS"), "NBan"), "SigningTime") ?? inv.Nky ?? "";
        var original = inv.RelativeInvoices.FirstOrDefault(r => r.Shdgoc == null);
        int? originalNumber = original?.Shdon > 0 ? original.Shdon : inv.Shdgoc;
        string relatedNote = "";
        if (inv.Tthai is 2 or 3 && originalNumber.HasValue)
        {
            string action = inv.Tthai == 2 ? "Thay thế" : "Điều chỉnh";
            string originalDate = original?.Tdlap.HasValue == true
                ? ", ngày lập <b>" + Escape(DateText(original.Tdlap)) + "</b>" : "";
            relatedNote = "<div class=\"mg-bottom\"><span>" + action +
                " cho ký hiệu mẫu số hóa đơn </span><b>" + Escape(inv.Khmshdgoc ?? inv.Khmshdon.ToString(Vi)) +
                "</b>, ký hiệu hóa đơn <b>" + Escape(inv.Khhdgoc ?? inv.Khhdon) +
                "</b>, số hóa đơn <b>" + originalNumber.Value.ToString(Vi) + "</b>" +
                originalDate + "</div>";
        }

        var items = new List<string>();
        int index = 0;
        foreach (var item in inv.Hdhhdvu.OrderBy(i => i.Sxep ?? i.Stt ?? int.MaxValue))
        {
            index++;
            items.Add(Fill(itemTemplate, new Dictionary<string, string>
            {
                ["ITEM_INDEX"] = index.ToString(Vi),
                ["ITEM_NATURE"] = item.Tchat switch { 2 => "Khuyến mại", 3 => "Chiết khấu thương mại", 4 => "Không tính tiền", _ => "Hàng hóa, dịch vụ" },
                ["ITEM_NAME"] = item.Ten ?? "",
                ["ITEM_UNIT"] = item.Dvtinh ?? "",
                ["ITEM_QUANTITY"] = Number(item.Sluong),
                ["ITEM_PRICE"] = Number(item.Dgia),
                ["ITEM_DISCOUNT"] = Number(item.Tlckhau),
                ["ITEM_TAX_RATE"] = item.Ltsuat ?? (item.Tsuat.HasValue ? Number(item.Tsuat.Value * 100) + "%" : ""),
                ["ITEM_AMOUNT"] = Number(item.Thtien)
            }));
        }

        var taxes = new List<string>();
        var xmlRates = Child(totals, "THTTLTSuat")?.Elements().Where(e => e.Name.LocalName == "LTSuat").ToList();
        if (xmlRates is { Count: > 0 })
        {
            foreach (var rate in xmlRates)
                taxes.Add(Fill(taxTemplate, new Dictionary<string, string>
                {
                    ["TAX_RATE"] = X(rate, "TSuat") ?? "",
                    ["TAX_BASE"] = FormatXmlNumber(X(rate, "ThTien")),
                    ["TAX_AMOUNT"] = FormatXmlNumber(X(rate, "TThue"))
                }));
        }
        else
        {
            foreach (var group in inv.Hdhhdvu.GroupBy(i => i.Ltsuat ?? (i.Tsuat.HasValue ? Number(i.Tsuat.Value * 100) + "%" : "")))
                taxes.Add(Fill(taxTemplate, new Dictionary<string, string>
                {
                    ["TAX_RATE"] = group.Key,
                    ["TAX_BASE"] = Number(group.Sum(i => i.Thtien)),
                    ["TAX_AMOUNT"] = Number(group.Sum(i => i.Tthue ?? 0))
                }));
        }

        var values = new Dictionary<string, string>
        {
            ["KHMSHDON"] = inv.Khmshdon.ToString(Vi), ["KHHDON"] = inv.Khhdon,
            ["SHDON"] = inv.Shdon.ToString(Vi),
            ["TDLAP"] = inv.Tdlap.HasValue
                ? $"Ngày {inv.Tdlap.Value:dd} tháng {inv.Tdlap.Value:MM} năm {inv.Tdlap.Value:yyyy}" : "",
            ["RELATED_NOTE"] = relatedNote,
            ["MHDON"] = inv.Mhdon ?? "", ["NBTEN"] = inv.Nbten ?? "",
            ["NBMST"] = inv.Nbmst ?? "", ["NBDCHI"] = inv.Nbdchi ?? "",
            ["NBMCUAHANG"] = X(seller, "MCuaHang") ?? "",
            ["NBTCUAHANG"] = X(seller, "TCuaHang") ?? "",
            ["NBSDTHOAI"] = X(seller, "SDThoai") ?? inv.Nbsdthoai ?? "",
            ["NBSTKHOAN"] = inv.Nbstkhoan ?? X(seller, "STKhoan") ?? "",
            ["NBTNHANG"] = inv.Nbtnhang ?? X(seller, "TNHang") ?? "",
            ["NMTEN"] = inv.Nmten ?? "", ["NMTNMUA"] = inv.Nmtnmua ?? "",
            ["NMMST"] = inv.Nmmst ?? "", ["NMMDVQHNSACH"] = X(buyer, "MDVQHNSach") ?? "",
            ["NMCMND"] = inv.Nmcmnd ?? "", ["NMSHCHIEU"] = X(buyer, "SHChieu") ?? "",
            ["NMDCHI"] = inv.Nmdchi ?? "", ["NMSTKHOAN"] = inv.Nmstkhoan ?? "",
            ["THTTTOAN"] = inv.Thtttoan ?? X(general, "HTTToan") ?? "",
            ["TGTCTHUE"] = Number(inv.Tgtcthue), ["TGTTHUE"] = Number(inv.Tgtthue),
            ["TGTPHI"] = Number(inv.Tgtphi), ["TTCKTMAI"] = Number(inv.Ttcktmai),
            ["TGTTTBSO"] = Number(inv.Tgtttbso), ["TGTTTBCHU"] = totalWords,
            ["SIGN_SUBJECT"] = signSubject, ["SIGN_TIME"] = signTime,
            ["QRCODE"] = ""
        };
        values["ITEM_ROWS"] = string.Join("\n", items);
        values["TAX_ROWS"] = string.Join("\n", taxes);
        string html = Fill(template, values, new HashSet<string> { "ITEM_ROWS", "TAX_ROWS", "RELATED_NOTE" });
        if (UnfilledToken.IsMatch(html)) throw new InvalidDataException("Mẫu HTML còn biến chưa được điền.");
        return html;
    }

    private static string FormatXmlNumber(string? text) =>
        double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var n)
            ? n.ToString("#,##0.##", Vi) : text ?? "";

    private static string Fill(string template, Dictionary<string, string> values, HashSet<string>? raw = null) =>
        UnfilledToken.Replace(template, match =>
        {
            string key = match.Value[2..^2];
            if (!values.TryGetValue(key, out string? value))
                throw new InvalidDataException($"Thiếu giá trị cho biến {key} trong mẫu hóa đơn.");
            return raw?.Contains(key) == true ? value : Escape(value);
        });

    private static string Escape(string value) => value.Replace("&", "&amp;")
        .Replace("<", "&lt;").Replace(">", "&gt;")
        .Replace("\"", "&quot;").Replace("'", "&#39;");

    private static string ReadTemplate(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "FdiEInvoiceTemplates", name);
        if (!File.Exists(path)) throw new FileNotFoundException($"Không tìm thấy mẫu hóa đơn: {path}", path);
        return File.ReadAllText(path);
    }
}
