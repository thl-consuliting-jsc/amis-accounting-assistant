using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using AmisAssistant.Server.Models;

namespace AmisAssistant.Server.Services.Invoicing
{
    public class XmlInvoiceParser
    {
        public List<EInvoiceRecordDto> ParseFromStream(
            Stream stream,
            string fileName,
            string companyTaxCode,
            string? saveFolder = null,
            string? forcedInvoiceType = null)
        {
            var results = new List<EInvoiceRecordDto>();
            string ext = Path.GetExtension(fileName).ToLowerInvariant();

            if (ext == ".zip")
            {
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
                foreach (var entry in archive.Entries)
                {
                    if (entry.Length == 0) continue;
                    string entryExt = Path.GetExtension(entry.Name).ToLowerInvariant();
                    if (entryExt == ".xml" || entryExt == ".zip")
                    {
                        using var ms = new MemoryStream();
                        using (var es = entry.Open())
                        {
                            es.CopyTo(ms);
                        }
                        ms.Position = 0;
                        results.AddRange(ParseFromStream(ms, entry.Name, companyTaxCode, saveFolder, forcedInvoiceType));
                    }
                }
                return results;
            }

            if (ext == ".xml")
            {
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                byte[] bytes = ms.ToArray();
                ms.Position = 0;

                var record = ParseSingleXml(ms, fileName, companyTaxCode, forcedInvoiceType);
                if (record != null)
                {
                    if (!string.IsNullOrWhiteSpace(saveFolder))
                    {
                        try
                        {
                            string subDir = Path.Combine(
                                saveFolder,
                                "xml",
                                $"{record.Year}_{record.Month:D2}",
                                record.InvoiceType);
                            Directory.CreateDirectory(subDir);
                            string safeFile = $"{record.InvoiceSymbol}_{record.InvoiceNo}_{Path.GetFileName(fileName)}";
                            foreach (char c in Path.GetInvalidFileNameChars())
                                safeFile = safeFile.Replace(c, '_');
                            string fullPath = Path.Combine(subDir, safeFile);
                            File.WriteAllBytes(fullPath, bytes);
                            record.XmlFilePath = fullPath;
                        }
                        catch
                        {
                            // Ignore file write errors, DB record still valid
                        }
                    }
                    results.Add(record);
                }
            }

            return results;
        }

