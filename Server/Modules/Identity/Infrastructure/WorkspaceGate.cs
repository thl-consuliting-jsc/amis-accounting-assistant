using AmisAssistant.Server.Modules.Identity.Application;
using Microsoft.AspNetCore.Mvc.Controllers;
namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

public sealed class WorkspaceGate(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext ctx, GoogleAuthService auth, SqlIdentityRepository repo)
    {
        var req = ctx.Request;
        ctx.Response.Headers.CacheControl = "no-store";
        var action = ctx.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
        bool workspace = req.Path == "/api/identity/workspaces";
        if (action?.ControllerName == "Auth" || (!workspace && action == null && !req.Path.StartsWithSegments("/hubs")))
        {
            await next(ctx);
            return;
        }
        var user = auth.ReadSession(req.Cookies[GoogleAuthService.SessionCookieName]).User;
        if (user == null) { ctx.Response.StatusCode = 401; return; }
        List<Workspace> list;
        try
        {
            list = await repo.AccessAsync(user,workspace,ctx.RequestAborted);
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            ctx.Response.StatusCode = 503;
            return;
        }
        if (workspace)
        {
            await ctx.Response.WriteAsJsonAsync(new { user.Email, workspaces = list });
            return;
        }
        var w = Guid.TryParse(req.Headers["X-Organization-Id"],out var id)
            ? list.Find(x => x.OrgId == id) : !req.Headers.ContainsKey("X-Organization-Id") && list.Count == 1 ? list[0] : null;
        if (w == null || action == null || !Allows(w,req,action))
        {
            ctx.Response.StatusCode = 403;
            return;
        }
        ctx.Items[typeof(Workspace)] = w;
        ctx.Items["actor"] = user.GoogleSub;
        try { await next(ctx); }
        catch(Exception ex) when(action.ControllerName=="Drive" && !ctx.Response.HasStarted && ex is not OperationCanceledException)
        {
            ctx.Response.StatusCode=502;
            await ctx.Response.WriteAsJsonAsync(new {message="Không truy cập được kho. Kiểm tra kết nối Google Drive."});
        }
    }

    public static bool Allows(Workspace w,HttpRequest req,ControllerActionDescriptor action)
    {
        var read = HttpMethods.IsGet(req.Method);
        if(action.ControllerName=="Drive")
        {
            if(action.ActionName=="RefreshQuota")return w.Permissions.Contains("DRIVE:MANAGE");
            if(!w.Companies.TryGetValue(req.RouteValues["taxCode"]?.ToString() ?? "",out var p)) return false;
            return action.ActionName switch
            {
                "Status" => p.Contains("DRIVE:READ") || p.Contains("DRIVE:WRITE") || p.Contains("DRIVE:MANAGE"),
                "Unlink" => w.Role=="OWNER" && p.Contains("DRIVE:MANAGE"),
                "List" or "Download" => p.Contains("DRIVE:READ"),
                "Upload" => p.Contains("DRIVE:WRITE"),
                _ => false
            };
        }
        if (action.ControllerName == "Iam")
        {
            if (req.RouteValues.TryGetValue("orgId",out var org) && Guid.Parse(org!.ToString()!) != w.OrgId) return false;
            if(action.AttributeRouteInfo?.Template?.EndsWith("/drives")==true)
                return read && w.Permissions.Contains("DRIVE:MANAGE");
            if(action.ActionName=="AssignCompanyVault")
                return w.Role=="OWNER" && w.Permissions.Contains("DRIVE:MANAGE");
            if(action.ActionName=="OffboardMember" && w.Role!="OWNER") return false;
            return w.Permissions.Contains("IAM:MANAGE");
        }
        if (action.ControllerName == "SystemArchitecture")
        {
            if (read && action.ActionName is "GetManifest" or "GetClientMigrations" or "GetMasterStatus")
                return true;
            return HttpMethods.IsPost(req.Method) && w.Role == "OWNER" &&
                   action.ActionName is "SyncMasterDatabase" or "RegisterMigration" or "NotifyRuleUpdated";
        }
        if (action.ControllerName == "ETaxClientSync")
        {
            if (!w.Companies.TryGetValue(req.RouteValues["taxCode"]?.ToString() ?? "", out var syncRights))
                return false;
            bool hasAnyView = syncRights.Contains("EINVOICE:VIEW") ||
                              syncRights.Contains("ETAX:VIEW") ||
                              syncRights.Contains("GNT:VIEW");
            if (!hasAnyView) return false;
            return read || (HttpMethods.IsPost(req.Method) && action.ActionName == "Acknowledge");
        }
        if (action.ControllerName is not ("FdiEInvoice" or "FdiTax")) return false;
        var route = action.AttributeRouteInfo?.Template ?? "";
        if (action.ActionName == "Companies") return read && w.Companies.Values.Any(p=>p.Any(c=>c.EndsWith(":VIEW")));
        if (route.EndsWith("/credentials") || action.ActionName == "SaveCompany")
            return w.Role=="OWNER" && w.Companies.TryGetValue(req.RouteValues["taxCode"]?.ToString() ?? "",out var companyRights) &&
                companyRights.Contains("SECRET:MANAGE");
        if(route.Contains("/lookup/")) return false;
        bool tax = action.ControllerName == "FdiTax";
        if (!req.RouteValues.TryGetValue("taxCode",out var mst))
            return (route.Contains("/captcha") || route.EndsWith("/login")) &&
                w.Companies.Values.Any(p => p.Contains(tax ? "ETAX:SYNC" : "EINVOICE:SYNC"));
        if (!w.Companies.TryGetValue(mst?.ToString() ?? "",out var rights)) return false;
        var module = !tax ? "EINVOICE" : route.Contains("/payment-vouchers") ? "GNT" : "ETAX";
        var op = read ? (route.EndsWith("/export") || route.EndsWith("/file") || route.EndsWith("/xml") ||
            route.EndsWith("/pdf") || route.EndsWith(".xlsx") ? "EXPORT" : "VIEW") :
            req.Method == "DELETE" ? "DELETE" : req.Method == "PUT" ? "EDIT" :
            route.Contains("/jobs") || route.EndsWith("/sync") ? "SYNC" : "CREATE";
        if (tax && !route.Contains("/declarations") && !route.Contains("/payment-vouchers") && !rights.Contains("GNT:"+op)) return false;
        return rights.Contains(module+":"+op) && rights.Contains(module+":VIEW");
    }
}
