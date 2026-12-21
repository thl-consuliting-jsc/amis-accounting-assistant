using AmisAssistant.Server.Modules.CFlow.Contracts;
using AmisAssistant.Server.Modules.CFlow.Domain;
using AmisAssistant.Server.Modules.CFlow.Infrastructure;

namespace AmisAssistant.Server.Modules.CFlow.Application;

public sealed record BatchDraft(string FileSha256, ExtractedContractDraft Draft);

public sealed partial class CFlowContractService
{
    private static string BatchKey(string number) => ContractValidator.NormalizeContractNo(number).Replace('Đ','D');
    private static int OrderOf(string kind) => kind switch {
        "HDKT" => 0, "QT" or "BBNT" => 1, "DNTT" => 2,
        _ => throw new ArgumentException("Chỉ chọn hợp đồng, nghiệm thu, quyết toán hoặc đề nghị thanh toán.")
    };

    private static void CheckBatch(IEnumerable<(string Hash,string Kind,string Number)> items)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new HashSet<string>();
        foreach (var (hash,kind,number) in items)
        {
            _ = OrderOf(kind);
            if (hash?.Length != 64 || !hash.All(Uri.IsHexDigit) || !files.Add(hash))
                throw new ArgumentException("Tệp không hợp lệ hoặc bị chọn trùng.");
            if (kind == "HDKT" && !roots.Add(BatchKey(number)))
                throw new ArgumentException("Có hai hợp đồng cùng số " + number + ". Hãy kiểm tra lại.");
        }
        if (files.Count < 2) throw new ArgumentException("Cần ít nhất hai tệp.");
    }

    public async Task<List<BatchDraft>> PreviewBatchAsync(string mst, BatchDraft[] items, CancellationToken ct = default)
    {
        CheckBatch(items.Select(i => (i.FileSha256,i.Draft.DocType,i.Draft.ContractNo)));
        var contracts = (await repo.GetContractsAsync(mst,ct)).ToList();
        var milestones = new List<ContractMilestoneRowDto>();
        var result = new List<BatchDraft>();
        var chain = new ContractChain(repo,contracts,milestones);
        foreach (var item in items.OrderBy(i => OrderOf(i.Draft.DocType)))
        {
            var d = item.Draft;
            var key = BatchKey(d.ContractNo);
            if (d.DocType == "HDKT")
            {
                var existing = contracts.Where(x => BatchKey(x.ContractNo)==key).ToArray();
                if (existing.Length > 0)
                    throw new ArgumentException($"Hợp đồng {d.ContractNo} đã có trong hệ thống. Chỉ chọn các chứng từ bổ sung.");
                var id = mst + ":" + ContractValidator.NormalizeContractNo(d.ContractNo);
                contracts.Add(new ContractRowDto(id,mst,d.SuggestedProjectCode,d.Direction,"HDKT",d.ContractNo,
                    d.ContractType,ParseIsoDate(d.ContractDate),d.PartnerTaxCode,d.PartnerName,d.PartnerBankAccount,
                    d.PartnerBankName,d.SiteAddress,d.PreTaxAmount,d.VatRate,d.VatAmount,d.TotalAmount,"VND",
                    d.PaymentTerms,d.WarrantyMonths,"APPROVED",null,"",item.FileSha256,d.EngineUsed,d.Confidence,
                    "{}","[]",null,DateTime.UtcNow,default,default));
            }
            else
            {
                d = await chain.ResolveAsync(mst,d with { ConflictFields=[], Sources=new(d.Sources),
                    LinkedContractId=null, LinkedMilestoneId=null },d.LocalOcrText ?? "",ct);
                if (d.LinkedContractId==null)
                    d=d with { Warnings=d.Warnings.Append("Chưa khớp hợp đồng. Kiểm tra số hợp đồng trước khi duyệt.").ToArray() };
                if (d.DocType is "BBNT" or "QT" && d.LinkedContractId is string parent)
                {
                    var id = $"{parent}:{d.DocType}:{item.FileSha256[..10]}";
                    milestones.Add(new ContractMilestoneRowDto(id,parent,mst,d.DocType,d.StageName,
                        ParseIsoDate(d.ContractDate),null,d.PreTaxAmount,d.VatAmount,d.TotalAmount,null,null,null,
                        "","APPROVED",default,default));
                }
            }
            result.Add(item with { Draft=d });
        }
        return result;
    }

    public async Task ApproveBatchAsync(string mst,string actor,ApproveContractRequest[] items,CancellationToken ct=default)
    {
        CheckBatch(items.Select(i => (i.FileSha256,i.DocType,i.ContractNo)));
        async Task Save(ICFlowRepository target)
        {
            var service = new CFlowContractService(target,localRule,localModel,geminiVision);
            var contracts = await target.GetContractsAsync(mst,ct);
            foreach (var r in items.OrderBy(i => OrderOf(i.DocType)))
            {
                try
                {
                    if (r.DocType=="HDKT" && (r.ContractId!=null || contracts.Any(x=>BatchKey(x.ContractNo)==BatchKey(r.ContractNo))))
                        throw new ArgumentException("Hợp đồng đã tồn tại. Chỉ chọn chứng từ bổ sung.");
                    await service.ApproveAndSaveAsync(mst,actor,r with { SampleId=mst+":"+r.FileSha256[..16] },ct);
                }
                catch (ArgumentException e) { throw new ArgumentException(r.FileName + " — " + e.Message,e); }
            }
        }
        await repo.RunBatchAsync(Save,ct);
    }
}