        public EInvoiceRecordDto? ParseSingleXml(
            Stream xmlStream,
            string sourceName,
            string companyTaxCode,
            string? forcedInvoiceType = null)
        {
            var doc = XDocument.Load(xmlStream);
            var hdon = FindDescendant(doc.Root, "HDon") ?? doc.Root;
            if (hdon == null) return null;

            var dlhdon = FindDescendant(hdon, "DLHDon") ?? hdon;
            var ttchung = FindDescendant(dlhdon, "TTChung");
            var ndhdon = FindDescendant(dlhdon, "NDHDon");
            if (ttchung == null && ndhdon == null) return null;

            var nban = FindDescendant(ndhdon, "NBan");
            var nmua = FindDescendant(ndhdon, "NMua");
            var ttoan = FindDescendant(ndhdon, "TToan");
            var dshhdvu = FindDescendant(ndhdon, "DSHHDVu");
            var ttkhac = FindDescendant(ttchung, "TTKhac");

            string templateCode = GetVal(ttchung, "KHMSHDon");
            string symbol = GetVal(ttchung, "KHHDon");
            string invNo = GetVal(ttchung, "SHDon");
            DateTime invDate = ParseDate(GetVal(ttchung, "NLap")) ?? DateTime.Today;
            string currency = GetVal(ttchung, "DVTTe");
            if (string.IsNullOrWhiteSpace(currency)) currency = "VND";
            decimal exRate = ParseDec(GetVal(ttchung, "TGia"));
            if (exRate <= 0) exRate = 1m;
            string paymentMethod = GetVal(ttchung, "HTTToan");

            // Thông tin hóa đơn liên quan (Điều chỉnh / Thay thế theo NĐ123)
            var tthdlquan = FindDescendant(ttchung, "TTHDLQuan");
            int invState = 1;
            string? origSymbol = null;
            string? origNo = null;
            if (tthdlquan != null)
            {
                string tchatLq = GetVal(tthdlquan, "TChat");
                if (tchatLq == "1") invState = 2; // Thay thế
                else if (tchatLq == "2") invState = 3; // Điều chỉnh
                origSymbol = GetVal(tthdlquan, "KHHDonHDGoc");
                origNo = GetVal(tthdlquan, "SHDonHDGoc");
                if (string.IsNullOrWhiteSpace(origSymbol)) origSymbol = GetVal(tthdlquan, "KHHDon");
                if (string.IsNullOrWhiteSpace(origNo)) origNo = GetVal(tthdlquan, "SHDon");
            }

            // Mã cơ quan thuế & ngày ký
            string mccqt = GetVal(hdon, "MCCQT");
            DateTime? signedDate = ParseDate(GetVal(hdon, "SigningTime"));

            string nbMst = GetVal(nban, "MST");
            string nbTen = GetVal(nban, "Ten");
            string nbDchi = GetVal(nban, "DChi");
            string nbStk = GetVal(nban, "STKNHang");
            string nbBank = GetVal(nban, "TNHang");

            string nmMst = GetVal(nmua, "MST");
            string nmTen = GetVal(nmua, "Ten");
            if (string.IsNullOrWhiteSpace(nmTen)) nmTen = GetVal(nmua, "HVTNMHang");
            string nmDchi = GetVal(nmua, "DChi");
            string nmStk = GetVal(nmua, "STKNHang");

            // Tự xác định IN (Mua vào) hay OUT (Bán ra) dựa vào MST công ty
            string normComp = (companyTaxCode ?? "").Trim();
            string invType = !string.IsNullOrWhiteSpace(forcedInvoiceType)
                ? forcedInvoiceType
                : (!string.IsNullOrWhiteSpace(normComp) && nbMst.Equals(normComp, StringComparison.OrdinalIgnoreCase)
                    ? "OUT"
                    : "IN");

            decimal preTax = ParseDec(GetVal(ttoan, "TgTCThue"));
            decimal taxAmt = ParseDec(GetVal(ttoan, "TgTThue"));
            decimal discountAmt = ParseDec(GetVal(ttoan, "TTCKTMai"));
            decimal totalAmt = ParseDec(GetVal(ttoan, "TgTTTBSo"));
            decimal feeAmt = 0m;
            var tltPhi = FindDescendant(ttoan, "DSLPhi");
            if (tltPhi != null)
            {
                foreach (var lphi in FindDescendants(tltPhi, "LPhi"))
                {
                    feeAmt += ParseDec(GetVal(lphi, "TPhi"));
                }
            }

            var items = new List<EInvoiceItemDto>();
            if (dshhdvu != null)
            {
                int idx = 1;
                foreach (var hhdvu in FindDescendants(dshhdvu, "HHDVu"))
                {
                    int stt = (int)ParseDec(GetVal(hhdvu, "STT"));
                    if (stt <= 0) stt = idx;
                    int tchat = (int)ParseDec(GetVal(hhdvu, "TChat"));
                    if (tchat <= 0) tchat = 1;

                    string tsuatStr = GetVal(hhdvu, "TSuat");
                    var (label, numericRate) = NormalizeTaxRate(tsuatStr);

                    decimal sl = ParseDec(GetVal(hhdvu, "SLuong"));
                    decimal dg = ParseDec(GetVal(hhdvu, "DGia"));
                    decimal thtien = ParseDec(GetVal(hhdvu, "ThTien"));
                    decimal tlck = ParseDec(GetVal(hhdvu, "TLCKhau"));
                    decimal stck = ParseDec(GetVal(hhdvu, "STCKhau"));

                    // Một số hóa đơn để TThue trong TTKhac của HHDVu
                    decimal lineTax = ParseDec(GetVal(hhdvu, "TThue"));
                    if (lineTax == 0)
                    {
                        lineTax = FindExtraDecimal(hhdvu, "TThue", "Tiền thuế");
                    }
                    if (lineTax == 0 && numericRate > 0 && tchat != 4)
                    {
                        lineTax = Math.Round(thtien * numericRate / 100m, 0, MidpointRounding.AwayFromZero);
                    }

                    items.Add(new EInvoiceItemDto
                    {
                        LineNo = stt,
                        LineNature = tchat,
                        ItemCode = GetVal(hhdvu, "MHHDVu"),
                        ItemName = GetVal(hhdvu, "THHDVu"),
                        Unit = GetVal(hhdvu, "DVTinh"),
                        Quantity = sl,
                        UnitPrice = dg,
                        DiscountRate = tlck,
                        DiscountAmount = stck,
                        TaxRateLabel = label,
                        TaxRate = numericRate,
                        PreTaxAmount = thtien,
                        TaxAmount = lineTax,
                        TotalAmount = thtien + lineTax
                    });
                    idx++;
                }
            }

            if (preTax == 0 && items.Count > 0)
            {
                preTax = items.Where(i => i.LineNature != 4).Sum(i => i.PreTaxAmount);
            }
            if (taxAmt == 0 && items.Count > 0)
            {
                taxAmt = items.Where(i => i.LineNature != 4).Sum(i => i.TaxAmount);
            }
            if (totalAmt == 0)
            {
                totalAmt = preTax + taxAmt + feeAmt - discountAmt;
            }

            string statusText = invState switch
            {
                2 => "Hóa đơn thay thế",
                3 => "Hóa đơn điều chỉnh",
                4 => "Đã bị thay thế",
                5 => "Đã bị điều chỉnh",
                6 => "Đã bị hủy",
                _ => "Hóa đơn mới"
            };

            return new EInvoiceRecordDto
            {
                InvoiceNo = invNo,
                InvoiceSymbol = $"{templateCode}{symbol}",
                TemplateCode = templateCode,
                InvoiceDate = invDate,
                SignedDate = signedDate,
                TaxAuthorityCode = mccqt,
                InvoiceType = invType,
                PartnerCode = invType == "IN" ? nbMst : nmMst,
                PartnerName = invType == "IN" ? nbTen : nmTen,
                TaxCode = invType == "IN" ? nbMst : nmMst,
                SellerTaxCode = nbMst,
                SellerName = nbTen,
                SellerAddress = nbDchi,
                SellerBankAccount = nbStk,
                SellerBankName = nbBank,
                BuyerTaxCode = nmMst,
                BuyerName = nmTen,
                BuyerAddress = nmDchi,
                BuyerBankAccount = nmStk,
                CurrencyCode = currency,
                ExchangeRate = exRate,
                PreTaxAmount = preTax,
                TaxAmount = taxAmt,
                FeeAmount = feeAmt,
                DiscountAmount = discountAmt,
                TotalAmount = totalAmt,
                TotalAmountInWords = GetVal(ttoan, "TgTTTBChu"),
                PaymentMethod = paymentMethod,
                DebitAccount = invType == "IN" ? "6427" : "131",
                CreditAccount = invType == "IN" ? "331" : "5111",
                InvoiceState = invState,
                Status = statusText,
                IsNotForDeclaration = invState == 4 || invState == 6,
                RelatedOriginalSymbol = origSymbol,
                RelatedOriginalTemplateCode = GetVal(tthdlquan, "KHMSHDonHDGoc"),
                RelatedOriginalNo = origNo,
                LookupKey = FindExtraText(ttkhac, "Mã tra cứu", "Ma tra cuu", "TraCuuKey"),
                LookupUrl = FindExtraText(ttkhac, "Đường dẫn tra cứu", "Duong dan tra cuu", "TraCuuUrl"),
                RawFileSource = Path.GetFileName(sourceName),
                Month = invDate.Month,
                Year = invDate.Year,
                Items = items
            };
        }

