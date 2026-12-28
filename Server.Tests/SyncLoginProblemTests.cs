using AmisAssistant.Server.Modules.FdiEInvoice;
using Xunit;

namespace Server.Tests;

public sealed class SyncLoginProblemTests
{
    [Fact]
    public void Session_accepted_is_not_a_problem() => Assert.Null(FdiSyncJobService.LoginProblem(false, null));

    [Fact]
    public void Expired_session_without_saved_password_is_reported() =>
        Assert.Contains("chưa lưu mật khẩu", FdiSyncJobService.LoginProblem(true, null));

    [Fact]
    public void Wrong_saved_password_keeps_the_portal_reason() =>
        Assert.Equal("Sai mật khẩu", FdiSyncJobService.LoginProblem(true, "Sai mật khẩu"));

    [Fact]
    public void Still_rejected_after_a_new_login_is_reported() =>
        Assert.Contains("vẫn từ chối", FdiSyncJobService.LoginProblem(true, ""));
}
