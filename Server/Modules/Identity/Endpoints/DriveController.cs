using AmisAssistant.Server.Modules.Identity.Infrastructure;
using AmisAssistant.Server.Modules.Identity.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using System.Security.Cryptography;

namespace AmisAssistant.Server.Modules.Identity.Endpoints;

[ApiController,Route("api/identity/drive/{taxCode}")]
public sealed class DriveController(SqlIdentityRepository repo,IGoogleDriveStorageClient storage,
    IGoogleDriveQuotaClient quota,IDataProtectionProvider dp):ControllerBase
{
    Workspace Scope => (Workspace)HttpContext.Items[typeof(Workspace)]!;
    string Actor => (string)HttpContext.Items["actor"]!;
    private static readonly SemaphoreSlim[] Locks = Enumerable.Range(0,64).Select(_=>new SemaphoreSlim(1)).ToArray();

    [HttpPost("~/api/identity/drive/vaults/{vault:guid}/quota")]
    public async Task<IActionResult> RefreshQuota(Guid vault,CancellationToken ct)
    {
        var cipher=await repo.QuotaKey(Scope.OrgId,vault,Scope.Role=="OWNER"?null:Actor,ct);
        if(cipher==null)return NotFound();
        var token=await Token(new VaultKey(vault,"",cipher),ct);
        var value=await quota.EvaluateQuotaAsync(token,null,null,ct);
        await repo.SaveQuota(Scope.OrgId,vault,value,ct);
        return Ok(value);
    }

    [HttpPost("unlink")]
    public async Task<IActionResult> Unlink(string taxCode,CancellationToken ct)
    {
        await repo.UnlinkDrive(Scope.OrgId,Actor,taxCode,ct);
        return NoContent();
    }

    [HttpGet("files")]
    public async Task<IActionResult> List(string taxCode,CancellationToken ct)
    {
        if(await repo.ResolveDrive(Scope.OrgId,taxCode,null,ct)==null)return NotFound();
        return Ok(await repo.Documents(Scope.OrgId,taxCode,ct));
    }

    private Task<string> Token(VaultKey vault,CancellationToken ct) =>
        storage.RefreshAccessTokenAsync(dp.CreateProtector("THL.Drive.v1",Scope.OrgId.ToString()).Unprotect(vault.Cipher),ct);

    [HttpGet("files/{document:guid}")]
    public async Task<IActionResult> Download(string taxCode,Guid document,CancellationToken ct)
    {
        var target=await repo.ResolveDrive(Scope.OrgId,taxCode,document,ct);
        if(target==null)return NotFound();
        var file=await storage.DownloadFileAsync(await Token(target.Value.Key,ct),target.Value.FileId,ct);
        return File(file.Content,"application/octet-stream",Path.GetFileName(file.FileName));
    }

    [HttpPost("files"),RequestSizeLimit(26*1024*1024)]
    public async Task<IActionResult> Upload(string taxCode,IFormFile file,CancellationToken ct)
    {
        if(file.Length is <=0 or >25*1024*1024 || file.FileName.Length>255)return BadRequest();
        var org=Scope.OrgId;
        await using var stream=file.OpenReadStream();
        var hash=Convert.ToHexString(await SHA256.HashDataAsync(stream,ct));
        stream.Position=0;
        var gate=Locks[HashCode.Combine(org,taxCode,hash)&63];
        await gate.WaitAsync(ct);
        try
        {
            var target=await repo.ResolveDrive(org,taxCode,null,ct);
            if(target==null)return NotFound();
            if(await repo.Exists(org,taxCode,hash,ct))return Ok(new {duplicate=true});
            var key=target.Value.Key;
            var token=await Token(key,ct);
            var check=await quota.EvaluateQuotaAsync(token,null,null,ct);
            await repo.SaveQuota(org,key.Id,check,ct);
            if(!check.Meets10GbRequirement)return Conflict(new {message=check.Message});
            const string category=DriveVaultCategories.RawInput;
            var folder=await storage.EnsureCategoryFolderAsync(token,key.Root,taxCode,category,ct);
            var uploaded=await storage.UploadFileAsync(token,folder,category,Path.GetFileName(file.FileName),"application/octet-stream",stream,ct,hash);
            await repo.RecordDocument(org,Actor,taxCode,key.Id,uploaded,hash,CancellationToken.None);
            return Ok(new {duplicate=false});
        }
        finally {gate.Release();}
    }
}
