using AmisAssistant.Server.Modules.Identity.Application;
using Microsoft.AspNetCore.Mvc.Controllers;
namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

public sealed class WorkspaceGate(RequestDelegate next)
{
    private sealed record JoinWorkspaceRequest(Guid OrgId);

    public async Task InvokeAsync(HttpContext ctx, GoogleAuthService auth, SqlIdentityRepository repo)
    {
        var req = ctx.Request;
        ctx.Response.Headers.CacheControl = "no-store";
        var action = ctx.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
        bool workspace = req.Path == "/api/identity/workspaces";
        bool joinRequest = req.Path == "/api/identity/workspaces/request-join" && HttpMethods.IsPost(req.Method);
        if (action?.ControllerName == "Auth" || (!workspace && !joinRequest && action == null && !req.Path.StartsWithSegments("/hubs")))
        {
            await next(ctx);
            return;
        }
        var user = auth.ReadSession(req.Cookies[GoogleAuthService.SessionCookieName]).User;
        if (user == null) { ctx.Response.StatusCode = 401; return; }
        if (joinRequest)
        {
            JoinWorkspaceRequest? body;
            try
            {
                body = await req.ReadFromJsonAsync<JoinWorkspaceRequest>(ctx.RequestAborted);
            }
            catch
            {
                ctx.Response.StatusCode = 400;
                await ctx.Response.WriteAsJsonAsync(new { message = "Dữ liệu yêu cầu không hợp lệ." });
                return;
            }
            if (body == null || body.OrgId == Guid.Empty)
            {
                ctx.Response.StatusCode = 400;
                await ctx.Response.WriteAsJsonAsync(new { message = "Vui lòng chọn công ty / tổ chức." });
                return;
            }
            try
            {
                await repo.RequestJoinOrganizationAsync(user, body.OrgId, ctx.RequestAborted);
                var pending = await repo.GetPendingMembershipsAsync(user.GoogleSub, ctx.RequestAborted);
                var available = await repo.GetJoinableOrganizationsAsync(ctx.RequestAborted);
                await ctx.Response.WriteAsJsonAsync(new { success = true, pendingOrganizations = pending, availableOrganizations = available });
            }
            catch (KeyNotFoundException ex)
            {
                ctx.Response.StatusCode = 404;
                await ctx.Response.WriteAsJsonAsync(new { message = ex.Message });
            }
            catch (ArgumentException ex)
            {
                ctx.Response.StatusCode = 400;
                await ctx.Response.WriteAsJsonAsync(new { message = ex.Message });
            }
            catch (Microsoft.Data.SqlClient.SqlException)
            {
                ctx.Response.StatusCode = 503;
            }
            return;
        }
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
            var pending = list.Count == 0 ? await repo.GetPendingMembershipsAsync(user.GoogleSub, ctx.RequestAborted) : [];
            var available = list.Count == 0 ? await repo.GetJoinableOrganizationsAsync(ctx.RequestAborted) : [];
            await ctx.Response.WriteAsJsonAsync(new { user.Email, workspaces = list, pendingOrganizations = pending, availableOrganizations = available });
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
        ctx.Items["actorEmail"] = user.Email;
        try { await next(ctx); }
        catch(Exception ex) when((action.ControllerName=="Drive" || action.ControllerName=="BankStatements") && !ctx.Response.HasStarted && ex is not OperationCanceledException)
        {
            ctx.Response.StatusCode=502;
            await ctx.Response.WriteAsJsonAsync(new {message="Không truy cập được kho. Kiểm tra kết nối Google Drive."});
        }
    }

    internal static bool HasBusinessView(HashSet<string> rights) =>
        rights.Contains("EINVOICE:VIEW") || rights.Contains("ETAX:VIEW") || rights.Contains("GNT:VIEW");

    internal static bool InvoiceAccess(Workspace w, string? taxCode, bool sync) =>
        !string.IsNullOrWhiteSpace(taxCode) && w.Companies.TryGetValue(taxCode.Trim(), out var rights) &&
        rights.Contains("EINVOICE:VIEW") && (!sync || rights.Contains("EINVOICE:SYNC"));

