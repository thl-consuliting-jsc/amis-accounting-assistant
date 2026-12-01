using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Xunit;

namespace FdiEInvoice.Tests;

public class GdtXmlRecoveryBatchTests
{
    [Fact]
    public async Task MissingXmlRecovery_LimitsConcurrentRequestsAndTriesEachEndpointOnce()
    {
        using var handler = new MissingXmlHandler();
        using var http = new HttpClient(handler);
        var client = new GdtPortalClient(http, new XmlInvoiceParser());
        var invoices = Enumerable.Range(1, 8).Select(number => new FdiInvoiceDto
        {
            CompanyTaxCode = "0111154196",
            InvoiceType = "PURCHASE",
            Khmshdon = 1,
            Khhdon = "K26TTD",
            Shdon = number,
            Nbmst = "0100233583"
        }).ToArray();
        var updates = new ConcurrentBag<int>();
        var progress = new InlineProgress(value => updates.Add(value));

        int recovered = await client.DownloadOriginalXmlBatchAsync("test-token", invoices,
            System.IO.Path.GetTempPath(), progress);

        Assert.Equal(0, recovered);
        Assert.Equal(invoices.Length, handler.RegularRequests);
        Assert.Equal(invoices.Length, handler.ScoRequests);
        Assert.Equal(0, handler.MissingAuthorization);
        Assert.InRange(handler.PeakRequests, 2, 3);
        Assert.Equal(invoices.Length, updates.Count);
        Assert.Contains(invoices.Length, updates);
    }

    private sealed class InlineProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    private sealed class MissingXmlHandler : HttpMessageHandler
    {
        private int _active;
        private int _peak;
        private int _regular;
        private int _sco;
        private int _missingAuthorization;

        public int PeakRequests => _peak;
        public int RegularRequests => _regular;
        public int ScoRequests => _sco;
        public int MissingAuthorization => _missingAuthorization;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.Parameter != "test-token")
                Interlocked.Increment(ref _missingAuthorization);
            if (request.RequestUri!.AbsolutePath.Contains("/sco-query/", StringComparison.Ordinal))
                Interlocked.Increment(ref _sco);
            else
                Interlocked.Increment(ref _regular);

            int active = Interlocked.Increment(ref _active);
            int current;
            do
            {
                current = Volatile.Read(ref _peak);
                if (current >= active) break;
            } while (Interlocked.CompareExchange(ref _peak, active, current) != current);
            try
            {
                await Task.Delay(100, cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }
            finally { Interlocked.Decrement(ref _active); }
        }
    }
}
