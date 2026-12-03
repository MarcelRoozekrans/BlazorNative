namespace BlazorNative.Runtime.Tests;

/// <summary>
/// RUNS A BLOCKING TEST BODY ON A DEDICATED THREAD (#551). An async test body resumes
/// on a thread-pool thread after an await, and a body that blocks there, in a process
/// wait or a sleep-poll, holds its pool thread for as long as it waits. A synchronous
/// fact body was measured off the pool in 19.6 (#711): about 38 unwrapped ones reached
/// FaultNoticeTests.ThrowIfOnPool in a passing run without tripping it. Every blocking
/// fact goes through this class anyway, so a runner that moved them onto the pool would
/// not reintroduce #551; nothing pins that measurement. Early in a run the test process
/// held enough of its own pool threads that a frame crossing the pool once came more
/// than 10 s late. A fact that returns <see cref="Run(Action)"/>'s Task frees its pool
/// thread while the body runs.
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
