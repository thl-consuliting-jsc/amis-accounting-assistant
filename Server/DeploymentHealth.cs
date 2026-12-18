using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using System.Net;
using System.Security.Cryptography;
using System.Text;

internal static class DeploymentHealth
{
    public static void MapDeploymentHealth(this WebApplication app)
    {
        var version = Path.Combine(AppContext.BaseDirectory, "thl-release.txt");
        var keyPath = Path.Combine(AppContext.BaseDirectory, "thl-probe.key");
        if (!File.Exists(version) || !File.Exists(keyPath)) return;
        var revision = File.ReadAllText(version).Trim();
        if (revision.Length != 40 || !revision.All(char.IsAsciiHexDigit)) return;
        // Captured once at startup so a stale process cannot report newly copied files.
        app.MapGet("/api/deployment/version", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Text(revision);
        });
        var secret = Encoding.UTF8.GetBytes(File.ReadAllText(keyPath).Trim());
        app.MapGet("/api/deployment/ready", async (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (ctx.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip) ||
                secret.Length < 32 || !CryptographicOperations.FixedTimeEquals(secret,
                    Encoding.UTF8.GetBytes(ctx.Request.Headers["X-THL-Probe"].ToString())))
                return Results.NotFound();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                timeout.CancelAfter(TimeSpan.FromSeconds(6));
                await using var db = new SqlConnection(app.Configuration.GetConnectionString("IdentityDb"));
                await db.OpenAsync(timeout.Token);
                await using var cmd = db.CreateCommand();
                cmd.CommandText = "SELECT CASE WHEN DB_NAME() = 'HUNG_DB3' AND OBJECT_ID('core.OrganizationMembers','U') IS NOT NULL AND OBJECT_ID('iam.RolePermissions','U') IS NOT NULL THEN 1 ELSE 0 END";
                if (!Equals(await cmd.ExecuteScalarAsync(timeout.Token), 1)) return Results.StatusCode(503);
                return Results.Text(revision);
            }
            catch (Exception) { return Results.StatusCode(503); }
        });
    }
}
