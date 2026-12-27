using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using AmisAssistant.Server.Services.Assistant;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Controllers;

public sealed record AssistantHistoryTurn(string Role, string Text);

public sealed record AssistantAskRequest(
    string Question,
    string? Screen = null,
    IReadOnlyList<AssistantHistoryTurn>? History = null);

/// <param name="Mode">kb: trả lời từ hướng dẫn; choose: hỏi lại ý; none: chưa có hướng dẫn; chat: chào hỏi; llm: AI trực tuyến.</param>
/// <param name="Section">Màn hình liên quan để giao diện hiện nút mở.</param>
public sealed record AssistantAskResponse(string Answer, string Mode, IReadOnlyList<string> Suggestions, string Section = "");

public sealed record AssistantTopic(string Group, string Question, string Answer, string Section, IReadOnlyList<string> Suggestions);

[ApiController]
[Route("api/assistant")]
public sealed class AssistantController(IConfiguration config, IHttpClientFactory httpFactory) : ControllerBase
{
    private static readonly HelpSearch Help = HelpSearch.Default;
    private static readonly Dictionary<string, string> ScreenTopics = new()
    {
        ["HOME"] = "bat-dau", ["INVOICES"] = "dong-bo-hoa-don", ["SUPPLIERS"] = "nha-cung-cap", ["TAX"] = "dong-bo-to-khai", ["BANK"] = "sao-ke",
        ["STEP3"] = "luong-bhxh", ["STEP4"] = "hop-dong", ["STEP5"] = "chay-phan-loai", ["MASTER_A"] = "danh-muc-nen",
        ["SCHEDULES"] = "lich-dong-bo", ["HISTORY"] = "lich-dong-bo", ["DRIVE"] = "kho-drive", ["IAM"] = "phan-quyen"
    };

    private static readonly Lock CallLock = new();
    private static (DateOnly Day, int Count) _calls;

    /// <summary>Toàn bộ câu hỏi thường gặp, để người dùng tự xem khi không biết hỏi thế nào.</summary>
    [HttpGet("topics")]
    public IActionResult Topics() =>
        Ok(Help.Topics.Select(t => new AssistantTopic(t.Group, t.Question, t.Answer, t.Section, Titles(t.Next))));

    [HttpPost("ask")]
    public async Task<IActionResult> Ask([FromBody] AssistantAskRequest req, CancellationToken ct)
    {
        var question = (req?.Question ?? "").Trim();
        if (question.Length == 0) return BadRequest(new { message = "Vui lòng nhập câu hỏi." });
        if (question.Length > 1000) return BadRequest(new { message = "Câu hỏi tối đa 1000 ký tự." });

        var local = Answer(question, req!.Screen, req.History);
        // Hướng dẫn có sẵn trả lời được thì không gọi ra ngoài. AI trực tuyến chỉ đỡ những câu còn mơ hồ.
        if (local.Mode is not ("choose" or "none") || !TakeOnlineCall()) return Ok(local);
        var online = await AskOnlineAsync(question, ct);
        return Ok(online == null ? local : local with { Answer = online, Mode = "llm" });
    }

