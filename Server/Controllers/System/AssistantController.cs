using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;

namespace AmisAssistant.Server.Controllers;

public sealed record AssistantAskRequest(
    string Question,
    string? CurrentPage = null,
    string? ActiveTaxCode = null);

public sealed record AssistantAskResponse(
    string Answer,
    string Mode,
    IReadOnlyList<string> Suggestions);

[ApiController]
[Route("api/assistant")]
public sealed class AssistantController : ControllerBase
{
    private readonly IConfiguration _config;
    private readonly IHttpClientFactory _httpFactory;

    private static readonly string[] DefaultSuggestions =
    [
        "Cách liên kết kho Google Drive?",
        "Cách đồng bộ hóa đơn điện tử?",
        "Cách phân quyền thành viên và chia nhóm?",
        "Tại sao đồng bộ tờ khai có cảnh báo?"
    ];

    private sealed record KnowledgeEntry(string[] Keywords, string Answer);

    private static readonly KnowledgeEntry[] KnowledgeBase =
    [
        new(
            ["drive", "google drive", "kho", "liên kết", "thư mục", "folder", "10gb", "dung lượng"],
            """
            **Quản lý & liên kết kho Google Drive:**
            1. Mở nút **Kho Drive** trên thanh công cụ (hoặc vào **Quản trị tài khoản → Kho Drive**).
            2. Bấm **Liên kết kho Drive** và chọn Gmail làm chủ kho (yêu cầu còn trống tối thiểu **10 GB**).
            3. Hệ thống tự tạo thư mục gốc theo định dạng **`MST-Tên công ty`** (hoặc tên tổ chức nếu liên kết cấp tổ chức) và các thư mục con chuẩn kế toán theo từng bước.
            4. Chủ công ty (`OWNER`) có thể gán nhiều MST dùng chung 1 kho Drive và kiểm tra lại dung lượng định kỳ bằng nút **Kiểm tra dung lượng**.
            """),
        new(
            ["hóa đơn", "hoa don", "đồng bộ hóa đơn", "einvoice", "bán ra", "mua vào", "xml", "pdf"],
            """
            **Đồng bộ & tra cứu Hóa đơn điện tử:**
            1. Chọn đúng **Mã số thuế (MST)** ở ô góc trên màn hình.
            2. Trong mục **Hóa đơn điện tử**, chọn kỳ cần lấy (tháng/quý) rồi bấm **Đồng bộ**.
            3. Hệ thống tự kết nối cổng Tổng cục Thuế, tách chi tiết từng dòng hàng hóa/dịch vụ, nhận diện hóa đơn điều chỉnh/thay thế/hủy.
            4. Sau khi đồng bộ xong, bạn có thể xuất trọn bộ bảng kê **Excel, XML, HTML hoặc PDF** gộp in hai mặt.
            """),
        new(
            ["tờ khai", "to khai", "gnt", "giấy nộp tiền", "dvc", "tđt", "thuế điện tử", "cảnh báo", "partial", "98%"],
            """
            **Tờ khai thuế (DVC / TĐT) & Giấy nộp tiền:**
            1. Chọn MST cần làm việc, mở tab **Tờ khai thuế** hoặc **Giấy nộp tiền**.
            2. Bấm **Đồng bộ** — hai cổng Dịch vụ công (DVC) và Thuế điện tử (TĐT) chạy song song cho cùng 1 công ty.
            3. Nếu kết thúc với trạng thái **cảnh báo (`PARTIAL`)**, nghĩa là phần lớn hồ sơ đã tải xong nhưng có một vài hồ sơ cổng Thuế chưa trả về kịp hoặc lỗi tạm thời — bấm xem chi tiết cảnh báo hoặc chạy đồng bộ lại riêng kỳ đó.
            """),
        new(
            ["phân quyền", "phan quyen", "thành viên", "nhóm", "team", "iam", "mời", "duyệt", "owner", "chủ công ty", "tài khoản"],
            """
            **Phân quyền thành viên & chia nhóm (dành cho `OWNER`):**
            1. Bấm **Quản trị tài khoản** trên thanh công cụ (`/admin/iam`).
            2. Có **2 cách** thêm nhân viên:
               - **Cách 1:** Nhân viên tự đăng nhập Google lần đầu và chọn công ty cần gia nhập → xuất hiện ở tab **Chờ duyệt**.
               - **Cách 2:** Chủ công ty chủ động mời trước bằng Gmail ở mục **Thành viên**.
            3. Khi duyệt, chọn vai trò (`Chủ công ty`, `Kế toán trưởng`, `Kế toán viên`, `Quản lý Drive`, `Người xem`, `Khách hàng`), xếp vào **Nhóm (`Teams`)** và tích chọn các **MST** được phép truy cập.
            """),
        new(
            ["rủi ro", "rui ro", "nhà cung cấp", "ncc", "ngừng hoạt động", "bỏ địa chỉ"],
            """
            **Kiểm tra rủi ro nhà cung cấp:**
            - Hệ thống hỗ trợ tra cứu tình trạng hoạt động của MST người bán trên cổng thông tin Thuế.
            - Các đối tác có trạng thái bất thường (ngừng hoạt động, bỏ địa chỉ kinh doanh, tạm nghỉ…) sẽ được đánh dấu cảnh báo để kế toán rà soát tính hợp lệ của hóa đơn đầu vào trước khi kê khai.
            """),
        new(
            ["lịch", "tự động", "scheduler", "schedule", "quét định kỳ"],
            """
            **Lịch đồng bộ tự động:**
            - Bạn có thể cấu hình lịch chạy định kỳ cho từng MST trong khu vực **eTax**.
            - Khi lịch kích hoạt, hệ thống tự xếp hàng và cập nhật tiến độ trực tiếp trên thanh thông báo nổi góc dưới màn hình.
            """),
        new(
            ["đổi công ty", "đổi mst", "mã số thuế", "tổ chức", "ama", "thl"],
            """
            **Chuyển đổi tổ chức / Mã số thuế:**
            - Nếu tài khoản của bạn thuộc nhiều tổ chức (ví dụ `THL`, `AMA`…), bấm **Đổi tổ chức** trên thanh công cụ trên cùng.
            - Trong cùng một tổ chức, dùng ô chọn **MST: ...** ở header để chuyển nhanh giữa các công ty khách hàng được phân quyền.
            """)
    ];

