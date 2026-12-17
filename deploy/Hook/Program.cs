using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

const string repo = "thl-consuliting-jsc/amis-accounting-assistant";
var test = args is ["--test"];
var secret = Encoding.UTF8.GetBytes(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"hook.key")).Trim());
if (secret.Length < 32) throw new InvalidOperationException("Short key");
var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(o => {
    o.Listen(IPAddress.Loopback, test ? 19096 : 19095);
    o.Limits.MaxRequestBodySize = 2_097_152;
    o.Limits.MaxConcurrentConnections = 32;
});
var app = builder.Build();
var recent = new HashSet<string>();
var gate = new SemaphoreSlim(1);
app.MapGet("/ready", () => "thl-hook-v1");
app.MapPost("/github", async (HttpRequest req) => {
    if (!req.HasJsonContentType()) return Results.StatusCode(415);
    using var buf = new MemoryStream();
    await req.Body.CopyToAsync(buf, req.HttpContext.RequestAborted);
    var expected = "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(secret,buf.ToArray()));
    if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected),
        Encoding.ASCII.GetBytes(req.Headers["X-Hub-Signature-256"].ToString()))) return Results.Unauthorized();
    JsonElement payload;
    try { payload = JsonSerializer.Deserialize<JsonElement>(buf.ToArray()); }
    catch (JsonException) { return Results.BadRequest(); }
    static JsonElement Field(JsonElement e,string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key,out var v) ? v : default;
    static string? S(JsonElement e,string key) => Field(e,key) is {ValueKind: JsonValueKind.String} v ? v.GetString() : null;
    if (S(Field(payload,"repository"),"full_name") != repo) return Results.StatusCode(403);
    var evt = req.Headers["X-GitHub-Event"].ToString();
    if (evt == "ping") return Results.Ok();
    var run = Field(payload,"workflow_run");
    if (evt != "workflow_run" || S(payload,"action") != "completed" ||
        S(run,"status") != "completed" || S(run,"conclusion") != "success" ||
        S(run,"event") != "push" || S(run,"head_branch") != "main" ||
        S(run,"path") != ".github/workflows/thl-release.yml" ||
        S(Field(run,"head_repository"),"full_name") != repo) return Results.NoContent();
    var key = Convert.ToHexString(SHA256.HashData(buf.ToArray()));
    if (!await gate.WaitAsync(1000)) return Results.StatusCode(503);
    try {
        if (recent.Contains(key)) return Results.NoContent();
        if (!test) {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"schtasks.exe"),
                "/Run /TN THL-Main-Deploy") {UseShellExecute=false, CreateNoWindow=true};
            using var p = Process.Start(info);
            if (p == null || !p.WaitForExit(4000) || p.ExitCode != 0) return Results.StatusCode(503);
        }
        if (recent.Count >= 512) recent.Clear();
        recent.Add(key);
        return Results.Accepted();
    } finally { gate.Release(); }
});
app.Run();