    public static AssistantAskResponse Answer(string question, string? screen = null, IReadOnlyList<AssistantHistoryTurn>? history = null)
    {
        var plain = $" {HelpSearch.Normalize(question)} ";
        var words = plain.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        bool Says(params string[] phrases) => phrases.Any(p => plain.Contains($" {p} ", StringComparison.Ordinal));

        var hits = Help.Search(question);
        var top = hits.FirstOrDefault();
        var sure = HelpSearch.IsSure(hits);
        if (top == null || top.Score < HelpSearch.Sure)
        {
            if (words <= 5 && Says("cam on", "thanks", "thank you", "tks", "ok", "oke", "okay", "hieu roi", "duoc roi"))
                return new("Không có gì. Cần gì thêm bạn cứ hỏi nhé.", "chat", Titles(ForScreen(screen).Next));
            if (words <= 5 && Says("alo", "chao", "xin chao", "hi", "hello", "hey", "co ai khong", "ban oi", "ad oi", "tro ly oi"))
                return new("Chào bạn! Bạn đang vướng ở đâu? Cứ gõ như đang nói chuyện, không dấu cũng được, hoặc chọn một câu bên dưới.", "chat",
                    Titles([ForScreen(screen).Id, .. ForScreen(screen).Next]));
            // "Màn này để làm gì", "trang này dùng sao": trả lời theo màn hình đang mở.
            if (words <= 10 && Says("man nay", "man hinh nay", "trang nay", "cho nay", "muc nay", "tab nay", "o day") && screen != null && ScreenTopics.ContainsKey(screen))
                return Reply(ForScreen(screen));
            // Câu nối ngắn như "chi tiết hơn", "rồi sao nữa": ghép với câu hỏi trước.
            var previous = history?.LastOrDefault(h => h.Role == "user")?.Text;
            if (words <= 6 && !string.IsNullOrWhiteSpace(previous) && Help.Search(previous) is var earlier && HelpSearch.IsSure(earlier))
            {
                var both = Help.Search($"{previous} {question}").First();
                if (top == null || top.Score < HelpSearch.Unsure || both.Topic == earlier[0].Topic) return Reply(earlier[0].Topic);
            }
        }

        if (top == null || top.Score < HelpSearch.Unsure)
            return new("Câu này chưa có trong hướng dẫn nên mình không đoán bừa. Bạn thử nói rõ đang ở màn hình nào, bấm nút gì, hoặc gửi cho đội kỹ thuật bằng nút bên dưới.",
                "none", Titles([ForScreen(screen).Id, "bat-dau", "phan-hoi"]), "FEEDBACK");

        if (sure)
        {
            var others = hits.Skip(1).Where(h => h.Score > top.Score - 0.12 && h.Score >= HelpSearch.Unsure).Select(h => h.Topic.Id);
            return Reply(top.Topic, others);
        }
        return new("Mình chưa chắc ý bạn. Có phải bạn muốn hỏi một trong các câu này?", "choose",
            Titles(hits.Where(h => h.Score > top.Score * 0.6).Take(4).Select(h => h.Topic.Id)));
    }

    private static AssistantAskResponse Reply(HelpTopic t, IEnumerable<string>? others = null) =>
        new(t.Answer, "kb", Titles((others ?? []).Concat(t.Next).Where(id => id != t.Id)), t.Section);

    private static HelpTopic ForScreen(string? screen) => Help.Find(ScreenTopics.GetValueOrDefault(screen ?? "", "bat-dau"))!;

    private static List<string> Titles(IEnumerable<string> ids) => ids.Distinct().Take(4).Select(id => Help.Find(id)!.Question).ToList();

    private string? OnlineKey => new[] { config["AiAssistant:GeminiApiKey"], Environment.GetEnvironmentVariable("GEMINI_API_KEY") }.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    /// <summary>Giới hạn số lần gọi AI trực tuyến mỗi ngày (mặc định 200) để không phát sinh chi phí ngoài ý muốn.</summary>
    private bool TakeOnlineCall()
    {
        if (OnlineKey == null) return false;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        lock (CallLock)
        {
            if (_calls.Day != today) _calls = (today, 0);
            if (_calls.Count >= config.GetValue("AiAssistant:DailyLimit", 200)) return false;
            _calls.Count++;
            return true;
        }
    }

    /// <summary>Che email và dãy số dài (MST, số tài khoản, số tiền) trước khi gửi ra ngoài.</summary>
    public static string Mask(string text) =>
        Regex.Replace(Regex.Replace(text, @"\S+@\S+", "[email]"), @"\d(?:[\s.,-]?\d){5,}", "[số]");

    private async Task<string?> AskOnlineAsync(string question, CancellationToken ct)
    {
        try
        {
            var model = config["AiAssistant:Model"] is { Length: > 0 } m ? m : "gemini-3.5-flash-lite";
            var guides = string.Join("\n\n", Help.Search(question).Take(5).Select(h => $"## {h.Topic.Question}\n{h.Topic.Answer}"));
            var system = $"""
                Bạn hướng dẫn sử dụng web kế toán THL cho người không rành máy tính. Trả lời tiếng Việt, tối đa 120 từ, theo từng bước.
                Chỉ dùng thông tin trong phần HƯỚNG DẪN. Không tự nghĩ ra nút, màn hình hay số liệu. Không hỏi mật khẩu.
                Nếu HƯỚNG DẪN không trả lời được câu hỏi, chỉ viết đúng một chữ: KHONG.

                HƯỚNG DẪN
                {guides}
                """;
            using var client = httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(12);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent");
            req.Headers.Add("x-goog-api-key", OnlineKey);
            req.Content = new StringContent(JsonSerializer.Serialize(new
            {
                system_instruction = new { parts = new[] { new { text = system } } },
                contents = new[] { new { role = "user", parts = new[] { new { text = Mask(question) } } } }
            }), Encoding.UTF8, "application/json");
            using var res = await client.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var text = doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString()?.Trim();
            return string.IsNullOrEmpty(text) || text.StartsWith("KHONG", StringComparison.Ordinal) ? null : text;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
