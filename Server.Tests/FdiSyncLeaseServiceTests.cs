using AmisAssistant.Server.Modules.FdiEInvoice;
using Xunit;

namespace Server.Tests;

public class FdiSyncLeaseServiceTests
{
    [Fact]
    public void OnlyOneMemberHoldsLeaseAndOthersAreBlockedUntilTimeoutOrRelease()
    {
        var now = new DateTime(2026, 12, 21, 7, 0, 0, DateTimeKind.Utc);
        var svc = new FdiSyncLeaseService(() => now, TimeSpan.FromSeconds(90));

        // User A acquires lease
        var a1 = svc.TryAcquire("0111192875", "sub-a", "a@thl.vn", "User A");
        Assert.True(a1.Acquired);
        Assert.False(a1.TookOver);
        Assert.Equal("a@thl.vn", a1.Lease!.HolderEmail);

        // User B tries at the same time -> blocked!
        var b1 = svc.TryAcquire("0111192875", "sub-b", "b@thl.vn", "User B");
        Assert.False(b1.Acquired);
        Assert.False(b1.TookOver);
        Assert.Equal("a@thl.vn", b1.Lease!.HolderEmail);

        // User A sends heartbeat at +60s -> lease extended to +150s
        now = now.AddSeconds(60);
        var hb = svc.Heartbeat("0111192875", "sub-a", "a@thl.vn", "User A");
        Assert.True(hb.Acquired);

        // At +100s (still within extended lease), User B is still blocked
        now = now.AddSeconds(40);
        var b2 = svc.TryAcquire("0111192875", "sub-b", "b@thl.vn", "User B");
        Assert.False(b2.Acquired);

        // User A stops sending heartbeat and timeout passes -> User B automatically takes over!
        now = now.AddSeconds(60);
        var b3 = svc.TryAcquire("0111192875", "sub-b", "b@thl.vn", "User B");
        Assert.True(b3.Acquired);
        Assert.True(b3.TookOver);
        Assert.Equal("b@thl.vn", b3.Lease!.HolderEmail);

        // User B logs out and releases -> User A can immediately acquire
        Assert.True(svc.Release("0111192875", "sub-b"));
        var a2 = svc.TryAcquire("0111192875", "sub-a", "a@thl.vn", "User A");
        Assert.True(a2.Acquired);
        Assert.False(a2.TookOver);
    }
}
