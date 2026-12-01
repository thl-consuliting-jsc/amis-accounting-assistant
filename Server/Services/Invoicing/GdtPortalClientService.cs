using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using AmisAssistant.Server.Models;

namespace AmisAssistant.Server.Services.Invoicing
{
    public class GdtPortalClientService
    {
        private const string GdtBaseUrl = "https://hoadondientu.gdt.gov.vn/api";
        private readonly IHttpClientFactory _httpFactory;
        private readonly XmlInvoiceParser _xmlParser;

        public GdtPortalClientService(IHttpClientFactory httpFactory, XmlInvoiceParser xmlParser)
        {
            _httpFactory = httpFactory;
            _xmlParser = xmlParser;
        }

        private HttpClient CreateGdtClient(string? token = null)
        {
            var client = _httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "vi-VN,vi;q=0.9,en-US;q=0.8,en;q=0.7");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Origin", "https://hoadondientu.gdt.gov.vn");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://hoadondientu.gdt.gov.vn/");
            client.DefaultRequestHeaders.TryAddWithoutValidation("End-Point", "/");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Action", "");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Request-Id", Guid.NewGuid().ToString());
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");
            if (!string.IsNullOrWhiteSpace(token))
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            }
            return client;
        }

        /// <summary>
        /// Lấy ảnh SVG Captcha chính thức từ Tổng cục Thuế để hiển thị lên UI cho kế toán tự nhập.
        /// </summary>
        public async Task<GdtCaptchaResult> GetCaptchaAsync()
        {
            try
            {
                var client = CreateGdtClient();
                var res = await client.GetAsync($"{GdtBaseUrl}/captcha");
                string body = await res.Content.ReadAsStringAsync();

                if (!res.IsSuccessStatusCode)
                {
                    return new GdtCaptchaResult { Success = false, Message = $"Cổng TCT phản hồi HTTP {(int)res.StatusCode}: {body}" };
                }

                using var doc = JsonDocument.Parse(body);
                return new GdtCaptchaResult
                {
                    Success = true,
                    Key = doc.RootElement.TryGetProperty("key", out var k) ? k.GetString() : "",
                    SvgContent = doc.RootElement.TryGetProperty("content", out var c) ? c.GetString() : ""
                };
            }
            catch (Exception ex)
            {
                return new GdtCaptchaResult { Success = false, Message = $"Không thể kết nối cổng Tổng cục Thuế: {ex.Message}" };
            }
        }

        /// <summary>
        /// Đăng nhập cổng hoadondientu.gdt.gov.vn bằng tài khoản + mã Captcha người dùng nhập để nhận JWT Token hợp lệ.
        /// </summary>
        public async Task<GdtLoginResult> AuthenticateAsync(GdtLoginRequest req)
        {
            try
            {
                var client = CreateGdtClient();
                var payload = JsonSerializer.Serialize(new
                {
                    username = req.Username.Trim(),
                    password = req.Password,
                    cvalue = req.CaptchaValue.Trim(),
                    ckey = req.CaptchaKey.Trim()
                });

                using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                var res = await client.PostAsync($"{GdtBaseUrl}/security-taxpayer/authenticate", content);
                string body = await res.Content.ReadAsStringAsync();

                if (!res.IsSuccessStatusCode)
                {
                    return new GdtLoginResult { Success = false, Message = $"Đăng nhập thất bại (HTTP {(int)res.StatusCode}): {body}" };
                }

                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("token", out var tok) && !string.IsNullOrWhiteSpace(tok.GetString()))
                {
                    return new GdtLoginResult { Success = true, Token = tok.GetString(), Message = "Đăng nhập cổng Hóa đơn điện tử thành công!" };
                }

                return new GdtLoginResult { Success = false, Message = "Phản hồi không chứa Token đăng nhập." };
            }
            catch (Exception ex)
            {
                return new GdtLoginResult { Success = false, Message = $"Lỗi đăng nhập cổng TCT: {ex.Message}" };
            }
        }

        /// <summary>
        /// Kéo danh sách + chi tiết + file XML hóa đơn từ hoadondientu.gdt.gov.vn bằng JWT Token phiên hợp lệ.
        /// </summary>
        public async Task<List<EInvoiceRecordDto>> FetchInvoicesAsync(
            string token,
            string companyTaxCode,
            DateTime dateFrom,
            DateTime dateTo,
            string invoiceType,
            bool includeLineDetails,
            bool downloadXml,
            string? saveFolder,
            bool requireComplete = false)
        {
            using var client = CreateGdtClient(token);
            var list = new List<EInvoiceRecordDto>();

            var queries = new List<(string Endpoint, string DetailEndpoint, string XmlEndpoint, string LocalType)>();

            bool wantIn = invoiceType == "ALL" || invoiceType == "IN" || invoiceType == "PURCHASE";
            bool wantOut = invoiceType == "ALL" || invoiceType == "OUT" || invoiceType == "SOLD";

            if (wantIn)
            {
                queries.Add(("query/invoices/purchase", "query/invoices/detail", "query/invoices/export-xml", "IN"));
                queries.Add(("sco-query/invoices/purchase", "sco-query/invoices/detail", "sco-query/invoices/export-xml", "IN"));
            }
            if (wantOut)
            {
                queries.Add(("query/invoices/sold", "query/invoices/detail", "query/invoices/export-xml", "OUT"));
                queries.Add(("sco-query/invoices/sold", "sco-query/invoices/detail", "sco-query/invoices/export-xml", "OUT"));
            }

            // Chia khoảng thời gian tối đa 30 ngày/lượt theo giới hạn của cổng TCT
            var cursor = dateFrom.Date;
            while (cursor <= dateTo.Date)
            {
                var chunkEnd = cursor.AddDays(29);
                if (chunkEnd > dateTo.Date) chunkEnd = dateTo.Date;

                string searchParam = Uri.EscapeDataString($"tdlap=ge={cursor:dd/MM/yyyy}T00:00:00;tdlap=le={chunkEnd:dd/MM/yyyy}T23:59:59");

                foreach (var q in queries)
                {
                    string? stateToken = null;
                    do
                    {
                        string url = $"{GdtBaseUrl}/{q.Endpoint}?sort=tdlap:desc,khmshdon:asc,shdon:desc&size=50&search={searchParam}";
                        if (!string.IsNullOrEmpty(stateToken))
                            url += $"&state={Uri.EscapeDataString(stateToken)}";

                        using var res = await client.GetAsync(url);
                        if (!res.IsSuccessStatusCode)
                        {
                            if (res.StatusCode == HttpStatusCode.Unauthorized)
                                throw new UnauthorizedAccessException("Token cổng Hóa đơn điện tử đã hết hạn hoặc không hợp lệ. Vui lòng đăng nhập lại.");
                            if (requireComplete)
                                throw new HttpRequestException($"Cổng TCT trả HTTP {(int)res.StatusCode} ở {q.Endpoint} ({cursor:dd/MM/yyyy}-{chunkEnd:dd/MM/yyyy}).");
                            break;
                        }

                        string body = await res.Content.ReadAsStringAsync();
                        using var doc = JsonDocument.Parse(body);

                        stateToken = doc.RootElement.TryGetProperty("state", out var stEl) && stEl.ValueKind == JsonValueKind.String
                            ? stEl.GetString()
                            : null;

                        if (!doc.RootElement.TryGetProperty("datas", out var datas) || datas.ValueKind != JsonValueKind.Array)
                        {
                            if (requireComplete) throw new InvalidDataException($"Cổng TCT không trả danh sách ở {q.Endpoint}.");
                            break;
                        }

                        var page = new List<EInvoiceRecordDto>();
                        foreach (var row in datas.EnumerateArray())
                        {
                            var dto = MapGdtJsonToDto(row, companyTaxCode, q.LocalType);
                            if (dto == null) continue;
                            page.Add(dto);
                        }

                        await Parallel.ForEachAsync(page,
                            new ParallelOptions { MaxDegreeOfParallelism = 2 },
                            async (dto, _) =>
                            {
                                if (downloadXml && !string.IsNullOrWhiteSpace(saveFolder))
                                {
                                    await TryDownloadXmlAsync(client, q.XmlEndpoint, dto, saveFolder, requireComplete);
                                }

                                if (includeLineDetails && dto.Items.Count == 0)
                                {
                                    await TryFetchLineDetailsAsync(client, q.DetailEndpoint, dto, requireComplete);
                                }
                            });
                        list.AddRange(page);
                    } while (!string.IsNullOrEmpty(stateToken));
                }

                cursor = chunkEnd.AddDays(1);
            }

            return list;
        }

        private static EInvoiceRecordDto? MapGdtJsonToDto(JsonElement row, string companyTaxCode, string localType)
        {
            string nbmst = GetJsonStr(row, "nbmst");
            string khmshdon = GetJsonStr(row, "khmshdon");
            string khhdon = GetJsonStr(row, "khhdon");
            string shdon = GetJsonStr(row, "shdon");
            if (string.IsNullOrWhiteSpace(shdon)) return null;

            DateTime invDate = DateTime.TryParse(GetJsonStr(row, "tdlap"), out var d) ? d : DateTime.Today;
            DateTime? signed = DateTime.TryParse(GetJsonStr(row, "nky"), out var sd) ? sd : null;

            int tthai = GetJsonInt(row, "tthai", 1);
            int ttxly = GetJsonInt(row, "ttxly", 5);
            string gdtId = GetJsonStr(row, "id");
            if (string.IsNullOrWhiteSpace(gdtId))
                gdtId = $"{nbmst}_{khmshdon}_{khhdon}_{shdon}";

            decimal preTax = GetJsonDec(row, "tgtcthue");
            decimal tax = GetJsonDec(row, "tgtthue");
            decimal discount = GetJsonDec(row, "ttcktmai");
            decimal fee = GetJsonDec(row, "tgtphi");
            decimal total = GetJsonDec(row, "tgtttbso");
            decimal exRate = GetJsonDec(row, "tgia");
            if (exRate <= 0) exRate = 1m;

            string nmMst = GetJsonStr(row, "nmmst");
            string nbTen = GetJsonStr(row, "nbten");
            string nmTen = GetJsonStr(row, "nmten");
            if (string.IsNullOrWhiteSpace(nmTen)) nmTen = GetJsonStr(row, "nmtnmua");

            string statusText = tthai switch
            {
                2 => "Hóa đơn thay thế",
                3 => "Hóa đơn điều chỉnh",
                4 => "Đã bị thay thế",
                5 => "Đã bị điều chỉnh",
                6 => "Đã bị hủy",
                _ => ttxly == 8 ? "HĐ máy tính tiền" : "Hóa đơn mới"
            };

            return new EInvoiceRecordDto
            {
                GdtInvoiceId = gdtId,
                InvoiceNo = shdon,
                InvoiceSymbol = $"{khmshdon}{khhdon}",
                TemplateCode = khmshdon,
                InvoiceDate = invDate,
                SignedDate = signed,
                TaxAuthorityCode = GetJsonStr(row, "mhdon"),
                InvoiceType = localType,
                PartnerCode = localType == "IN" ? nbmst : nmMst,
                PartnerName = localType == "IN" ? nbTen : nmTen,
                TaxCode = localType == "IN" ? nbmst : nmMst,
                SellerTaxCode = string.IsNullOrWhiteSpace(nbmst) && localType == "OUT" ? companyTaxCode : nbmst,
                SellerName = nbTen,
                SellerAddress = GetJsonStr(row, "nbdchi"),
                SellerBankAccount = GetJsonStr(row, "nbstkhoan"),
                SellerBankName = GetJsonStr(row, "nbtnhang"),
                BuyerTaxCode = nmMst,
                BuyerName = nmTen,
                BuyerAddress = GetJsonStr(row, "nmdchi"),
                BuyerBankAccount = GetJsonStr(row, "nmstkhoan"),
                CurrencyCode = string.IsNullOrWhiteSpace(GetJsonStr(row, "dvtte")) ? "VND" : GetJsonStr(row, "dvtte"),
                ExchangeRate = exRate,
                PreTaxAmount = preTax,
                TaxAmount = tax,
                FeeAmount = fee,
                DiscountAmount = discount,
                TotalAmount = total,
                TotalAmountInWords = GetJsonStr(row, "tgtttbchu"),
                PaymentMethod = GetJsonStr(row, "thtttoan"),
                DebitAccount = localType == "IN" ? "6427" : "131",
                CreditAccount = localType == "IN" ? "331" : "5111",
                InvoiceState = tthai,
                ProcessingStatus = ttxly,
                Status = statusText,
                IsNotForDeclaration = tthai == 4 || tthai == 6,
                RelatedOriginalSymbol = $"{GetJsonStr(row, "khmshdgoc")}{GetJsonStr(row, "khhdgoc")}",
                RelatedOriginalTemplateCode = GetJsonStr(row, "khmshdgoc"),
                RelatedOriginalNo = GetJsonStr(row, "shdgoc"),
                LookupKey = GetJsonStr(row, "traCuuKey"),
                LookupUrl = GetJsonStr(row, "traCuuUrl"),
                RawFileSource = "GDT_PORTAL",
                Month = invDate.Month,
                Year = invDate.Year
            };
        }

        private static async Task TryFetchLineDetailsAsync(HttpClient client, string detailEndpoint, EInvoiceRecordDto dto, bool requireComplete)
        {
            try
            {
                string nbmst = dto.SellerTaxCode ?? (dto.InvoiceType == "IN" ? dto.TaxCode : "");
                string khhdon = dto.InvoiceSymbol.StartsWith(dto.TemplateCode) && dto.InvoiceSymbol.Length > dto.TemplateCode.Length
                    ? dto.InvoiceSymbol[dto.TemplateCode.Length..]
                    : dto.InvoiceSymbol;

                string url = $"{GdtBaseUrl}/{detailEndpoint}?nbmst={Uri.EscapeDataString(nbmst)}&khhdon={Uri.EscapeDataString(khhdon)}&shdon={Uri.EscapeDataString(dto.InvoiceNo)}&khmshdon={Uri.EscapeDataString(dto.TemplateCode)}";
                using var res = await client.GetAsync(url);
                if (!res.IsSuccessStatusCode)
                {
                    if (requireComplete) res.EnsureSuccessStatusCode();
                    return;
                }

                string body = await res.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("hdhhdvu", out var lines) || lines.ValueKind != JsonValueKind.Array)
                {
                    if (requireComplete) throw new InvalidDataException("Cổng TCT không trả chi tiết dòng hàng.");
                    return;
                }

                int idx = 1;
                foreach (var l in lines.EnumerateArray())
                {
                    int stt = GetJsonInt(l, "stt", idx);
                    int tchat = GetJsonInt(l, "tchat", 1);
                    string ltsuat = GetJsonStr(l, "ltsuat");
                    var (label, rate) = XmlInvoiceParser.NormalizeTaxRate(ltsuat);

                    decimal preTax = GetJsonDec(l, "thtien");
                    decimal lineTax = GetJsonDec(l, "tthue");
                    if (lineTax == 0 && rate > 0 && tchat != 4)
                    {
                        lineTax = Math.Round(preTax * rate / 100m, 0, MidpointRounding.AwayFromZero);
                    }

                    dto.Items.Add(new EInvoiceItemDto
                    {
                        LineNo = stt,
                        LineNature = tchat,
                        ItemCode = GetJsonStr(l, "mhhdvu"),
                        ItemName = GetJsonStr(l, "ten"),
                        Unit = GetJsonStr(l, "dvtinh"),
                        Quantity = GetJsonDec(l, "sluong"),
                        UnitPrice = GetJsonDec(l, "dgia"),
                        DiscountRate = GetJsonDec(l, "tlckhau"),
                        DiscountAmount = GetJsonDec(l, "stckhau"),
                        TaxRateLabel = label,
                        TaxRate = rate,
                        PreTaxAmount = preTax,
                        TaxAmount = lineTax,
                        TotalAmount = preTax + lineTax
                    });
                    idx++;
                }
            }
            catch when (!requireComplete)
            {
                // Ignore individual detail failures
            }
        }

        private async Task TryDownloadXmlAsync(HttpClient client, string xmlEndpoint, EInvoiceRecordDto dto, string saveFolder, bool requireComplete)
        {
            try
            {
                string nbmst = dto.SellerTaxCode ?? (dto.InvoiceType == "IN" ? dto.TaxCode : "");
                string khhdon = dto.InvoiceSymbol.StartsWith(dto.TemplateCode) && dto.InvoiceSymbol.Length > dto.TemplateCode.Length
                    ? dto.InvoiceSymbol[dto.TemplateCode.Length..]
                    : dto.InvoiceSymbol;

                string url = $"{GdtBaseUrl}/{xmlEndpoint}?nbmst={Uri.EscapeDataString(nbmst)}&khhdon={Uri.EscapeDataString(khhdon)}&shdon={Uri.EscapeDataString(dto.InvoiceNo)}&khmshdon={Uri.EscapeDataString(dto.TemplateCode)}";
                using var res = await client.GetAsync(url);
                if (!res.IsSuccessStatusCode)
                {
                    if (requireComplete) res.EnsureSuccessStatusCode();
                    return;
                }

                byte[] zipBytes = await res.Content.ReadAsByteArrayAsync();
                if (zipBytes.Length == 0)
                {
                    if (requireComplete) throw new InvalidDataException("Cổng TCT trả XML rỗng.");
                    return;
                }

                using var ms = new MemoryStream(zipBytes);
                var parsed = _xmlParser.ParseFromStream(ms, $"{dto.InvoiceSymbol}_{dto.InvoiceNo}.zip", dto.BuyerTaxCode ?? "", saveFolder, dto.InvoiceType);
                if (parsed.Count > 0)
                {
                    dto.XmlFilePath = parsed[0].XmlFilePath;
                    if (dto.Items.Count == 0 && parsed[0].Items.Count > 0)
                    {
                        dto.Items = parsed[0].Items;
                    }
                }
                else if (requireComplete) throw new InvalidDataException("Không đọc được XML từ Cổng TCT.");
            }
            catch when (!requireComplete)
            {
                // Ignore XML download failure when GDT omits zip
            }
        }

        /// <summary>
        /// Kiểm tra thông tin doanh nghiệp và trạng thái hoạt động công khai (masothue.com / vietqr API công khai).
        /// </summary>
        public async Task<PartnerTaxCacheDto> LookupTaxpayerPublicAsync(string taxCode)
        {
            var result = new PartnerTaxCacheDto
            {
                TaxCode = taxCode.Trim(),
                TaxStatus = "Chưa xác minh",
                IsRisky = false,
                LastCheckedAt = DateTime.UtcNow
            };

            try
            {
                var client = _httpFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(8);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/130.0.0.0 Safari/537.36");

                // 1. Tra cứu chuẩn từ VietQR Business API
                var res = await client.GetAsync($"https://api.vietqr.io/v2/business/{Uri.EscapeDataString(result.TaxCode)}");
                if (res.IsSuccessStatusCode)
                {
                    string json = await res.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("code", out var code) && code.GetString() == "00" &&
                        doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
                    {
                        result.CompanyName = GetJsonStr(data, "name");
                        result.Address = GetJsonStr(data, "address");
                        result.TaxStatus = "NNT đang hoạt động";
                        result.IsRisky = false;
                        return result;
                    }
                }

                // 2. Fallback: tra cứu trạng thái công khai trên masothue.com
                var mstRes = await client.GetAsync($"https://masothue.com/Search/?q={Uri.EscapeDataString(result.TaxCode)}&type=auto");
                if (mstRes.IsSuccessStatusCode)
                {
                    string html = await mstRes.Content.ReadAsStringAsync();
                    if (html.Contains("Ngừng hoạt động", StringComparison.OrdinalIgnoreCase) ||
                        html.Contains("không hoạt động tại địa chỉ", StringComparison.OrdinalIgnoreCase) ||
                        html.Contains("đã đóng MST", StringComparison.OrdinalIgnoreCase))
                    {
                        result.TaxStatus = "NNT ngừng hoạt động / Rủi ro";
                        result.IsRisky = true;
                    }
                    else if (html.Contains("Đang hoạt động", StringComparison.OrdinalIgnoreCase))
                    {
                        result.TaxStatus = "NNT đang hoạt động";
                        result.IsRisky = false;
                    }
                }
            }
            catch
            {
                // Fallback gracefully
            }

            return result;
        }

        private static string GetJsonStr(JsonElement el, string prop)
        {
            if (el.TryGetProperty(prop, out var val))
            {
                if (val.ValueKind == JsonValueKind.String) return val.GetString() ?? "";
                if (val.ValueKind == JsonValueKind.Number) return val.GetRawText();
            }
            return "";
        }

        private static int GetJsonInt(JsonElement el, string prop, int defVal)
        {
            if (el.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int i))
                return i;
            return defVal;
        }

        private static decimal GetJsonDec(JsonElement el, string prop)
        {
            if (el.TryGetProperty(prop, out var val))
            {
                if (val.ValueKind == JsonValueKind.Number && val.TryGetDecimal(out decimal d)) return d;
                if (val.ValueKind == JsonValueKind.String && decimal.TryParse(val.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var d2)) return d2;
            }
            return 0m;
        }
    }
}
