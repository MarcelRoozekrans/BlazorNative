using System.ComponentModel;
using System.Diagnostics;
using BlazorNative.Tests.Shared;
using Xunit.Sdk;

namespace BlazorNative.Runtime.Tests;

/// <summary>One finished <see cref="BoundedScript.RunBounded"/> run: the exit code, and
/// stdout and stderr interleaved in arrival order, one line per entry.</summary>
internal sealed record GeneratorRun(int ExitCode, string Log);

/// <summary>
/// THE ONE WAY A TEST SHELLS OUT TO A <c>.ps1</c> (#454). The reference fixtures used
/// to read stdout and stderr to the end and then wait for exit, with no bound. In the
/// 2026-10-01 Windows and 2026-10-15 Linux hangs, a process somewhere below the
/// script kept an output pipe open, the end never came, and the suite sat silent
/// until CI's job timeout.
///
/// <para>A run FINISHES when the process has exited AND both of its streams have
/// reached EOF, all within one deadline. Either one missing at the deadline is a
/// failure that names the script, its arguments, the bound and the last 20 lines of
/// output. It is never a wait. The failure says which case it hit: the script still
/// running at the bound, which is a slow step or the dumps' shape, or the script
/// exited with its own output pipe still held. GeneratorRunTests pins both cases, the
/// first against a stub with the dumps' shape and against a plain sleeper.</para>
///
/// <para>On expiry the process tree is killed. A tree kill reaches only processes
/// still linked to the launched one: a descendant re-parented after its own parent
/// exited, such as an MSBuild node whose publish is done, is out of its reach. The
/// failure message says so and how to clear one. EOF is not awaited after the kill,
/// because such a descendant may still hold the pipe.</para>
///
/// <para>NEVER ON A POOL THREAD (#551). <see cref="RunBounded"/> blocks its calling
/// thread for up to the bound, and refuses a thread-pool thread. A pool thread held in
/// a process wait starved the test process's pool on the Windows runner, and
/// ShutdownQuiescenceTests' positive control, whose frame then crossed the pool once, saw
/// no frame for 10 s. Callers await <see cref="RunBoundedAsync"/>, which runs the same
/// waits on a dedicated thread.</para>
/// </summary>
internal static class BoundedScript
{
    /// <summary>Runs <see cref="RunBounded"/> on a dedicated thread, through
    /// <see cref="OffPool"/>, so that no pool thread waits on the script.</summary>
    internal static Task<GeneratorRun> RunBoundedAsync(string script, IReadOnlyList<string> args, TimeSpan bound)
        => OffPool.Run(() => RunBounded(script, args, bound));

    internal static GeneratorRun RunBounded(string script, IReadOnlyList<string> args, TimeSpan bound)
    {
        if (Thread.CurrentThread.IsThreadPoolThread)
            throw new InvalidOperationException(
                $"BoundedScript.RunBounded must not be called on a thread-pool thread: it would hold "
                + $"that thread for up to {bound} while {script} runs, and a test process that holds its "
                + "own pool threads delays every continuation queued behind them (#551). "
                + "Await BoundedScript.RunBoundedAsync, which runs the waits on a dedicated thread.");

        var psi = new ProcessStartInfo("pwsh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = BnRepo.Root(),
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(script);
        foreach (string a in args) psi.ArgumentList.Add(a);

        // One locked buffer for both streams. The EOF signals are TaskCompletionSources,
        // not disposable events: a handler can still fire after this method returns,
        // and it must not touch a disposed object on a pool thread.
        var lines = new List<string>();
        var outEof = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errEof = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => Collect(e.Data, lines, outEof);
        p.ErrorDataReceived += (_, e) => Collect(e.Data, lines, errEof);

        var clock = Stopwatch.StartNew();
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        bool exited = p.WaitForExit(bound);
        bool finished = exited
            && outEof.Task.Wait(Remaining(bound, clock))
            && errEof.Task.Wait(Remaining(bound, clock));

        if (!finished)
        {
            try { p.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* it exited; only the pipe was held */ }
            catch (AggregateException) { /* a tree member could not be killed; still named below */ }
            catch (Win32Exception) { /* the kill was refused; still named below */ }

            string tail;
            lock (lines) tail = string.Join("\n", lines.TakeLast(20));
            string run = $"{script} {string.Join(' ', args)} did not finish within {bound}: ";
            throw new XunitException(exited
                ? run + $"the script exited with code {p.ExitCode}, but its output never reached end of file. "
                    + "A descendant of the script holds the script's own output pipe. It was re-parented "
                    + "when the script exited, so no tree kill reaches it, and it may linger. In the 18.8 "
                    + "experiment, #530, the pipe's holder in the still-running shape was a reused MSBuild "
                    + "worker node; this exited shape was not observed there. See "
                    + "docs/plans/2026-11-13-phase-18.8-record.md section 2.\n"
                    + $"Last output:\n{tail}"
                : run + "the script was still running at the bound, and its process tree was killed. "
                    + "Either a step is slow, such as a cold `dotnet tool restore`, or the script is in the "
                    + "#454 shape: it waits for end of file from a child command that has exited while a "
                    + "descendant of that child still holds the child's output pipe. In the 18.8 experiment, "
                    + "#530, that descendant was a reused MSBuild worker node; see "
                    + "docs/plans/2026-11-13-phase-18.8-record.md section 2. "
                    + "A descendant re-parented after its parent exited, such as an MSBuild "
                    + "node, is out of a tree kill's reach and may linger.\n"
                    + $"Last output:\n{tail}\n"
                    + "A stray MSBuild node can be cleared with `dotnet build-server shutdown`.");
        }

        // Both EOFs are in, so this cannot wait on a held pipe; it only lets the
        // async handlers drain before the buffer is read.
        p.WaitForExit();
        lock (lines) return new GeneratorRun(p.ExitCode, string.Join("\n", lines));
    }

    private static void Collect(string? line, List<string> lines, TaskCompletionSource eof)
    {
        if (line is null) { eof.TrySetResult(); return; }
        lock (lines) lines.Add(line);
    }

    private static TimeSpan Remaining(TimeSpan bound, Stopwatch clock)
    {
        TimeSpan left = bound - clock.Elapsed;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }
}
