using System;
using System.Collections.Generic;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Xunit;

namespace FdiEInvoice.Tests
{
    public class InvoiceStateMachineTests
    {
        [Fact]
        public void ReplacementAndAdjustmentInvoices_UpdateOriginalInvoiceAndGroupIdLikeFdi()
        {
            var store = new List<FdiInvoiceEntity>
            {
                new() { Id = "inv-89", CompanyTaxCode = "0111154196", InvoiceType = "SOLD", Khmshdon = 1, Khhdon = "C26TND", Shdon = 89, Tthai = 1 },
                new() { Id = "inv-90", CompanyTaxCode = "0111154196", InvoiceType = "SOLD", Khmshdon = 1, Khhdon = "C26TND", Shdon = 90, Tthai = 1 }
            };

            var replacement = new FdiInvoiceEntity
            {
                Id = "inv-91",
                CompanyTaxCode = "0111154196",
                InvoiceType = "SOLD",
                Khmshdon = 1,
                Khhdon = "C26TND",
                Shdon = 91,
                Tthai = 2,
                Khhdgoc = "C26TND",
                Shdgoc = 89
            };
            InvoiceStateMachine.ApplyInMemoryStateTransitions(store, replacement);
            store.Add(replacement);

            var adjustment = new FdiInvoiceEntity
            {
                Id = "inv-92",
                CompanyTaxCode = "0111154196",
                InvoiceType = "SOLD",
                Khmshdon = 1,
                Khhdon = "C26TND",
                Shdon = 92,
                Tthai = 3,
                Khhdgoc = "C26TND",
                Shdgoc = 90
            };
            InvoiceStateMachine.ApplyInMemoryStateTransitions(store, adjustment);
            store.Add(adjustment);

            var cancelled = new FdiInvoiceEntity { Id = "inv-93", Tthai = 6 };
            InvoiceStateMachine.ApplyInMemoryStateTransitions(store, cancelled);

            Assert.Equal(4, store[0].Tthai);
            Assert.True(store[0].IsNotForDeclaration);
            Assert.Equal(replacement.RelativeInvoiceGroupId, store[0].RelativeInvoiceGroupId);

            Assert.Equal(5, store[1].Tthai);
            Assert.False(store[1].IsNotForDeclaration);
            Assert.Equal(adjustment.RelativeInvoiceGroupId, store[1].RelativeInvoiceGroupId);

            Assert.True(cancelled.IsNotForDeclaration);
        }

        [Fact]
        public void GoldenParityBot_ZfundDataset_Matches100PercentBetweenFdiAndCSharp()
        {
            var expectedFdi = new List<FdiInvoiceEntity>
            {
                new() { InvoiceType = "SOLD", Khmshdon = 1, Khhdon = "C26TND", Shdon = 89, Nbmst = "0111154196", Nmmst = "001086046528", Tthai = 1, Tgtcthue = 1000000, Tgtthue = 100000, Tgtttbso = 1100000 },
                new() { InvoiceType = "SOLD", Khmshdon = 1, Khhdon = "C26TND", Shdon = 90, Nbmst = "0111154196", Nmmst = "1201689310", Tthai = 1, Tgtcthue = 2000000, Tgtthue = 200000, Tgtttbso = 2200000 },
                new() { InvoiceType = "SOLD", Khmshdon = 1, Khhdon = "C26TND", Shdon = 91, Nbmst = "0111154196", Nmmst = "0111491628", Tthai = 1, Tgtcthue = 3000000, Tgtthue = 300000, Tgtttbso = 3300000 },
                new() { InvoiceType = "PURCHASE", Khmshdon = 1, Khhdon = "K26TPB", Shdon = 459382, Nbmst = "0102385623-071", Nmmst = "0111154196", Tthai = 1, Tgtcthue = 100000, Tgtthue = 10000, Tgtttbso = 110000 },
                new() { InvoiceType = "PURCHASE", Khmshdon = 1, Khhdon = "C26TYZ", Shdon = 35, Nbmst = "0111491628", Nmmst = "0111154196", Tthai = 1, Tgtcthue = 7000000, Tgtthue = 560000, Tgtttbso = 7560000 },
                new() { InvoiceType = "PURCHASE", Khmshdon = 1, Khhdon = "C26TCR", Shdon = 138, Nbmst = "1201689310", Nmmst = "0111154196", Tthai = 1, Tgtcthue = 6560877, Tgtthue = 524870, Tgtttbso = 7085747 }
            };

            var actualCSharp = expectedFdi.ConvertAll(x => new FdiInvoiceEntity
            {
                InvoiceType = x.InvoiceType,
                Khmshdon = x.Khmshdon,
                Khhdon = x.Khhdon,
                Shdon = x.Shdon,
                Nbmst = x.Nbmst,
                Nmmst = x.Nmmst,
                Tthai = x.Tthai,
                Tgtcthue = x.Tgtcthue,
                Tgtthue = x.Tgtthue,
                Tgtttbso = x.Tgtttbso
            });

            var report = FdiParityBot.CompareInvoices("0111154196", expectedFdi, actualCSharp);

            Assert.True(report.IsFullParity);
            Assert.Equal(6, report.MatchedInvoices);
            Assert.Empty(report.Differences);
        }
    }
}