    // Both the overview and the scheduler include invoices, declarations and payment vouchers.
    internal static HashSet<string> CombinedCompanies(Workspace w, bool sync) =>
        w.Companies.Where(pair =>
            pair.Value.Contains("EINVOICE:VIEW") && pair.Value.Contains("ETAX:VIEW") && pair.Value.Contains("GNT:VIEW") &&
            (!sync || (pair.Value.Contains("EINVOICE:SYNC") && pair.Value.Contains("ETAX:SYNC") && pair.Value.Contains("GNT:SYNC"))))
            .Select(pair => pair.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool Allows(Workspace w,HttpRequest req,ControllerActionDescriptor action)
    {
        var read = HttpMethods.IsGet(req.Method);
        if(action.ControllerName=="Step5")
        {
            if(!w.Companies.TryGetValue(req.RouteValues["taxCode"]?.ToString() ?? "", out var s5p)) return false;
            bool canReadS5 = s5p.Contains("DRIVE:READ") || s5p.Contains("DRIVE:WRITE") || s5p.Contains("DRIVE:MANAGE") || HasBusinessView(s5p);
            bool canWriteS5 = s5p.Contains("DRIVE:WRITE") || s5p.Contains("DRIVE:MANAGE") || s5p.Contains("EINVOICE:SYNC") || s5p.Contains("ETAX:SYNC");
            bool canApproveGate3 = w.Role is "OWNER" or "CHIEF_ACCOUNTANT";
            return action.ActionName switch
            {
                "GetPeriod" or "GetGate2Checks" or "ExportVatWorkbook" or "ExportAmisZip" => read && canReadS5,
                "RunClassification" or "UpdateEntry" or "ConfirmEntry" or "SubmitForApproval" or "PublishToDrive" => !read && canWriteS5,
                "ApprovePeriod" or "RejectPeriod" => !read && canApproveGate3,
                _ => false
            };
        }
        if(action.ControllerName=="MonthOverview")
        {
            if(!w.Companies.TryGetValue(req.RouteValues["taxCode"]?.ToString() ?? "", out var ovp)) return false;
            bool canWriteOverview = ovp.Contains("DRIVE:WRITE") || ovp.Contains("DRIVE:MANAGE");
            return action.ActionName switch
            {
                "GetYear" or "GetQuestions" => read && (ovp.Contains("DRIVE:READ") || canWriteOverview || HasBusinessView(ovp)),
                "InspectFiles" or "SaveAnswer" or "SaveSkip" => !read && canWriteOverview,
                _ => false
            };
        }
        if(action.ControllerName=="MasterData")
        {
            if(!w.Companies.TryGetValue(req.RouteValues["taxCode"]?.ToString() ?? "", out var mp)) return false;
            bool canReadMaster = mp.Contains("DRIVE:READ") || mp.Contains("DRIVE:WRITE") || mp.Contains("DRIVE:MANAGE") || HasBusinessView(mp);
            bool canWriteMaster = mp.Contains("DRIVE:WRITE") || mp.Contains("DRIVE:MANAGE") || mp.Contains("EINVOICE:SYNC") || mp.Contains("ETAX:SYNC");
            return action.ActionName switch
            {
                "GetSnapshot" or "ExportPendingDeltas" => read && canReadMaster,
                "ImportExcel" or "UpsertPartner" or "UpsertProject" or "UpsertRule" or "UpdateRule" or "DeleteRule" or "SeedDefaultRules" or "ConfirmAmisDelta" => !read && canWriteMaster,
                _ => false
            };
        }
        if(action.ControllerName=="CFlow")
        {
            if(!w.Companies.TryGetValue(req.RouteValues["taxCode"]?.ToString() ?? "", out var cp)) return false;
            bool canReadCflow = cp.Contains("DRIVE:READ") || cp.Contains("DRIVE:WRITE") || cp.Contains("DRIVE:MANAGE") || HasBusinessView(cp);
            bool canWriteCflow = cp.Contains("DRIVE:WRITE") || cp.Contains("DRIVE:MANAGE");
            return action.ActionName switch
            {
                "ListProjects" or "ProjectPnL" or "ListContracts" or "ListMilestones" or "ListWaiting" or "TrainingStats" or "ExportTrainingJsonl" => read && canReadCflow,
                "UpsertProject" or "ExtractContract" or "ApproveContract" or "PreviewBatch" or "ApproveBatch" => !read && canWriteCflow,
                _ => false
            };
        }
        if(action.ControllerName=="BankStatements")
        {
            if(action.ActionName=="Catalog") return read;
            if(!w.Companies.TryGetValue(req.RouteValues["taxCode"]?.ToString() ?? "", out var bp)) return false;
            bool canReadBank = bp.Contains("DRIVE:READ") || bp.Contains("DRIVE:WRITE") || bp.Contains("DRIVE:MANAGE") || HasBusinessView(bp);
            bool canWriteBank = bp.Contains("DRIVE:WRITE") || bp.Contains("DRIVE:MANAGE");
            return action.ActionName switch
            {
                "List" or "Download" or "Preview" or "Overview" or "Transactions" => read && canReadBank,
                "Inspect" or "Upload" or "PublishSnapshot" => !read && canWriteBank,
                _ => false
            };
        }
        if(action.ControllerName=="Drive")
        {
            if(action.ActionName=="StepDocumentCatalog")return read;
            if(!w.Companies.TryGetValue(req.RouteValues["taxCode"]?.ToString() ?? "",out var p)) return false;
            bool hasAnyView = HasBusinessView(p);
            bool hasAnyDrive = p.Contains("DRIVE:READ") || p.Contains("DRIVE:WRITE") || p.Contains("DRIVE:MANAGE");
            return action.ActionName switch
            {
                "Status" => hasAnyDrive,
                "Unlink" => w.Role=="OWNER" && p.Contains("DRIVE:MANAGE"),
                "List" or "Download" or "Preview" => p.Contains("DRIVE:READ"),
                "Archive" => HttpMethods.IsDelete(req.Method) && w.CanArchive(req.RouteValues["taxCode"]!.ToString()!),
                "Upload" => p.Contains("DRIVE:WRITE"),
                "InspectStepDocuments" or "UploadStepDocuments" => p.Contains("DRIVE:WRITE") || p.Contains("DRIVE:MANAGE"),
                "SnapshotMeta" => hasAnyDrive || hasAnyView,
                "DownloadSnapshot" => hasAnyDrive || hasAnyView,
                "UploadSnapshot" => p.Contains("DRIVE:WRITE") || p.Contains("DRIVE:MANAGE"),
                _ => false
            };
        }
        if (action.ControllerName == "Iam")
        {
            if (req.RouteValues.TryGetValue("orgId",out var org) && Guid.Parse(org!.ToString()!) != w.OrgId) return false;
            if(action.AttributeRouteInfo?.Template?.EndsWith("/drives")==true)
                return read && w.Permissions.Contains("DRIVE:MANAGE");
            if(action.ActionName is "AssignCompanyVault" or "DeleteDriveVault")
                return w.Role=="OWNER" && w.Permissions.Contains("DRIVE:MANAGE");
            if(action.ActionName is "OffboardMember" or "DeleteMember" or "DeleteCompany" && w.Role!="OWNER") return false;
            return w.Permissions.Contains("IAM:MANAGE");
        }
        if (action.ControllerName == "Assistant")
            return action.ActionName == "Ask" && HttpMethods.IsPost(req.Method) || action.ActionName == "Topics" && read;
        if (action.ControllerName == "Feedback")
            return action.ActionName is "CheckAccess" or "Submit" or "List" or "DownloadFile" or "UpdateStatus";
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
            if (!HasBusinessView(syncRights)) return false;
            return read || (HttpMethods.IsPost(req.Method) && action.ActionName == "Acknowledge");
        }
        string? taxCode = req.RouteValues["taxCode"]?.ToString();
        if (action.ControllerName == "FdiSyncSchedule")
        {
            var permitted = CombinedCompanies(w, sync: !read);
            return action.ActionName switch
            {
                "CompanySchedules" or "Coverage" or "LatestScheduleRun" =>
                    read && taxCode != null && permitted.Contains(taxCode),
                "CompanyRetryQueue" =>
                    read && InvoiceAccess(w, taxCode, sync: false),
                "RunRetryQueueNow" or "DismissRetryQueueItem" =>
                    !read && InvoiceAccess(w, taxCode, sync: true),
                "UpsertSchedule" or "StartOnboardingSync" or "CancelCompanyScheduleRun" or "CatchUpIfMissing" =>
                    !read && taxCode != null && permitted.Contains(taxCode),
                "SyncLeaseStatus" => read && taxCode != null && permitted.Contains(taxCode),
                "SyncLeaseHeartbeat" or "SyncLeaseRelease" => !read && taxCode != null && permitted.Contains(taxCode),
                "AllSchedules" or "QueueSummary" => read && permitted.Count > 0,
                // The controller checks every schedule ID and body MST before executing a command.
                "ToggleSchedule" or "DeleteSchedule" or "RunNow" or "BatchUpsert" or "BatchRun" or
                "BatchToggle" or "BatchDelete" or "StopAllScheduleRuns" => !read && permitted.Count > 0,
                _ => false
            };
        }
        if (action.ControllerName is not ("FdiEInvoice" or "FdiTax")) return false;
        var route = action.AttributeRouteInfo?.Template ?? "";
        if (action.ActionName == "Companies") return read && w.Companies.Values.Any(HasBusinessView);
        if (action.ControllerName == "FdiEInvoice")
        {
            if (action.ActionName == "LookupCompany") return read && InvoiceAccess(w, taxCode, sync: false);
            if (action.ActionName is "OriginalPdfCaptcha" or "DownloadVerifiedOriginalPdf")
                return HttpMethods.IsPost(req.Method) && InvoiceAccess(w, taxCode, sync: true);
            if (action.ActionName == "Overview") return read && CombinedCompanies(w, sync: false).Count > 0;
            if (action.ActionName == "CompanyMonthlyOverview")
                return read && taxCode != null && CombinedCompanies(w, sync: false).Contains(taxCode);
            if (action.ActionName is "StartBatchSyncJob" or "BatchSyncJob" or "CancelBatchSyncJob")
                return (read ? action.ActionName == "BatchSyncJob" : HttpMethods.IsPost(req.Method) && action.ActionName != "BatchSyncJob")
                    && w.Companies.Keys.Any(code => InvoiceAccess(w, code, sync: !read));
        }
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
