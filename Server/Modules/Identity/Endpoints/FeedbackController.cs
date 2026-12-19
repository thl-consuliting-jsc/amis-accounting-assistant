using AmisAssistant.Server.Modules.Identity.Application;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Modules.Identity.Endpoints;

public sealed record UpdateFeedbackStatusRequest(string Status);

[ApiController]
[Route("api/feedback")]
public sealed class FeedbackController : ControllerBase
{
    private const int MaxFiles = 5;
    private const long MaxFileSizeBytes = 10 * 1024 * 1024;
    private static readonly HashSet<string> AllowedCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "SUGGESTION", "BUG", "SUPPORT", "OTHER"
    };
    private static readonly HashSet<string> AllowedStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "NEW", "REVIEWED", "RESOLVED"
    };

    private readonly SqlIdentityRepository _repo;
    private readonly GoogleAuthService _auth;

    public FeedbackController(SqlIdentityRepository repo, GoogleAuthService auth)
    {
        _repo = repo;
        _auth = auth;
    }

    private Workspace CurrentWorkspace => (Workspace)HttpContext.Items[typeof(Workspace)]!;
    private string ActorSub => HttpContext.Items["actor"]?.ToString() ?? "";

    [HttpGet("me/access")]
    public async Task<IActionResult> CheckAccess(CancellationToken ct)
    {
        var isSuperAdmin = await _repo.IsSuperAdminAsync(CurrentWorkspace.OrgId, ActorSub, ct);
        return Ok(new { isSuperAdmin });
    }

    [HttpPost]
    [RequestSizeLimit(55 * 1024 * 1024)]
    public async Task<IActionResult> Submit(
        [FromForm] string? message,
        [FromForm] string? category = "SUGGESTION",
        [FromForm] string? taxCode = null,
        [FromForm] List<IFormFile>? files = null,
        CancellationToken ct = default)
    {
        var text = (message ?? "").Trim();
        var fileList = files?.Where(f => f != null && f.Length > 0).ToList() ?? [];
        if (string.IsNullOrWhiteSpace(text) && fileList.Count == 0)
            return BadRequest(new { message = "Vui lòng nhập nội dung phản hồi hoặc đính kèm file/hình ảnh." });
        if (text.Length > 5000)
            return BadRequest(new { message = "Nội dung phản hồi tối đa 5000 ký tự." });
        if (fileList.Count > MaxFiles)
            return BadRequest(new { message = $"Chỉ được đính kèm tối đa {MaxFiles} file/hình ảnh mỗi lần gửi." });

        var normCat = AllowedCategories.Contains((category ?? "").Trim())
            ? category!.Trim().ToUpperInvariant()
            : "SUGGESTION";

        var user = _auth.ReadSession(Request.Cookies[GoogleAuthService.SessionCookieName]).User;
        if (user == null) return Unauthorized();

        var encodedFiles = new List<FeedbackFileInput>();
        foreach (var f in fileList)
        {
            if (f.Length > MaxFileSizeBytes)
                return BadRequest(new { message = $"File \"{f.FileName}\" vượt quá giới hạn 10 MB." });

            var safeName = Path.GetFileName(f.FileName);
            if (string.IsNullOrWhiteSpace(safeName)) safeName = "attachment";
            var contentType = string.IsNullOrWhiteSpace(f.ContentType) ? "application/octet-stream" : f.ContentType;

            await using var ms = new MemoryStream((int)Math.Min(f.Length, MaxFileSizeBytes));
            await f.CopyToAsync(ms, ct);
            var rawBytes = ms.ToArray();
            var (encoding, encodedData) = FeedbackPayloadCodec.Encode(rawBytes);

            encodedFiles.Add(new FeedbackFileInput(
                Guid.NewGuid(),
                safeName,
                contentType,
                rawBytes.Length,
                encoding,
                encodedData));
        }

        var feedbackId = await _repo.CreateFeedbackAsync(
            CurrentWorkspace.OrgId,
            user.GoogleSub,
            user.Email,
            user.DisplayName,
            taxCode,
            normCat,
            text,
            encodedFiles,
            ct);

        return Ok(new
        {
            success = true,
            feedbackId,
            files = encodedFiles.Select(f => new
            {
                f.FileId,
                f.FileName,
                f.SizeBytes,
                f.Encoding,
                encodedChars = f.EncodedData.Length
            })
        });
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        if (!await _repo.IsSuperAdminAsync(CurrentWorkspace.OrgId, ActorSub, ct))
            return StatusCode(403, new { message = "Chỉ Super Admin mới có quyền xem phản hồi." });

        var rows = await _repo.ListFeedbackForOrgAsync(CurrentWorkspace.OrgId, ct);
        return Ok(rows);
    }

    [HttpGet("files/{fileId:guid}")]
    public async Task<IActionResult> DownloadFile(Guid fileId, [FromQuery] bool inline = false, CancellationToken ct = default)
    {
        if (!await _repo.IsSuperAdminAsync(CurrentWorkspace.OrgId, ActorSub, ct))
            return StatusCode(403);

        var rec = await _repo.GetFeedbackFileAsync(CurrentWorkspace.OrgId, fileId, ct);
        if (rec == null)
            return NotFound();

        Response.Headers.XContentTypeOptions = "nosniff";
        var isImage = rec.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);

        if (!string.IsNullOrEmpty(rec.EncodedData))
        {
            var decodedBytes = FeedbackPayloadCodec.Decode(rec.Encoding, rec.EncodedData);
            if (inline && isImage)
                return File(decodedBytes, rec.ContentType);

            return File(decodedBytes, "application/octet-stream", Path.GetFileName(rec.FileName));
        }

        if (!string.IsNullOrWhiteSpace(rec.StoredPath) && System.IO.File.Exists(rec.StoredPath))
        {
            var stream = System.IO.File.OpenRead(rec.StoredPath);
            if (inline && isImage)
                return File(stream, rec.ContentType);

            return File(stream, "application/octet-stream", Path.GetFileName(rec.FileName));
        }

        return NotFound();
    }

    [HttpPatch("{feedbackId:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid feedbackId, [FromBody] UpdateFeedbackStatusRequest req, CancellationToken ct)
    {
        if (!await _repo.IsSuperAdminAsync(CurrentWorkspace.OrgId, ActorSub, ct))
            return StatusCode(403);

        var status = (req?.Status ?? "").Trim().ToUpperInvariant();
        if (!AllowedStatuses.Contains(status))
            return BadRequest(new { message = "Trạng thái không hợp lệ." });

        var ok = await _repo.UpdateFeedbackStatusAsync(CurrentWorkspace.OrgId, feedbackId, status, ct);
        return ok ? Ok(new { success = true, status }) : NotFound();
    }
}