        public static (string Label, decimal Rate) NormalizeTaxRate(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return ("10%", 10m);
            string s = raw.Trim().ToUpperInvariant();
            if (s.Contains("KCT")) return ("KCT", 0m);
            if (s.Contains("KKKNT")) return ("KKKNT", 0m);
            if (s.Contains("KHAC")) return ("KHAC", 0m);

            string numOnly = s.Replace("%", "").Trim();
            if (decimal.TryParse(numOnly, NumberStyles.Any, CultureInfo.InvariantCulture, out var rate))
            {
                if (rate > 0 && rate < 1) rate *= 100m;
                return ($"{rate:0.#}%", rate);
            }
            return (s, 0m);
        }

        private static XElement? FindDescendant(XElement? parent, string localName)
        {
            if (parent == null) return null;
            return parent.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));
        }

        private static IEnumerable<XElement> FindDescendants(XElement? parent, string localName)
        {
            if (parent == null) return Enumerable.Empty<XElement>();
            return parent.Descendants().Where(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));
        }

        private static string GetVal(XElement? parent, string localName)
        {
            if (parent == null) return "";
            var el = parent.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))
                  ?? parent.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));
            return el?.Value.Trim() ?? "";
        }

        private static decimal FindExtraDecimal(XElement hhdvu, params string[] keys)
        {
            var ttkhac = FindDescendant(hhdvu, "TTKhac");
            if (ttkhac == null) return 0m;
            foreach (var ttin in FindDescendants(ttkhac, "TTin"))
            {
                string ttruong = GetVal(ttin, "TTruong");
                if (keys.Any(k => ttruong.Contains(k, StringComparison.OrdinalIgnoreCase)))
                {
                    return ParseDec(GetVal(ttin, "DLieu"));
                }
            }
            return 0m;
        }

        private static string? FindExtraText(XElement? ttKhac, params string[] keys)
        {
            if (ttKhac == null) return null;
            foreach (var info in FindDescendants(ttKhac, "TTin"))
            {
                var name = GetVal(info, "TTruong");
                if (keys.Any(key => name.Contains(key, StringComparison.OrdinalIgnoreCase)))
                    return GetVal(info, "DLieu");
            }
            return null;
        }

        private static decimal ParseDec(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0m;
            if (decimal.TryParse(raw.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var val))
                return val;
            return 0m;
        }

        private static DateTime? ParseDate(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            if (DateTime.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
                return dt;
            if (DateTime.TryParseExact(raw.Trim(), new[] { "yyyy-MM-dd", "dd/MM/yyyy", "yyyy-MM-ddTHH:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                return dt;
            return null;
        }
    }
}
