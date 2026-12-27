using System.Security.Cryptography;
using AmisAssistant.Server.Modules.Identity;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public class WorkspaceGateTests
{
    private readonly Workspace access = new(Guid.NewGuid(), "THL", "VIEWER", new(), new()
    {
        ["1234567890"] = new() {"EINVOICE:VIEW","ETAX:VIEW"}
    });

    private bool Can(string name,string verb,string route,string mst="1234567890",Guid? org=null)
    {
        var req = new DefaultHttpContext().Request;
        req.Method = verb;
        if (name == "Iam") req.RouteValues["orgId"] = org ?? access.OrgId;
        else if (mst != "") req.RouteValues["taxCode"] = mst;
        return WorkspaceGate.Allows(access,req,new ControllerActionDescriptor
        {
            ControllerName = name, ActionName = "Test",
            AttributeRouteInfo = new AttributeRouteInfo { Template = route }
        });
    }

    [Fact]
    public void SavingCredentialsRequiresOwnerAndCompanyPermission()
    {
        var req = new DefaultHttpContext().Request;
        req.Method = "PUT";
        req.RouteValues["taxCode"] = "1234567890";
        var action = new ControllerActionDescriptor
        {
            ControllerName = "FdiEInvoice", ActionName = "SaveCompanyCredentials",
            AttributeRouteInfo = new AttributeRouteInfo { Template = "companies/{taxCode}/credentials" }
        };
        var owner = access with { Role = "OWNER" };
        Assert.False(WorkspaceGate.Allows(owner,req,action));
        owner.Companies["1234567890"].Add("SECRET:MANAGE");
        Assert.True(WorkspaceGate.Allows(owner,req,action));
        Assert.False(WorkspaceGate.Allows(owner with { Role = "DRIVE_MANAGER" },req,action));
        req.RouteValues["taxCode"] = "9876543210";
        Assert.False(WorkspaceGate.Allows(owner,req,action));
    }

    [Theory]
    [InlineData("FdiEInvoice","GET","/invoices",true)]
    [InlineData("FdiEInvoice","GET","/export",false)]
    [InlineData("FdiEInvoice","PUT","/invoices/{id}/flags",false)]
    [InlineData("FdiEInvoice","POST","/gdt/jobs",false)]
    [InlineData("FdiTax","GET","/tax/declarations",true)]
    [InlineData("FdiTax","GET","/tax/payment-vouchers",false)]
    [InlineData("FdiTax","GET","/tax/declarations/{id}/file",false)]
    [InlineData("FdiTax","POST","/tax/jobs",false)]
    public void EnforcesScope(string name,string verb,string path,bool expected)
    {
        var route = "api/etax/companies/{taxCode}"+path;
        Assert.Equal(expected,Can(name,verb,route));
        Assert.False(Can(name,verb,route,"9876543210"));
    }

    [Fact]
    public void OverviewIsReadableByViewersButOnlyDriveWritersCanChangeIt()
    {
        bool Run(string action, string verb, string mst = "1234567890", string controller = "MonthOverview")
        {
            var req = new DefaultHttpContext().Request;
            req.Method = verb;
            req.RouteValues["taxCode"] = mst;
            return WorkspaceGate.Allows(access, req, new ControllerActionDescriptor { ControllerName = controller, ActionName = action });
        }
        Assert.True(Run("GetYear", "GET"));
        Assert.False(Run("GetYear", "GET", "9876543210"));
        Assert.False(Run("SaveAnswer", "PUT"));
        Assert.False(Run("InspectFiles", "POST"));
        Assert.False(Run("ConfirmEntry", "POST", controller: "Step5"));
        access.Companies["1234567890"].Add("DRIVE:WRITE");
        Assert.True(Run("SaveAnswer", "PUT"));
        Assert.True(Run("InspectFiles", "POST"));
        Assert.True(Run("SaveSkip", "PUT"));
        Assert.True(Run("ConfirmEntry", "POST", controller: "Step5"));
        Assert.False(Run("SaveSkip", "PUT", "9876543210"));
    }

    [Fact]
    public void SeparatesDriveFromAdministration()
    {
        access.Permissions.Add("DRIVE:MANAGE");
        Assert.True(Can("Iam","GET","orgs/{orgId}/drives"));
        Assert.False(Can("Iam","GET","orgs/{orgId}/members"));
        access.Permissions.Add("IAM:MANAGE");
        Assert.True(Can("Iam","GET","orgs/{orgId}/members"));
        Assert.False(Can("Iam","GET","orgs/{orgId}/members",org:Guid.NewGuid()));
        Assert.False(Can("FdiEInvoice","GET","api/etax/overview",""));

        var req = new DefaultHttpContext().Request;
        req.Method = "GET";
        req.RouteValues["taxCode"] = "1234567890";
        var statusAction = new ControllerActionDescriptor
        {
            ControllerName = "Drive",
            ActionName = "Status",
            AttributeRouteInfo = new AttributeRouteInfo { Template = "api/identity/drive/{taxCode}/status" }
        };
        Assert.False(WorkspaceGate.Allows(access, req, statusAction));
        access.Companies["1234567890"].Add("DRIVE:READ");
        Assert.True(WorkspaceGate.Allows(access, req, statusAction));
    }

    [Fact]
    public void AllowsClientSyncOnlyForAssignedCompaniesWithViewRights()
    {
        var req = new DefaultHttpContext().Request;
        req.Method = "GET";
        req.RouteValues["taxCode"] = "1234567890";
        var stateAction = new ControllerActionDescriptor
        {
            ControllerName = "ETaxClientSync",
            ActionName = "GetState",
            AttributeRouteInfo = new AttributeRouteInfo { Template = "api/etax/companies/{taxCode}/client-sync/state" }
        };
        Assert.True(WorkspaceGate.Allows(access, req, stateAction));

        req.RouteValues["taxCode"] = "9876543210";
        Assert.False(WorkspaceGate.Allows(access, req, stateAction));

        var ackReq = new DefaultHttpContext().Request;
        ackReq.Method = "POST";
        ackReq.RouteValues["taxCode"] = "1234567890";
        var ackAction = new ControllerActionDescriptor
        {
            ControllerName = "ETaxClientSync",
            ActionName = "Acknowledge",
            AttributeRouteInfo = new AttributeRouteInfo { Template = "api/etax/companies/{taxCode}/client-sync/ack" }
        };
        Assert.True(WorkspaceGate.Allows(access, ackReq, ackAction));

        var archReq = new DefaultHttpContext().Request;
        archReq.Method = "GET";
        var archManifest = new ControllerActionDescriptor
        {
            ControllerName = "SystemArchitecture",
            ActionName = "GetManifest",
            AttributeRouteInfo = new AttributeRouteInfo { Template = "api/system/architecture/manifest" }
        };
        Assert.True(WorkspaceGate.Allows(access, archReq, archManifest));

        archReq.Method = "POST";
        var archMutate = new ControllerActionDescriptor
        {
            ControllerName = "SystemArchitecture",
            ActionName = "NotifyRuleUpdated",
            AttributeRouteInfo = new AttributeRouteInfo { Template = "api/system/architecture/notify-rule-updated" }
        };
        Assert.False(WorkspaceGate.Allows(access, archReq, archMutate));

        var syncMasterAction = new ControllerActionDescriptor
        {
            ControllerName = "SystemArchitecture",
            ActionName = "SyncMasterDatabase",
            AttributeRouteInfo = new AttributeRouteInfo { Template = "api/system/architecture/sync-master" }
        };
        Assert.False(WorkspaceGate.Allows(access, archReq, syncMasterAction));
        Assert.True(WorkspaceGate.Allows(access with { Role = "OWNER" }, archReq, syncMasterAction));

        archReq.Method = "GET";
        var masterStatusAction = new ControllerActionDescriptor
        {
            ControllerName = "SystemArchitecture",
            ActionName = "GetMasterStatus",
            AttributeRouteInfo = new AttributeRouteInfo { Template = "api/system/architecture/master-status" }
        };
        Assert.True(WorkspaceGate.Allows(access, archReq, masterStatusAction));
    }

    [Fact]
    public void EnforcesDrivePgliteSnapshotPermissionsAcrossViewersAndDriveManagers()
    {
        var req = new DefaultHttpContext().Request;
        req.RouteValues["taxCode"] = "1234567890";

        var metaAction = new ControllerActionDescriptor
        {
            ControllerName = "Drive",
            ActionName = "SnapshotMeta",
            AttributeRouteInfo = new AttributeRouteInfo { Template = "api/identity/drive/{taxCode}/pglite-snapshot/meta" }
        };
        var dlAction = new ControllerActionDescriptor
        {
            ControllerName = "Drive",
            ActionName = "DownloadSnapshot",
            AttributeRouteInfo = new AttributeRouteInfo { Template = "api/identity/drive/{taxCode}/pglite-snapshot" }
        };
        var upAction = new ControllerActionDescriptor
        {
            ControllerName = "Drive",
            ActionName = "UploadSnapshot",
            AttributeRouteInfo = new AttributeRouteInfo { Template = "api/identity/drive/{taxCode}/pglite-snapshot" }
        };

        // Thành viên được phân quyền MST có quyền VIEW: được tự kiểm tra & tải gói (sẽ bị lọc theo quyền), KHÔNG được ghi đè lên Drive
        req.Method = "GET";
        Assert.True(WorkspaceGate.Allows(access, req, metaAction));
        Assert.True(WorkspaceGate.Allows(access, req, dlAction));
        req.Method = "PUT";
        Assert.False(WorkspaceGate.Allows(access, req, upAction));

        // Thành viên không thuộc MST đó bị chặn hoàn toàn
        req.RouteValues["taxCode"] = "9876543210";
        req.Method = "GET";
        Assert.False(WorkspaceGate.Allows(access, req, metaAction));
        Assert.False(WorkspaceGate.Allows(access, req, dlAction));

        // Người quản lý Drive (DRIVE:WRITE hoặc DRIVE:MANAGE) của đúng MST được phép đọc/đẩy snapshot (để đồng bộ sao kê & dữ liệu nhóm)
        var driveManager = new Workspace(Guid.NewGuid(), "THL", "DRIVE_MANAGER", new() { "DRIVE:MANAGE" }, new()
        {
            ["1234567890"] = new() { "DRIVE:READ", "DRIVE:WRITE", "DRIVE:MANAGE" }
        });
        req.RouteValues["taxCode"] = "1234567890";
        req.Method = "GET";
        Assert.True(WorkspaceGate.Allows(driveManager, req, metaAction));
        Assert.True(WorkspaceGate.Allows(driveManager, req, dlAction));
        req.Method = "PUT";
        Assert.True(WorkspaceGate.Allows(driveManager, req, upAction));
    }

    [Fact]
    public void IdentityModuleDataProtectionPersistsKeysAcrossRestarts()
    {
        var keysDir = Path.Combine(Path.GetTempPath(), $"thl-dp-keys-{Guid.NewGuid():N}");
        try
        {
            var orgId = Guid.NewGuid().ToString();
            const string sampleRefreshToken = "1//0gSampleGoogleDriveRefreshToken";
            string cipher;

            ServiceProvider BuildProvider()
            {
                var cfg = new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["DataProtection:KeysPath"] = keysDir
                    })
                    .Build();
                var services = new ServiceCollection();
                services.AddSingleton<IConfiguration>(cfg);
                services.AddLogging();
                services.AddHttpClient();
                services.AddIdentityModule();
                return services.BuildServiceProvider();
            }

            using (var p1 = BuildProvider())
            {
                var dp1 = p1.GetRequiredService<IDataProtectionProvider>();
                cipher = dp1.CreateProtector("THL.Drive.v1", orgId).Protect(sampleRefreshToken);
            }

            Assert.True(Directory.Exists(keysDir));
            Assert.NotEmpty(Directory.GetFiles(keysDir, "*.xml"));

            using (var p2 = BuildProvider())
            {
                var dp2 = p2.GetRequiredService<IDataProtectionProvider>();
                var plain = dp2.CreateProtector("THL.Drive.v1", orgId).Unprotect(cipher);
                Assert.Equal(sampleRefreshToken, plain);
            }
        }
        finally
        {
            if (Directory.Exists(keysDir)) Directory.Delete(keysDir, true);
        }
    }

    [Fact]
    public void DriveQuotaRefreshFailureClassificationIdentifiesRelinkConditions()
    {
        var crypto = DriveVaultQuotaRefreshService.ClassifyRefreshFailure(
            new CryptographicException("The key {abc} was not found in the key ring."));
        Assert.True(crypto.NeedsRelink);
        Assert.Equal("DRIVE_TOKEN_UNREADABLE", crypto.ErrorCode);

        var revoked = DriveVaultQuotaRefreshService.ClassifyRefreshFailure(
            new InvalidOperationException("Không làm mới được Google Drive token (HTTP 400): {\"error\":\"invalid_grant\"}"));
        Assert.True(revoked.NeedsRelink);
        Assert.Equal("DRIVE_TOKEN_REVOKED", revoked.ErrorCode);

        var forbidden = DriveVaultQuotaRefreshService.ClassifyRefreshFailure(
            new InvalidOperationException("Không kiểm tra được quota Google Drive (HTTP 403): insufficientPermissions"));
        Assert.False(forbidden.NeedsRelink);
        Assert.Equal("DRIVE_API_FORBIDDEN", forbidden.ErrorCode);
    }

    [Fact]
    public void EnforcesOwnerOnlyDeletePermissionsAcrossMembersCompaniesAndDriveVaults()
    {
        var orgId = Guid.NewGuid();
        var owner = new Workspace(orgId, "THL", "OWNER", new() { "IAM:MANAGE", "DRIVE:MANAGE" }, new());
        var chief = new Workspace(orgId, "THL", "CHIEF_ACCOUNTANT", new() { "IAM:MANAGE" }, new());
        var driveMgr = new Workspace(orgId, "THL", "DRIVE_MANAGER", new() { "DRIVE:MANAGE" }, new());

        bool CheckDelete(Workspace w, string actionName, string template)
        {
            var req = new DefaultHttpContext().Request;
            req.Method = "DELETE";
            req.RouteValues["orgId"] = orgId.ToString();
            return WorkspaceGate.Allows(w, req, new ControllerActionDescriptor
            {
                ControllerName = "Iam",
                ActionName = actionName,
                AttributeRouteInfo = new AttributeRouteInfo { Template = template }
            });
        }

        Assert.True(CheckDelete(owner, "DeleteMember", "api/identity/iam/orgs/{orgId}/members/{memberId}"));
        Assert.True(CheckDelete(owner, "DeleteCompany", "api/identity/iam/orgs/{orgId}/companies/{taxCode}"));
        Assert.True(CheckDelete(owner, "DeleteDriveVault", "api/identity/iam/orgs/{orgId}/drives/{vaultId}"));

        Assert.False(CheckDelete(chief, "DeleteMember", "api/identity/iam/orgs/{orgId}/members/{memberId}"));
        Assert.False(CheckDelete(chief, "DeleteCompany", "api/identity/iam/orgs/{orgId}/companies/{taxCode}"));
        Assert.False(CheckDelete(chief, "DeleteDriveVault", "api/identity/iam/orgs/{orgId}/drives/{vaultId}"));

        Assert.False(CheckDelete(driveMgr, "DeleteMember", "api/identity/iam/orgs/{orgId}/members/{memberId}"));
        Assert.False(CheckDelete(driveMgr, "DeleteCompany", "api/identity/iam/orgs/{orgId}/companies/{taxCode}"));
        Assert.False(CheckDelete(driveMgr, "DeleteDriveVault", "api/identity/iam/orgs/{orgId}/drives/{vaultId}"));
    }
}
