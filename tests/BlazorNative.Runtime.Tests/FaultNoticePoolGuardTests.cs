using BlazorNative.Renderer;
using BlazorNative.Runtime;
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

    /// <summary>TearDown's restores run whatever it throws (#711 final review). Called on a pool
    /// thread, its notice wait throws the #711 guard's exception; the observer the fact replaced
    /// must still be restored, and the guard's exception must still surface. The sentinel is a
    /// fresh delegate, neither the observer the fact installed nor the one before it, so only a
    /// restore can make the assertion pass.</summary>
    [Fact]
    public Task TearDown_OnAPoolThread_FailsNaming711_AndStillRestoresTheObserver() => OffPool.Run(() =>
    {
        Action<ulong, string, Task>? original = Exports.PendingDispatchObserver;
        Action<ulong, string, Task> sentinel = (_, _, _) => { };
        try
        {
            FaultNoticeTests.StartSession(strict: false, new List<RenderFrame>());
            // As a fact does: its own observer replaces the one TearDown must restore.
            Action<ulong, string, Task> factsOwn = (_, _, _) => { };
            Exports.PendingDispatchObserver = factsOwn;

            var ex = Assert.Throws<InvalidOperationException>(
                () => Task.Run(() => FaultNoticeTests.TearDown([], sentinel)).GetAwaiter().GetResult());

            Assert.Contains("#711", ex.Message);
            Assert.True(ReferenceEquals(sentinel, Exports.PendingDispatchObserver),
                "TearDown threw before it restored the observer it was given, so the fact's own observer leaks into the next fact.");
        }
        finally
        {
            Exports.PendingDispatchObserver = original;
            HostSession.ResetForTests();
            NativeShellBridge.ResetForTests();
        }
    });
}
