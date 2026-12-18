using System.Net.Http.Headers;
using System.Net.Http.Json;
using FdiEInvoice.Core.Models;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Controllers.Invoicing;

// Keep the accounting ZIP unchanged. Send the full warning list alongside it without
// putting invoice identifiers into HTTP headers or buffering a second ZIP in memory.
public sealed class InvoiceExportReportResult(string zipPath, ExportPipelineResult result) : IActionResult
{
    public async Task ExecuteResultAsync(ActionContext context)
    {
        var response = context.HttpContext.Response;
        using var parts = new MultipartFormDataContent();
        parts.Add(JsonContent.Create(new { result.Assets, result.Warnings }), "\"report\"");
        var archive = new StreamContent(File.OpenRead(zipPath));
        archive.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        parts.Add(archive, "\"archive\"", Path.GetFileName(zipPath));
        archive.Headers.ContentDisposition!.FileName = $"\"{Path.GetFileName(zipPath)}\"";
        response.ContentType = parts.Headers.ContentType!.ToString();
        await parts.CopyToAsync(response.Body, context.HttpContext.RequestAborted);
    }
}
