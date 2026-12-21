using AmisAssistant.Server.Modules.CFlow.Domain;
using AmisAssistant.Server.Modules.CFlow.Application;
using AmisAssistant.Server.Modules.CFlow.Contracts;
using AmisAssistant.Server.Modules.CFlow.Infrastructure;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Server.Tests;

public class CFlowContractServiceTests
{
    [Fact]
    public void AddressMatchIgnoresCityPrefixButRejectsAmbiguity()
    {
        var p = new ProjectRowDto("A","0000000001","Example","","","42 Example, TP Hà Nội",2026,"",0,"",default,default);
        string Match(params ProjectRowDto[] rows) =>
            ContractValidator.SuggestProjectCode("Shop 42 Example Hà Nội", "", "", rows, []);
        Assert.Equal("A", Match(p));
        Assert.Empty(Match(p, p with { ProjectCode = "B" }));
        Assert.Empty(Match(p with { SiteAddress = "142 Example Hà Nội" }));
        Assert.Empty(Match());
    }

    [Fact]
    public async Task EndToEndExtractApproveLearnsAliasBuildsPnLAndExportsVerifiedJsonl()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"cflow_test_{Guid.NewGuid():N}.json");
        try
        {
            var repo = new LocalJsonCFlowRepository(tempFile);
            var cfg = new ConfigurationBuilder().Build();
            var fakeFactory = new DummyHttpClientFactory();
            var svc = new CFlowContractService(
                repo,
                new LocalRuleContractExtractor(),
                new LocalModelContractExtractor(fakeFactory, cfg),
                new GeminiVisionContractExtractor(fakeFactory, cfg));

            const string mst = "0111192875";
            var ocrText = """
                HỢP ĐỒNG KINH TẾ
                Số: 01102026/HĐKT/BBH-TP
                BÊN MUA: CÔNG TY CP THIẾT KẾ VÀ THI CÔNG XÂY DỰNG TP
                Mã số thuế: 0111192875
                BÊN BÁN: CÔNG TY TNHH THƯƠNG MẠI VÀ DỊCH VỤ TỔNG HỢP BBHOUSE
                Mã số thuế: 0109990820
                Địa chỉ thi công: Shop con cưng 392 Lý Bôn Thái Bình
                Giá trị trước thuế: 73,657,000
                Thuế GTGT 8%: 5,892,560
                Tổng giá trị thanh toán: 79,549,560
                """;

            var (sampleId, sha, draft) = await svc.ExtractDocumentAsync(
                mst, "2026-10-01_HĐKT_BBHOUSE.pdf", "application/pdf", [1, 2, 3], ocrText);

            Assert.Equal("LOCAL_RULE", draft.EngineUsed);
            Assert.Equal("01102026/HĐKT/BBH-TP", draft.ContractNo);
            Assert.Equal("0109990820", draft.PartnerTaxCode);
            Assert.Equal(73_657_000m, draft.PreTaxAmount);
            Assert.Equal(5_892_560m, draft.VatAmount);
            Assert.Equal(79_549_560m, draft.TotalAmount);

            // Accountant approves & maps to project code "ConCung-392LyBon"
            var request = new ApproveContractRequest(
                SampleId: sampleId,
                ContractId: null,
                DocType: "HDKT",
                Direction: "PURCHASE",
                ContractNo: draft.ContractNo,
                ContractType: "Thi công",
                ContractDate: "2026-10-01",
                PartnerTaxCode: draft.PartnerTaxCode,
                PartnerName: "CÔNG TY TNHH TM VÀ DV TỔNG HỢP BBHOUSE",
                PartnerBankAccount: "656868686",
                PartnerBankName: "MB Bank",
                SiteAddress: "Shop con cưng 392 Lý Bôn Thái Bình",
                ProjectCode: "ConCung-392LyBon",
                NewProjectName: "Shop Con Cưng 392 Lý Bôn Thái Bình",
                PreTaxAmount: 73_657_000m,
                VatRate: 8m,
                VatAmount: 5_892_560m,
                TotalAmount: 79_549_560m,
                PaymentTerms: "Thanh toán ngay sau khi ký BBNT",
                WarrantyMonths: 12,
                StageName: "Hợp đồng gốc",
                DueDate: null,
                CostBucket: "MAT_621",
                DriveFileId: "drive-file-1",
                FileName: "10_0111192875_HDKT_BBHOUSE_202610.pdf",
                FileSha256: sha,
                EngineUsed: draft.EngineUsed,
                LocalOcrText: ocrText,
                TeacherOutputJson: null,
                LearnAlias: true);
            // Simulate an unordered selection. No parent or milestone exists at preview time.
            var root = new BatchDraft(sha, draft with { ContractDate="2026-10-01", SuggestedProjectCode=request.ProjectCode });
            var acceptanceFile = new BatchDraft(new string('b',64),draft with {
                DocType="BBNT", ContractDate="2026-10-22", LocalOcrText="BIÊN BẢN NGHIỆM THU",
                Sources=new(), PartnerTaxCode="", SuggestedProjectCode="" });
            var paymentFile = new BatchDraft(new string('c',64),draft with {
                DocType="DNTT", ContractDate="2026-10-28", LocalOcrText="ĐỀ NGHỊ THANH TOÁN",
                Sources=new(), PartnerTaxCode="", SuggestedProjectCode="", PreTaxAmount=0, VatAmount=0 });
            var batch = await svc.PreviewBatchAsync(mst,[paymentFile,acceptanceFile,root]);
            Assert.Equal(new[]{"HDKT","BBNT","DNTT"},batch.Select(b=>b.Draft.DocType));
            Assert.NotNull(batch[2].Draft.LinkedMilestoneId);
            Assert.Equal(request.ProjectCode,batch[2].Draft.SuggestedProjectCode);
            await Assert.ThrowsAsync<ArgumentException>(()=>svc.PreviewBatchAsync(mst,[root,root]));
            var docs=batch.Select(b=>request with {DocType=b.Draft.DocType, FileSha256=b.FileSha256,
                ContractId=b.Draft.LinkedContractId, LinkedMilestoneId=b.Draft.LinkedMilestoneId,
                ContractDate=b.Draft.ContractDate, ReviewedWarnings=true}).ToArray();
            await Assert.ThrowsAsync<ArgumentException>(()=>svc.ApproveBatchAsync(mst,"test",
                [docs[2] with {TotalAmount=1},docs[1],docs[0]]));
            Assert.Empty(await repo.GetContractsAsync(mst));
            Assert.Empty(await repo.GetLinksAsync(mst));

            foreach (var invalid in new[] {
                request with { PartnerTaxCode = mst }, request with { TotalAmount = 1 },
                request with { VatRate = 10 }, request with { ProjectCode = "" },
                request with { NewProjectName = null }, request with { PaymentTerms = "" } })
                await Assert.ThrowsAsync<ArgumentException>(() => svc.ApproveAndSaveAsync(mst, "test", invalid));
            Assert.Empty(await repo.GetProjectsAsync(mst, default));
            var (contract, _, sample) = await svc.ApproveAndSaveAsync(mst, "test", request);

            Assert.Equal("APPROVED", contract.Status);
            Assert.True(sample.IsVerified);

            // Second document for the SAME site -> auto-suggests learned project code!
            var (_, _, draft2) = await svc.ExtractDocumentAsync(
                mst, "2026-10-22_BBNT_BBHOUSE.pdf", "application/pdf", [4, 5, 6],
                "Địa chỉ thi công: Shop con cưng 392 Lý Bôn Thái Bình\nSố: 01102026/HĐKT/BBH-TP");
            Assert.Equal("ConCung-392LyBon", draft2.SuggestedProjectCode);

            // Verify Project P&L aggregation
            var pnl = await svc.BuildProjectPnLAsync(mst, 2026);
            Assert.Single(pnl);
            Assert.Equal("ConCung-392LyBon", pnl[0].ProjectCode);
            Assert.Equal(73_657_000m, pnl[0].Material621);
            Assert.Equal(73_657_000m, pnl[0].EndingWip154);

            // Verify training stats & JSONL export
            var stats = await svc.GetTrainingStatsAsync(mst);
            Assert.Equal(1, stats.VerifiedSamples);
            var jsonl = await svc.ExportTrainingJsonlAsync(mst);
            Assert.Contains("ConCung-392LyBon", jsonl);
            Assert.Contains("79549560", jsonl);

            var child = request with { DocType="BBNT", ContractId=contract.Id, SampleId=null,
                FileSha256=new string('a',64), ContractDate="2026-10-22", NewProjectName=null };
            await Assert.ThrowsAsync<ArgumentException>(() => svc.ApproveAndSaveAsync(mst,"test",child));
            child=child with { ReviewedWarnings=true };
            foreach (var bad in new[] { child with {ContractId=null}, child with {ProjectCode="OTHER"},
                child with {ContractDate="2025-01-01"}, child with {TotalAmount=1} })
                await Assert.ThrowsAsync<ArgumentException>(() => svc.ApproveAndSaveAsync(mst,"test",bad));
            var (_, acceptance, _) = await svc.ApproveAndSaveAsync(mst,"test",child);
            var (_, _, payment) = await svc.ExtractDocumentAsync(mst,"2026-10-28_DNTT.pdf","application/pdf",[7,8,9],
                "ĐỀ NGHỊ THANH TOÁN, ngày 28 tháng 10 năm 2026 Hợp đồng số: " + request.ContractNo +
                " Số tiền cần thanh toán là: 79.549.560 đồng Tài khoản số: 123456789 Tại MB");
            Assert.Equal(contract.Id,payment.LinkedContractId);
            Assert.Equal(acceptance!.Id,payment.LinkedMilestoneId);
            Assert.Equal("acceptance",payment.Sources["preTaxAmount"]);
            Assert.Contains("partnerBankAccount",payment.ConflictFields);
            Assert.Single(await repo.GetLinksAsync(mst,default));
            var batchRepo = new LocalJsonCFlowRepository(tempFile+".batch");
            try
            {
                var batchService=new CFlowContractService(batchRepo,new LocalRuleContractExtractor(),
                    new LocalModelContractExtractor(fakeFactory,cfg),new GeminiVisionContractExtractor(fakeFactory,cfg));
                await batchService.ApproveBatchAsync(mst,"test",[docs[2],docs[0],docs[1]]);
                Assert.Single(await batchRepo.GetContractsAsync(mst));
                Assert.Equal(2,(await batchRepo.GetMilestonesAsync(mst)).Count);
                Assert.Single(await batchRepo.GetLinksAsync(mst));
            }
            finally { File.Delete(tempFile+".batch"); }
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    private sealed class DummyHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
