using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AmisAssistant.Server.BuildingBlocks.Architecture;
using AmisAssistant.Server.Modules.FdiEInvoice.Contracts;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

public sealed class ETaxClientSyncService
{
    public const int CurrentSchemaVersion = 4;

    private readonly IEInvoiceRepository _invoiceRepo;
    private readonly ITaxDocumentRepository _taxRepo;
    private readonly IETaxClientSyncRelay _relay;
    private readonly SystemArchitectureRegistry? _architectureRegistry;

    public ETaxClientSyncService(
        IEInvoiceRepository invoiceRepo,
        ITaxDocumentRepository taxRepo,
        IETaxClientSyncRelay relay,
        SystemArchitectureRegistry? architectureRegistry = null)
    {
        _invoiceRepo = invoiceRepo;
        _taxRepo = taxRepo;
        _relay = relay;
        _architectureRegistry = architectureRegistry;
    }

    public int EffectiveSchemaVersion =>
        Math.Max(CurrentSchemaVersion, _architectureRegistry?.CurrentDbSchemaVersion ?? CurrentSchemaVersion);

    public static HashSet<string> ResolveAllowedStreams(IReadOnlySet<string>? companyRights)
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (companyRights == null) return allowed;

        bool hasAny = false;
        if (companyRights.Contains("EINVOICE:VIEW"))
        {
            allowed.Add(ETaxClientStreamKeys.Invoices);
            allowed.Add(ETaxClientStreamKeys.Suppliers);
            hasAny = true;
        }
        if (companyRights.Contains("ETAX:VIEW"))
        {
            allowed.Add(ETaxClientStreamKeys.Declarations);
            hasAny = true;
        }
        if (companyRights.Contains("GNT:VIEW"))
        {
            allowed.Add(ETaxClientStreamKeys.PaymentVouchers);
            hasAny = true;
        }
        if (hasAny)
        {
            allowed.Add(ETaxClientStreamKeys.SyncHistories);
        }
        return allowed;
    }

    public async Task<ETaxClientSyncStateDto> GetSyncStateAsync(
        string taxCode,
        IReadOnlySet<string> allowedStreams,
        CancellationToken ct = default)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        await EnsureSchemaIfNeededAsync();

        var streams = new Dictionary<string, ETaxStreamRevisionDto>(StringComparer.OrdinalIgnoreCase);

        if (allowedStreams.Contains(ETaxClientStreamKeys.Invoices))
        {
            var invoices = await ReadAllInvoicesAsync(taxCode, includeLines: false);
            streams[ETaxClientStreamKeys.Invoices] = new ETaxStreamRevisionDto(
                ETaxClientStreamKeys.Invoices,
                invoices.Count,
                ComputeInvoicesRevision(invoices));
        }

        if (allowedStreams.Contains(ETaxClientStreamKeys.Declarations))
        {
            var user = await ResolveTaxUserAsync(taxCode);
            var declarations = await _taxRepo.QueryToKhaiAsync(new ToKhaiFilter { UserName = user });
            streams[ETaxClientStreamKeys.Declarations] = new ETaxStreamRevisionDto(
                ETaxClientStreamKeys.Declarations,
                declarations.Count,
                ComputeDeclarationsRevision(declarations));
        }

        if (allowedStreams.Contains(ETaxClientStreamKeys.PaymentVouchers))
        {
            var user = await ResolveTaxUserAsync(taxCode);
            var vouchers = await _taxRepo.QueryGiayNopTienAsync(new GiayNopTienFilter { UserName = user });
            streams[ETaxClientStreamKeys.PaymentVouchers] = new ETaxStreamRevisionDto(
                ETaxClientStreamKeys.PaymentVouchers,
                vouchers.Count,
                ComputePaymentVouchersRevision(vouchers));
        }

        if (allowedStreams.Contains(ETaxClientStreamKeys.Suppliers))
        {
            var suppliers = await _invoiceRepo.GetSuppliersAsync(taxCode);
            streams[ETaxClientStreamKeys.Suppliers] = new ETaxStreamRevisionDto(
                ETaxClientStreamKeys.Suppliers,
                suppliers.Count,
                ComputeSuppliersRevision(suppliers));
        }

        if (allowedStreams.Contains(ETaxClientStreamKeys.SyncHistories))
        {
            var histories = await _invoiceRepo.GetSyncHistoriesAsync(taxCode);
            streams[ETaxClientStreamKeys.SyncHistories] = new ETaxStreamRevisionDto(
                ETaxClientStreamKeys.SyncHistories,
                histories.Count,
                ComputeSyncHistoriesRevision(histories));
        }

        return new ETaxClientSyncStateDto(
            TaxCode: taxCode,
            SchemaVersion: EffectiveSchemaVersion,
            LatestSequence: _relay.GetLatestSequence(taxCode),
            ServerTimeUtc: DateTime.UtcNow,
            Streams: streams);
    }

    public async Task<ETaxBootstrapResponseDto> BuildBootstrapPackageAsync(
        string taxCode,
        IReadOnlySet<string> allowedStreams,
        IEnumerable<string>? requestedStreams = null,
        CancellationToken ct = default)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        await EnsureSchemaIfNeededAsync();

        var targets = new HashSet<string>(
            (requestedStreams ?? ETaxClientStreamKeys.All)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToLowerInvariant())
                .Where(allowedStreams.Contains),
            StringComparer.OrdinalIgnoreCase);

        if (targets.Count == 0)
        {
            foreach (var s in allowedStreams) targets.Add(s.ToLowerInvariant());
        }

        var streamPayloads = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        var streamRevs = new Dictionary<string, ETaxStreamRevisionDto>(StringComparer.OrdinalIgnoreCase);

        if (targets.Contains(ETaxClientStreamKeys.Invoices))
        {
            var invoices = await ReadAllInvoicesAsync(taxCode, includeLines: true);
            var rev = ComputeInvoicesRevision(invoices);
            streamRevs[ETaxClientStreamKeys.Invoices] = new ETaxStreamRevisionDto(
                ETaxClientStreamKeys.Invoices, invoices.Count, rev);
            streamPayloads[ETaxClientStreamKeys.Invoices] = new
            {
                revision = rev,
                operation = ETaxSyncOperations.ReplaceStream,
                rows = invoices.Select(MapInvoiceToClientRow).ToList()
            };
        }

        if (targets.Contains(ETaxClientStreamKeys.Declarations))
        {
            var user = await ResolveTaxUserAsync(taxCode);
            var declarations = await _taxRepo.QueryToKhaiAsync(new ToKhaiFilter { UserName = user });
            var rev = ComputeDeclarationsRevision(declarations);
            streamRevs[ETaxClientStreamKeys.Declarations] = new ETaxStreamRevisionDto(
                ETaxClientStreamKeys.Declarations, declarations.Count, rev);
            streamPayloads[ETaxClientStreamKeys.Declarations] = new
            {
                revision = rev,
                operation = ETaxSyncOperations.ReplaceStream,
                rows = declarations.Select(MapDeclarationToClientRow).ToList()
            };
        }

        if (targets.Contains(ETaxClientStreamKeys.PaymentVouchers))
        {
            var user = await ResolveTaxUserAsync(taxCode);
            var vouchers = await _taxRepo.QueryGiayNopTienAsync(new GiayNopTienFilter { UserName = user });
            var rev = ComputePaymentVouchersRevision(vouchers);
            streamRevs[ETaxClientStreamKeys.PaymentVouchers] = new ETaxStreamRevisionDto(
                ETaxClientStreamKeys.PaymentVouchers, vouchers.Count, rev);
            streamPayloads[ETaxClientStreamKeys.PaymentVouchers] = new
            {
                revision = rev,
                operation = ETaxSyncOperations.ReplaceStream,
                rows = vouchers.Select(MapPaymentVoucherToClientRow).ToList()
            };
        }

        if (targets.Contains(ETaxClientStreamKeys.Suppliers))
        {
            var suppliers = await _invoiceRepo.GetSuppliersAsync(taxCode);
            var rev = ComputeSuppliersRevision(suppliers);
            streamRevs[ETaxClientStreamKeys.Suppliers] = new ETaxStreamRevisionDto(
                ETaxClientStreamKeys.Suppliers, suppliers.Count, rev);
            streamPayloads[ETaxClientStreamKeys.Suppliers] = new
            {
                revision = rev,
                operation = ETaxSyncOperations.ReplaceStream,
                rows = suppliers.Select(MapSupplierToClientRow).ToList()
            };
        }

        if (targets.Contains(ETaxClientStreamKeys.SyncHistories))
        {
            var histories = await _invoiceRepo.GetSyncHistoriesAsync(taxCode);
            var rev = ComputeSyncHistoriesRevision(histories);
            streamRevs[ETaxClientStreamKeys.SyncHistories] = new ETaxStreamRevisionDto(
                ETaxClientStreamKeys.SyncHistories, histories.Count, rev);
            streamPayloads[ETaxClientStreamKeys.SyncHistories] = new
            {
                revision = rev,
                operation = ETaxSyncOperations.ReplaceStream,
                rows = histories.Select(MapSyncHistoryToClientRow).ToList()
            };
        }

        var latestSeq = _relay.GetLatestSequence(taxCode);
        var schemaVer = EffectiveSchemaVersion;
        var now = DateTime.UtcNow;
        var payloadObj = new
        {
            envelopeVersion = 3,
            minSchemaVersion = schemaVer,
            moduleId = "etax",
            companyTaxCode = taxCode,
            latestSequence = latestSeq,
            createdAtUtc = now,
            streams = streamPayloads
        };

        var (gzBytes, sha256) = CompressPayload(payloadObj);
        return new ETaxBootstrapResponseDto(
            EnvelopeVersion: 3,
            MinSchemaVersion: schemaVer,
            ModuleId: "etax",
            CompanyTaxCode: taxCode,
            LatestSequence: latestSeq,
            CreatedAtUtc: now,
            PayloadSha256: sha256,
            CompressedPayloadBase64: Convert.ToBase64String(gzBytes),
            Streams: streamRevs);
    }

    public async Task<(byte[] CompressedBytes, ETaxSyncManifestEntry Entry)> PublishInvoicesDeltaAsync(
        string taxCode,
        IReadOnlyCollection<FdiInvoiceEntity> changedInvoices,
        CancellationToken ct = default)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        var allHeader = await ReadAllInvoicesAsync(taxCode, includeLines: false);
        var rev = ComputeInvoicesRevision(allHeader);
        var rows = changedInvoices.Select(MapInvoiceToClientRow).ToList();
        return await PublishStreamEnvelopeAsync(
            taxCode,
            ETaxClientStreamKeys.Invoices,
            ETaxSyncOperations.Upsert,
            rev,
            rows,
            ct);
    }

    public async Task PublishDeclarationsDeltaAsync(
        string taxCode,
        IReadOnlyCollection<ToKhaiMainEntity> changedDeclarations,
        CancellationToken ct = default)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        var user = await ResolveTaxUserAsync(taxCode);
        var all = await _taxRepo.QueryToKhaiAsync(new ToKhaiFilter { UserName = user });
        var rev = ComputeDeclarationsRevision(all);
        var rows = changedDeclarations.Select(MapDeclarationToClientRow).ToList();
        await PublishStreamEnvelopeAsync(
            taxCode,
            ETaxClientStreamKeys.Declarations,
            ETaxSyncOperations.Upsert,
            rev,
            rows,
            ct);
    }

    public async Task PublishDeclarationsSnapshotAsync(string taxCode, CancellationToken ct = default)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        var user = await ResolveTaxUserAsync(taxCode);
        var all = await _taxRepo.QueryToKhaiAsync(new ToKhaiFilter { UserName = user });
        var rev = ComputeDeclarationsRevision(all);
        var rows = all.Select(MapDeclarationToClientRow).ToList();
        await PublishStreamEnvelopeAsync(
            taxCode,
            ETaxClientStreamKeys.Declarations,
            ETaxSyncOperations.ReplaceStream,
            rev,
            rows,
            ct);
    }

    public async Task PublishPaymentVouchersDeltaAsync(
        string taxCode,
        IReadOnlyCollection<GiayNopTienEntity> changedVouchers,
        CancellationToken ct = default)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        var user = await ResolveTaxUserAsync(taxCode);
        var all = await _taxRepo.QueryGiayNopTienAsync(new GiayNopTienFilter { UserName = user });
        var rev = ComputePaymentVouchersRevision(all);
        var rows = changedVouchers.Select(MapPaymentVoucherToClientRow).ToList();
        await PublishStreamEnvelopeAsync(
            taxCode,
            ETaxClientStreamKeys.PaymentVouchers,
            ETaxSyncOperations.Upsert,
            rev,
            rows,
            ct);
    }

    public async Task PublishPaymentVouchersSnapshotAsync(string taxCode, CancellationToken ct = default)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        var user = await ResolveTaxUserAsync(taxCode);
        var all = await _taxRepo.QueryGiayNopTienAsync(new GiayNopTienFilter { UserName = user });
        var rev = ComputePaymentVouchersRevision(all);
        var rows = all.Select(MapPaymentVoucherToClientRow).ToList();
        await PublishStreamEnvelopeAsync(
            taxCode,
            ETaxClientStreamKeys.PaymentVouchers,
            ETaxSyncOperations.ReplaceStream,
            rev,
            rows,
            ct);
    }

    public async Task PublishSuppliersSnapshotAsync(string taxCode, CancellationToken ct = default)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        var suppliers = await _invoiceRepo.GetSuppliersAsync(taxCode);
        var rev = ComputeSuppliersRevision(suppliers);
        var rows = suppliers.Select(MapSupplierToClientRow).ToList();
        await PublishStreamEnvelopeAsync(
            taxCode,
            ETaxClientStreamKeys.Suppliers,
            ETaxSyncOperations.ReplaceStream,
            rev,
            rows,
            ct);
    }

    public async Task PublishSyncHistoriesSnapshotAsync(string taxCode, CancellationToken ct = default)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        var histories = await _invoiceRepo.GetSyncHistoriesAsync(taxCode);
        var rev = ComputeSyncHistoriesRevision(histories);
        var rows = histories.Select(MapSyncHistoryToClientRow).ToList();
        await PublishStreamEnvelopeAsync(
            taxCode,
            ETaxClientStreamKeys.SyncHistories,
            ETaxSyncOperations.ReplaceStream,
            rev,
            rows,
            ct);
    }

    private async Task<(byte[] CompressedBytes, ETaxSyncManifestEntry Entry)> PublishStreamEnvelopeAsync<TRow>(
        string taxCode,
        string streamKey,
        string operation,
        string revision,
        IReadOnlyCollection<TRow> rows,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var schemaVer = EffectiveSchemaVersion;
        var payloadObj = new
        {
            envelopeVersion = 3,
            minSchemaVersion = schemaVer,
            moduleId = "etax",
            companyTaxCode = taxCode,
            streamKey,
            operation,
            revision,
            createdAtUtc = now,
            rowCount = rows.Count,
            rows
        };

        var (gzBytes, sha256) = CompressPayload(payloadObj);
        var envelope = new ETaxSyncEnvelope(
            EnvelopeVersion: 3,
            MinSchemaVersion: schemaVer,
            ModuleId: "etax",
            CompanyTaxCode: taxCode,
            StreamKey: streamKey,
            SequenceNumber: 0,
            CreatedAtUtc: now,
            PayloadSha256: sha256,
            RowCount: rows.Count,
            CompressedPayloadBase64: Convert.ToBase64String(gzBytes),
            Operation: operation,
            Revision: revision);

        var entry = await _relay.PublishPackageAsync(envelope, ct);
        return (gzBytes, entry);
    }

    private static (byte[] GzBytes, string Sha256) CompressPayload(object payloadObj)
    {
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payloadObj);
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            gz.Write(jsonBytes, 0, jsonBytes.Length);
        }
        var gzBytes = ms.ToArray();
        var sha256 = Convert.ToHexString(SHA256.HashData(gzBytes)).ToLowerInvariant();
        return (gzBytes, sha256);
    }

    private async Task<List<FdiInvoiceEntity>> ReadAllInvoicesAsync(string taxCode, bool includeLines)
    {
        var result = new List<FdiInvoiceEntity>();
        foreach (var type in new[] { "SOLD", "PURCHASE" })
        {
            int offset = 0;
            while (true)
            {
                var (page, total) = await _invoiceRepo.QueryInvoicesAsync(new InvoiceFilter
                {
                    CompanyTaxCode = taxCode,
                    InvoiceType = type,
                    Limit = 1000,
                    Offset = offset
                }, includeLines);
                result.AddRange(page);
                offset += page.Count;
                if (offset >= total || page.Count == 0) break;
            }
        }
        return result;
    }

    private async Task<string> ResolveTaxUserAsync(string taxCode)
    {
        var comp = (await _invoiceRepo.GetCompaniesAsync())
            .FirstOrDefault(c => c.TaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase));
        return !string.IsNullOrWhiteSpace(comp?.TdtUsername) ? comp.TdtUsername.Trim() : taxCode;
    }

    private async Task EnsureSchemaIfNeededAsync()
    {
        if (_invoiceRepo is PostgresFdiRepository pg)
        {
            await pg.EnsureSchemaAsync();
        }
    }

    /// <summary>
    /// Ánh xạ 100% không bỏ sót bất kỳ cột nào của FdiInvoiceEntity + HdHhdVuEntity xuống PGlite máy khách.
    /// </summary>
    public static object MapInvoiceToClientRow(FdiInvoiceEntity x) => new
    {
        id = x.Id,
        invoiceType = x.InvoiceType,
        companyTaxCode = x.CompanyTaxCode,
        ghiChu = x.GhiChu,
        khmshdon = x.Khmshdon,
        khhdon = x.Khhdon,
        shdon = x.Shdon,
        tdlap = x.Tdlap,
        nky = x.Nky,
        mhdon = x.Mhdon,
        dvtte = string.IsNullOrWhiteSpace(x.Dvtte) ? "VND" : x.Dvtte,
        tgia = x.Tgia ?? 1.0,
        nbten = x.Nbten,
        nbmst = x.Nbmst,
        nbdchi = x.Nbdchi,
        nbstkhoan = x.Nbstkhoan,
        nbtnhang = x.Nbtnhang,
        nbsdthoai = x.Nbsdthoai,
        nbwebsite = x.Nbwebsite,
        nmten = x.Nmten ?? x.Nmtnmua,
        nmtnmua = x.Nmtnmua,
        nmmst = x.Nmmst,
        nmdchi = x.Nmdchi,
        nmstkhoan = x.Nmstkhoan,
        nmcmnd = x.Nmcmnd,
        tthai = x.Tthai,
        ttxly = x.Ttxly,
        tchat = x.Tchat,
        ladhddt = x.Ladhddt,
        tgtcthue = x.Tgtcthue,
        tgtthue = x.Tgtthue,
        ttcktmai = x.Ttcktmai,
        tgtphi = x.Tgtphi,
        tgtttbso = x.Tgtttbso,
        tgtttbchu = x.Tgtttbchu,
        thttoan = x.Thttoan,
        cqt = x.Cqt,
        khmshdgoc = x.Khmshdgoc,
        khhdgoc = x.Khhdgoc,
        shdgoc = x.Shdgoc,
        relativeInvoiceGroupId = x.RelativeInvoiceGroupId,
        relativeInvoices = x.RelativeInvoices ?? [],
        traCuuUrl = x.TraCuuUrl,
        traCuuKey = x.TraCuuKey,
        ngcnhat = x.Ngcnhat,
        cqtcks = x.Cqtcks,
        fileName = x.FileName,
        folderUrl = x.FolderUrl,
        trangThaiHoatDongNNT = x.TrangThaiHoatDongNNT,
        isTuChoiKeKhai = x.IsTuChoiKeKhai,
        isKhongDuDieuKienKhauTru = x.IsKhongDuDieuKienKhauTru,
        isNotForDeclaration = x.IsNotForDeclaration,
        isErrorInvoice = x.IsErrorInvoice,
        createdAt = x.CreatedAt,
        updatedAt = x.UpdatedAt,
        lines = (x.Lines ?? []).Select((l, idx) => new
        {
            id = string.IsNullOrWhiteSpace(l.Id) ? $"{x.Id}:{l.Stt ?? (idx + 1)}" : l.Id,
            invoiceId = x.Id,
            stt = l.Stt ?? (idx + 1),
            tchat = l.Tchat ?? 1,
            mhhdvu = l.Mhhdvu,
            ten = l.Ten,
            dvtinh = l.Dvtinh,
            sluong = l.Sluong,
            dgia = l.Dgia,
            tlckhau = l.Tlckhau,
            stckhau = l.Stckhau,
            ltsuat = l.Ltsuat,
            tsuat = l.Tsuat,
            thtien = l.Thtien,
            tthue = l.Tthue,
            dvtte = string.IsNullOrWhiteSpace(l.Dvtte) ? (x.Dvtte ?? "VND") : l.Dvtte,
            tgia = l.Tgia ?? x.Tgia ?? 1.0,
            sxep = l.Sxep ?? (idx + 1),
            ttkhac = l.Ttkhac ?? [],
            tthhdtrung = l.Tthhdtrung ?? []
        }).ToList()
    };

    /// <summary>
    /// Ánh xạ 100% trường ToKhaiMainEntity + ThongBaoEntity + ToKhaiAttachmentEntity.
    /// </summary>
    public static object MapDeclarationToClientRow(ToKhaiMainEntity x) => new
    {
        id = x.Id,
        toKhaiId = x.ToKhaiId,
        userName = x.UserName,
        maGiaoDich = x.MaGiaoDich,
        tenTTHC = x.TenTTHC,
        toKhai = x.ToKhai,
        kyTinhThue = x.KyTinhThue,
        loaiToKhai = x.LoaiToKhai,
        lanNop = x.LanNop,
        lanBoSung = x.LanBoSung,
        ngayNop = x.NgayNop,
        noiNop = x.NoiNop,
        trangThai = x.TrangThai,
        fileUrl = x.FileUrl,
        source = ToKhaiSourceConstants.Normalize(x.Source),
        hasFile = !string.IsNullOrWhiteSpace(x.FileUrl),
        notifications = (x.ThongBao ?? []).Select(tb => new
        {
            id = tb.Id,
            toKhaiMainId = x.Id,
            stt = tb.Stt,
            soThongBao = tb.SoThongBao,
            tieuDe = tb.TieuDe,
            ngayGui = tb.NgayGui,
            nguoiGui = tb.NguoiGui,
            fileUrl = tb.FileUrl,
            hasFile = !string.IsNullOrWhiteSpace(tb.FileUrl)
        }).ToList(),
        attachments = (x.ToKhaiAttachments ?? []).Select(att => new
        {
            id = att.Id,
            toKhaiMainId = x.Id,
            maTep = att.MaTep,
            maHso = att.MaHso,
            tenTep = att.TenTep,
            dinhDangTep = att.DinhDangTep,
            noiDungTep = att.NoiDungTep,
            ecmId = att.EcmId,
            fileUrl = att.FileUrl,
            hasFile = !string.IsNullOrWhiteSpace(att.FileUrl)
        }).ToList()
    };

    /// <summary>
    /// Ánh xạ 100% trường GiayNopTienEntity.
    /// </summary>
    public static object MapPaymentVoucherToClientRow(GiayNopTienEntity x) => new
    {
        id = x.Id,
        userName = x.UserName,
        maGiaoDich = x.MaGiaoDich,
        maGiaoDichDs = x.MaGiaoDichDs,
        lanNop = x.LanNop,
        soGnt = x.SoGnt,
        soTien = x.SoTien,
        loaiTien = x.LoaiTien,
        trangThai = x.TrangThai,
        soChungTu = x.SoChungTu,
        ngayLapGNT = x.NgayLapGNT,
        ngayGuiGNT = x.NgayGuiGNT,
        ngayNopThue = x.NgayNopThue,
        ngayNopDsChiTiet = x.NgayNopDsChiTiet,
        hinhThucNop = x.HinhThucNop,
        nganHang = x.NganHang,
        taiKhoanNganHang = x.TaiKhoanNganHang,
        ctuId = x.CtuId,
        fileUrl = x.FileUrl,
        hasFile = !string.IsNullOrWhiteSpace(x.FileUrl)
    };

    /// <summary>
    /// Ánh xạ 100% trường NhaCungCapEntity.
    /// </summary>
    public static object MapSupplierToClientRow(NhaCungCapEntity x) => new
    {
        id = x.Id,
        mst = x.Mst,
        newMst = x.NewMst,
        name = x.Name,
        internationalName = x.InternationalName,
        shortName = x.ShortName,
        address = x.Address,
        status = x.Status,
        statusChecked = x.StatusChecked,
        invoiceCount = x.InvoiceCount,
        totalAmount = x.TotalAmount,
        createdAt = x.CreatedAt,
        updatedAt = x.UpdatedAt
    };

    /// <summary>
    /// Ánh xạ 100% trường SyncHistoryEntity.
    /// </summary>
    public static object MapSyncHistoryToClientRow(SyncHistoryEntity x) => new
    {
        id = x.Id,
        companyTaxCode = x.CompanyTaxCode,
        dateFrom = x.DateFrom,
        dateTo = x.DateTo,
        description = x.Description,
        totalDocument = x.TotalDocument,
        syncedDocument = x.SyncedDocument,
        status = x.Status,
        documentTye = x.DocumentTye,
        documentType = x.DocumentTye,
        type = x.Type,
        syncType = x.Type,
        createdAt = x.CreatedAt
    };

    private static string ComputeInvoicesRevision(IReadOnlyCollection<FdiInvoiceEntity> items)
    {
        if (items.Count == 0) return "s3-empty-0";
        var sb = new StringBuilder(items.Count * 56);
        foreach (var x in items.OrderBy(i => i.Id, StringComparer.Ordinal))
        {
            sb.Append(x.Id).Append('|')
              .Append(x.Tthai).Append('|')
              .Append(x.Ttxly).Append('|')
              .Append(x.IsTuChoiKeKhai ? '1' : '0')
              .Append(x.IsKhongDuDieuKienKhauTru ? '1' : '0')
              .Append(x.IsNotForDeclaration ? '1' : '0')
              .Append(x.IsErrorInvoice ? '1' : '0').Append('|')
              .Append(x.Tgtttbso ?? 0).Append('|')
              .Append(x.TrangThaiHoatDongNNT).Append('|')
              .Append(x.UpdatedAt?.Ticks ?? 0).Append('\n');
        }
        return ShortSha256(items.Count, sb.ToString());
    }

    private static string ComputeDeclarationsRevision(IReadOnlyCollection<ToKhaiMainEntity> items)
    {
        if (items.Count == 0) return "s3-empty-0";
        var sb = new StringBuilder(items.Count * 56);
        foreach (var x in items.OrderBy(i => i.Id, StringComparer.Ordinal))
        {
            sb.Append(x.Id).Append('|')
              .Append(x.Source).Append('|')
              .Append(x.MaGiaoDich).Append('|')
              .Append(x.TrangThai).Append('|')
              .Append(x.LanNop).Append('|')
              .Append(x.LanBoSung).Append('|')
              .Append(x.ThongBao?.Count ?? 0).Append('|')
              .Append(x.ToKhaiAttachments?.Count ?? 0).Append('\n');
        }
        return ShortSha256(items.Count, sb.ToString());
    }

    private static string ComputePaymentVouchersRevision(IReadOnlyCollection<GiayNopTienEntity> items)
    {
        if (items.Count == 0) return "s3-empty-0";
        var sb = new StringBuilder(items.Count * 48);
        foreach (var x in items.OrderBy(i => i.Id, StringComparer.Ordinal))
        {
            sb.Append(x.Id).Append('|')
              .Append(x.MaGiaoDich).Append('|')
              .Append(x.SoGnt).Append('|')
              .Append(x.SoTien).Append('|')
              .Append(x.TaiKhoanNganHang).Append('|')
              .Append(x.TrangThai).Append('\n');
        }
        return ShortSha256(items.Count, sb.ToString());
    }

    private static string ComputeSuppliersRevision(IReadOnlyCollection<NhaCungCapEntity> items)
    {
        if (items.Count == 0) return "s3-empty-0";
        var sb = new StringBuilder(items.Count * 48);
        foreach (var x in items.OrderBy(i => i.Mst, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(x.Mst).Append('|')
              .Append(x.Status).Append('|')
              .Append(x.StatusChecked ? '1' : '0').Append('|')
              .Append(x.InvoiceCount).Append('|')
              .Append(x.TotalAmount).Append('|')
              .Append(x.UpdatedAt.Ticks).Append('\n');
        }
        return ShortSha256(items.Count, sb.ToString());
    }

    private static string ComputeSyncHistoriesRevision(IReadOnlyCollection<SyncHistoryEntity> items)
    {
        if (items.Count == 0) return "s3-empty-0";
        var sb = new StringBuilder(items.Count * 40);
        foreach (var x in items.OrderBy(i => i.Id, StringComparer.Ordinal))
        {
            sb.Append(x.Id).Append('|')
              .Append(x.Status).Append('|')
              .Append(x.SyncedDocument).Append('|')
              .Append(x.TotalDocument).Append('\n');
        }
        return ShortSha256(items.Count, sb.ToString());
    }

    private static string ShortSha256(int count, string raw)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return $"s3-{count}-{Convert.ToHexString(hash.AsSpan(0, 10)).ToLowerInvariant()}";
    }
}
