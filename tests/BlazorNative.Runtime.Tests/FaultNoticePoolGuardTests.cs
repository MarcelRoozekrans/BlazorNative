using Xunit;

namespace BlazorNative.Runtime.Tests;

/// <summary>Pins the #711 guard: a FaultNotice wait refuses a thread-pool thread.</summary>
[Collection("host-session")]
public class FaultNoticePoolGuardTests
{
    [Theory]
    [InlineData("WaitUntil")]
    [InlineData("WaitForNoticeSends")]
    public async Task ANoticeWait_OnAPoolThread_FailsNaming711(string helper)
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Task.Run(() =>
        {
            if (helper == "WaitUntil")
                FaultNoticeTests.WaitUntil(() => true, TimeSpan.Zero);
            else
                FaultNoticeTests.WaitForNoticeSends();
        }));
        Assert.Contains(helper, ex.Message);
        Assert.Contains("#711", ex.Message);
    }

    [Fact]
    public Task ANoticeWait_OffThePool_DoesNotThrow() => OffPool.Run(() =>
    {
        FaultNoticeTests.WaitUntil(() => true, TimeSpan.Zero);
        FaultNoticeTests.WaitForNoticeSends();
    });
}
