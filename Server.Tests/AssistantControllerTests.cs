using AmisAssistant.Server.Controllers;
using Xunit;

namespace AmisAssistant.Server.Tests;

public sealed class AssistantControllerTests
{
    [Theory]
    [InlineData("alo")]
    [InlineData("Chào bạn")]
    [InlineData("hi")]
    [InlineData("có ai không")]
    public void MatchKnowledgeBase_HandlesGreetingsNaturally(string input)
    {
        var res = AssistantController.MatchKnowledgeBase(input, workspace: null, activeTaxCode: "0111192875");

        Assert.Equal("kb", res.Mode);
        Assert.Contains("Chào bạn", res.Answer);
        Assert.Contains("0111192875", res.Answer);
        Assert.DoesNotContain("chưa tìm thấy", res.Answer);
        Assert.NotEmpty(res.Suggestions);
    }

    [Theory]
    [InlineData("sua loi 429 nhu nao", "hàng đợi chạy bù")]
    [InlineData("cach dan anh ctrl+v vao phan hoi", "Ctrl + V")]
    [InlineData("xoa tai khoan gmail o dau", "OWNER")]
    [InlineData("du lieu pglite luu o dau tren o c", "ETax_PGlite_Latest")]
    [InlineData("thu muc driver chia theo nam nhu nao", "Năm YYYY")]
    [InlineData("khong thay tai khoan moi dang ky cho duyet", "Chờ duyệt")]
    [InlineData("xuat excel hoa don ban ra", "Xuất Excel")]
    public void MatchKnowledgeBase_MatchesUnaccentedAndSlangQueries(string question, string expectedSnippet)
    {
        var res = AssistantController.MatchKnowledgeBase(question, workspace: null);

        Assert.Equal("kb", res.Mode);
        Assert.Contains(expectedSnippet, res.Answer);
        Assert.NotEmpty(res.Suggestions);
    }

    [Fact]
    public void MatchKnowledgeBase_UsesHistoryForShortFollowUp()
    {
        var history = new List<AssistantHistoryTurn>
        {
            new("user", "loi 429 la gi"),
            new("assistant", "Loi 429...")
        };

        var res = AssistantController.MatchKnowledgeBase("chi tiet hon", workspace: null, history: history);

        Assert.Contains("HTTP 429", res.Answer);
    }

    [Fact]
    public void NormalizeVietnamese_StripsDiacriticsAndMapsD()
    {
        var normalized = AssistantController.NormalizeVietnamese("Đồng bộ Hóa đơn Điện tử & Tờ khai!");
        Assert.Equal("dong bo hoa don dien tu to khai", normalized);
    }
}
