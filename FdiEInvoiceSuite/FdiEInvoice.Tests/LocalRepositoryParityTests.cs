using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Xunit;

namespace FdiEInvoice.Tests
{
    public class LocalRepositoryParityTests
    {
        [Fact]
        public async Task PortableCopy_UsesXmlBesideItsOwnDatabase()
        {
            string root = Path.Combine(Path.GetTempPath(), $"fdi_portable_{Guid.NewGuid():N}");
            string dbPath = Path.Combine(root, "Data", "fdi_local_db.json");
            string xmlDirectory = Path.Combine(root, "XmlStorage", "0111154196", "sold", "2026_11");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
                Directory.CreateDirectory(xmlDirectory);
                File.WriteAllText(Path.Combine(xmlDirectory, "sample.xml"), "<invoice />");
                var invoice = new FdiInvoiceEntity
                {
                    CompanyTaxCode = "0111154196", InvoiceType = "SOLD", Shdon = 1,
                    FileName = "sample.xml", FolderUrl = @"C:\old-machine\XmlStorage\0111154196\sold\2026_11"
                };
                File.WriteAllText(dbPath, JsonSerializer.Serialize(new { Invoices = new[] { invoice } }));

                var repo = new LocalJsonFdiRepository(dbPath);
                var (items, total) = await repo.QueryInvoicesAsync(new InvoiceFilter
                {
                    CompanyTaxCode = "0111154196", InvoiceType = "SOLD"
                });
                Assert.Equal(1, total);
                Assert.Equal(xmlDirectory, items[0].FolderUrl);
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }

        [Fact]
        public async Task NewLocalRepository_DoesNotPreloadAnotherCompany()
        {
            string path = Path.Combine(Path.GetTempPath(), $"fdi_empty_{Guid.NewGuid():N}.json");
            try
            {
                var repo = new LocalJsonFdiRepository(path);
                Assert.Empty(await repo.GetCompaniesAsync());
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [Fact]
        public async Task LocalJsonRepository_UpsertFilterRelativeGroupAndSuppliers_BehavesIdenticallyToFdi()
        {
            string tmpDb = Path.Combine(Path.GetTempPath(), $"fdi_local_test_{Guid.NewGuid():N}.json");
            try
            {
                IEInvoiceRepository repo = new LocalJsonFdiRepository(tmpDb);
                string mst = "0111154196";

                var invOrig = new FdiInvoiceEntity
                {
                    CompanyTaxCode = mst, InvoiceType = "SOLD", Khmshdon = 1, Khhdon = "C26TND", Shdon = 89,
                    Tdlap = new DateTime(2026, 10, 29), Nbmst = mst, Nbten = "ZFUND", Nmmst = "001086046528", Nmten = "Chu Hải Đăng",
                    Tthai = 1, Ttxly = 5, Tgtcthue = 1000000, Tgtthue = 100000, Tgtttbso = 1100000,
                    Lines = new List<HdHhdVuEntity>
                    {
                        new() { Stt = 1, Tchat = 1, Ten = "Dịch vụ tư vấn", Sluong = 1, Dgia = 1000000, Thtien = 1000000, Ltsuat = "10%", Tthue = 100000 }
                    }
                };
                var invReplace = new FdiInvoiceEntity
                {
                    CompanyTaxCode = mst, InvoiceType = "SOLD", Khmshdon = 1, Khhdon = "C26TND", Shdon = 90,
                    Tdlap = new DateTime(2026, 10, 31), Nbmst = mst, Nbten = "ZFUND", Nmmst = "001086046528", Nmten = "Chu Hải Đăng",
                    Tthai = 2, Ttxly = 5, Khhdgoc = "C26TND", Shdgoc = 89, Tgtcthue = 1200000, Tgtthue = 120000, Tgtttbso = 1320000
                };
                var invPurchase = new FdiInvoiceEntity
                {
                    CompanyTaxCode = mst, InvoiceType = "PURCHASE", Khmshdon = 1, Khhdon = "C26TYZ", Shdon = 35,
                    Tdlap = new DateTime(2026, 10, 30), Nbmst = "0111491628", Nbten = "THL CONSULTING", Nmmst = mst, Nmten = "ZFUND",
                    Tthai = 1, Ttxly = 5, Tgtcthue = 7000000, Tgtthue = 560000, Tgtttbso = 7560000
                };

                await repo.UpsertInvoicesAsync(mst, new[] { invOrig, invReplace, invPurchase });
                await repo.UpsertInvoicesAsync(mst, new[] { invOrig, invReplace, invPurchase }); // Lần 2 không được trùng

                var (soldItems, soldTotal) = await repo.QueryInvoicesAsync(new InvoiceFilter { CompanyTaxCode = mst, InvoiceType = "SOLD" });
                Assert.Equal(2, soldTotal);

                var h89 = soldItems.Find(x => x.Shdon == 89);
                Assert.NotNull(h89);
                Assert.Equal(4, h89!.Tthai);
                Assert.True(h89.IsNotForDeclaration);

                int supCount = await repo.ExtractSuppliersFromInvoicesAsync(mst);
                Assert.Equal(1, supCount);
                var sups = await repo.GetSuppliersAsync(mst);
                Assert.Single(sups);
                Assert.Equal("0111491628", sups[0].Mst);
            }
            finally
            {
                if (File.Exists(tmpDb)) File.Delete(tmpDb);
            }
        }
    }
}
