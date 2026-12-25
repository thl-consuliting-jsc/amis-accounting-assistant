using System;
using System.IO;
using System.Linq;
using AmisAssistant.Server.BuildingBlocks.Architecture;
using AmisAssistant.Server.Modules.Accounting;
using AmisAssistant.Server.Modules.Bank;
using AmisAssistant.Server.Modules.AccountingFlow;
using AmisAssistant.Server.Modules.CFlow;
using AmisAssistant.Server.Modules.MasterDataV2;
using AmisAssistant.Server.Modules.FdiEInvoice;
using AmisAssistant.Server.Modules.Identity;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

// Configure URLs: port 9092 (Client & API) and port 9093 (API) - support both IPv4 and IPv6
var urls = Environment.GetEnvironmentVariable("ASPNETCORE_URLS") ?? "http://0.0.0.0:9092;http://0.0.0.0:9093;http://[::]:9092;http://[::]:9093";
builder.WebHost.UseUrls(urls);
builder.WebHost.UseShutdownTimeout(TimeSpan.FromSeconds(2));
builder.Services.Configure<HostOptions>(options =>
{
    options.ShutdownTimeout = TimeSpan.FromSeconds(2);
});

// Add services to the container.
builder.Services.AddControllers();
builder.Services.AddHttpClient();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "thl_session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Events.OnRedirectToLogin = ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
    });
builder.Services.AddSystemArchitectureBuildingBlocks();
builder.Services.AddIdentityModule();
builder.Services.AddBankModule(builder.Configuration);
builder.Services.AddCFlowModule(builder.Configuration);
builder.Services.AddMasterDataV2Module(builder.Configuration);
builder.Services.AddAccountingFlowModule(builder.Configuration);
builder.Services.AddAccountingModule();
builder.Services.AddETaxModule(builder.Configuration);

// Configure CORS for Angular and Tauri UI
builder.Services.AddCors(options =>
{
    options.AddPolicy("WebClient", policy =>
    {
        policy.WithOrigins((builder.Configuration["GoogleOAuth:FrontendBaseUrl"] ?? builder.Configuration["Authentication:Google:FrontendBaseUrl"] ?? "http://localhost:1420").TrimEnd('/'))
              .AllowCredentials()
              .AllowAnyMethod()
              .AllowAnyHeader();
    });
});

var app = builder.Build();

app.UseCors("WebClient");
app.UseSystemVersionHeaders();

// Serve Angular Web Client
string currentDir = Directory.GetCurrentDirectory();
string[] clientCandidates = new[]
{
    Path.Combine(currentDir, "Client", "dist", "amt-chat-internal", "browser"),
    Path.Combine(AppContext.BaseDirectory, "Client"),
    Path.Combine(AppContext.BaseDirectory, "..", "Client", "dist", "amt-chat-internal", "browser"),
    @"D:\2026\1.Work\9.PHUONG\Client\dist\amt-chat-internal\browser"
};

string? clientDist = clientCandidates.FirstOrDefault(Directory.Exists);
if (clientDist != null)
{
    var fileProvider = new PhysicalFileProvider(clientDist);
    app.UseDefaultFiles(new DefaultFilesOptions
    {
        FileProvider = fileProvider
    });
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = fileProvider
    });
}

app.UseRouting();
app.UseAuthentication();
app.UseMiddleware<AmisAssistant.Server.Modules.Identity.Infrastructure.WorkspaceGate>();
app.UseAuthorization();

app.MapControllers();
app.MapDeploymentHealth();
app.MapHub<SystemArchitectureHub>("/hubs/system-architecture");

if (clientDist != null)
{
    string indexPath = Path.Combine(clientDist, "index.html");
    if (File.Exists(indexPath))
    {
        app.MapFallback(async context =>
        {
            if (context.Request.Path.Value?.StartsWith("/api") != true)
            {
                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.SendFileAsync(indexPath);
            }
            else
            {
                context.Response.StatusCode = 404;
            }
        });
    }
}

app.Run();
