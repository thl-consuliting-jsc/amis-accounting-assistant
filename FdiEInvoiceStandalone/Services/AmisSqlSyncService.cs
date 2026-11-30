using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Dapper;
using FdiEInvoiceStandalone.Models;
using Microsoft.Data.SqlClient;

namespace FdiEInvoiceStandalone.Services
{
    public class AmisSqlSyncService
    {
        private readonly LocalStoreService _store;

        public AmisSqlSyncService(LocalStoreService store)
        {
            _store = store;
        }

        public async Task<(bool Success, int SyncedCount, string Message)> PushToAmisAsync(string companyTaxCode)
        {
            string cs = await _store.GetAmisConnectionStringAsync();
            var sold = await _store.QueryInvoicesAsync(new InvoiceFilterQuery { CompanyTaxCode = companyTaxCode, InvoiceType = "SOLD" });
            var purchase = await _store.QueryInvoicesAsync(new InvoiceFilterQuery { CompanyTaxCode = companyTaxCode, InvoiceType = "PURCHASE" });
            var all = sold.Concat(purchase).ToList();

            if (all.Count == 0)
                return (true, 0, "Chưa có hóa đơn nào để đẩy sang AmisAssistant.");

            try
            {
                using var conn = new SqlConnection(cs);
                await conn.OpenAsync();

                int? companyId = await conn.ExecuteScalarAsync<int?>(
                    "SELECT TOP 1 [Id] FROM [Companies] WHERE [TaxCode] = @TaxCode;",
                    new { TaxCode = companyTaxCode.Trim() });

                if (!companyId.HasValue)
                    return (false, 0, $"Không tìm thấy công ty có MST '{companyTaxCode}' trong bảng [Companies] của HUNG_DB2.");

                int count = 0;
                foreach (var inv in all)
                {
                    string mappedType = inv.InvoiceType == "SOLD" ? "OUT" : "IN";
                    string partnerMst = mappedType == "OUT" ? (inv.Nmmst ?? "") : inv.Nbmst;
                    string partnerName = mappedType == "OUT" ? (inv.Nmten ?? inv.Nmtnmua ?? "") : inv.Nbten;

                    int? existingId = await conn.ExecuteScalarAsync<int?>(@"
                        SELECT TOP 1 [Id] FROM [Invoices]
                        WHERE [CompanyId] = @CompanyId AND [InvoiceType] = @Type
                          AND [InvoiceNo] = @Shdon AND ISNULL([InvoiceSymbol], '') IN (@Sym1, @Sym2);",
                        new
                        {
                            CompanyId = companyId.Value,
                            Type = mappedType,
                            Shdon = inv.Shdon,
                            Sym1 = inv.Khhdon,
                            Sym2 = $"{inv.Khmshdon}{inv.Khhdon}"
                        });

                    int invoiceId;
                    if (!existingId.HasValue)
                    {
                        invoiceId = await conn.ExecuteScalarAsync<int>(@"
                            INSERT INTO [Invoices] (
                                [CompanyId], [GdtInvoiceId], [InvoiceNo], [InvoiceSymbol], [TemplateCode],
                                [InvoiceDate], [SignedDate], [TaxAuthorityCode], [InvoiceType],
                                [PartnerCode], [PartnerName], [TaxCode],
                                [SellerAddress], [SellerBankAccount], [SellerBankName],
                                [BuyerTaxCode], [BuyerName], [BuyerAddress], [BuyerBankAccount], [SellerTaxStatus],
                                [CurrencyCode], [ExchangeRate], [PreTaxAmount], [TaxAmount], [FeeAmount], [DiscountAmount], [TotalAmount],
                                [PaymentMethod], [DebitAccount], [CreditAccount],
                                [InvoiceState], [ProcessingStatus], [Status],
                                [IsNotForDeclaration], [IsRejectedForDeclaration], [IsNotDeductible], [IsErrorInvoice],
                                [RawFileSource], [Month], [Year], [UpdatedAt]
                            ) VALUES (
                                @CompanyId, @GdtId, @Shdon, @Khhdon, @Khmshdon,
                                @Tdlap, @Nky, @Mhdon, @Type,
                                @PartnerMst, @PartnerName, @PartnerMst,
                                @Nbdchi, @Nbstkhoan, @Nbtnhang,
                                @Nmmst, @Nmten, @Nmdchi, @Nmstkhoan, @TrangThaiHoatDongNNT,
                                @Dvtte, @Tgia, @Tgtcthue, @Tgtthue, @Tgtphi, @Ttcktmai, @Tgtttbso,
                                @Thttoan, @Debit, @Credit,
                                @Tthai, @Ttxly, @StatusText,
                                @IsNotForDecl, @IsTuChoi, @IsKhongKhauTru, @IsError,
                                @Source, @Month, @Year, SYSUTCDATETIME()
                            );
                            SELECT CAST(SCOPE_IDENTITY() AS INT);",
                            new
                            {
                                CompanyId = companyId.Value,
                                inv.GdtId,
                                inv.Shdon,
                                inv.Khhdon,
                                inv.Khmshdon,
                                inv.Tdlap,
                                inv.Nky,
                                inv.Mhdon,
                                Type = mappedType,
                                PartnerMst = partnerMst,
                                PartnerName = partnerName,
                                inv.Nbdchi,
                                inv.Nbstkhoan,
                                inv.Nbtnhang,
                                inv.Nmmst,
                                Nmten = inv.Nmten ?? inv.Nmtnmua,
                                inv.Nmdchi,
                                inv.Nmstkhoan,
                                inv.TrangThaiHoatDongNNT,
                                inv.Dvtte,
                                inv.Tgia,
                                inv.Tgtcthue,
                                inv.Tgtthue,
                                inv.Tgtphi,
                                inv.Ttcktmai,
                                inv.Tgtttbso,
                                inv.Thttoan,
                                Debit = mappedType == "IN" ? "6427" : "131",
                                Credit = mappedType == "IN" ? "331" : "5111",
                                inv.Tthai,
                                inv.Ttxly,
                                StatusText = XmlAndRenderService.GetInvoiceStatusText(inv.Tthai),
                                IsNotForDecl = inv.IsNotForDeclaration,
                                IsTuChoi = inv.IsTuChoiKeKhai,
                                IsKhongKhauTru = inv.IsKhongDuDieuKienKhauTru,
                                IsError = inv.IsErrorInvoice,
                                Source = "FDI_STANDALONE_CSHARP",
                                inv.Tdlap.Month,
                                inv.Tdlap.Year
                            });
                    }
                    else
                    {
                        invoiceId = existingId.Value;
                        await conn.ExecuteAsync(@"
                            UPDATE [Invoices] SET
                                [TemplateCode] = @Khmshdon,
                                [InvoiceSymbol] = @Khhdon,
                                [PreTaxAmount] = @Tgtcthue,
                                [TaxAmount] = @Tgtthue,
                                [TotalAmount] = @Tgtttbso,
                                [SellerTaxStatus] = COALESCE(@TrangThaiHoatDongNNT, [SellerTaxStatus]),
                                [IsNotForDeclaration] = @IsNotForDecl,
                                [IsRejectedForDeclaration] = @IsTuChoi,
                                [IsNotDeductible] = @IsKhongKhauTru,
                                [UpdatedAt] = SYSUTCDATETIME()
                            WHERE [Id] = @Id;",
                            new
                            {
                                Id = invoiceId,
                                inv.Khmshdon,
                                inv.Khhdon,
                                inv.Tgtcthue,
                                inv.Tgtthue,
                                inv.Tgtttbso,
                                inv.TrangThaiHoatDongNNT,
                                IsNotForDecl = inv.IsNotForDeclaration,
                                IsTuChoi = inv.IsTuChoiKeKhai,
                                IsKhongKhauTru = inv.IsKhongDuDieuKienKhauTru
                            });
                    }

                    if (inv.Lines.Count > 0)
                    {
                        await conn.ExecuteAsync("DELETE FROM [InvoiceItems] WHERE [InvoiceId] = @Id;", new { Id = invoiceId });
                        foreach (var l in inv.Lines)
                        {
                            await conn.ExecuteAsync(@"
                                INSERT INTO [InvoiceItems] (
                                    [InvoiceId], [LineNo], [LineNature], [ItemCode], [ItemName], [Unit],
                                    [Quantity], [UnitPrice], [DiscountRate], [DiscountAmount],
                                    [TaxRateLabel], [TaxRate], [PreTaxAmount], [TaxAmount], [TotalAmount], [MappingStatus]
                                ) VALUES (
                                    @InvoiceId, @Stt, @Tchat, @Mhhdvu, @Ten, @Dvtinh,
                                    @Sluong, @Dgia, @Tlckhau, @Stckhau,
                                    @Ltsuat, @Tsuat, @Thtien, @Tthue, @TotalAmount, 'MISSING_CODE'
                                );",
                                new
                                {
                                    InvoiceId = invoiceId,
                                    l.Stt,
                                    l.Tchat,
                                    l.Mhhdvu,
                                    l.Ten,
                                    l.Dvtinh,
                                    l.Sluong,
                                    l.Dgia,
                                    l.Tlckhau,
                                    l.Stckhau,
                                    l.Ltsuat,
                                    l.Tsuat,
                                    l.Thtien,
                                    l.Tthue,
                                    l.TotalAmount
                                });
                        }
                    }

                    count++;
                }

                return (true, count, $"Đã đẩy thành công {count} hóa đơn sang HUNG_DB2 (AmisAssistant)!");
            }
            catch (Exception ex)
            {
                return (false, 0, $"Lỗi kết nối/đẩy dữ liệu sang HUNG_DB2: {ex.Message}");
            }
        }
    }
}
