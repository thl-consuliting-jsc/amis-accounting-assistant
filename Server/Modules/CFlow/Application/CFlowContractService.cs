using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AmisAssistant.Server.Modules.CFlow.Contracts;
using AmisAssistant.Server.Modules.CFlow.Domain;
using AmisAssistant.Server.Modules.CFlow.Infrastructure;

namespace AmisAssistant.Server.Modules.CFlow.Application;

public sealed partial class CFlowContractService(
    ICFlowRepository repo,
    LocalRuleContractExtractor localRule,
    LocalModelContractExtractor localModel,
    GeminiVisionContractExtractor geminiVision)
{
    public const int TargetSamplesForFineTune = 500;
    private static readonly JsonSerializerOptions CamelJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>
    /// Router 3 tầng tự động:
    /// 1) LocalRule (0đ) -> nếu HIGH &amp; không có cảnh báo nghiêm trọng -> chốt ngay.
    /// 2) LocalModel tự train (0đ, Ollama/vLLM) -> nếu đã cấu hình &amp; đọc tốt -> dùng luôn.
    /// 3) Gemini Vision API (tạm thời làm Thầy) -> đọc PDF scan có dấu đỏ/chữ ký tay.
    /// Với tệp đơn, lưu bản nháp vào ai_training_samples để kế toán duyệt thành Ground Truth.
    /// </summary>
    public async Task<(string SampleId, string Sha256, ExtractedContractDraft Draft)> ExtractDocumentAsync(
        string companyTaxCode,
        string fileName,
        string contentType,
        byte[] fileBytes,
        string? localOcrText = null,
        CancellationToken ct = default, bool previewOnly = false)
    {
        var projects = await repo.GetProjectsAsync(companyTaxCode, ct);
        var aliases = await repo.GetProjectAliasesAsync(companyTaxCode, ct);
        var ocrText = localOcrText ?? "";
        bool scanned = string.IsNullOrWhiteSpace(ocrText) && fileBytes.AsSpan().StartsWith("%PDF-"u8);
        if (scanned)
        {
            try { ocrText = await ScanReader.ReadAsync(fileBytes, ct); }
            catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
            {
                ocrText = "";
            }
        }

        // Tầng 1: Local Rule
        var draft = await localRule.TryExtractAsync(companyTaxCode, fileName, contentType, fileBytes, ocrText, projects, aliases, ct);

        // Tầng 2: Local Model (nếu Tầng 1 chưa đủ độ tin cậy HIGH)
        if ((draft == null || draft.Confidence != "HIGH") && localModel.IsConfigured)
        {
            var localAiDraft = await localModel.TryExtractAsync(companyTaxCode, fileName, contentType, fileBytes, ocrText, projects, aliases, ct);
            if (localAiDraft != null) draft = localAiDraft;
        }

        // Tầng 3: Cloud Vision (Gemini) nếu vẫn chưa đạt HIGH
        if ((draft == null || draft.Confidence != "HIGH") && geminiVision.IsConfigured)
        {
            var cloudDraft = await geminiVision.TryExtractAsync(companyTaxCode, fileName, contentType, fileBytes, ocrText, projects, aliases, ct);
            if (cloudDraft != null) draft = cloudDraft;
        }

        draft ??= new ExtractedContractDraft(
            "HDKT", "PURCHASE", "", "Thi công", null, "", "", "", "", "", "",
            0, 8, 0, 0, "", null, "Hợp đồng gốc", null, "LOCAL_RULE", "LOW", ocrText, "{}",
            ["Chưa cấu hình AI Vision (GEMINI_API_KEY) — vui lòng nhập tay để hệ thống bắt đầu học."]);

        if (scanned && draft.EngineUsed == "LOCAL_RULE")
            draft = draft with { EngineUsed = ocrText.Length > 0 ? "OCR_VIE" : "OCR_FAILED" };
        draft = await new ContractChain(repo).ResolveAsync(companyTaxCode, draft, ocrText, ct);
        var validatedWarnings = ContractValidator.ValidateDraft(draft, companyTaxCode, projects);
        draft = draft with { Warnings = validatedWarnings };

        var sha256 = Convert.ToHexString(SHA256.HashData(fileBytes));
        var sampleId = $"{companyTaxCode}:{sha256[..16]}";
        if (previewOnly) return (sampleId, sha256, draft with {LocalOcrText=ocrText});
        var teacherJson = JsonSerializer.Serialize(draft, CamelJson);

        await repo.UpsertTrainingSampleAsync(new AiTrainingSampleRowDto(
            SampleId: sampleId,
            CompanyTaxCode: companyTaxCode,
            DocType: draft.DocType,
            FileName: Path.GetFileName(fileName),
            DriveFileId: null,
            FileSha256: sha256,
            LocalOcrText: ocrText,
            TeacherOutputJson: teacherJson,
            ApprovedOutputJson: "{}",
            CorrectedFields: [],
            EngineUsed: draft.EngineUsed,
            IsVerified: false,
            VerifiedBy: null,
            VerifiedAtUtc: null,
            CreatedAtUtc: DateTime.UtcNow), ct);

        return (sampleId, sha256, draft);
    }

    /// <summary>
    /// Kế toán xác nhận duyệt hồ sơ B4:
    /// - Tự tạo Project (A3) nếu chưa tồn tại &amp; học Alias địa chỉ thi công cho lần sau.
    /// - Nếu là HDKT -> lưu vào cflow.contracts.
    /// - Nếu là BBNT/DNTT/PLHD/QT -> tự nối vào HDKT gốc theo contract_no &amp; lưu vào cflow.contract_milestones.
    /// - Tự ghi nhận vào document_project_links để lên Bảng Doanh thu - Giá vốn công trình.
    /// - Chốt Ground Truth (is_verified = true) + danh sách trường đã sửa vào ai_training_samples.
    /// </summary>
    public async Task<(ContractRowDto Contract, ContractMilestoneRowDto? Milestone, AiTrainingSampleRowDto Sample)> ApproveAndSaveAsync(
        string companyTaxCode,
        string actorEmail,
        ApproveContractRequest req,
        CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var projectCode = (req.ProjectCode ?? "").Trim();
        var existingProjects = await repo.GetProjectsAsync(companyTaxCode, ct);
        ContractValidator.CheckApproval(req, companyTaxCode, existingProjects);
        projectCode = existingProjects.FirstOrDefault(p => p.ProjectCode.Equals(projectCode, StringComparison.OrdinalIgnoreCase))?.ProjectCode ?? projectCode;
        var docType = (req.DocType ?? "HDKT").Trim().ToUpperInvariant();
        var direction = string.Equals(req.Direction, "SALE", StringComparison.OrdinalIgnoreCase) ? "SALE" : "PURCHASE";
        DateTime? contractDate = ParseIsoDate(req.ContractDate);
        DateTime? dueDate = ParseIsoDate(req.DueDate);

        var normContractNo = ContractValidator.NormalizeContractNo(req.ContractNo);
        bool child = docType is "BBNT" or "DNTT" or "QT";
        var parentContract = child
            ? await new ContractChain(repo).ValidateAsync(companyTaxCode, req, ct)
            : normContractNo.Length == 0 ? null : await repo.FindContractByNoAsync(companyTaxCode, normContractNo, ct);

        // 1. Đảm bảo Mã vụ việc (projects) & học Alias địa chỉ
        if (!child && !string.IsNullOrWhiteSpace(projectCode))
        {

            if (!existingProjects.Any(p => string.Equals(p.ProjectCode, projectCode, StringComparison.OrdinalIgnoreCase)))
            {
                await repo.UpsertProjectAsync(new ProjectRowDto(
                    ProjectCode: projectCode,
                    CompanyTaxCode: companyTaxCode,
                    ProjectName: !string.IsNullOrWhiteSpace(req.NewProjectName) ? req.NewProjectName.Trim() : (!string.IsNullOrWhiteSpace(req.SiteAddress) ? req.SiteAddress.Trim() : projectCode),
                    CustomerTaxCode: direction == "SALE" ? req.PartnerTaxCode.Trim() : "",
                    CustomerName: direction == "SALE" ? req.PartnerName.Trim() : "",
                    SiteAddress: req.SiteAddress.Trim(),
                    Year: contractDate?.Year ?? now.Year,
                    Status: "dang thi cong",
                    OpeningWip154: 0m,
                    Notes: "",
                    CreatedAtUtc: now,
                    UpdatedAtUtc: now), ct);
            }

            if (req.LearnAlias && !string.IsNullOrWhiteSpace(req.SiteAddress))
            {
                var normAddr = ContractValidator.NormalizeAscii(req.SiteAddress);
                if (normAddr.Length >= 4)
                {
                    var aliasId = $"{companyTaxCode}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{projectCode}|{normAddr}")))[..16]}";
                    await repo.UpsertProjectAliasAsync(new ProjectAliasRowDto(
                        aliasId, companyTaxCode, projectCode, req.SiteAddress.Trim(), "AUTO_LEARNED", now), ct);
                }
            }
        }

        // 2. Lưu Contract hoặc gắn Milestone vào Contract gốc theo Số hợp đồng


        ContractRowDto savedContract;
        ContractMilestoneRowDto? savedMilestone = null;

        if (docType == "HDKT" || parentContract == null)
        {
            var contractId = !string.IsNullOrWhiteSpace(req.ContractId)
                ? req.ContractId.Trim()
                : parentContract?.Id ?? $"{companyTaxCode}:{(string.IsNullOrWhiteSpace(normContractNo) ? Guid.NewGuid().ToString("N")[..12] : normContractNo)}";

            savedContract = new ContractRowDto(
                Id: contractId,
                CompanyTaxCode: companyTaxCode,
                ProjectCode: projectCode,
                Direction: direction,
                DocType: docType == "HDKT" ? "HDKT" : (parentContract?.DocType ?? docType),
                ContractNo: req.ContractNo.Trim(),
                ContractType: string.IsNullOrWhiteSpace(req.ContractType) ? "Thi công" : req.ContractType.Trim(),
                ContractDate: contractDate,
                PartnerTaxCode: req.PartnerTaxCode.Trim(),
                PartnerName: req.PartnerName.Trim(),
                PartnerBankAccount: req.PartnerBankAccount.Trim(),
                PartnerBankName: req.PartnerBankName.Trim(),
                SiteAddress: req.SiteAddress.Trim(),
                PreTaxAmount: req.PreTaxAmount,
                VatRate: req.VatRate,
                VatAmount: req.VatAmount,
                TotalAmount: req.TotalAmount,
                CurrencyCode: "VND",
                PaymentTerms: req.PaymentTerms.Trim(),
                WarrantyMonths: req.WarrantyMonths,
                Status: "APPROVED",
                DriveFileId: req.DriveFileId,
                FileName: req.FileName,
                FileSha256: req.FileSha256,
                EngineUsed: string.IsNullOrWhiteSpace(req.EngineUsed) ? "MANUAL" : req.EngineUsed,
                Confidence: "HIGH",
                AiRawJson: string.IsNullOrWhiteSpace(req.TeacherOutputJson) ? "{}" : req.TeacherOutputJson,
                WarningsJson: "[]",
                ApprovedBy: actorEmail,
                ApprovedAtUtc: now,
                CreatedAtUtc: parentContract?.CreatedAtUtc ?? now,
                UpdatedAtUtc: now);

            await repo.UpsertContractAsync(savedContract, ct);
        }
        else
        {
            savedContract = parentContract;
        }

        if (docType != "HDKT")
        {
            var msId = $"{savedContract.Id}:{docType}:{(string.IsNullOrWhiteSpace(req.FileSha256) ? Guid.NewGuid().ToString("N")[..8] : req.FileSha256[..Math.Min(10, req.FileSha256.Length)])}";
            savedMilestone = new ContractMilestoneRowDto(
                Id: msId,
                ContractId: savedContract.Id,
                CompanyTaxCode: companyTaxCode,
                DocType: docType,
                StageName: string.IsNullOrWhiteSpace(req.StageName) ? docType : req.StageName.Trim(),
                DocDate: contractDate,
                DueDate: dueDate,
                AcceptedPreTax: req.PreTaxAmount,
                AcceptedVat: req.VatAmount,
                AcceptedTotal: req.TotalAmount,
                LinkedInvoiceId: null,
                LinkedBankTxId: null,
                DriveFileId: req.DriveFileId,
                FileName: req.FileName,
                Status: "APPROVED",
                CreatedAtUtc: now,
                UpdatedAtUtc: now);
            await repo.UpsertMilestoneAsync(savedMilestone, ct);
        }

        // 3. Tự tạo link hạch toán sang Bảng Doanh thu - Giá vốn công trình
        if (!string.IsNullOrWhiteSpace(projectCode) && docType == "HDKT")
        {
            var bucket = ContractValidator.DefaultBucket(direction, req.CostBucket);
            var linkId = $"{companyTaxCode}:{projectCode}:{savedContract.Id}:{bucket}";
            await repo.UpsertLinkAsync(new DocumentProjectLinkRowDto(
                Id: linkId,
                CompanyTaxCode: companyTaxCode,
                ProjectCode: projectCode,
                ContractId: savedContract.Id,
                SourceType: direction == "SALE" ? "CONTRACT_SALE" : "CONTRACT_PURCHASE",
                SourceId: savedMilestone?.Id ?? savedContract.Id,
                Bucket: bucket,
                Amount: req.PreTaxAmount,
                VatAmount: req.VatAmount,
                MatchSource: string.IsNullOrWhiteSpace(req.EngineUsed) ? "MANUAL" : "AI",
                Confidence: "HIGH",
                CreatedAtUtc: now), ct);
        }

        // 4. Lưu Ground Truth vào Kho Training Dataset (ai_training_samples)
        ExtractedContractDraft? teacher = null;
        if (!string.IsNullOrWhiteSpace(req.TeacherOutputJson))
        {
            try { teacher = JsonSerializer.Deserialize<ExtractedContractDraft>(req.TeacherOutputJson, CamelJson); }
            catch { }
        }
        var correctedFields = ContractValidator.DiffCorrectedFields(teacher, req);
        var sampleId = !string.IsNullOrWhiteSpace(req.SampleId)
            ? req.SampleId.Trim()
            : $"{companyTaxCode}:{(string.IsNullOrWhiteSpace(req.FileSha256) ? Guid.NewGuid().ToString("N")[..16] : req.FileSha256[..Math.Min(16, req.FileSha256.Length)])}";

        var approvedGroundTruth = JsonSerializer.Serialize(new
        {
            docType,
            direction,
            contractNo = req.ContractNo.Trim(),
            contractType = req.ContractType.Trim(),
            contractDate = req.ContractDate,
            partnerTaxCode = req.PartnerTaxCode.Trim(),
            partnerName = req.PartnerName.Trim(),
            partnerBankAccount = req.PartnerBankAccount.Trim(),
            partnerBankName = req.PartnerBankName.Trim(),
            siteAddress = req.SiteAddress.Trim(),
            projectCode,
            preTaxAmount = req.PreTaxAmount,
            vatRate = req.VatRate,
            vatAmount = req.VatAmount,
            totalAmount = req.TotalAmount,
            paymentTerms = req.PaymentTerms.Trim(),
            warrantyMonths = req.WarrantyMonths,
            stageName = req.StageName,
            reviewedWarnings = req.ReviewedWarnings,
            linkedMilestoneId = req.LinkedMilestoneId,
            dueDate = req.DueDate
        }, CamelJson);

        var sample = new AiTrainingSampleRowDto(
            SampleId: sampleId,
            CompanyTaxCode: companyTaxCode,
            DocType: docType,
            FileName: req.FileName,
            DriveFileId: req.DriveFileId,
            FileSha256: req.FileSha256,
            LocalOcrText: req.LocalOcrText ?? "",
            TeacherOutputJson: string.IsNullOrWhiteSpace(req.TeacherOutputJson) ? "{}" : req.TeacherOutputJson,
            ApprovedOutputJson: approvedGroundTruth,
            CorrectedFields: correctedFields,
            EngineUsed: string.IsNullOrWhiteSpace(req.EngineUsed) ? "MANUAL" : req.EngineUsed,
            IsVerified: true,
            VerifiedBy: actorEmail,
            VerifiedAtUtc: now,
            CreatedAtUtc: now);

        await repo.UpsertTrainingSampleAsync(sample, ct);
        return (savedContract, savedMilestone, sample);
    }

    public async Task<IReadOnlyList<ProjectPnLRowDto>> BuildProjectPnLAsync(string companyTaxCode, int? year = null, CancellationToken ct = default)
    {
        var projects = await repo.GetProjectsAsync(companyTaxCode, ct);
        var contracts = await repo.GetContractsAsync(companyTaxCode, ct);
        var milestones = await repo.GetMilestonesAsync(companyTaxCode, null, ct);
        var links = await repo.GetLinksAsync(companyTaxCode, ct);

        var rows = new List<ProjectPnLRowDto>();
        foreach (var p in projects)
        {
            if (year.HasValue && p.Year != year.Value) continue;
            var pLinks = links.Where(l => string.Equals(l.ProjectCode, p.ProjectCode, StringComparison.OrdinalIgnoreCase)).ToList();
            var pContracts = contracts.Where(c => string.Equals(c.ProjectCode, p.ProjectCode, StringComparison.OrdinalIgnoreCase)).ToList();
            var contractIds = pContracts.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var pMilestones = milestones.Where(m => contractIds.Contains(m.ContractId)).ToList();

            decimal netRev = pLinks.Where(l => l.Bucket == "REV_511").Sum(l => l.Amount);
            decimal outVat = pLinks.Where(l => l.Bucket == "REV_511").Sum(l => l.VatAmount);
            decimal mat621 = pLinks.Where(l => l.Bucket == "MAT_621").Sum(l => l.Amount);
            decimal lab622 = pLinks.Where(l => l.Bucket == "LABOR_622").Sum(l => l.Amount);
            decimal ovh627 = pLinks.Where(l => l.Bucket == "CPC_627").Sum(l => l.Amount);
            decimal sub331 = pLinks.Where(l => l.Bucket == "SUB_331").Sum(l => l.Amount);
            decimal total154Period = mat621 + lab622 + ovh627 + sub331;

            bool isDone = string.Equals(p.Status, "da xong", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(p.Status, "đã xong", StringComparison.OrdinalIgnoreCase);
            decimal cogs = isDone ? (p.OpeningWip154 + total154Period) : 0m;
            decimal endingWip = isDone ? 0m : (p.OpeningWip154 + total154Period);
            decimal profit = isDone ? (netRev - cogs) : 0m;
            decimal ratio = netRev > 0 ? Math.Round((cogs / netRev) * 100m, 2) : 0m;

            var saleContract = pContracts.FirstOrDefault(c => c.Direction == "SALE") ?? pContracts.FirstOrDefault();
            rows.Add(new ProjectPnLRowDto(
                ProjectCode: p.ProjectCode,
                Year: p.Year,
                ProjectName: p.ProjectName,
                ContractType: saleContract?.ContractType ?? "",
                CustomerName: !string.IsNullOrWhiteSpace(p.CustomerName) ? p.CustomerName : (saleContract?.PartnerName ?? ""),
                CustomerTaxCode: !string.IsNullOrWhiteSpace(p.CustomerTaxCode) ? p.CustomerTaxCode : (saleContract?.PartnerTaxCode ?? ""),
                ContractNo: saleContract?.ContractNo ?? "",
                NetRevenue: netRev,
                OutputVat: outVat,
                TotalRevenueWithVat: netRev + outVat,
                OpeningWip154: p.OpeningWip154,
                Material621: mat621,
                Labor622: lab622,
                Overhead627: ovh627,
                Subcontract331: sub331,
                TotalWip154Period: total154Period,
                CostOfGoodsSold: cogs,
                EndingWip154: endingWip,
                GrossProfit: profit,
                CostToRevenueRatioPct: ratio,
                Status: p.Status,
                ContractCount: pContracts.Count,
                MilestoneCount: pMilestones.Count));
        }

        return rows;
    }

    public async Task<TrainingDatasetStatsDto> GetTrainingStatsAsync(string companyTaxCode, CancellationToken ct = default)
    {
        var all = await repo.GetTrainingSamplesAsync(companyTaxCode, onlyVerified: false, ct);
        var verified = all.Where(s => s.IsVerified).ToList();
        int zeroEdit = verified.Count(s => s.CorrectedFields.Count == 0);
        double accPct = verified.Count > 0 ? Math.Round((zeroEdit * 100.0) / verified.Count, 1) : 0.0;

        var fieldFreq = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in verified)
        {
            foreach (var f in s.CorrectedFields)
                fieldFreq[f] = fieldFreq.TryGetValue(f, out var c) ? c + 1 : 1;
        }

        return new TrainingDatasetStatsDto(
            CompanyTaxCode: companyTaxCode,
            StorageBackend: repo.BackendName,
            TotalSamples: all.Count,
            VerifiedSamples: verified.Count,
            TargetForLocalFineTune: TargetSamplesForFineTune,
            LocalRuleCount: verified.Count(s => s.EngineUsed == "LOCAL_RULE"),
            LocalModelCount: verified.Count(s => s.EngineUsed == "LOCAL_MODEL"),
            CloudApiCount: verified.Count(s => s.EngineUsed == "GEMINI_VISION"),
            ZeroEditAccuracyPct: accPct,
            CloudApiConfigured: geminiVision.IsConfigured,
            LocalModelConfigured: localModel.IsConfigured,
            TopCorrectedFields: fieldFreq.OrderByDescending(kv => kv.Value).Take(8).ToDictionary(kv => kv.Key, kv => kv.Value));
    }

    /// <summary>
    /// Xuất dataset chuẩn JSONL (ChatML / Fine-tune LoRA cho Qwen2.5 / Qwen2.5-VL)
    /// chỉ gồm các mẫu đã được kế toán xác nhận (is_verified = true).
    /// </summary>
    public async Task<string> ExportTrainingJsonlAsync(string companyTaxCode, CancellationToken ct = default)
    {
        var verified = await repo.GetTrainingSamplesAsync(companyTaxCode, onlyVerified: true, ct);
        var sb = new StringBuilder();
        foreach (var s in verified)
        {
            var record = new
            {
                sampleId = s.SampleId,
                companyTaxCode = s.CompanyTaxCode,
                docType = s.DocType,
                fileName = s.FileName,
                driveFileId = s.DriveFileId,
                fileSha256 = s.FileSha256,
                engineUsed = s.EngineUsed,
                correctedFields = s.CorrectedFields,
                messages = new[]
                {
                    new { role = "system", content = "Bạn là trợ lý kế toán xây dựng THL. Trích xuất thông tin hợp đồng/nghiệm thu/đề nghị thanh toán ra JSON chuẩn." },
                    new { role = "user", content = $"Tệp: {s.FileName}\nMST: {s.CompanyTaxCode}\nOCR:\n{s.LocalOcrText}" },
                    new { role = "assistant", content = s.ApprovedOutputJson }
                }
            };
            sb.AppendLine(JsonSerializer.Serialize(record));
        }
        return sb.ToString();
    }

    private static DateTime? ParseIsoDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (DateTime.TryParseExact(raw.Trim(), ["yyyy-MM-dd", "dd/MM/yyyy", "dd-MM-yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
        return DateTime.TryParse(raw, out var fb) ? DateTime.SpecifyKind(fb, DateTimeKind.Utc) : null;
    }
}