    public AssistantController(IConfiguration config, IHttpClientFactory httpFactory)
    {
        _config = config;
        _httpFactory = httpFactory;
    }

    [HttpPost("ask")]
    public async Task<IActionResult> Ask([FromBody] AssistantAskRequest req, CancellationToken ct)
    {
        var question = (req?.Question ?? "").Trim();
        if (string.IsNullOrWhiteSpace(question))
            return BadRequest(new { message = "Vui lòng nhập câu hỏi." });
        if (question.Length > 1000)
            return BadRequest(new { message = "Câu hỏi tối đa 1000 ký tự." });

        var workspace = HttpContext.Items[typeof(Workspace)] as Workspace;

        // Layer 2: optional live LLM (Gemini API or OpenAI-compatible) if configured on server.
        var apiKey = _config["AiAssistant:ApiKey"];
        var geminiKey = _config["AiAssistant:GeminiApiKey"];
        if (!string.IsNullOrWhiteSpace(geminiKey))
        {
            var live = await TryAskGeminiAsync(geminiKey, question, workspace, req?.ActiveTaxCode, ct);
            if (!string.IsNullOrWhiteSpace(live))
                return Ok(new AssistantAskResponse(live, "llm", DefaultSuggestions));
        }
        else if (!string.IsNullOrWhiteSpace(apiKey))
        {
            var live = await TryAskOpenAiCompatibleAsync(apiKey, question, workspace, req?.ActiveTaxCode, ct);
            if (!string.IsNullOrWhiteSpace(live))
                return Ok(new AssistantAskResponse(live, "llm", DefaultSuggestions));
        }

        // Layer 1: fast, deterministic built-in knowledge base fallback.
        var answer = MatchKnowledgeBase(question, workspace);
        return Ok(new AssistantAskResponse(answer, "kb", DefaultSuggestions));
    }

