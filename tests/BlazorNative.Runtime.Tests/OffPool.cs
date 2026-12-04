namespace BlazorNative.Runtime.Tests;

/// <summary>
/// RUNS A BLOCKING TEST BODY ON A DEDICATED THREAD (#551). An async test body can resume
/// on a thread-pool thread after an await, and a body that blocks there, in a process
/// wait or a sleep-poll, holds that pool thread for as long as it waits. Early in a run
/// the test process held enough of its own pool threads that a frame crossing the pool
/// once came more than 10 s late. A fact that returns <see cref="Run(Action)"/>'s Task
/// runs its body off the pool, so the body cannot hold a pool thread at all.
///
/// <para>Synchronous fact bodies were measured off the pool in 19.6 (#711): about 38
/// unwrapped ones reached FaultNoticeTests.ThrowIfOnPool in a passing run without
/// tripping it. Every fact that blocks on a FaultNotice wait, FaultNoticeTests.WaitUntil,
/// WaitForNoticeSends or TearDown, goes through this class; other sleep-polling
/// facts in this project do not. Nothing pins the measurement.</para>
///
/// <para><see cref="TaskCreationOptions.LongRunning"/> gives the body its own thread,
/// outside the pool. An exception the body throws faults the Task, so xUnit reports
/// it as the fact's failure.</para>
/// </summary>
internal static class OffPool
{
    internal static Task Run(Action body)
        => Task.Factory.StartNew(body, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    internal static Task<T> Run<T>(Func<T> body)
        => Task.Factory.StartNew(body, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}
