using System.Globalization;
using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.CFlow.Contracts;
using AmisAssistant.Server.Modules.CFlow.Domain;
using AmisAssistant.Server.Modules.CFlow.Infrastructure;

namespace AmisAssistant.Server.Modules.CFlow.Application;

internal sealed class ContractChain(ICFlowRepository repo, IReadOnlyList<ContractRowDto>? preview=null, List<ContractMilestoneRowDto>? additions=null)
{
    private static string Norm(string? text) => ContractValidator.NormalizeAscii(text);
    private static string Digits(string? text) => Regex.Replace(text ?? "", "[^0-9]", "");
    private static string Field(string text, string expression) =>
        Regex.Match(text, expression, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)).Groups[1].Value.Trim();
    private static decimal Money(string text) => decimal.TryParse(Digits(text), out var n) ? n : 0;
    private static string Key(string? value) => ContractValidator.NormalizeContractNo(value).Replace('Đ','D');

    private async Task<ContractRowDto?> Parent(string mst, string number, CancellationToken ct)
    {
        if (Key(number).Length == 0) return null;
        var rows = (preview ?? await repo.GetContractsAsync(mst, ct)).Where(c => c.CompanyTaxCode == mst &&
            c.DocType == "HDKT" && c.ApprovedAtUtc != null && Key(c.ContractNo) == Key(number)).Take(2).ToList();
        return rows.Count == 1 ? rows[0] : null;
    }

    private async Task<ContractMilestoneRowDto[]> Acceptances(ContractRowDto parent, CancellationToken ct) =>
        (await repo.GetMilestonesAsync(parent.CompanyTaxCode, parent.Id, ct)).Concat(additions ?? []).DistinctBy(m=>m.Id)
        .Where(m => m.ContractId == parent.Id && m.CompanyTaxCode == parent.CompanyTaxCode &&
            m.DocType is "BBNT" or "QT" && m.Status is "APPROVED" or "PAID").ToArray();

    public async Task<ContractRowDto> ValidateAsync(string mst, ApproveContractRequest r, CancellationToken ct)
    {
        var p = await Parent(mst,r.ContractNo,ct);
        if (p == null || p.Id != r.ContractId)
            throw new ArgumentException("Chưa liên kết đúng một hợp đồng gốc đã duyệt của MST này. Chọn lại PDF sau khi duyệt hợp đồng.");
        if (p.Direction != r.Direction || !string.Equals(p.ProjectCode, r.ProjectCode?.Trim(), StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(r.ProjectCode) || Digits(p.PartnerTaxCode) != Digits(r.PartnerTaxCode)
            || Digits(r.PartnerTaxCode) == Digits(mst) || string.IsNullOrWhiteSpace(r.PartnerName))
            throw new ArgumentException("Kiểm tra lại MST đối tác, chiều giao dịch và mã vụ việc so với hợp đồng gốc.");
        if (!DateOnly.TryParseExact(r.ContractDate,"yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,out var day)
            || p.ContractDate is DateTime signed && day < DateOnly.FromDateTime(signed))
            throw new ArgumentException("Ngày chứng từ thiếu hoặc trước ngày hợp đồng.");
        if (r.TotalAmount <= 0 || r.PreTaxAmount <= 0 || r.VatAmount < 0 ||
            r.TotalAmount != r.PreTaxAmount + r.VatAmount || r.VatRate is < 0 or > 100 ||
            Math.Round(r.PreTaxAmount * r.VatRate / 100m, MidpointRounding.AwayFromZero) != r.VatAmount)
            throw new ArgumentException("Số tiền, thuế suất hoặc tổng thanh toán chưa khớp.");
        if (r.DocType.Trim().Equals("DNTT",StringComparison.OrdinalIgnoreCase) && p.Direction == "PURCHASE" && Digits(p.PartnerBankAccount).Length > 0 &&
            Digits(p.PartnerBankAccount) != Digits(r.PartnerBankAccount))
            throw new ArgumentException("Tài khoản thụ hưởng khác hợp đồng. Hãy xác minh lại trước khi duyệt.");
        if (r.LinkedMilestoneId != null && !(await Acceptances(p,ct)).Any(a => a.Id == r.LinkedMilestoneId &&
            a.AcceptedTotal == r.TotalAmount && (a.DocDate == null || DateOnly.FromDateTime(a.DocDate.Value) <= day)))
            throw new ArgumentException("Biên bản nghiệm thu không còn khớp với đề nghị. Hãy đọc lại hồ sơ.");
        if (!r.ReviewedWarnings) throw new ArgumentException("Xác nhận đã đối chiếu chứng từ với hồ sơ gốc trước khi lưu.");
        return p;
    }

    public async Task<ExtractedContractDraft> ResolveAsync(string mst, ExtractedContractDraft d,
        string text, CancellationToken ct)
    {
        var src = d.Sources;
        var warnings = new List<string>();
        if (preview != null && d.Sources.GetValueOrDefault("totalAmount")=="rule") warnings.Add("Tổng tiền tính từ giá trị trước thuế và thuế suất. Kiểm tra bản gốc.");
        void Warn(string key, string message)
        {
            warnings.Add(message);
            if (!d.ConflictFields.Contains(key)) d.ConflictFields.Add(key);
        }
        var header = Norm(text[..Math.Min(text.Length, 500)]);
        var kind = header.Contains("DE NGHI THANH TOAN") ? "DNTT" :
            header.Contains("BIEN BAN NGHIEM THU") && !header.Contains("HOP DONG KINH TE SO") ? "BBNT" : d.DocType;
        if (header.Contains("BIEN BAN NGHIEM THU") && header.IndexOf("BIEN BAN NGHIEM THU",StringComparison.Ordinal) <
            header.IndexOf("CAN CU",StringComparison.Ordinal) && kind != "DNTT") kind = "BBNT";
        bool request = kind == "DNTT";
        bool child = kind is "BBNT" or "DNTT" or "QT";
        src["docType"] = header.Contains(request ? "DE NGHI THANH TOAN" : child ? "BIEN BAN NGHIEM THU" : "HOP DONG KINH TE") ? "pdf" : "rule";
        src["contractDate"] = "rule";
        src["stageName"] = src["costBucket"] = src["direction"] = "rule";
        if (d.SuggestedProjectCode.Length > 0) src["projectCode"] = "a3";
        if (d.PartnerName.Length > 0 && !Norm(text).Contains(Norm(d.PartnerName))) src["partnerName"] = "rule";
        if (!child)
        {
            if (Regex.IsMatch(text, @"(?i)hôm nay[, ]+ngày")) src["contractDate"]="pdf";
            return d;
        }
        var flat = Regex.Replace(text, @"\s+", " ");
        var date = Regex.Match(flat, request ? @"(?i),\s*ngày (\d{1,2}) tháng (\d{1,2}) năm (\d{4})" :
            @"(?i)(?:Bắt đầu|Kết thúc|Thời gian nghiệm thu).{0,50}?ngày (\d{1,2}) tháng (\d{1,2}) năm (\d{4})");
        if (date.Success)
        {
            d = d with { ContractDate = $"{date.Groups[3]}-{date.Groups[2].Value.PadLeft(2,'0')}-{date.Groups[1].Value.PadLeft(2,'0')}" };
            src["contractDate"] = "pdf";
        }
        var number = Field(flat,@"Hợp đồng(?: kinh tế)? (?:số )?số\s*:\s*([\p{L}0-9/_.-]+)");
        d = d with { ContractNo = number.Length > 0 ? number : d.ContractNo, DocType = kind,
            StageName = request ? "Đề nghị thanh toán" : Norm(flat).Contains("QUYET TOAN") ? "Nghiệm thu quyết toán và bàn giao" : "Nghiệm thu bàn giao" };
        if (request)
        {
            var amount = Money(Field(flat, @"(?:số tiền|cần thanh toán|đề nghị thanh toán)[^:]{0,260}?(?:là|thanh toán)\s*:?\s*([\d.,]{5,24})\s*đ"));
            string account = Digits(Field(flat,@"(?:tài khoản số|số tài khoản|STK)\s*:\s*([\d ]{5,30})"));
            var bank = Field(text,@"(?:tài khoản số|số tài khoản|STK)[^\r\n]*?tại\s+([^\r\n]+)");
            bank = Regex.Replace(bank,@"\s+\d\s*$","").Replace("chỉ nhánh","chi nhánh");
            d = d with { TotalAmount = amount > 0 ? amount : d.TotalAmount,
                PartnerBankAccount = account, PartnerBankName = bank };
            if (Regex.IsMatch(flat,@"(?i)ký ngày\s+tháng\s+năm"))
                Warn("stageName","Đề nghị để trống ngày, tháng ký biên bản nghiệm thu. Kiểm tra bản gốc.");
        }
        else
        {
            if (Norm(flat).Contains("BAO HANH") && Norm(flat).Contains("MOT NAM KE TU NGAY KY"))
                d = d with { WarrantyMonths = 12 };
            d = d with { SiteAddress = d.SiteAddress.TrimEnd(' ',':','|').Replace("Thành Phó","Thành Phố") };
            if (Norm(flat).Contains("CHU DAU TU BEN B") && Norm(flat).Contains("NHA THAU BEN A") &&
                Regex.IsMatch(Norm(flat), @"BEN B .{0,60}BAO HANH") && Regex.IsMatch(Norm(flat), @"BEN A .{0,60}TAI CHINH"))
                Warn("direction","Biên bản ghi chủ đầu tư bên B chịu bảo hành và nhà thầu bên A chịu nghĩa vụ tài chính. Đối chiếu lại vai trò hai bên.");
        }

        if (!request && d.PreTaxAmount > 0 && d.VatRate > 0 && (d.VatAmount == 0 || d.TotalAmount == 0))
        {
            var vat = d.VatAmount > 0 ? d.VatAmount : Math.Round(d.PreTaxAmount*d.VatRate/100m,MidpointRounding.AwayFromZero);
            if (d.VatAmount == 0) src["vatAmount"]="rule";
            if (d.TotalAmount == 0) src["totalAmount"]="rule";
            d=d with { VatAmount=vat, TotalAmount=d.TotalAmount>0 ? d.TotalAmount : d.PreTaxAmount+vat };
            warnings.Add("Có số tiền tính từ giá trước thuế và thuế suất. Kiểm tra bảng quyết toán.");
        }
        var p=await Parent(mst,d.ContractNo,ct);
        if (p == null)
        {
            Warn("contractNo","Không xác định duy nhất hợp đồng đã duyệt theo MST và số hợp đồng.");
            return d with { Warnings=warnings };
        }
        string Fill(string key,string? value,string fallback)
        {
            if (!string.IsNullOrWhiteSpace(value)) return value;
            src[key]="contract";
            return fallback;
        }
        var party=Field(Norm(flat),request ? @"DON VI NHAN TIEN (.{1,150})" : @"DAI DIEN NHA THAU (.{1,140})");
        var token=Norm(p.PartnerName).Split(' ').Last();
        if (p.Direction=="PURCHASE" && party.Length>0 && !party.Contains(token))
            Warn("partnerName","Tên nhà thầu hoặc bên nhận tiền khác hợp đồng. Đối chiếu bản scan với "+p.PartnerName);
        if (d.PartnerTaxCode.Length>0 && Digits(d.PartnerTaxCode)!=Digits(p.PartnerTaxCode))
            Warn("partnerTaxCode","MST đối tác khác hợp đồng: "+p.PartnerTaxCode);
        if (d.SuggestedProjectCode.Length>0 && d.SuggestedProjectCode!=p.ProjectCode)
            Warn("projectCode","Gợi ý A3 khác hợp đồng: "+d.SuggestedProjectCode);
        if (d.PartnerBankAccount.Length>0 && p.PartnerBankAccount.Length>0 && Digits(d.PartnerBankAccount)!=Digits(p.PartnerBankAccount))
            Warn("partnerBankAccount","Tài khoản khác hợp đồng. Xác minh người thụ hưởng.");
        if (d.SiteAddress.Length>0 && p.SiteAddress.Length>0 && Regex.IsMatch(p.SiteAddress,@"\d+") &&
            Field(p.SiteAddress,@"(\d+)")!=Field(d.SiteAddress,@"(\d+)"))
            Warn("siteAddress","Địa chỉ thi công khác hợp đồng: "+p.SiteAddress);
        if (d.WarrantyMonths!=null && p.WarrantyMonths!=null && d.WarrantyMonths!=p.WarrantyMonths)
            Warn("warrantyMonths","Bảo hành khác hợp đồng.");
        if (d.ContractDate==null || string.CompareOrdinal(d.ContractDate,p.ContractDate?.ToString("yyyy-MM-dd"))<0)
            Warn("contractDate","Kiểm tra ngày chứng từ so với ngày ký.");
        if (d.TotalAmount!=p.TotalAmount) Warn("totalAmount","Số tiền khác giá trị hợp đồng. Kiểm tra đợt thanh toán hoặc khối lượng thực tế.");
        src["direction"]=src["projectCode"]="contract";
        if (d.WarrantyMonths==null) src["warrantyMonths"]="contract";
        var bucket=(await repo.GetLinksAsync(mst,ct)).FirstOrDefault(x=>x.ContractId==p.Id)?.Bucket;
        if (bucket!=null) src["costBucket"]="contract";
        var name=Norm(p.PartnerName).Contains(Norm(d.PartnerName)) ? "" : d.PartnerName;
        d=d with {
            LinkedContractId=p.Id, Direction=p.Direction, SuggestedProjectCode=p.ProjectCode, CostBucket=bucket,
            PartnerName=Fill("partnerName",name,p.PartnerName),
            PartnerTaxCode=Fill("partnerTaxCode",d.PartnerTaxCode,p.PartnerTaxCode),
            PartnerBankName=Fill("partnerBankName",d.PartnerBankName,p.PartnerBankName),
            PartnerBankAccount=Fill("partnerBankAccount",d.PartnerBankAccount,p.PartnerBankAccount),
            SiteAddress=Fill("siteAddress",d.SiteAddress,p.SiteAddress),
            WarrantyMonths=d.WarrantyMonths??p.WarrantyMonths,
            PaymentTerms=Fill("paymentTerms",d.PaymentTerms,p.PaymentTerms)
        };
        if (request && d.TotalAmount>0)
        {
            var all=await Acceptances(p,ct);
            var matches=all.Where(a=>a.AcceptedTotal==d.TotalAmount && a.DocDate!=null &&
                string.CompareOrdinal(a.DocDate.Value.ToString("yyyy-MM-dd"),d.ContractDate)<=0).ToArray();
            var a=matches.Length==1 ? matches[0] : null;
            if (a==null) Warn("stageName","Chưa có đúng một nghiệm thu khớp số tiền và ngày. Kiểm tra đợt thanh toán.");
            if (a!=null || (all.Length==0 && d.TotalAmount==p.TotalAmount))
            {
                var origin=a==null?"contract":"acceptance";
                if (d.PreTaxAmount==0) src["preTaxAmount"]=origin;
                if (d.VatAmount==0) src["vatAmount"]=origin;
                if (d.VatRate==0) src["vatRate"]="contract";
                d=d with {LinkedMilestoneId=a?.Id,
                    PreTaxAmount=d.PreTaxAmount>0?d.PreTaxAmount:a?.AcceptedPreTax??p.PreTaxAmount,
                    VatAmount=d.VatAmount>0?d.VatAmount:a?.AcceptedVat??p.VatAmount,
                    VatRate=d.VatRate>0?d.VatRate:p.VatRate};
            }
        }
        if (d.VatRate!=p.VatRate) Warn("vatRate","Thuế suất khác hợp đồng.");
        if (d.TotalAmount!=d.PreTaxAmount+d.VatAmount) Warn("totalAmount","Tổng tiền không khớp trước thuế và thuế.");
        return d with {Warnings=warnings};
    }
}