    private static string MatchKnowledgeBase(string question, Workspace? workspace)
    {
        var lower = question.ToLowerInvariant();
        KnowledgeEntry? best = null;
        int bestScore = 0;

        foreach (var entry in KnowledgeBase)
        {
            int score = entry.Keywords.Count(k => lower.Contains(k, StringComparison.OrdinalIgnoreCase));
            if (score > bestScore)
            {
                bestScore = score;
                best = entry;
            }
        }

        if (best != null && bestScore > 0)
            return best.Answer;

        var orgNote = workspace != null ? $" (tổ chức hiện tại: **{workspace.OrgName}**, vai trò: **{workspace.Role}**)" : "";
        return $"""
            Mình là trợ lý hướng dẫn sử dụng hệ thống Trợ lý Kế toán THL{orgNote}.

            Mình chưa tìm thấy câu trả lời khớp chính xác cho câu hỏi: *"{question}"*.
            Bạn có thể thử hỏi về một trong các chủ đề sau:
            - **Kho Google Drive:** cách liên kết, kiểm tra dung lượng 10 GB, cấu trúc thư mục `MST-Tên công ty`.
            - **Hóa đơn điện tử:** cách chọn MST, đồng bộ mua vào/bán ra, xuất Excel/XML/PDF.
            - **Tờ khai & Giấy nộp tiền:** đồng bộ DVC/TĐT, ý nghĩa trạng thái cảnh báo.
            - **Quản trị tài khoản & phân quyền:** mời Gmail, duyệt thành viên chờ, chia nhóm và gán MST.
            """;
    }

    private async Task<string?> TryAskGeminiAsync(
        string apiKey, string question, Workspace? workspace, string? taxCode, CancellationToken ct)
    {
        try
        {
            var model = _config["AiAssistant:Model"];
            if (string.IsNullOrWhiteSpace(model)) model = "gemini-2.0-flash";
            var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey)}";
            var systemPrompt = BuildSystemPrompt(workspace, taxCode);
            var payload = JsonSerializer.Serialize(new
            {
                system_instruction = new { parts = new[] { new { text = systemPrompt } } },
                contents = new[] { new { role = "user", parts = new[] { new { text = question } } } }
            });
            using var client = _httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);
            using var res = await client.PostAsync(url, new StringContent(payload, Encoding.UTF8, "application/json"), ct);
            if (!res.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            return doc.RootElement
                .GetProperty("candidates")[0]
                .GetProperty("content")
                .GetProperty("parts")[0]
                .GetProperty("text")
                .GetString();
        }
        catch
        {
            return null;
        }
    }

    private async Task<string?> TryAskOpenAiCompatibleAsync(
        string apiKey, string question, Workspace? workspace, string? taxCode, CancellationToken ct)
    {
        try
        {
            var endpoint = _config["AiAssistant:Endpoint"];
            if (string.IsNullOrWhiteSpace(endpoint)) endpoint = "https://api.openai.com/v1/chat/completions";
            var model = _config["AiAssistant:Model"];
            if (string.IsNullOrWhiteSpace(model)) model = "gpt-4o-mini";
            var payload = JsonSerializer.Serialize(new
            {
                model,
                messages = new[]
                {
                    new { role = "system", content = BuildSystemPrompt(workspace, taxCode) },
                    new { role = "user", content = question }
                }
            });
            using var client = _httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var res = await client.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            return doc.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString();
        }
        catch
        {
            return null;
        }
    }

    private static string BuildSystemPrompt(Workspace? workspace, string? taxCode)
    {
        var org = workspace?.OrgName ?? "THL Consulting";
        var role = workspace?.Role ?? "USER";
        var mst = string.IsNullOrWhiteSpace(taxCode) ? "chưa chọn" : taxCode;
        return $"""
            Bạn là Trợ lý AI hướng dẫn sử dụng phần mềm Trợ lý Kế toán THL.
            Trả lời ngắn gọn, dễ hiểu bằng tiếng Việt, chỉ dựa trên các tính năng có thật trong website:
            - Thanh công cụ trên cùng: chọn Tổ chức (THL, AMA...), chọn MST đang làm việc, nút Quản trị tài khoản (/admin/iam), Kho Drive, Hướng dẫn từng bước.
            - Hóa đơn điện tử: đồng bộ mua vào/bán ra từ cổng Thuế, xuất bảng kê Excel/XML/HTML/PDF.
            - Tờ khai thuế (DVC, TĐT) & Giấy nộp tiền: đồng bộ song song 2 cổng; trạng thái PARTIAL nghĩa là xong nhưng có cảnh báo cần xem lại.
            - Kho Google Drive: liên kết Gmail chủ kho (>= 10 GB trống), tự tạo thư mục gốc dạng MST-Tên công ty và thư mục con theo bước kế toán.
            - Phân quyền: 2 cách thêm nhân viên (nhân viên tự đăng nhập chọn công ty chờ duyệt, hoặc chủ công ty mời Gmail); chia nhóm và gán MST.
            Ngữ cảnh người dùng hiện tại: Tổ chức={org}, Vai trò={role}, MST đang xem={mst}.
            Không bịa tính năng chưa tồn tại và không yêu cầu người dùng cung cấp mật khẩu hay token.
            """;
    }
}
