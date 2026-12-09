using System.IO;
using System.Linq;
using AmisAssistant.Server.BuildingBlocks.Architecture;
using AmisAssistant.Server.Modules.Accounting;
using AmisAssistant.Server.Modules.FdiEInvoice;
using AmisAssistant.Server.Modules.Identity;
using Microsoft.AspNetCore.Builder;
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

// Add services to the container.
builder.Services.AddControllers();
builder.Services.AddHttpClient();
builder.Services.AddSystemArchitectureBuildingBlocks();
builder.Services.AddIdentityModule();
builder.Services.AddAccountingModule();
builder.Services.AddFdiEInvoiceModule(builder.Configuration);

// Configure CORS for Angular and Tauri UI
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll", policy =>
    {
        policy.AllowAnyOrigin()
              .AllowAnyMethod()
              .AllowAnyHeader();
    });
});

var app = builder.Build();

app.Use(async (context, next) =>
{
    if (context.Request.Headers.ContainsKey("Access-Control-Request-Private-Network"))
    {
        context.Response.Headers["Access-Control-Allow-Private-Network"] = "true";
    }
    if (context.Request.Method == "OPTIONS")
    {
        context.Response.Headers["Access-Control-Allow-Origin"] = "*";
        context.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST, PUT, DELETE, OPTIONS";
        context.Response.Headers["Access-Control-Allow-Headers"] = "*";
        context.Response.Headers["Access-Control-Allow-Private-Network"] = "true";
        context.Response.StatusCode = 204;
        return;
    }
    await next();
});

app.UseCors("AllowAll");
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

app.UseAuthorization();

app.MapControllers();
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
