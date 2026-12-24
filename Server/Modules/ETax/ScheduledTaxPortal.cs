using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

internal sealed class TaxPortalLoginException(string message) : UnauthorizedAccessException(message);

/// <summary>One company, portal and scheduling pass. TĐT declarations and payments share a login.</summary>
public sealed class ScheduledTaxPortal
{
    private readonly string _taxCode;
    private readonly string _portal;
    private readonly string _accountType;
    private readonly string? _username;
    private readonly Func<CancellationToken, Task<TaxPortalSession>> _login;
    private TaxPortalSession? _session;
    private bool _loginAttempted;

    public ScheduledTaxPortal(TaxPortalSessionStore sessions, string taxCode, string portal,
        string accountType, string? username, string? explicitId,
        Func<CancellationToken, Task<TaxPortalSession>> login)
    {
        _taxCode = taxCode;
        _portal = portal;
        _accountType = accountType;
        _username = username?.Trim();
        _login = login;
        var candidate = sessions.Get(explicitId);
        if (!Matches(candidate)) candidate = sessions.FindLatestAuthenticated(taxCode, portal);
        if (Matches(candidate)) _session = candidate;
    }

    private bool Matches(TaxPortalSession? session) =>
        session is { IsAuthenticated: true } &&
        _taxCode.Equals(session.CompanyTaxCode, StringComparison.OrdinalIgnoreCase) &&
        _portal.Equals(session.Portal, StringComparison.OrdinalIgnoreCase) &&
        _accountType.Equals(session.AccountType, StringComparison.OrdinalIgnoreCase) &&
        (string.IsNullOrWhiteSpace(_username) || _username.Equals(session.Username, StringComparison.OrdinalIgnoreCase));

    public async Task<TaxSyncResult> SyncAsync(PlannedSyncChunk chunk,
        Func<FdiTaxSyncRequest, CancellationToken, Task<TaxSyncResult>> sync, CancellationToken ct)
    {
        if (FdiTaxSuiteService.ResolveRequiredPortal(chunk.Stream, _accountType) != _portal)
            throw new ArgumentException("Luồng không thuộc cổng thuế đang chạy.", nameof(chunk));

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (!Matches(_session))
            {
                if (_loginAttempted)
                    throw new TaxPortalLoginException("Cổng thuế không chấp nhận phiên mới. Cần đăng nhập lại.");
                _loginAttempted = true;
                _session = await _login(ct);
                if (!Matches(_session))
                    throw new TaxPortalLoginException("Phiên không khớp tài khoản thuế đang đồng bộ.");
            }

            var session = _session!;
            try
            {
                return await sync(new FdiTaxSyncRequest
                {
                    SessionId = session.SessionId, DocumentType = chunk.Stream, AccountType = _accountType,
                    From = chunk.DateFrom, To = chunk.DateTo
                }, ct);
            }
            catch (TaxPortalExpiredException)
            {
                // A portal can expire an otherwise valid local session mid-run. Replay this chunk only.
                session.IsAuthenticated = false;
                _session = null;
            }
        }
    }
}
