using System;
using System.Collections.Generic;
using System.Linq;
using AmisAssistant.Server.Models;

namespace AmisAssistant.Server.Services.Invoicing
{
    public sealed class GdtSyncCoverageRange
    {
        public string InvoiceType { get; set; } = "IN";
        public DateTime DateFrom { get; set; }
        public DateTime DateTo { get; set; }
    }

    public static class GdtSyncPlanner
    {
        public static List<GdtSyncStepDto> Plan(Guid jobId, GdtSyncRequest request,
            IReadOnlyCollection<GdtSyncCoverageRange> completedCoverage)
        {
            int windowDays = request.WindowDays is 5 or 7 or 10 ? request.WindowDays : 7;
            string[] types = request.InvoiceType == "ALL"
                ? new[] { "OUT", "IN" }
                : new[] { request.InvoiceType };
            var steps = new List<GdtSyncStepDto>();

            foreach (string type in types)
            {
                var covered = request.ForceRefresh
                    ? new HashSet<DateTime>()
                    : completedCoverage.Where(c => c.InvoiceType == type)
                        .SelectMany(c => Enumerable.Range(0, (c.DateTo.Date - c.DateFrom.Date).Days + 1)
                            .Select(offset => c.DateFrom.Date.AddDays(offset)))
                        .ToHashSet();

                for (DateTime cursor = request.DateFrom.Date; cursor <= request.DateTo.Date;)
                {
                    bool skip = covered.Contains(cursor);
                    DateTime end = cursor;
                    while (end < request.DateTo.Date && (end - cursor).Days + 1 < windowDays &&
                           covered.Contains(end.AddDays(1)) == skip)
                        end = end.AddDays(1);

                    steps.Add(new GdtSyncStepDto
                    {
                        Id = Guid.NewGuid(), JobId = jobId, InvoiceType = type,
                        DateFrom = cursor, DateTo = end, Status = skip ? "SKIPPED" : "PENDING"
                    });
                    cursor = end.AddDays(1);
                }
            }

            return steps;
        }
    }
}
