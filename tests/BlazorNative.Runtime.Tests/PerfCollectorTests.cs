using System.Text.Json;
using BlazorNative.Tests.Shared;

namespace BlazorNative.Runtime.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// PerfCollectorTests — Phase 19.2 final review, I3. The collectors' assertion
// logic decides whether a perf run's q1 passes and whether a click log is
// complete, and it had no test. Each fact dot-sources one of scripts/perf's
// scripts through TestData/perf-collector-probe.ps1, the way GeneratorRunTests
// shells out, through BoundedScript, and feeds one detector a passing input and
// planted violations. No device and no simulator: the functions read only their
// input. Each fact is one pwsh start-up.
//
// The planted lines are shaped like the real logs: `logcat -v threadtime` lines
// on Android, `log show --style ndjson` records on iOS.
// ─────────────────────────────────────────────────────────────────────────────

public sealed class PerfCollectorTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(60);

    private static string Probe => Path.Combine(
        BnRepo.Root(), "tests", "BlazorNative.Runtime.Tests", "TestData", "perf-collector-probe.ps1");

    private sealed record Call(string Function, params object[] Args);

    /// <summary>Runs <paramref name="calls"/> in one probe and returns each call's value; a call that threw fails the fact.</summary>
    private static async Task<JsonElement[]> RunAsync(string script, params Call[] calls)
    {
        (JsonElement Value, string? Error)[] results = await RunCatchingAsync(script, calls);
        for (int i = 0; i < results.Length; i++)
            Assert.True(results[i].Error is null, $"call {i}, {calls[i].Function}, threw: {results[i].Error}");
        return [.. results.Select(r => r.Value)];
    }

    /// <summary>Runs <paramref name="calls"/> in one probe and returns each call's value, or the message it threw.</summary>
    private static async Task<(JsonElement Value, string? Error)[]> RunCatchingAsync(string script, params Call[] calls)
    {
        string file = Path.Combine(Path.GetTempPath(), "bn-perf-probe-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(file, JsonSerializer.Serialize(
                calls.Select(c => new { function = c.Function, args = c.Args })));
            GeneratorRun run = await BoundedScript.RunBoundedAsync(Probe, ["-Script", script, "-CallsFile", file], Bound);
            Assert.True(run.ExitCode == 0, $"the probe exited with {run.ExitCode}:\n{run.Log}");
            string? line = run.Log.Split('\n').LastOrDefault(l => l.StartsWith("PROBE-RESULT: ", StringComparison.Ordinal));
            Assert.True(line is not null, $"the probe printed no PROBE-RESULT line:\n{run.Log}");
            // ASCII on every OS, so the console encoding cannot change a character on its way here: Windows writes
            // a redirected stdout in a code page that turned the click capture's U+2026 into a full stop.
            Assert.True(line!.All(char.IsAscii), $"the probe's result line is not ASCII, so its encoding decides what arrives:\n{line}");
            using JsonDocument doc = JsonDocument.Parse(line!["PROBE-RESULT: ".Length..]);
            (JsonElement, string?)[] results = [.. doc.RootElement.EnumerateArray().Select(e =>
                (e.GetProperty("value").Clone(), e.GetProperty("error").ValueKind == JsonValueKind.Null ? null : e.GetProperty("error").GetString()))];
            Assert.Equal(calls.Length, results.Length);
            return results;
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>A probe arg the probe turns into a scriptblock.</summary>
    private static object Block(string text) => new { scriptblock = text };

    /// <summary>A failure list, or any value PowerShell may unroll: null is empty, a string is one.</summary>
    private static string[] Strings(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null => [],
        JsonValueKind.String => [e.GetString()!],
        JsonValueKind.Array => [.. e.EnumerateArray().Select(x => x.GetString()!)],
        _ => throw new InvalidOperationException($"not a string list: {e}"),
    };

    private static string Logcat(string priority, string tag, string message) =>
        $"11-23 10:00:00.123  4321  4350 {priority} {tag}: {message}";

    private const string FullyDrawn = "11-23 10:00:01.000   600   650 I ActivityTaskManager: Fully drawn io.blazornative.shell/.MainActivity: +812ms";
    private const string FullyDrawnV015 = "11-23 10:00:01.000   600   650 I ActivityTaskManager: Fully drawn io.blazornative.shell.v015/io.blazornative.shell.MainActivity: +1s282ms";
    private const string Shell = "io.blazornative.shell";
    private const string ShellV015 = "io.blazornative.shell.v015";
    private const string ShellActivity = "io.blazornative.shell.MainActivity";
    private const string Displayed ="11-23 10:00:01.000   600   650 I ActivityTaskManager: Displayed io.blazornative.shell/.MainActivity for user 0: +640ms";

    private static string OsLog(string type, string subsystem, int pid, string message) =>
        JsonSerializer.Serialize(new { messageType = type, subsystem, processID = pid, eventMessage = message });

    [Fact]
    public async Task AndroidQ1Default_PassesAQuietLaunch_AndRedsMarksGatedTagsAndAJoinedRead()
    {
        string[] quiet = [Logcat("W", "BlazorNative", "[BN|W|boot] slow start"), Logcat("I", "ActivityManager", "Start proc"), FullyDrawn];
        string[] mark = [.. quiet, Logcat("V", "BlazorNative/Perf", "BNPERF boot.start seq=1 t=5")];
        string[] gated = [.. quiet, Logcat("I", "BlazorNative", "[BN|I|BnRuntime] mounted")];
        string[] joined = [string.Join(" ", quiet)];

        // The control must be the selected app's own record: the backport's, when head was launched, is not.
        string[] otherApp = [.. quiet.Where(l => l != FullyDrawn), FullyDrawnV015];

        JsonElement[] r = await RunAsync("android",
            new Call("Test-Q1Default", quiet, Shell, ShellActivity), new Call("Test-Q1Default", mark, Shell, ShellActivity),
            new Call("Test-Q1Default", gated, Shell, ShellActivity), new Call("Test-Q1Default", joined, Shell, ShellActivity),
            new Call("Test-Q1Default", otherApp, Shell, ShellActivity));

        Assert.Empty(Strings(r[0]));
        Assert.Contains("BNPERF line at the default level", Assert.Single(Strings(r[1])));
        Assert.Contains("I line from tag BlazorNative at the default level", Assert.Single(Strings(r[2])));
        Assert.Contains("control failed: no Fully drawn line", Assert.Single(Strings(r[3])));
        Assert.Contains("control failed: no Fully drawn line for io.blazornative.shell", Assert.Single(Strings(r[4])));
    }

    // ActivityTaskManager prints head's component short, because its class starts with its package, and
    // the backport's in full, because its package carries the .v015 suffix and its class does not.
    [Fact]
    public async Task AndroidFullyDrawn_AcceptsTheSelectedAppInEitherForm_AndRedsAnotherAppOrABadTiming()
    {
        string Drawn(string component, string time) => $"11-23 10:00:01.000   600   650 I ActivityTaskManager: Fully drawn {component}: {time}";
        string headShort = Drawn("io.blazornative.shell/.MainActivity", "+1s180ms");
        string headFull = Drawn("io.blazornative.shell/io.blazornative.shell.MainActivity", "+812ms");
        string launcher = Drawn("com.google.android.apps.nexuslauncher/.NexusLauncherActivity", "+640ms");
        string badTime = Drawn("io.blazornative.shell/.MainActivity", "+?");

        JsonElement[] r = await RunAsync("android",
            new Call("Test-LogHasFullyDrawn", new[] { headShort }, Shell, ShellActivity),
            new Call("Test-LogHasFullyDrawn", new[] { headFull }, Shell, ShellActivity),
            new Call("Test-LogHasFullyDrawn", new[] { FullyDrawnV015 }, ShellV015, ShellActivity),
            new Call("Test-LogHasFullyDrawn", new[] { FullyDrawnV015, launcher }, Shell, ShellActivity),
            new Call("Test-LogHasFullyDrawn", new[] { headShort, launcher }, ShellV015, ShellActivity),
            new Call("Test-LogHasFullyDrawn", new[] { badTime }, Shell, ShellActivity),
            new Call("Test-LogHasFullyDrawn", new[] { headShort.Replace(".MainActivity", ".OtherActivity") }, Shell, ShellActivity));

        Assert.True(r[0].GetBoolean());
        Assert.True(r[1].GetBoolean());
        Assert.True(r[2].GetBoolean());
        Assert.False(r[3].GetBoolean());
        Assert.False(r[4].GetBoolean());
        Assert.False(r[5].GetBoolean());
        Assert.False(r[6].GetBoolean());
    }

    // PerfMeasurementTest is the one test its annotation selects, so only "OK (1 test)" is a pass.
    [Fact]
    public async Task AndroidInstrumentPassed_NeedsExactlyOneTest_AndRedsZeroManyOrAFailure()
    {
        string[] one = ["INSTRUMENTATION_STATUS_CODE: 0", "OK (1 test)"];
        string[] none = ["OK (0 tests)"];
        string[] two = ["OK (2 tests)"];
        string[] failures = ["FAILURES!!!", "OK (1 test)"];
        string[] crashed = ["OK (1 test)", "INSTRUMENTATION_FAILED: io.blazornative.shell.test/io.blazornative.shell.BlazorNativeTestRunner"];

        JsonElement[] r = await RunAsync("android",
            new Call("Test-InstrumentPassed", [one]), new Call("Test-InstrumentPassed", [none]),
            new Call("Test-InstrumentPassed", [two]), new Call("Test-InstrumentPassed", [failures]),
            new Call("Test-InstrumentPassed", [crashed]));

        Assert.True(r[0].GetBoolean());
        Assert.False(r[1].GetBoolean());
        Assert.False(r[2].GetBoolean());
        Assert.False(r[3].GetBoolean());
        Assert.False(r[4].GetBoolean());
    }

    [Fact]
    public async Task AndroidQ1DefaultClick_PassesAQuietRun_AndRedsMarksGatedTagsAndAMissingLaunch()
    {
        // The instrumentation's own lines: its runner's tags, and the androidTest sources' BlazorNative* tag.
        string[] quiet =
        [
            Logcat("I", "TestRunner", "started: testSerialClicksOnPerfProbe"), Displayed,
            Logcat("I", "BlazorNative.Test", "[7.2-throughput] burst"), Logcat("W", "BlazorNative", "[BN|W|boot] slow"),
        ];
        string[] mark = [.. quiet, Logcat("V", "BlazorNative/Perf", "BNPERF dispatch.post seq=1 t=5 id=3")];
        string[] gated = [.. quiet, Logcat("D", "BlazorNative.WidgetMapper", "applied batch")];
        string[] noLaunch = [.. quiet.Where(l => l != Displayed)];

        JsonElement[] r = await RunAsync("android",
            new Call("Test-Q1DefaultClick", [quiet, "io.blazornative.shell"]),
            new Call("Test-Q1DefaultClick", [mark, "io.blazornative.shell"]),
            new Call("Test-Q1DefaultClick", [gated, "io.blazornative.shell"]),
            new Call("Test-Q1DefaultClick", [noLaunch, "io.blazornative.shell"]));

        Assert.Empty(Strings(r[0]));
        Assert.Contains("BNPERF line in a default-level click run", Assert.Single(Strings(r[1])));
        Assert.Contains("D line from tag BlazorNative.WidgetMapper in a default-level click run", Assert.Single(Strings(r[2])));
        Assert.Contains("control failed: no 'Displayed io.blazornative.shell/...' line", Assert.Single(Strings(r[3])));
    }

    [Fact]
    public async Task IosQ1Default_PassesAQuietLaunch_AndRedsMarksSubsystemDebugAndGatedDotNetLines()
    {
        string[] quiet =
        [
            "Timestamp               Thread     Type        Activity             PID    TTL",
            OsLog("Default", "io.blazornative", 812, "booted"),
            OsLog("Default", "", 812, "[BN|W|boot] slow start"),
            OsLog("Info", "com.apple.UIKit", 812, "scene connected"),
        ];
        string[] mark = [.. quiet, OsLog("Debug", "io.blazornative", 812, "BNPERF boot.start seq=1 t=5")];
        string[] debug = [.. quiet, OsLog("Debug", "io.blazornative", 812, "mapper ready")];
        // NSLog's own copy of a .NET line: the app's Default record outside the subsystem.
        string[] nsLog = [.. quiet, OsLog("Default", "", 812, "[BN|I|BnRuntime] mounted")];
        // The stderr pump's relay of the same line: a subsystem record of category native, also Default.
        string[] relayed = [.. quiet, OsLog("Default", "io.blazornative", 812, "[BN|V|dispatch] lane idle")];

        JsonElement[] r = await RunAsync("ios",
            new Call("Test-Q1Default", [quiet]), new Call("Test-Q1Default", [mark]), new Call("Test-Q1Default", [debug]),
            new Call("Test-Q1Default", [nsLog]), new Call("Test-Q1Default", [relayed]));

        Assert.Empty(Strings(r[0]));
        Assert.Contains("BNPERF line at the default level", Assert.Single(Strings(r[1])));
        Assert.Contains("Debug line from subsystem io.blazornative", Assert.Single(Strings(r[2])));
        Assert.Contains(".NET line below Warn at the default level", Assert.Single(Strings(r[3])));
        Assert.Contains(".NET line below Warn at the default level", Assert.Single(Strings(r[4])));
    }

    [Fact]
    public async Task IosQ1DefaultClick_PassesAQuietRun_AndRedsMarksGatedDotNetLinesAndAnUnreadWindow()
    {
        string[] host = [OsLog("Default", "", 900, "Test Suite 'Selected tests' started"), OsLog("Default", "", 900, "[BN|E|render] patch failed")];
        string[] noMarks = ["Timestamp               Ty Process[PID:TID]"];
        string[] withMark = [.. noMarks, "2026-11-23 10:00:00.1 Df BnHost[900:1] BNPERF dispatch.post seq=1 t=5 id=3"];
        string[] gatedHost = [.. host, OsLog("Default", "", 900, "[BN|D|dispatch] lane idle")];
        // A subsystem mark outside category Perf, which the click predicate does not read: only the host window holds it.
        string[] markedHost = [.. host, OsLog("Debug", "io.blazornative", 900, "BNPERF dispatch.post seq=1 t=5 id=3")];

        JsonElement[] r = await RunAsync("ios",
            new Call("Test-Q1DefaultClick", [noMarks, host]),
            new Call("Test-Q1DefaultClick", [withMark, host]),
            new Call("Test-Q1DefaultClick", [noMarks, gatedHost]),
            new Call("Test-Q1DefaultClick", [noMarks, Array.Empty<string>()]),
            new Call("Test-Q1DefaultClick", [noMarks, markedHost]));

        Assert.Empty(Strings(r[0]));
        Assert.Contains("BNPERF line in a default-level click run", Assert.Single(Strings(r[1])));
        Assert.Contains(".NET line below Warn in a default-level click run", Assert.Single(Strings(r[2])));
        Assert.Contains("control failed: the default-level click window holds no record", Assert.Single(Strings(r[3])));
        Assert.Contains("BNPERF line in the test host's window of a default-level click run", Assert.Single(Strings(r[4])));
    }

    // q1's default-level reads must include Info records, which Test-Q1Default flags; the parsed boot and
    // click reads keep their arguments. A launch must replace a process Stop-App failed to end.
    [Fact]
    public async Task IosSimctlArgs_DefaultLevelReadsTakeInfo_AndALaunchTerminatesARunningProcess()
    {
        JsonElement[] r = await RunAsync("ios",
            new Call("Get-OsLogArgs", "UDID", "2026-11-23 10:00:00", "ndjson", "processID == 812", true),
            new Call("Get-OsLogArgs", "UDID", "2026-11-23 10:00:00", "compact", "subsystem == \"io.blazornative\"", false),
            new Call("Get-LaunchArgs", "UDID", "io.blazornative.bnhost"));

        Assert.Equal(["spawn", "UDID", "log", "show", "--debug", "--info", "--style", "ndjson", "--start", "2026-11-23 10:00:00", "--predicate", "processID == 812"], Strings(r[0]));
        Assert.Equal(["spawn", "UDID", "log", "show", "--debug", "--style", "compact", "--start", "2026-11-23 10:00:00", "--predicate", "subsystem == \"io.blazornative\""], Strings(r[1]));
        Assert.Equal(["launch", "--terminate-running-process", "UDID", "io.blazornative.bnhost"], Strings(r[2]));
    }

    [Fact]
    public async Task Q1Verbose_PassesEveryBootAndFramePoint_AndRedsTheOneMissing()
    {
        string[] all = ["BNPERF boot.start seq=1 t=1", "BNPERF boot.content seq=1 t=2", "BNPERF frame.recv seq=1 t=3", "BNPERF frame.applied seq=1 t=4"];

        JsonElement[] r = await RunAsync("common",
            new Call("Test-Q1Verbose", [all]), new Call("Test-Q1Verbose", [all[..3]]));

        Assert.Empty(Strings(r[0]));
        Assert.Equal("no BNPERF frame.applied at Verbose", Assert.Single(Strings(r[1])));
    }

    [Fact]
    public async Task SideId_PassesMatchingIds_AndRedsACrossedOrEmptyId()
    {
        JsonElement[] r = await RunAsync("common",
            new Call("Test-SideId", "head", "io.blazornative.shell", "Package"),
            new Call("Test-SideId", "v015", "io.blazornative.bnhost.v015", "Bundle"),
            new Call("Test-SideId", "head", "io.blazornative.shell.v015", "Package"),
            new Call("Test-SideId", "v015", "io.blazornative.bnhost", "Bundle"),
            new Call("Test-SideId", "head", "", "Bundle"));

        Assert.Equal(JsonValueKind.Null, r[0].ValueKind);
        Assert.Equal(JsonValueKind.Null, r[1].ValueKind);
        Assert.Equal("-Side head needs HEAD's package id, not the backport's 'io.blazornative.shell.v015'", r[2].GetString());
        Assert.Equal("-Side v015 needs the backport's bundle id ending in .v015, got 'io.blazornative.bnhost'", r[3].GetString());
        Assert.Equal("-Bundle must not be empty", r[4].GetString());
    }

    // Not a detector but the env a launch carries: BN_LOG_LEVEL must be the NAME Verbose, because
    // BnLogLevel.fromName does not read digits. At the default level it is null, which
    // Invoke-BoundedProcess removes, so the collector's own environment cannot set the level.
    [Fact]
    public async Task LaunchEnv_CarriesTheComponent_AndTheVerboseNameOnlyAtVerbose()
    {
        JsonElement[] r = await RunAsync("ios",
            new Call("Get-LaunchEnv", true, "PerfProbe"), new Call("Get-LaunchEnv", false, "PerfProbe"));

        Dictionary<string, string?> verbose = r[0].Deserialize<Dictionary<string, string?>>()!;
        Dictionary<string, string?> quiet = r[1].Deserialize<Dictionary<string, string?>>()!;
        Assert.Equal(new Dictionary<string, string?>
        {
            ["SIMCTL_CHILD_BN_LAUNCH_COMPONENT"] = "PerfProbe",
            ["SIMCTL_CHILD_BN_LOG_LEVEL"] = "Verbose",
        }, verbose);
        Assert.Equal(new Dictionary<string, string?>
        {
            ["SIMCTL_CHILD_BN_LAUNCH_COMPONENT"] = "PerfProbe",
            ["SIMCTL_CHILD_BN_LOG_LEVEL"] = null,
        }, quiet);
    }

    // The xcodebuild env: both levels name the level the test asserts, and the default level removes
    // BN_LOG_LEVEL rather than leave it to the collector's environment.
    [Fact]
    public async Task MeasurementEnv_SetsThePerfLevelAtBothLevels_AndRemovesTheLogLevelAtTheDefault()
    {
        JsonElement[] r = await RunAsync("ios",
            new Call("Get-MeasurementEnv", 25, false), new Call("Get-MeasurementEnv", 3, true));

        Assert.Equal(new Dictionary<string, string?>
        {
            ["TEST_RUNNER_PERF_CLICKS"] = "25",
            ["TEST_RUNNER_PERF_LEVEL"] = "Verbose",
            ["TEST_RUNNER_BN_LOG_LEVEL"] = "Verbose",
        }, r[0].Deserialize<Dictionary<string, string?>>()!);
        Assert.Equal(new Dictionary<string, string?>
        {
            ["TEST_RUNNER_PERF_CLICKS"] = "3",
            ["TEST_RUNNER_PERF_LEVEL"] = "default",
            ["TEST_RUNNER_BN_LOG_LEVEL"] = null,
        }, r[1].Deserialize<Dictionary<string, string?>>()!);
    }

    // The launch reports a pid, and the boot wait accepts only that process's marks: a mark of another
    // BnHost process in the window, or of a pid that merely starts with the same digits, does not count.
    [Fact]
    public async Task BootMarksOfPid_NeedsBothMarksFromTheLaunchedProcess()
    {
        string Mark(int pid, string point) => $"2026-11-23 10:00:00.123 Db BnHost[{pid}:1a2b] [io.blazornative:Perf] BNPERF {point} seq=1 t=5";
        string[] both = ["Timestamp               Ty Process[PID:TID]", Mark(900, "boot.start"), Mark(900, "boot.content")];
        string[] split = [Mark(900, "boot.start"), Mark(901, "boot.content")];
        string[] longer = [Mark(9001, "boot.start"), Mark(9001, "boot.content")];

        JsonElement[] r = await RunAsync("ios",
            new Call("Test-BootMarksOfPid", both, 900), new Call("Test-BootMarksOfPid", split, 900),
            new Call("Test-BootMarksOfPid", split, 901), new Call("Test-BootMarksOfPid", longer, 900));

        Assert.True(r[0].GetBoolean());
        Assert.False(r[1].GetBoolean());
        Assert.False(r[2].GetBoolean());
        Assert.False(r[3].GetBoolean());
    }

    [Fact]
    public async Task XcodebuildPassed_NeedsTheMarkerAndOneExecutedTest_AndRedsAnEmptyOrFailedRun()
    {
        string[] passed = ["Test Suite 'BnPerfMeasurementTests' passed", "Executed 1 test, with 0 failures (0 unexpected) in 4.2 seconds", "** TEST EXECUTE SUCCEEDED **"];
        string[] none = ["Executed 0 tests, with 0 failures (0 unexpected) in 0.0 seconds", "** TEST EXECUTE SUCCEEDED **"];
        string[] failed = ["Executed 1 test, with 1 failure (0 unexpected) in 4.2 seconds", "** TEST EXECUTE FAILED **"];
        string[] markerOnly = ["** TEST SUCCEEDED **"];

        JsonElement[] r = await RunAsync("ios",
            new Call("Test-XcodebuildPassed", [passed]), new Call("Test-XcodebuildPassed", [none]),
            new Call("Test-XcodebuildPassed", [failed]), new Call("Test-XcodebuildPassed", [markerOnly]));

        Assert.True(r[0].GetBoolean());
        Assert.False(r[1].GetBoolean());
        Assert.False(r[2].GetBoolean());
        Assert.False(r[3].GetBoolean());
    }

    [Fact]
    public async Task SelectRunningAppJobs_PicksTheAppsRunningJob_NotTheBackportsOrAStoppedOne()
    {
        string[] list =
        [
            "PID\tStatus\tLabel",
            "812\t0\tUIKitApplication:io.blazornative.bnhost[1a2b][rb-legacy]",
            "-\t0\tUIKitApplication:io.blazornative.bnhost[3c4d][rb-legacy]",
            "915\t0\tUIKitApplication:io.blazornative.bnhost.v015[5e6f][rb-legacy]",
        ];

        JsonElement[] r = await RunAsync("common",
            new Call("Select-RunningAppJobs", list, "io.blazornative.bnhost"),
            new Call("Select-RunningAppJobs", list, "io.blazornative.bnhost.v015"),
            new Call("Select-RunningAppJobs", list[..3], "io.blazornative.bnhost.v015"));

        Assert.Equal([list[1]], Strings(r[0]));
        Assert.Equal([list[3]], Strings(r[1]));
        Assert.Empty(Strings(r[2]));
    }

    [Fact]
    public async Task ClickLogComplete_NeedsEachMarkOncePerClick_AndRedsAShortLongOrEmptyLog()
    {
        string Line(string point, int seq) => $"BNPERF {point} seq={seq} t={seq} id=3";
        string[] points = ["dispatch.post", "dispatch.enter", "dispatch.handler"];
        string[] three = [.. Enumerable.Range(1, 3).SelectMany(n => points.Select(p => Line(p, n)))];

        var calls = new List<Call> { new("Test-ClickLogComplete", three, 3), new("Test-ClickLogComplete", three, 0) };
        foreach (string p in points)
        {
            calls.Add(new("Test-ClickLogComplete", three.Where(l => l != Line(p, 3)).ToArray(), 3));
            calls.Add(new("Test-ClickLogComplete", three.Append(Line(p, 4)).ToArray(), 3));
        }

        JsonElement[] r = await RunAsync("common", [.. calls]);

        Assert.True(r[0].GetBoolean());
        Assert.False(r[1].GetBoolean());
        for (int i = 2; i < r.Length; i++)
            Assert.False(r[i].GetBoolean(), $"case {i}: a short or long {points[(i - 2) / 2]} count passed");
    }

    // ── Get-SideWriteError: meta.json may not relabel logs it does not describe ──

    [Fact]
    public async Task SideWriteError_RefusesAnExistingRunOrARelabel_AndAllowsInterleavedRunsAndAFullReplace()
    {
        string root = Path.Combine(Path.GetTempPath(), "bn-perf-side-" + Guid.NewGuid().ToString("N"));
        string Dir(string name, string? meta, params string[] logs)
        {
            string d = Path.Combine(root, name);
            Directory.CreateDirectory(d);
            if (meta is not null) File.WriteAllText(Path.Combine(d, "meta.json"), meta);
            foreach (string l in logs) File.WriteAllText(Path.Combine(d, l), "BNPERF boot.start seq=1 t=1");
            return d;
        }
        const string Meta = """{ "sdk": "10.0.100", "commit": "aaaa" }""";
        try
        {
            string missing = Path.Combine(root, "missing");
            string interleaved = Dir("interleaved", Meta, "boot-0.log", "click-0.log");
            string third = Dir("third", Meta, "boot-2.log");
            string onlyRun = Dir("onlyRun", Meta, "boot-0.log");
            string bootAndClick = Dir("bootAndClick", Meta, "boot-0.log", "click-0.log");
            string noMeta = Dir("noMeta", null, "boot-0.log");

            (JsonElement Value, string? Error)[] r = await RunCatchingAsync("common",
                // A fresh side directory.
                new Call("Get-SideWriteError", missing, "boot", new[] { 0, 1 }, false, true, "10.0.100", "aaaa"),
                // Interleaved: the next run of either kind under the same build.
                new Call("Get-SideWriteError", interleaved, "boot", new[] { 1 }, false, false, "10.0.100", "aaaa"),
                // Every requested run is checked, not only the first.
                new Call("Get-SideWriteError", third, "boot", new[] { 0, 1, 2 }, false, true, "10.0.100", "aaaa"),
                // The next run under another build would relabel the runs already there.
                new Call("Get-SideWriteError", interleaved, "boot", new[] { 1 }, false, false, "10.0.101", "aaaa"),
                new Call("Get-SideWriteError", interleaved, "boot", new[] { 1 }, false, false, "10.0.100", "bbbb"),
                // -Force -Run 0 replaces boot-0 and nothing else: the only log, so a new label is safe...
                new Call("Get-SideWriteError", onlyRun, "boot", new[] { 0 }, true, false, "10.0.101", "bbbb"),
                // ...but click-0 would keep the new label.
                new Call("Get-SideWriteError", bootAndClick, "boot", new[] { 0 }, true, false, "10.0.101", "bbbb"),
                // -Force without -Run removes the kind's logs, but not the other kind's.
                new Call("Get-SideWriteError", onlyRun, "boot", new[] { 0, 1 }, true, true, "10.0.101", "bbbb"),
                new Call("Get-SideWriteError", bootAndClick, "boot", new[] { 0, 1 }, true, true, "10.0.101", "bbbb"),
                // Logs with no meta.json cannot be shown to match.
                new Call("Get-SideWriteError", noMeta, "boot", new[] { 1 }, false, false, "10.0.100", "aaaa"));

            Assert.All(r, x => Assert.Null(x.Error));
            Assert.Equal(JsonValueKind.Null, r[0].Value.ValueKind);
            Assert.Equal(JsonValueKind.Null, r[1].Value.ValueKind);
            Assert.StartsWith($"refusing to overwrite {Path.Combine(third, "boot-2.log")}", r[2].Value.GetString());
            Assert.Contains("records sdk '10.0.100' and commit 'aaaa'", r[3].Value.GetString());
            Assert.Contains("records sdk '10.0.100' and commit 'aaaa'", r[4].Value.GetString());
            Assert.Equal(JsonValueKind.Null, r[5].Value.ValueKind);
            Assert.Contains("such as click-0.log would keep that label", r[6].Value.GetString());
            Assert.Equal(JsonValueKind.Null, r[7].Value.ValueKind);
            Assert.Contains("such as click-0.log would keep that label", r[8].Value.GetString());
            Assert.Contains("but no meta.json", r[9].Value.GetString());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // ── Initialize-SideDir: a relabel never outlives the log it replaces ─────────

    [Fact]
    public async Task InitializeSideDir_RemovesTheReplacedRunBeforeTheRelabel_AndKeepsInterleavedRuns()
    {
        string root = Path.Combine(Path.GetTempPath(), "bn-perf-init-" + Guid.NewGuid().ToString("N"));
        const string Meta = """{ "sdk": "10.0.100", "commit": "aaaa" }""";
        string Dir(string name, params string[] logs)
        {
            string d = Path.Combine(root, name);
            Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(d, "meta.json"), Meta);
            foreach (string l in logs) File.WriteAllText(Path.Combine(d, l), "BNPERF boot.start seq=1 t=1");
            return d;
        }
        try
        {
            string relabel = Dir("relabel", "boot-0.log");
            string interleaved = Dir("interleaved", "boot-0.log", "click-0.log");
            string refused = Dir("refused", "boot-0.log", "click-0.log");
            string cased = Dir("cased", "boot-0.log");

            (JsonElement Value, string? Error)[] r = await RunCatchingAsync("common",
                // -Force -Run 0 under another build: boot-0 is the only log, so the relabel is allowed, and
                // the old build's boot-0 must be gone before meta.json names the new one.
                new Call("Initialize-SideDir", relabel, "boot", new[] { 0 }, true, false, "10.0.101", "bbbb"),
                // The next interleaved run under the same build touches no log.
                new Call("Initialize-SideDir", interleaved, "boot", new[] { 1 }, false, false, "10.0.100", "aaaa"),
                // A relabel click-0 would keep is refused before anything is written.
                new Call("Initialize-SideDir", refused, "boot", new[] { 0 }, true, false, "10.0.101", "bbbb"),
                // ValidateSet lets -Kind Boot through; the replaced file is still the lowercase boot-0.log.
                new Call("Initialize-SideDir", cased, "Boot", new[] { 0 }, true, false, "10.0.101", "bbbb"));

            Assert.Null(r[0].Error);
            Assert.Equal(relabel, r[0].Value.GetString());
            Assert.False(File.Exists(Path.Combine(relabel, "boot-0.log")), "the old build's boot-0.log survived the relabel");
            Assert.Contains("\"bbbb\"", File.ReadAllText(Path.Combine(relabel, "meta.json")));

            Assert.Null(r[1].Error);
            Assert.True(File.Exists(Path.Combine(interleaved, "boot-0.log")));
            Assert.True(File.Exists(Path.Combine(interleaved, "click-0.log")));
            Assert.Contains("\"aaaa\"", File.ReadAllText(Path.Combine(interleaved, "meta.json")));

            Assert.Contains("such as click-0.log would keep that label", r[2].Error);
            Assert.True(File.Exists(Path.Combine(refused, "boot-0.log")));
            Assert.Equal(Meta, File.ReadAllText(Path.Combine(refused, "meta.json")));

            Assert.Null(r[3].Error);
            Assert.False(File.Exists(Path.Combine(cased, "boot-0.log")), "-Kind Boot left the old build's boot-0.log under the new label");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // A relative -Out names a directory under PowerShell's location, which Set-Location moves and .NET's
    // current directory does not follow: meta.json must land beside the logs, without a BOM.
    [Fact]
    public async Task InitializeSideDir_ResolvesARelativePathFromThePowerShellLocation()
    {
        string root = Path.Combine(Path.GetTempPath(), "bn-perf-loc-" + Guid.NewGuid().ToString("N"));
        string rel = "rel-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(root);
        try
        {
            JsonElement[] r = await RunAsync("common",
                new Call("Invoke-Command", Block("Set-Location -LiteralPath '" + root.Replace("'", "''") + "'")),
                new Call("Initialize-SideDir", rel + "/head", "boot", new[] { 0 }, false, true, "10.0.100", "aaaa"));

            string side = Path.Combine(root, rel, "head");
            Assert.Equal(Path.GetFullPath(side), Path.GetFullPath(r[1].GetString()!));
            byte[] bytes = File.ReadAllBytes(Path.Combine(side, "meta.json"));
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "meta.json has a BOM");
            Assert.Contains("\"aaaa\"", System.Text.Encoding.UTF8.GetString(bytes));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MetaValue_RefusesEmptyCommaPipeQuoteAndNewline()
    {
        JsonElement[] r = await RunAsync("common",
            new Call("Test-MetaValue", "Sdk", "10.0.100"), new Call("Test-MetaValue", "Sdk", " "),
            new Call("Test-MetaValue", "Sdk", "10,0"), new Call("Test-MetaValue", "Commit", "a|b"),
            new Call("Test-MetaValue", "Commit", "a\"b"), new Call("Test-MetaValue", "Commit", "a\nb"));

        Assert.Equal(JsonValueKind.Null, r[0].ValueKind);
        Assert.Equal("-Sdk is required for the boot and click kinds", r[1].GetString());
        for (int i = 2; i < r.Length; i++)
            Assert.True(r[i].ValueKind == JsonValueKind.String && r[i].GetString()!.Contains("must not contain commas, pipes, double quotes or newlines"),
                $"case {i} passed: {r[i]}");
    }

    // ── The boot log's records ──────────────────────────────────────────────────

    // The parser takes any `Fully drawn` line, and refuses a second: another component's record must not
    // reach it, and every record of the selected activity must.
    [Fact]
    public async Task SelectBootRecords_DropsAnotherComponentsFullyDrawn_AndKeepsEveryOneOfTheSelected()
    {
        string launcher = "11-23 10:00:01.000   600   650 I ActivityTaskManager: Fully drawn com.google.android.apps.nexuslauncher/.NexusLauncherActivity: +640ms";
        string mark = Logcat("V", "BlazorNative/Perf", "BNPERF boot.start seq=1 t=5");
        string[] lines = [mark, launcher, FullyDrawn, FullyDrawnV015, FullyDrawn];

        JsonElement[] r = await RunAsync("android",
            new Call("Select-BootRecords", lines, Shell, ShellActivity),
            new Call("Select-BootRecords", lines, ShellV015, ShellActivity));

        Assert.Equal([mark, FullyDrawn, FullyDrawn], Strings(r[0]));
        Assert.Equal([mark, FullyDrawnV015], Strings(r[1]));
    }

    // ── Wait-ForLog: each read gets only the budget left ────────────────────────

    // The read is stubbed to take 1.2 s and record the timeout it was handed. A 3 s wait must hand the first
    // read 3 s and each later one less, and give up near 3 s; a fixed per-read timeout would let one read
    // carry the wait far past it.
    [Theory]
    [InlineData("android", "function script:Get-Logcat { param([int]$TimeoutSeconds = 60) $global:Budgets.Add($TimeoutSeconds); Start-Sleep -Milliseconds 1200; return , @('no mark') }", new object[0])]
    [InlineData("ios", "function script:Get-OsLog { param([string]$Start, [string]$Style = 'compact', [string]$Predicate = '', [switch]$Info, [int]$TimeoutSeconds = 90) $global:Budgets.Add($TimeoutSeconds); Start-Sleep -Milliseconds 1200; return , @('no mark') }", new object[] { "2026-11-23 10:00:00" })]
    public async Task WaitForLog_HandsEachReadTheBudgetLeft(string script, string stub, object[] leading)
    {
        const string Reset = "$global:Budgets = New-Object System.Collections.Generic.List[int]";
        var clock = System.Diagnostics.Stopwatch.StartNew();
        (JsonElement Value, string? Error)[] r = await RunCatchingAsync(script,
            new Call("Invoke-Command", Block(Reset + "; " + stub)),
            new Call("Wait-ForLog", [.. leading, Block("param($l) $false"), "the mark", 3]),
            new Call("Invoke-Command", Block("$global:Budgets.ToArray()")),
            new Call("Invoke-Command", Block(Reset)),
            new Call("Wait-ForLog", [.. leading, Block("param($l) $global:Budgets.Count -ge 2"), "the mark", 30]));

        Assert.Equal("timed out after 3s waiting for the mark", r[1].Error);
        int[] budgets = [.. r[2].Value.EnumerateArray().Select(e => e.GetInt32())];
        Assert.True(budgets.Length >= 2, $"only {budgets.Length} read(s) in 3 s");
        Assert.Equal(3, budgets[0]);
        for (int i = 1; i < budgets.Length; i++)
            Assert.True(budgets[i] < budgets[i - 1] && budgets[i] >= 1, $"budgets {string.Join(",", budgets)}");
        // A match is returned as the read's lines.
        Assert.Null(r[4].Error);
        Assert.Equal(["no mark"], Strings(r[4].Value));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(45), $"the probe took {clock.Elapsed}");
    }

    // ── interleave.ps1's Stop-Side: bounded calls, and the state decides ────────

    private const string StopSideStub = """
        $global:Calls = New-Object System.Collections.Generic.List[string]
        function script:Invoke-BoundedProcess {
            param([string]$File, [string[]]$ArgumentList, [int]$TimeoutSeconds = 30, [hashtable]$EnvVars = @{})
            $global:Calls.Add("$File $($ArgumentList -join ' ') @$TimeoutSeconds")
            if ($ArgumentList -contains 'terminate') {
                if ($global:TerminateThrows) { throw 'xcrun simctl terminate timed out after 15s' }
                return [pscustomobject]@{ ExitCode = 1; Stdout = ''; Stderr = 'found nothing to terminate' }
            }
            if ($ArgumentList -contains 'launchctl') {
                $global:Lists++
                $col = if ($global:Lists -le $global:RunningFor) { '812' } else { '-' }
                return [pscustomobject]@{ ExitCode = 0; Stdout = "PID`tStatus`tLabel`n$col`t0`tUIKitApplication:io.x[1a2b][rb-legacy]"; Stderr = '' }
            }
            return [pscustomobject]@{ ExitCode = $global:AdbExit; Stdout = ''; Stderr = 'adb said no' }
        }
        """;

    private static object StopSideCase(string platform, int adbExit = 0, int runningFor = 0, bool terminateThrows = false) => Block(
        $"$global:Calls.Clear(); $global:Lists = 0; $global:AdbExit = {adbExit}; $global:RunningFor = {runningFor}; "
        + $"$global:TerminateThrows = ${terminateThrows.ToString().ToLowerInvariant()}; "
        + $"$script:Platform = '{platform}'; $script:Serial = 'SERIAL'; $script:Udid = 'UDID'");

    [Fact]
    public async Task StopSide_BoundsEveryToolCall_AndJudgesTheSimulatorByItsState()
    {
        object side = new { Id = "io.x" };
        const string Calls = "$global:Calls.ToArray()";
        (JsonElement Value, string? Error)[] r = await RunCatchingAsync("interleave",
            new Call("Invoke-Command", Block(StopSideStub)),
            // 1-2: Android stops the app and its test package; a failed force-stop throws.
            new Call("Invoke-Command", StopSideCase("android")),
            new Call("Stop-Side", side),
            new Call("Invoke-Command", Block(Calls)),
            new Call("Invoke-Command", StopSideCase("android", adbExit: 1)),
            new Call("Stop-Side", side),
            // 6-7: terminate exits 1, the app is reaped two polls later: stopped.
            new Call("Invoke-Command", StopSideCase("ios", runningFor: 2)),
            new Call("Stop-Side", side),
            new Call("Invoke-Command", Block(Calls)),
            // 9-10: terminate timed out, but the app is not running: stopped.
            new Call("Invoke-Command", StopSideCase("ios", terminateThrows: true)),
            new Call("Stop-Side", side),
            new Call("Invoke-Command", Block(Calls)),
            // 12-13: still running past the grace: throws.
            new Call("Invoke-Command", StopSideCase("ios", runningFor: 1000)),
            new Call("Stop-Side", side, 1));

        Assert.All(r[..5], x => Assert.Null(x.Error));
        Assert.Equal(["adb -s SERIAL shell am force-stop io.x @30", "adb -s SERIAL shell am force-stop io.x.test @30"], Strings(r[3].Value));
        Assert.StartsWith("adb am force-stop io.x failed with exit 1", r[5].Error);

        Assert.Null(r[7].Error);
        Assert.Equal(
            ["xcrun simctl terminate UDID io.x @15", .. Enumerable.Repeat("xcrun simctl spawn UDID launchctl list @30", 3)],
            Strings(r[8].Value));

        Assert.Null(r[10].Error);
        Assert.Equal(["xcrun simctl terminate UDID io.x @15", "xcrun simctl spawn UDID launchctl list @30"], Strings(r[11].Value));

        Assert.StartsWith("io.x is still running after simctl terminate (exit 1 found nothing to terminate)", r[13].Error);
    }

    // ── interleave.ps1's Get-CollectorArgs: the device platform, and the old two unchanged ──

    [Fact]
    public async Task InterleaveIosDevice_PassesTheDeviceTransportAndBundle_AndKeepsIosAndAndroidArgsUnchanged()
    {
        const string Setup =
            "$script:Out = 'OUT'; $script:Clicks = 7; $script:Serial = 'SER'; $script:Udid = 'UD'; $script:Device = 'DEV'; "
            + "$script:Transport = 'device'; $script:Q1Clicks = 3; $script:FactsFile = ''; "
            + "$script:Meta = [pscustomobject]@{ sdk = '11.0.100'; commit = 'abc123' }; "
            + "$script:Head = [pscustomobject]@{ Name = 'head'; Id = 'io.blazornative.bnhost'; Meta = $script:Meta; Project = 'P'; DerivedData = 'DD' }; "
            + "$script:Base = [pscustomobject]@{ Name = 'v015'; Id = 'io.blazornative.bnhost.v015'; Meta = $script:Meta; Project = 'P'; DerivedData = 'DD' }; ";
        static object Platform(string p, string extra = "") => Block($"$script:Platform = '{p}'; {extra}");
        const string Base = "$script:Base";
        const string Head = "$script:Head";
        static object Call2(string side, string kind, int run) => Block($"$r = Get-CollectorArgs {side} '{kind}' {run}; @((Split-Path -Leaf $r.Collector), $r.Args)");

        JsonElement[] r = await RunAsync("interleave",
            new Call("Invoke-Command", Block(Setup)),
            new Call("Invoke-Command", Platform("ios-device")),
            new Call("Invoke-Command", Call2(Base, "boot", 2)),
            new Call("Invoke-Command", Call2(Head, "click", 1)),
            new Call("Invoke-Command", Call2(Base, "q1", -1)),
            new Call("Invoke-Command", Platform("ios-device", "$script:Transport = 'simulator'; $script:Q1Clicks = 0; $script:FactsFile = 'facts.json'")),
            new Call("Invoke-Command", Call2(Head, "q1", -1)),
            new Call("Invoke-Command", Platform("ios")),
            new Call("Invoke-Command", Call2(Head, "click", 1)),
            new Call("Invoke-Command", Platform("android")),
            new Call("Invoke-Command", Call2(Base, "boot", 2)),
            new Call("Invoke-Command", Call2(Base, "q1", -1)));

        static string[] Flat(JsonElement e) => [.. e.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Array ? string.Join(" ", x.EnumerateArray().Select(y => y.GetString())) : x.GetString()!)];

        Assert.Equal(["ios-device-collect.ps1", "-Side v015 -Kind boot -Out OUT -Transport device -Device DEV -Bundle io.blazornative.bnhost.v015 -Sdk 11.0.100 -Commit abc123 -Run 2"], Flat(r[2]));
        Assert.Equal("-Side head -Kind click -Out OUT -Transport device -Device DEV -Bundle io.blazornative.bnhost -Sdk 11.0.100 -Commit abc123 -Run 1 -Clicks 7", Flat(r[3])[1]);
        Assert.Equal("-Side v015 -Kind q1 -Out OUT -Transport device -Device DEV -Bundle io.blazornative.bnhost.v015 -Q1Clicks 3", Flat(r[4])[1]);
        Assert.Equal("-Side head -Kind q1 -Out OUT -Transport simulator -Device DEV -Bundle io.blazornative.bnhost -Q1Clicks 0 -FactsFile facts.json", Flat(r[6])[1]);

        // The two older platforms: what Invoke-Collector built before the refactor.
        Assert.Equal(["ios-collect.ps1", "-Side head -Kind click -Out OUT -Udid UD -Bundle io.blazornative.bnhost -Project P -DerivedData DD -Sdk 11.0.100 -Commit abc123 -Run 1 -Clicks 7"], Flat(r[8]));
        Assert.Equal(["android-collect.ps1", "-Side v015 -Kind boot -Out OUT -Serial SER -Package io.blazornative.bnhost.v015 -Sdk 11.0.100 -Commit abc123 -Run 2"], Flat(r[10]));
        Assert.Equal("-Side v015 -Kind q1 -Out OUT -Serial SER -Package io.blazornative.bnhost.v015", Flat(r[11])[1]);
    }

    // Stop-Side on ios-device dot-sources the collector, whose parameters Transport, Device, Bundle and Side
    // share their names, case-insensitively, with the function's locals. A fake xcrun, a pwsh script that
    // BN_PERF_XCRUN puts in xcrun's place, records what Stop-App really calls, so a stop that targets the wrong
    // app or the wrong transport is seen. A script run through pwsh works on every OS; a fake named xcrun on
    // PATH cannot be started by Process.Start on Windows. The fake reads its arguments from the command line,
    // not $args: pwsh -File splits an argument that starts with a dash at a colon, see SimulatorStart_.
    [Fact]
    public async Task InterleaveIosDeviceStopSide_StopsTheNamedSidesBundleOnTheNamedTransport_AndNamesTheSideWhenItFails()
    {
        const string Body = """
            $dir = Join-Path ([System.IO.Path]::GetTempPath()) ('bn-fake-xcrun-' + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $dir | Out-Null
            $log = Join-Path $dir 'calls.txt'; $logLit = $log.Replace("'", "''")
            $fake = Join-Path $dir 'xcrun.ps1'
            # Failing, the fake answers info details with a planted identity and fails every other call with
            # output that names the phone, as a devicectl error may.
            Set-Content -LiteralPath $fake -Encoding utf8 -Value @(
                '# pwsh -File splits an argument that starts with a dash at its first colon, so $args would hold',
                '# --stdout=C for a Windows path, and the path after the colon as one more argument. Read them as given.',
                '$cl = [Environment]::GetCommandLineArgs()',
                '$k = [Array]::IndexOf($cl, ''-File'')',
                'if ($k -lt 0) { throw ''the fake xcrun must be started with -File'' }',
                '$a = @($cl | Select-Object -Skip ($k + 2))',
                "Add-Content -LiteralPath '$logLit' -Encoding utf8 -Value (`$a -join ' ')",
                'if ($env:XFAIL -eq ''1'') {',
                '  if (($a -join '' '') -like ''*info details*'') {',
                '    for ($i = 1; $i -lt $a.Count; $i++) { if ($a[$i - 1] -eq ''--json-output'') { [System.IO.File]::WriteAllText($a[$i], $env:BN_FAKE_DETAILS) } }',
                '    exit 0',
                '  }',
                '  ''ERROR: no such app on Test Phone (2), 00008110-000000000000001E''',
                '  exit 1',
                '}',
                'exit 0')
            $env:BN_FAKE_DETAILS = '{"result":{"identifier":"UDID-1","deviceProperties":{"name":"Test Phone (2)"},"hardwareProperties":{"udid":"00008110-000000000000001E"}}}'
            try {
                $env:BN_PERF_XCRUN = ConvertTo-Json -Compress -InputObject @('pwsh', '-NoProfile', '-File', $fake)
                $script:Platform = 'ios-device'; $script:Device = 'UDID-1'
                $head = [pscustomobject]@{ Name = 'head'; Id = 'io.blazornative.bnhost' }
                $base = [pscustomobject]@{ Name = 'v015'; Id = 'io.blazornative.bnhost.v015' }
                $script:Transport = 'simulator'
                Stop-Side $base
                Stop-Side $head
                $calls = @(Get-Content -LiteralPath $log -Encoding utf8)
                $env:XFAIL = '1'
                $script:Transport = 'device'
                $err = ''
                try { Stop-Side $base } catch { $err = $_.Exception.Message }
                ,@($calls + @($err))
            }
            finally { $env:BN_PERF_XCRUN = $null; $env:XFAIL = $null; $env:BN_FAKE_DETAILS = $null; Remove-Item -LiteralPath $dir -Recurse -Force }
            """;
        JsonElement[] r = await RunAsync("interleave", new Call("Invoke-Command", Block(Body)));
        string[] got = Strings(r[0]);
        // The failed device stop names the side, and the xcrun command it quotes has the -Device value
        // redacted, since interleave prints the message as it is.
        string failed = got[^1];
        Assert.StartsWith("stopping the v015 side (io.blazornative.bnhost.v015) failed", failed);
        Assert.Contains("--device <device>", failed);
        Assert.DoesNotContain("UDID-1", failed);
        // And the identity devicectl reports is redacted too, read once in the stop's own scope.
        Assert.Contains("no such app on <device-name>, <udid>", failed);
        Assert.DoesNotContain("Test Phone (2)", failed);
        Assert.DoesNotContain("00008110-000000000000001E", failed);
        // The simulator stop terminates the named bundle, then confirms through the launchd job list.
        Assert.Equal(
            ["simctl terminate UDID-1 io.blazornative.bnhost.v015", "simctl spawn UDID-1 launchctl list",
             "simctl terminate UDID-1 io.blazornative.bnhost", "simctl spawn UDID-1 launchctl list"],
            got[..^1]);
    }

    // ── Invoke-BoundedProcess: one deadline for the exit and both pipes ─────────

    // A null -EnvVars entry removes the variable from the child, so the collector's own environment cannot
    // set a level the default runs must not have.
    [Fact]
    public async Task BoundedProcess_RemovesANullEnvVar_FromTheChild()
    {
        const string Child = "'-NoProfile', '-Command', '[Console]::Out.Write([Environment]::GetEnvironmentVariables().Contains(''BN_PROBE_LEAK''))'";
        JsonElement[] r = await RunAsync("common",
            new Call("Invoke-Command", Block("$env:BN_PROBE_LEAK = 'Verbose'; (Invoke-BoundedProcess 'pwsh' @(" + Child + ") 30 @{ BN_PROBE_LEAK = $null }).Stdout")),
            new Call("Invoke-Command", Block("(Invoke-BoundedProcess 'pwsh' @(" + Child + ") 30 @{}).Stdout")));

        Assert.Equal("False", r[0].GetString());
        Assert.Equal("True", r[1].GetString());
    }

    private static string HoldStdout => Path.Combine(
        BnRepo.Root(), "tests", "BlazorNative.Runtime.Tests", "TestData", "hold-stdout.ps1");

    [Fact]
    public async Task BoundedProcess_KeepsBothStreamsOfANormalExit()
    {
        (JsonElement Value, string? Error)[] r = await RunCatchingAsync("common",
            new Call("Invoke-BoundedProcess", "pwsh",
                new[] { "-NoProfile", "-Command", "[Console]::Out.Write('out'); [Console]::Error.Write('err'); exit 3" }, 30),
            // Round 5: a child that writes UTF-8 bytes, as xcrun does, is decoded as UTF-8 on every OS. Left to
            // the default, Windows decodes with the console's code page.
            new Call("Invoke-BoundedProcess", "pwsh",
                new[] { "-NoProfile", "-Command", "$b = [System.Text.Encoding]::UTF8.GetBytes('a' + [char]0x2026 + 'b'); $o = [Console]::OpenStandardOutput(); $o.Write($b, 0, $b.Length); $o.Flush(); $e = [Console]::OpenStandardError(); $e.Write($b, 0, $b.Length); $e.Flush()" }, 30));

        Assert.Null(r[0].Error);
        Assert.Equal(3, r[0].Value.GetProperty("ExitCode").GetInt32());
        Assert.Equal("out", r[0].Value.GetProperty("Stdout").GetString());
        Assert.Equal("err", r[0].Value.GetProperty("Stderr").GetString());
        Assert.Null(r[1].Error);
        Assert.Equal("a\u2026b", r[1].Value.GetProperty("Stdout").GetString());
        Assert.Equal("a\u2026b", r[1].Value.GetProperty("Stderr").GetString());
    }

    // hold-stdout.ps1's launcher role starts a sleeper that inherits its stdout, and exits at once: the
    // process is gone, its pipe is not. Without the shared deadline the read waits for the sleeper's 600 s,
    // and the probe outlives its bound.
    [Fact]
    public async Task BoundedProcess_ThrowsAtTheDeadline_WhenAProcessItLeftHoldsThePipe()
    {
        string pidFile = Path.Combine(Path.GetTempPath(), "bn-perf-hold-" + Guid.NewGuid().ToString("N") + ".pids");
        DateTime factStart = DateTime.Now;
        try
        {
            // The probe kills the sleeper itself before it exits: on Windows the sleeper also inherits the
            // probe's own stdout, and the probe's run would not end while it lives.
            string killSleeper = "foreach ($l in @(Get-Content -LiteralPath '" + pidFile.Replace("'", "''") + "')) "
                + "{ $p = $l.Trim() -split ' '; if ($p[0] -eq 'sleeper') { Stop-Process -Id ([int]$p[1]) -Force -ErrorAction SilentlyContinue } }";
            (JsonElement Value, string? Error)[] r = await RunCatchingAsync("common",
                new Call("Invoke-BoundedProcess", "pwsh",
                    new[] { "-NoProfile", "-File", HoldStdout, "-PidFile", pidFile, "-Role", "launcher" }, 15),
                new Call("Invoke-Command", Block(killSleeper)));

            Assert.Null(r[1].Error);
            Assert.NotNull(r[0].Error);
            Assert.Contains("timed out after 15s: it exited with 0, but a process it left running held its output open", r[0].Error);
        }
        finally
        {
            foreach (string line in File.Exists(pidFile) ? File.ReadAllLines(pidFile) : [])
            {
                string[] parts = line.Trim().Split(' ');
                if (parts.Length != 2 || parts[0] != "sleeper" || !int.TryParse(parts[1], out int pid)) continue;
                try
                {
                    using var p = System.Diagnostics.Process.GetProcessById(pid);
                    if (!p.HasExited && p.StartTime >= factStart) p.Kill();
                }
                catch (ArgumentException) { /* already gone */ }
                catch (InvalidOperationException) { /* exited meanwhile */ }
                catch (System.ComponentModel.Win32Exception) { /* not ours to read, so not ours to kill */ }
            }
            try { File.Delete(pidFile); } catch (IOException) { /* temp file */ }
        }
    }

    // ── interleave.ps1's Invoke-WithSideCleanup ──────────────────────────────────

    [Fact]
    public async Task SideCleanup_StopsBothSidesAfterAFailure_AndKeepsTheCollectionError()
    {
        const string Reset = "$global:PerfStops = New-Object System.Collections.Generic.List[string]";
        const string Read = "$global:PerfStops.ToArray()";
        object stopFailingHead = Block("param($s) $global:PerfStops.Add($s); if ($s -eq 'head') { throw 'stopping head failed' }");
        object stop = Block("param($s) $global:PerfStops.Add($s)");
        string[] sides = ["head", "v015"];

        (JsonElement Value, string? Error)[] r = await RunCatchingAsync("interleave",
            new Call("Invoke-Command", Block(Reset)),
            new Call("Invoke-WithSideCleanup", sides, Block("throw 'click run 3 failed'"), stopFailingHead),
            new Call("Invoke-Command", Block(Read)),
            new Call("Invoke-Command", Block(Reset)),
            new Call("Invoke-WithSideCleanup", sides, Block("$null"), stopFailingHead),
            new Call("Invoke-Command", Block(Read)),
            new Call("Invoke-Command", Block(Reset)),
            new Call("Invoke-WithSideCleanup", sides, Block("$null"), stop),
            new Call("Invoke-Command", Block(Read)));

        // The collection failed and stopping head failed: v015 is still stopped, and the collection's error survives.
        Assert.Equal("click run 3 failed", r[1].Error);
        Assert.Equal(["head", "v015"], Strings(r[2].Value));
        // The collection passed and stopping head failed: v015 is still stopped, and the stop error is thrown.
        Assert.Equal("stopping head failed", r[4].Error);
        Assert.Equal(["head", "v015"], Strings(r[5].Value));
        // Both pass.
        Assert.Null(r[7].Error);
        Assert.Equal(["head", "v015"], Strings(r[8].Value));
    }

    // The phone wrapper refuses a phone that cannot load the arm64 libraries before it installs anything.
    [Fact]
    public async Task PhoneAbiList_AcceptsArm64_AndRedsAnX86OrA32BitOnlyPhone()
    {
        JsonElement[] r = await RunAsync("common",
            new Call("Test-PhoneAbiList", "arm64-v8a,armeabi-v7a,armeabi"),
            new Call("Test-PhoneAbiList", "armeabi-v7a,armeabi"),
            new Call("Test-PhoneAbiList", "x86_64"));

        Assert.Equal(JsonValueKind.Null, r[0].ValueKind);
        Assert.Contains("arm64-v8a", r[1].GetString());
        Assert.Contains("x86_64", r[2].GetString());
    }

    [Fact]
    public async Task PhoneArtifactDir_AcceptsACompleteSide_AndRedsAMissingFileOrABadMeta()
    {
        string root = Path.Combine(Path.GetTempPath(), "bn-phone-artifact-" + Guid.NewGuid().ToString("N"));
        const string GoodMeta = "{\"sdk\":\"36\",\"commit\":\"abc1234\"}";
        // name -> the file contents, null omits the file.
        (string Name, string? App, string? Test, string? Meta)[] cases =
        [
            ("complete", "apk", "apk", GoodMeta),
            ("no-app", null, "apk", GoodMeta),
            ("no-test", "apk", null, GoodMeta),
            ("no-meta", "apk", "apk", null),
            ("bad-sdk", "apk", "apk", "{\"sdk\":\"1,0\",\"commit\":\"abc1234\"}"),
            ("bad-commit", "apk", "apk", "{\"sdk\":\"36\",\"commit\":\"a|b\"}"),
            ("no-commit", "apk", "apk", "{\"sdk\":\"36\"}"),
            ("not-json", "apk", "apk", "this is not json"),
        ];
        try
        {
            foreach (var c in cases)
            {
                string d = Path.Combine(root, c.Name);
                Directory.CreateDirectory(d);
                if (c.App is not null) File.WriteAllText(Path.Combine(d, "app.apk"), c.App);
                if (c.Test is not null) File.WriteAllText(Path.Combine(d, "test.apk"), c.Test);
                if (c.Meta is not null) File.WriteAllText(Path.Combine(d, "meta.json"), c.Meta);
            }

            JsonElement[] r = await RunAsync("common",
                [.. cases.Select(c => new Call("Test-PhoneArtifactDir", Path.Combine(root, c.Name), "head"))]);

            Assert.Equal(JsonValueKind.Null, r[0].ValueKind);
            Assert.Contains("app.apk", r[1].GetString());
            Assert.Contains("test.apk", r[2].GetString());
            Assert.Contains("meta.json", r[3].GetString());
            Assert.Contains("sdk", r[4].GetString());
            Assert.Contains("commit", r[5].GetString());
            Assert.Contains("commit", r[6].GetString());
            Assert.Contains("not valid JSON", r[7].GetString());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // Pins the wrapper's download names to the artifacts perf.yml uploads for each side of the arm64 matrix.
    [Fact]
    public async Task PhoneArtifacts_AreTheArm64ArtifactsPerfYmlUploads_AsAFlatPairList()
    {
        string yml = File.ReadAllText(Path.Combine(BnRepo.Root(), ".github", "workflows", "perf.yml"));
        const string Template = "name: perf-apk-arm64-${{ matrix.side }}";
        // The sides are the "- side: x" matrix entries of the build-android-arm64 job, up to the next job.
        int start = yml.IndexOf("\n  build-android-arm64:", StringComparison.Ordinal);
        Assert.True(start >= 0, "perf.yml has no build-android-arm64 job");
        System.Text.RegularExpressions.Match next = System.Text.RegularExpressions.Regex.Match(yml[(start + 1)..], @"\n  [A-Za-z0-9_-]+:\s*\n");
        string job = next.Success ? yml.Substring(start, next.Index + 1) : yml[start..];
        string[] matrix = [.. System.Text.RegularExpressions.Regex.Matches(job, @"- side:\s*(\S+)").Select(m => m.Groups[1].Value)];
        // The upload name is the arm64 job's own, not some other job's in the same file.
        Assert.Contains(Template, job);
        string[] expected = [.. matrix.Select(side => Template["name: ".Length..].Replace("${{ matrix.side }}", side))];

        // Read the way the wrapper does, through @(): the nested shape of `return , @(...)` has one element.
        JsonElement[] r = await RunAsync("common", new Call("Invoke-Command", Block(
            "$a = @(Get-PhoneArtifacts); @{ count = $a.Count; names = @($a | ForEach-Object { $_.Name }); sides = @($a | ForEach-Object { $_.Side }) }")));

        Assert.Equal(2, expected.Length);
        Assert.Equal(2, r[0].GetProperty("count").GetInt32());
        Assert.Equal(expected, Strings(r[0].GetProperty("names")));
        Assert.Equal(matrix, Strings(r[0].GetProperty("sides")));
    }

    // Windows has no load average: the sampler says so in one line, rather than failing on a missing sysctl.
    [Fact]
    public async Task LoadSample_OnWindows_IsTheDeliberateOneLineUnavailable()
    {
        JsonElement[] r = await RunAsync("common", new Call("Get-LoadSample", "windows"), new Call("Get-HostPlatform"));

        Assert.Equal("unavailable: no load average on Windows", r[0].GetString());
        // The default platform is this host's OS, so the sampler picks the right branch on every host.
        string host = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows) ? "windows"
            : System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX) ? "macos"
            : "linux";
        Assert.Equal(host, r[1].GetString());
    }

    // An unexpected error text, as the owner's Windows pass produced, must stay one line and bounded.
    [Fact]
    public async Task UnavailableReason_IsOneBoundedLine_WhateverTheErrorSaid()
    {
        string multiLine = "The term 'sysctl' is not recognized as a name of a cmdlet.\r\nCheck the spelling of the name,\n\n   or if a path was included.";
        JsonElement[] r = await RunAsync("common",
            new Call("Format-UnavailableReason", multiLine),
            new Call("Format-UnavailableReason", new string('x', 5000)),
            new Call("Format-UnavailableReason", ""),
            new Call("Format-UnavailableReason", " \r\n\t "));

        Assert.Equal("unavailable: The term 'sysctl' is not recognized as a name of a cmdlet. Check the spelling of the name, or if a path was included.", r[0].GetString());
        Assert.DoesNotContain('\n', r[1].GetString()!);
        Assert.InRange(r[1].GetString()!.Length, 1, 220);
        // An empty or blank reason still says something.
        Assert.Equal("unavailable: unknown", r[2].GetString());
        Assert.Equal("unavailable: unknown", r[3].GetString());
    }

    // ── 19.7: the pure helpers of the iPhone console collector ───────────────────────────────────────
    /// <summary>One string[] argument, whatever its length: a bare array would spread into params object[].</summary>
    private static object Arr(params string[] lines) => lines;
    private static object Arr(string[] head, string tail) => (string[])[.. head, tail];

    // A devicectl --console mirror line, and a raw stderr line, as the collector will see them.
    private const string MirrorStart = "BnHost[412:9a3] [io.blazornative:perf] BNPERF boot.start seq=1 t=5";
    private const string MirrorContent = "BnHost[412:9a3] [io.blazornative:perf] BNPERF boot.content seq=2 t=9";
    private const string RawStderrMark = "[BN|V|perf] BNPERF dispatch.enter seq=2 t=9 id=3";

    // A capture killed mid-line leaves a half-written BNPERF line at the end of the buffer, and PerfReport
    // fails the whole run on a malformed mark, so the unterminated tail is dropped, not written.
    [Fact]
    public async Task ConsoleLines_DropsTheUnterminatedTail_AndNormalisesCrlf()
    {
        JsonElement[] r = await RunAsync("common",
            new Call("Get-ConsoleLines", "a\r\nb\n\nBNPERF boot.st"),
            new Call("Get-ConsoleLines", "a\n"),
            new Call("Get-ConsoleLines", "BNPERF boot.st"),
            new Call("Invoke-Command", Block("@(Get-ConsoleLines '').Count")),
            new Call("Invoke-Command", Block("@(Get-ConsoleLines \"BNPERF boot.st\").Count")),
            new Call("Invoke-Command", Block("@(Get-ConsoleLines \"a\n\").Count")));

        Assert.Equal(["a", "b"], Strings(r[0]));
        Assert.Equal(["a"], Strings(r[1]));
        Assert.Empty(Strings(r[2]));
        // Called as @(...), no lines is an empty array and one line is one element, never a nested array.
        Assert.Equal(0, r[3].GetInt32());
        Assert.Equal(0, r[4].GetInt32());
        Assert.Equal(1, r[5].GetInt32());
    }

    [Fact]
    public async Task BootConsole_AcceptsStartThenContent_AndRedsMissingDuplicateOrReversed()
    {
        JsonElement[] r = await RunAsync("common",
            new Call("Test-BootConsoleComplete", Arr("noise", MirrorStart, "more noise", MirrorContent)),
            new Call("Test-BootConsoleComplete", Arr(MirrorStart)),
            new Call("Test-BootConsoleComplete", Arr(MirrorContent)),
            new Call("Test-BootConsoleComplete", Arr(MirrorStart, MirrorStart, MirrorContent)),
            new Call("Test-BootConsoleComplete", Arr(MirrorStart, MirrorContent, MirrorContent)),
            new Call("Test-BootConsoleComplete", Arr(MirrorContent, MirrorStart)));

        Assert.True(r[0].GetBoolean());
        Assert.False(r[1].GetBoolean());
        Assert.False(r[2].GetBoolean());
        Assert.False(r[3].GetBoolean());
        Assert.False(r[4].GetBoolean());
        Assert.False(r[5].GetBoolean());
    }

    [Fact]
    public async Task Q1DefaultConsole_PassesAQuietLaunch_AndRedsAMarkOrAGatedLine()
    {
        string[] quiet = ["BnHost[412:9a3] launched", "[BN|W|boot] slow start", "[BN|E|boot] failed once"];
        JsonElement[] r = await RunAsync("common",
            new Call("Test-Q1DefaultConsole", (object)quiet),
            new Call("Test-Q1DefaultConsole", Arr(quiet, MirrorStart)),
            new Call("Test-Q1DefaultConsole", Arr(quiet, "[BN|I|BnRuntime] mounted")),
            new Call("Test-Q1DefaultConsole", Arr(quiet, "[BN|V|runtime] patch applied")),
            new Call("Test-Q1DefaultConsole", Arr(quiet, "[BN|D|runtime] detail")),
            new Call("Test-Q1DefaultConsole", Arr(quiet, "BnHost[412:9a3] cut BNPERF")));

        Assert.Empty(Strings(r[0]));
        Assert.Contains("BNPERF line at the default level", Assert.Single(Strings(r[1])));
        Assert.Contains("I .NET line at the default level", Assert.Single(Strings(r[2])));
        Assert.Contains("V .NET line at the default level", Assert.Single(Strings(r[3])));
        Assert.Contains("D .NET line at the default level", Assert.Single(Strings(r[4])));
        // A bare BNPERF token at the end of a line is still a mark.
        Assert.Contains("BNPERF line at the default level", Assert.Single(Strings(r[5])));
        // A raw stderr mark is both a mark and a V line, and each is its own failure.
        JsonElement[] raw = await RunAsync("common", new Call("Test-Q1DefaultConsole", (object)new[] { RawStderrMark }));
        Assert.Equal(2, Strings(raw[0]).Length);
    }

    [Fact]
    public async Task DeviceFacts_AcceptsAValidForm_AndRedsEachBadField()
    {
        JsonElement[] r = await RunAsync("common",
            new Call("Get-DeviceFactsError", "iPhone 13", "17.2", "free", "battery"),
            new Call("Get-DeviceFactsError", "iPhone 15 Pro", "18", "paid", "charging"),
            new Call("Get-DeviceFactsError", "iPhone 13", "16.7", "free", "battery"),
            new Call("Get-DeviceFactsError", "iPhone 13", "17.2", "team", "battery"),
            new Call("Get-DeviceFactsError", "iPhone 13", "17.2", "free", ""),
            new Call("Get-DeviceFactsError", "iPhone 13, 128 GB", "17.2", "free", "battery"),
            new Call("Get-DeviceFactsError", "", "17.2", "free", "battery"),
            new Call("Get-DeviceFactsError", "iPhone 13", "17.2.1.1", "free", "battery"),
            new Call("Get-DeviceFactsError", "iPhone 13", "17.x", "free", "battery"),
            new Call("Get-DeviceFactsError", "iPhone|13", "17.2", "free", "battery"),
            new Call("Get-DeviceFactsError", "iPhone \"13\"", "17.2", "free", "battery"),
            new Call("Get-DeviceFactsError", "iPhone\n13", "17.2", "free", "battery"),
            new Call("Get-DeviceFactsError", "iPhone 13", "99999999999", "free", "battery"),
            new Call("Get-DeviceFactsError", "iPhone 13", "17.2", "FREE", "battery"),
            new Call("Get-DeviceFactsError", "iPhone 13", "17.2", "free", "Battery"),
            new Call("Format-DeviceFacts", "iPhone 13", "17.2", "free", "battery"));

        Assert.Equal(JsonValueKind.Null, r[0].ValueKind);
        Assert.Equal(JsonValueKind.Null, r[1].ValueKind);
        for (int i = 2; i <= 14; i++)
            Assert.True(r[i].ValueKind == JsonValueKind.String && r[i].GetString()!.Length > 0, $"row {i} must return an error");
        Assert.Equal(["model: iPhone 13", "ios: 17.2", "signing: free", "charging: battery"], Strings(r[15]));
    }

    [Fact]
    public async Task DeviceIdentity_IsRedactedLiterally_AndAnEmptyIdentityThrows()
    {
        const string name = "Bob's iPhone (2)";
        const string udid = "00008110-001A2B3C4D5E801E";
        string line = "installed on Bob's iPhone (2) with 00008110-001a2b3c4d5e801e today";
        string clean = "installed on <device-name> with <udid> today";

        JsonElement[] r = await RunAsync("common",
            new Call("Test-DeviceIdentityFree", new[] { line }, name, udid),
            new Call("Remove-DeviceIdentity", new[] { line }, name, udid),
            new Call("Test-DeviceIdentityFree", new[] { clean }, name, udid),
            new Call("Remove-DeviceIdentity", new[] { "nothing here" }, name, udid),
            new Call("Remove-DeviceIdentity", new[] { "a device is here, udid too" }, "device", udid),
            new Call("Test-DeviceIdentityFree", new[] { "a <device-name> is here <udid>" }, "device", "udid"),
            new Call("Test-DeviceIdentityFree", new[] { "a device is here" }, "device", udid),
            // The UDID pass must not search the name pass's placeholder: name "device", UDID "ice".
            new Call("Remove-DeviceIdentity", new[] { "my device ice ABC" }, "device", "ice"));

        Assert.False(r[0].GetBoolean());
        Assert.Equal([clean], Strings(r[1]));
        Assert.True(r[2].GetBoolean());
        Assert.Equal(["nothing here"], Strings(r[3]));
        // A device named "device" is redacted, and the redacted line is then free of it.
        Assert.Equal(["a <device-name> is here, udid too"], Strings(r[4]));
        Assert.True(r[5].GetBoolean());
        Assert.False(r[6].GetBoolean());
        Assert.Equal(["my <device-name> <udid> ABC"], Strings(r[7]));

        (JsonElement Value, string? Error)[] thrown = await RunCatchingAsync("common",
            new Call("Remove-DeviceIdentity", new[] { "x" }, "", udid),
            new Call("Remove-DeviceIdentity", new[] { "x" }, "B", udid),
            new Call("Remove-DeviceIdentity", new[] { "x" }, name, ""),
            new Call("Remove-DeviceIdentity", new[] { "x" }, name, "0"),
            new Call("Test-DeviceIdentityFree", new[] { "x" }, "", udid));
        foreach ((JsonElement _, string? error) in thrown)
            Assert.False(string.IsNullOrEmpty(error), "an empty or one-character identity must throw");
    }

    // ── 19.7: the iPhone console collector, ios-device-collect.ps1 ─────────────────────────────────
    private static string ClickCapture => Path.Combine(
        BnRepo.Root(), "tests", "BlazorNative.Runtime.Tests", "TestData", "ios-device-click-capture.txt");

    /// <summary>The canned capture's lines, read as UTF-8, CRLF or LF. Line 5 holds U+2026, so a decode that is
    /// not UTF-8 anywhere on the way, here, in the probe's read or in its result line, changes a line.</summary>
    private static string[] CaptureLines() => File.ReadAllLines(ClickCapture, System.Text.Encoding.UTF8);

    /// <summary>Writes LF-terminated lines to a temp file the probe reads; the caller deletes it.</summary>
    private static string TempCapture(IEnumerable<string> lines)
    {
        string file = Path.Combine(Path.GetTempPath(), "bn-device-capture-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(file, string.Join("\n", lines) + "\n");
        return file;
    }

    /// <summary>A probe call that loads a capture file through Get-ConsoleLines and runs <paramref name="function"/> on it.</summary>
    private static Call OnCapture(string file, string function, string args) =>
        new("Invoke-Command", Block($"{function} @(Get-ConsoleLines (Get-Content -Raw -Encoding utf8 -LiteralPath {Ps(file)})) {args}"));

    private const string LatePost = "BnHost[412:9a3] [io.blazornative:Perf] BNPERF dispatch.post seq=11 t=21500000000 id=3";
    private const string LateEnter = "[BN|V|perf] BNPERF dispatch.enter seq=11 t=21500400000 id=3";
    private const string LateHandler = "[BN|V|perf] BNPERF dispatch.handler seq=11 t=21500900000 id=3";

    // Review Focus 2: a stray or double tap is refused with the rerun command, never truncated or paired.
    [Fact]
    public async Task DeviceClickReplay_AcceptsExactTaps_AndRefusesAnExtraOrMissingTap()
    {
        string[] lines = CaptureLines();
        int lastHandler = Array.FindLastIndex(lines, l => l.Contains("BNPERF dispatch.handler ", StringComparison.Ordinal));
        string extra = TempCapture([.. lines, LatePost, LateEnter, LateHandler]);
        string draining = TempCapture(lines.Where((_, i) => i != lastHandler));
        // The late tap: one capture read twice, before and after an 11th post arrived in the quiet window.
        string firstSnapshot = TempCapture(lines);
        string secondSnapshot = TempCapture([.. lines, LatePost]);
        try
        {
            (JsonElement Value, string? Error)[] r = await RunCatchingAsync("ios-device",
                OnCapture(ClickCapture, "Complete-ClickCapture", "10 4"),
                OnCapture(extra, "Complete-ClickCapture", "10 4"),
                OnCapture(draining, "Complete-ClickCapture", "10 4"),
                OnCapture(firstSnapshot, "Complete-ClickCapture", "10 2"),
                OnCapture(secondSnapshot, "Complete-ClickCapture", "10 2"));

            Assert.Null(r[0].Error);
            Assert.Equal(lines.Where(l => l.Length > 0).ToArray(), Strings(r[0].Value));
            Assert.Equal("click capture: 11 dispatch.post marks for 10 clicks; rerun this block with -Run 4 -Force", r[1].Error);
            Assert.Equal("click capture: 9 dispatch.handler marks for 10 clicks; rerun this block with -Run 4 -Force", r[2].Error);
            Assert.Null(r[3].Error);
            Assert.Equal("click capture: 11 dispatch.post marks for 10 clicks; rerun this block with -Run 2 -Force", r[4].Error);
        }
        finally
        {
            foreach (string f in new[] { extra, draining, firstSnapshot, secondSnapshot }) File.Delete(f);
        }
    }

    // The last click's frame.applied is stamped after its dispatch.handler, so a block whose last frame is
    // still in flight is not complete, even with every dispatch mark present.
    [Fact]
    public async Task DeviceClickComplete_WaitsForTheLastClicksFrame()
    {
        string[] lines = CaptureLines();
        int lastApplied = Array.FindLastIndex(lines, l => l.Contains("BNPERF frame.applied ", StringComparison.Ordinal));
        int lastHandler = Array.FindLastIndex(lines, l => l.Contains("BNPERF dispatch.handler ", StringComparison.Ordinal));
        string noFrame = TempCapture(lines.Where((_, i) => i != lastApplied));
        string noHandler = TempCapture(lines.Where((_, i) => i != lastHandler));
        try
        {
            JsonElement[] r = await RunAsync("ios-device",
                OnCapture(ClickCapture, "Test-DeviceClickComplete", "10"),
                OnCapture(noFrame, "Test-DeviceClickComplete", "10"),
                OnCapture(noHandler, "Test-DeviceClickComplete", "10"),
                OnCapture(ClickCapture, "Test-DeviceClickComplete", "9"));

            Assert.True(r[0].GetBoolean());
            Assert.False(r[1].GetBoolean());
            Assert.False(r[2].GetBoolean());
            Assert.False(r[3].GetBoolean());
        }
        finally
        {
            File.Delete(noFrame);
            File.Delete(noHandler);
        }
    }

    // devicectl's JSON shapes, as its help describes them; their first run against a real device is session 1.
    private const string ContainerHead = "file:///private/var/containers/Bundle/Application/0A0A0A0A-1111-4111-8111-111111111111/BnHost.app/";
    private const string ContainerV015 = "file:///private/var/containers/Bundle/Application/0B0B0B0B-2222-4222-8222-222222222222/BnHost.app/";

    private static int[] Ints(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null => [],
        JsonValueKind.Number => [e.GetInt32()],
        JsonValueKind.Array => [.. e.EnumerateArray().Select(x => x.GetInt32())],
        _ => throw new InvalidOperationException($"not an int list: {e}"),
    };

    // Both sides' executables are named BnHost, so only the container URL tells them apart.
    [Fact]
    public async Task DeviceAppPids_MatchOnlyTheBundlesContainer()
    {
        string processes = JsonSerializer.Serialize(new
        {
            result = new
            {
                runningProcesses = new object[]
                {
                    new { executable = "file:///usr/libexec/backboardd", processIdentifier = 60 },
                    new { executable = ContainerHead + "BnHost", processIdentifier = 412 },
                    new { executable = ContainerV015 + "BnHost", processIdentifier = 518 },
                    new { executable = "file:///private/var/containers/Bundle/Application/0A0A0A0A-1111-4111-8111-111111111111/BnHost.app.bak/BnHost", processIdentifier = 77 },
                },
            },
        });
        string apps = JsonSerializer.Serialize(new
        {
            result = new
            {
                apps = new object[]
                {
                    new { bundleIdentifier = "io.blazornative.bnhost.v015", url = ContainerV015 },
                    new { bundleIdentifier = "io.blazornative.bnhost", url = ContainerHead },
                },
            },
        });

        JsonElement[] r = await RunAsync("ios-device",
            new Call("Get-AppPids", processes, ContainerHead),
            new Call("Get-AppPids", processes, ContainerV015),
            // Without the trailing slash, the app's own directory still bounds the match.
            new Call("Get-AppPids", processes, ContainerHead.TrimEnd('/')),
            new Call("Get-AppPids", processes, "file:///private/var/containers/Bundle/Application/0C0C0C0C/BnHost.app/"),
            new Call("Invoke-Command", Block("@(Get-AppPids '{\"result\":{\"runningProcesses\":[]}}' 'file:///x/BnHost.app/').Count")),
            new Call("Get-AppUrl", apps, "io.blazornative.bnhost"),
            new Call("Get-AppUrl", apps, "io.blazornative.bnhost.v015"),
            new Call("Get-AppUrl", apps, "io.blazornative.other"));

        Assert.Equal([412], Ints(r[0]));
        Assert.Equal([518], Ints(r[1]));
        Assert.Equal([412], Ints(r[2]));
        Assert.Empty(Ints(r[3]));
        Assert.Equal(0, r[4].GetInt32());
        Assert.Equal(ContainerHead, r[5].GetString());
        Assert.Equal(ContainerV015, r[6].GetString());
        Assert.Equal(JsonValueKind.Null, r[7].ValueKind);
    }

    // Every file the collector writes goes through Write-RedactedLines: the identity is removed, a file that
    // still holds it is refused, and the first write records the device facts.
    [Fact]
    public async Task DeviceWrite_RedactsEveryLine_RefusesALeak_AndRecordsTheFactsOnce()
    {
        const string name = "Test Phone (2)";
        const string udid = "00008110-000000000000001E";
        string root = Path.Combine(Path.GetTempPath(), "bn-device-write-" + Guid.NewGuid().ToString("N"));
        string good = Path.Combine(root, "good");
        string bad = Path.Combine(root, "bad");
        Directory.CreateDirectory(Path.Combine(good, "head"));
        Directory.CreateDirectory(bad);
        string facts = Path.Combine(root, "facts.txt");
        string badFacts = Path.Combine(root, "bad-facts.txt");
        File.WriteAllText(facts, "model: iPhone 13\nios: 17.2\nsigning: free\ncharging: battery\n");
        File.WriteAllText(badFacts, "model: iPhone 13\nios: 16.1\nsigning: free\ncharging: battery\n");
        string boot = Path.Combine(good, "head", "boot-0.log");
        string leak = Path.Combine(good, "head", "boot-1.log");
        string q1 = Path.Combine(good, "q1-head-default.txt");
        string badQ1 = Path.Combine(bad, "q1-head-default.txt");
        try
        {
            (JsonElement Value, string? Error)[] r = await RunCatchingAsync("ios-device",
                new Call("Write-RedactedLines", boot,
                    Arr("launched on Test Phone (2)", "udid 00008110-000000000000001e here", "BnHost[412:9a3] [io.blazornative:Perf] BNPERF boot.start seq=1 t=5"),
                    new { Name = name, Udid = udid, OutDir = good, FactsFile = facts }),
                // device.txt exists now, so the facts are not read again, even from a file that would fail.
                new Call("Write-RedactedLines", q1, Arr("quiet"), new { Name = name, Udid = udid, OutDir = good, FactsFile = badFacts }),
                // "XXaa" redacts to "X<device-name>a", which still reads "Xa" once the placeholder is removed.
                new Call("Write-RedactedLines", leak, Arr("XXaa"), new { Name = "Xa", Udid = udid, OutDir = good, FactsFile = facts }),
                new Call("Write-RedactedLines", badQ1, Arr("quiet"), new { Name = name, Udid = udid, OutDir = bad, FactsFile = badFacts }),
                // Error text: before the identity is known only -Device is hidden, in any case; after, the name and UDID.
                new Call("Invoke-Command", Block($"$script:Device = '{udid}'; Format-Redacted 'xcrun devicectl device info details --device {udid.ToLowerInvariant()} failed'")),
                new Call("Invoke-Command", Block($"$script:Ctx = [pscustomobject]@{{ Name = '{name}'; Udid = '{udid}' }}; Format-Redacted \"capture ended`nBnHost on {name}`nudid {udid}\"")),
                // With the identity known, a -Device alias distinct from both is still hidden, in any case.
                new Call("Invoke-Command", Block("$script:Device = 'TestAlias-7F'; Format-Redacted 'devicectl --device testalias-7f failed for udid " + udid + "'")),
                new Call("Invoke-Command", Block("$script:Device = 'x'; Format-Redacted '--device x on " + name + "'")),
                // An alias that is a substring of a placeholder does not cut into it.
                new Call("Invoke-Command", Block("$script:Device = 'evi'; Format-Redacted 'alias EVI on " + name + "'")));

            Assert.Null(r[0].Error);
            Assert.Equal(["launched on <device-name>", "udid <udid> here", "BnHost[412:9a3] [io.blazornative:Perf] BNPERF boot.start seq=1 t=5"], File.ReadAllLines(boot));
            // The log is written to a .tmp and moved into place, so no .tmp is left behind.
            Assert.Empty(Directory.GetFiles(good, "*.tmp", SearchOption.AllDirectories));
            Assert.Equal(["model: iPhone 13", "ios: 17.2", "signing: free", "charging: battery"], File.ReadAllLines(Path.Combine(good, "device.txt")));
            Assert.Null(r[1].Error);
            Assert.Equal(["quiet"], File.ReadAllLines(q1));
            Assert.Contains("still holds the device name or UDID", r[2].Error);
            Assert.False(File.Exists(leak));
            Assert.Contains("below 17", r[3].Error);
            Assert.False(File.Exists(badQ1));
            Assert.False(File.Exists(Path.Combine(bad, "device.txt")));
            Assert.Equal("xcrun devicectl device info details --device <device> failed", r[4].Value.GetString());
            Assert.Equal("capture ended\nBnHost on <device-name>\nudid <udid>", r[5].Value.GetString());
            Assert.Equal("devicectl --device <device> failed for udid <udid>", r[6].Value.GetString());
            Assert.Equal("--device x on <device-name>", r[7].Value.GetString());
            Assert.Equal("alias <device> on <device-name>", r[8].Value.GetString());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // The launch environment by transport: the level is the name Verbose, never a digit, and the default
    // level leaves BN_LOG_LEVEL out: from devicectl's JSON, and removed from simctl's inherited environment.
    [Fact]
    public async Task DeviceLaunch_PassesTheEnvironmentByName_AndLeavesTheLevelOutAtDefault()
    {
        JsonElement[] r = await RunAsync("ios-device",
            new Call("Invoke-Command", Block("Get-CaptureCommand device D1 io.blazornative.bnhost (Get-DeviceLaunchEnv $true)")),
            new Call("Invoke-Command", Block("Get-CaptureCommand device D1 io.blazornative.bnhost (Get-DeviceLaunchEnv $false)")),
            new Call("Invoke-Command", Block("Get-CaptureCommand simulator S1 io.blazornative.bnhost.v015 (Get-DeviceLaunchEnv $true) OUT ERR")),
            new Call("Invoke-Command", Block("Get-CaptureCommand simulator S1 io.blazornative.bnhost.v015 (Get-DeviceLaunchEnv $false) OUT ERR")),
            // Round 5: BN_PERF_XCRUN puts an executable and its leading arguments in xcrun's place, and a value
            // that is not a JSON array of non-empty strings is refused rather than run.
            new Call("Invoke-Command", Block("$env:BN_PERF_XCRUN = '[\"pwsh\",\"-File\",\"f.ps1\"]'; try { Get-XcrunCommand (Get-CaptureCommand simulator S1 io.x (Get-DeviceLaunchEnv $true) OUT ERR).Args } finally { $env:BN_PERF_XCRUN = $null }")),
            new Call("Invoke-Command", Block("$env:BN_PERF_XCRUN = '[\"pwsh\",1]'; try { Get-XcrunCommand @('simctl') | Out-Null; 'no error' } catch { $_.Exception.Message } finally { $env:BN_PERF_XCRUN = $null }")));

        string[] DeviceArgs(JsonElement c) => Strings(c.GetProperty("Args"));
        Dictionary<string, string?> EnvJson(JsonElement c) =>
            JsonSerializer.Deserialize<Dictionary<string, string?>>(DeviceArgs(c)[9])!;

        string[] verboseArgs = DeviceArgs(r[0]);
        Assert.Equal("xcrun", r[0].GetProperty("File").GetString());
        Assert.Equal(["devicectl", "device", "process", "launch", "--device", "D1", "--console", "--terminate-existing", "--environment-variables"], verboseArgs[..9]);
        Assert.Equal("io.blazornative.bnhost", verboseArgs[10]);
        Assert.Equal(11, verboseArgs.Length);
        Assert.Equal(new Dictionary<string, string?> { ["OS_ACTIVITY_DT_MODE"] = "YES", ["BN_LAUNCH_COMPONENT"] = "PerfProbe", ["BN_LOG_LEVEL"] = "Verbose" }, EnvJson(r[0]));
        Assert.Equal(new Dictionary<string, string?> { ["OS_ACTIVITY_DT_MODE"] = "YES", ["BN_LAUNCH_COMPONENT"] = "PerfProbe" }, EnvJson(r[1]));

        // The simulator launch returns at once and writes the app's streams to two files: no simctl client
        // stays attached, since every simctl call hung after a --console-pty capture in the CI dry run.
        Assert.Equal(["simctl", "launch", "--terminate-running-process", "--stdout=OUT", "--stderr=ERR", "S1", "io.blazornative.bnhost.v015"], DeviceArgs(r[2]));
        Assert.Equal("Verbose", r[2].GetProperty("Env").GetProperty("SIMCTL_CHILD_BN_LOG_LEVEL").GetString());
        Assert.Equal("YES", r[2].GetProperty("Env").GetProperty("SIMCTL_CHILD_OS_ACTIVITY_DT_MODE").GetString());
        Assert.Equal("PerfProbe", r[2].GetProperty("Env").GetProperty("SIMCTL_CHILD_BN_LAUNCH_COMPONENT").GetString());
        // A null entry is removed from the child's environment, so a level in the collector's own cannot leak in.
        Assert.Equal(JsonValueKind.Null, r[3].GetProperty("Env").GetProperty("SIMCTL_CHILD_BN_LOG_LEVEL").ValueKind);
        Assert.Equal("pwsh", r[4].GetProperty("File").GetString());
        Assert.Equal(["-File", "f.ps1", "simctl", "launch", "--terminate-running-process", "--stdout=OUT", "--stderr=ERR", "S1", "io.x"], DeviceArgs(r[4]));
        Assert.Equal("BN_PERF_XCRUN must be a JSON array of non-empty strings, an executable first, not: [\"pwsh\",1]", r[5].GetString());
    }

    // Review Focus 1 at the capture: each stream's lines are assembled on their own, so a stdout chunk and a
    // stderr chunk cannot splice into one line, and an unterminated tail never reaches the buffer.
    [Fact]
    public async Task ConsoleBuffer_KeepsEachStreamsLinesWhole_AndDropsTheTails()
    {
        JsonElement[] r = await RunAsync("ios-device",
            new Call("Invoke-Command", Block(
                "$b = New-ConsoleBuffer ([IO.StringReader]::new(\"one`ntwo`r`nhal\")) ([IO.StringReader]::new(\"err`nBNPERF dispatch.po\")); " +
                "if (-not $b.WaitPumps(5000)) { throw 'the pumps did not finish' }; " +
                "[pscustomobject]@{ Text = $b.Snapshot(); Count = $b.LineCount; Lines = @(Get-ConsoleLines $b.Snapshot()) }")));

        Assert.Equal(3, r[0].GetProperty("Count").GetInt32());
        Assert.Equal(["err", "one", "two"], Strings(r[0].GetProperty("Lines")).Order(StringComparer.Ordinal).ToArray());
        string text = r[0].GetProperty("Text").GetString()!;
        Assert.DoesNotContain("hal", text);
        Assert.DoesNotContain("dispatch.po", text);
        Assert.EndsWith("\n", text);
    }

    // Review Focus 2 through the click kind itself, with the transport stubbed: the refusal that names the rerun
    // command survives a Stop-App failure in the finally, and a timeout says which marks were seen.
    [Fact]
    public async Task DeviceClickRun_KeepsTheRerunRefusal_WhenStoppingTheAppAlsoFails()
    {
        string extra = TempCapture([.. CaptureLines(), LatePost]);
        string side = Path.Combine(Path.GetTempPath(), "bn-device-click-" + Guid.NewGuid().ToString("N"));
        string Scenario(string capture, bool failStop, bool timeout, string waitError = "timed out after 120s waiting for 10 of each dispatch mark") => string.Join("; ",
            "$script:stops = 0", $"$script:failStop = ${failStop.ToString().ToLowerInvariant()}", $"$script:waitThrows = '{(timeout ? waitError : "")}'",
            $"$script:canned = @(Get-ConsoleLines (Get-Content -Raw -Encoding utf8 -LiteralPath {Ps(capture)}))",
            $"try {{ Invoke-ClickRun {Ps(side)} 3; 'no error' }} catch {{ $_.Exception.Message }}");
        try
        {
            JsonElement[] r = await RunAsync("ios-device",
                new Call("Invoke-Command", Block(string.Join("\n",
                    "$script:Transport = 'device'; $script:Device = 'D1'; $script:Bundle = 'io.blazornative.bnhost'; $script:Clicks = 10; $script:Ctx = $null",
                    "function script:Stop-App { $script:stops++; if ($script:stops -gt 1 -and $script:failStop) { throw 'io.blazornative.bnhost still running after terminate: pids 412' } }",
                    "function script:Start-ConsoleCapture { [pscustomobject]@{ Process = $null; Buffer = $null; Transport = 'device'; Device = 'D1'; Bundle = 'io.blazornative.bnhost' } }",
                    "function script:Wait-ConsoleCapture { if ($script:waitThrows) { throw $script:waitThrows } }",
                    "function script:Wait-ConsoleQuiet { $true }",
                    "function script:Read-ConsoleCapture { , [string[]]$script:canned }",
                    "function script:Write-RedactedLines { }",
                    "'stubbed'"))),
                new Call("Invoke-Command", Block(Scenario(extra, failStop: true, timeout: false))),
                new Call("Invoke-Command", Block(Scenario(extra, failStop: false, timeout: false))),
                new Call("Invoke-Command", Block(Scenario(ClickCapture, failStop: true, timeout: false))),
                new Call("Invoke-Command", Block(Scenario(ClickCapture, failStop: false, timeout: false))),
                new Call("Invoke-Command", Block(Scenario(extra, failStop: true, timeout: true))),
                // A capture that died is not a block to tap again: its message is kept, not made a click refusal.
                new Call("Invoke-Command", Block(Scenario(extra, failStop: false, timeout: true, waitError: "the console capture ended with exit 1 before 10 of each dispatch mark"))));

            const string refusal = "click capture: 11 dispatch.post marks for 10 clicks; rerun this block with -Run 3 -Force";
            const string stopFailed = "io.blazornative.bnhost still running after terminate: pids 412";
            Assert.Equal($"{refusal}\nand stopping the app afterwards failed: {stopFailed}", r[1].GetString());
            Assert.Equal(refusal, r[2].GetString());
            Assert.Equal(stopFailed, r[3].GetString());
            Assert.Equal("no error", r[4].GetString());
            string timedOut = r[5].GetString()!;
            Assert.StartsWith("click capture: timed out after 120s waiting for 10 of each dispatch mark; seen 11 dispatch.post", timedOut);
            Assert.Contains("rerun this block with -Run 3 -Force", timedOut);
            Assert.Contains($"and stopping the app afterwards failed: {stopFailed}", timedOut);
            Assert.Equal("the console capture ended with exit 1 before 10 of each dispatch mark", r[6].GetString());
        }
        finally
        {
            File.Delete(extra);
        }
    }

    // A doubled .NET mark, a missed tap and a missing last frame all time out; the counts tell them apart.
    [Fact]
    public async Task DeviceClickTimeout_ReportsEachPointsCount_AndTheRerunCommand()
    {
        string[] lines = CaptureLines();
        string doubled = TempCapture(lines.SelectMany(l => l.Contains("BNPERF dispatch.enter ", StringComparison.Ordinal) ? new[] { l, l } : [l]));
        int lastApplied = Array.FindLastIndex(lines, l => l.Contains("BNPERF frame.applied ", StringComparison.Ordinal));
        string noFrame = TempCapture(lines.Where((_, i) => i != lastApplied));
        const string reason = "'timed out after 120s waiting for 10 of each dispatch mark'";
        try
        {
            JsonElement[] r = await RunAsync("ios-device",
                OnCapture(doubled, "Format-ClickTimeout", "10 2 " + reason),
                OnCapture(noFrame, "Format-ClickTimeout", "10 2 " + reason));

            string twice = r[0].GetString()!;
            Assert.StartsWith("click capture: timed out after 120s waiting for 10 of each dispatch mark; seen 10 dispatch.post, 20 dispatch.enter, 10 dispatch.handler, 11 frame.applied marks for 10 clicks; rerun this block with -Run 2 -Force\nlast console lines:\n", twice);
            Assert.EndsWith("scene did become active", twice);
            string frame = r[1].GetString()!;
            Assert.Contains("seen 10 dispatch.post, 10 dispatch.enter, 10 dispatch.handler, 10 frame.applied marks for 10 clicks; the last click's frame.applied has not arrived; rerun this block with -Run 2 -Force", frame);
        }
        finally
        {
            File.Delete(doubled);
            File.Delete(noFrame);
        }
    }
    // ── 19.7 final review: resume, retry in place, the wider identity, the stop's controls ─────────

    // The interleaver's collector calls with the process stubbed: each call's arguments are recorded and the
    // exit code is taken from $global:Codes, 0 once it runs out.
    private const string InterleaveStub = """
        $global:Ran = New-Object System.Collections.Generic.List[string]
        $global:Stops = 0
        $global:Codes = New-Object System.Collections.Generic.Queue[int]
        function script:Invoke-CollectorProcess { param($Collector, $CollectorArgs) $global:Ran.Add(($CollectorArgs -join ' ')); $global:LASTEXITCODE = $(if ($global:Codes.Count -gt 0) { $global:Codes.Dequeue() } else { 0 }) }
        function script:Stop-Side { $global:Stops++ }
        function script:Write-LoadSample { }
        $script:Platform = 'ios-device'; $script:Device = 'DEV'; $script:Transport = 'device'; $script:Clicks = 10; $script:Q1Clicks = 3; $script:FactsFile = ''
        $script:Meta = [pscustomobject]@{ sdk = '11.0.100'; commit = 'abc123' }
        $script:Head = [pscustomobject]@{ Name = 'head'; Id = 'io.blazornative.bnhost'; Meta = $script:Meta }
        $script:Base = [pscustomobject]@{ Name = 'v015'; Id = 'io.blazornative.bnhost.v015'; Meta = $script:Meta }
        'stubbed'
        """;

    // Finding 1a: a session-2 abort is resumable. -Resume skips every boot or click run whose log is already
    // in the side directory and keeps the alternation; q1 writes no run log, so it runs again.
    [Fact]
    public async Task InterleaveResume_SkipsRunsAlreadyCollected_AndPrintsTheResumeCommand()
    {
        string root = Path.Combine(Path.GetTempPath(), "bn-interleave-resume-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "head"));
        Directory.CreateDirectory(Path.Combine(root, "v015"));
        File.WriteAllText(Path.Combine(root, "head", "boot-0.log"), "x\n");
        File.WriteAllText(Path.Combine(root, "v015", "click-1.log"), "x\n");
        // A write cut short leaves only a .tmp, which is not a collected run.
        File.WriteAllText(Path.Combine(root, "head", "boot-1.log.tmp"), "x\n");
        string Reset(bool resume) => $"$script:Out = {Ps(root)}; $script:Resume = ${resume.ToString().ToLowerInvariant()}; $global:Ran.Clear()";
        try
        {
            JsonElement[] r = await RunAsync("interleave",
                new Call("Invoke-Command", Block(InterleaveStub)),
                new Call("Invoke-Command", Block(Reset(resume: true))),
                new Call("Invoke-Command", Block(string.Join("; ",
                    "Invoke-Collector $script:Head $script:Base 'boot' 0",
                    "Invoke-Collector $script:Base $script:Head 'boot' 0",
                    "Invoke-Collector $script:Head $script:Base 'boot' 1",
                    "Invoke-Collector $script:Base $script:Head 'click' 1",
                    "Invoke-Collector $script:Head $script:Base 'click' 1",
                    "Invoke-Collector $script:Head $script:Base 'q1'",
                    ",$global:Ran.ToArray()"))),
                new Call("Invoke-Command", Block(Reset(resume: false))),
                new Call("Invoke-Command", Block("Invoke-Collector $script:Head $script:Base 'boot' 0; ,$global:Ran.ToArray()")),
                new Call("Invoke-Command", Block(
                    "Get-ResumeCommand 'scripts/perf/interleave.ps1' ([ordered]@{ Platform = 'ios-device'; Phases = 'q1,boot,click'; Runs = 20; Clicks = 10; "
                    + "Device = '0A0A0A0A-1111-4111-8111-111111111111'; Out = 'perf ios-device'; HeadMeta = \"it's/head-meta.json\"; Resume = [switch]$true })")),
                // After q1 itself failed, the command drops it: -Resume never skips q1.
                new Call("Invoke-Command", Block("Get-ResumeCommand 'i.ps1' ([ordered]@{ Phases = 'q1,boot,click'; Runs = 20 }) 'q1'")),
                new Call("Invoke-Command", Block("Get-ResumeCommand 'i.ps1' ([ordered]@{ Phases = 'q1'; Runs = 20 }) 'q1'")),
                // What the entrypoint prints when it stops, per failed phase.
                new Call("Invoke-Command", Block("Get-StopLines 'boom' $true 'q1' 'i.ps1' ([ordered]@{ Phases = 'q1,boot,click'; Runs = 20 })")),
                new Call("Invoke-Command", Block("Get-StopLines 'boom' $true 'q1' 'i.ps1' ([ordered]@{ Phases = 'q1'; Runs = 20 })")),
                new Call("Invoke-Command", Block("Get-StopLines 'boom' $true 'click' 'i.ps1' ([ordered]@{ Phases = 'q1,boot,click'; Runs = 20 })")),
                new Call("Invoke-Command", Block("Get-StopLines 'boom' $false '' 'i.ps1' ([ordered]@{ Phases = 'q1,boot,click'; Runs = 20 })")),
                // Windows paths, the first as the runner prints its own from the repository root, BoundedScript's
                // working directory: backslashes are outside Format-ShellArg's safe set, so the script is quoted.
                new Call("Invoke-Command", Block("Get-StopLines 'boom' $true 'click' 'scripts\\perf\\interleave.ps1' ([ordered]@{ Phases = 'q1'; Runs = 20 })")),
                new Call("Invoke-Command", Block("Get-StopLines 'boom' $true 'q1' 'D:\\a\\scripts\\perf\\interleave.ps1' ([ordered]@{ Phases = 'q1,boot'; Runs = 20 })")));

            string[] resumed = Strings(r[2]);
            Assert.Equal(4, resumed.Length);
            Assert.StartsWith("-Side v015 -Kind boot ", resumed[0]);
            Assert.EndsWith("-Run 0", resumed[0]);
            Assert.StartsWith("-Side head -Kind boot ", resumed[1]);
            Assert.EndsWith("-Run 1", resumed[1]);
            Assert.StartsWith("-Side head -Kind click ", resumed[2]);
            Assert.StartsWith("-Side head -Kind q1 ", resumed[3]);
            // Without -Resume nothing is skipped: the collector's own refusal to overwrite decides.
            Assert.Single(Strings(r[4]));
            Assert.Equal(
                "pwsh -NoProfile -File scripts/perf/interleave.ps1 -Platform ios-device -Phases q1,boot,click -Runs 20 -Clicks 10 "
                + "-Device 0A0A0A0A-1111-4111-8111-111111111111 -Out 'perf ios-device' -HeadMeta 'it'\\''s/head-meta.json' -Resume",
                r[5].GetString());
            Assert.Equal("pwsh -NoProfile -File i.ps1 -Phases boot,click -Runs 20 -Resume", r[6].GetString());
            Assert.Equal("pwsh -NoProfile -File i.ps1 -Phases q1 -Runs 20 -Resume", r[7].GetString());
            Assert.Equal(["interleave: boom", "interleave: q1 itself failed: send its message above with the bundle, then collect the rest without it.",
                "interleave: to continue without q1, run: pwsh -NoProfile -File i.ps1 -Phases boot,click -Runs 20 -Resume"], Strings(r[8]));
            Assert.Equal(["interleave: boom", "interleave: q1 itself failed and was the only phase asked for, so nothing remains to collect: send its message above with the bundle."], Strings(r[9]));
            Assert.Equal(["interleave: boom", "interleave: to continue where this stopped, run: pwsh -NoProfile -File i.ps1 -Phases q1,boot,click -Runs 20 -Resume"], Strings(r[10]));
            Assert.Equal(["interleave: boom"], Strings(r[11]));
            string[] windowsWhere = Strings(r[12]);
            Assert.Equal("interleave: to continue where this stopped, run: pwsh -NoProfile -File 'scripts\\perf\\interleave.ps1' -Phases q1 -Runs 20 -Resume", windowsWhere[^1]);
            AssertResumeLine("to continue where this stopped", "q1", windowsWhere[^1]);
            string[] windowsWithout = Strings(r[13]);
            Assert.Equal("interleave: to continue without q1, run: pwsh -NoProfile -File 'D:\\a\\scripts\\perf\\interleave.ps1' -Phases boot -Runs 20 -Resume", windowsWithout[^1]);
            AssertResumeLine("to continue without q1", "boot", windowsWithout[^1]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // Finding 1b: a refused iPhone click block is asked for again in place, with -Force, up to two times; then
    // the interleaver stops and says how to resume. Boot runs and the other platforms are not retried.
    [Fact]
    public async Task InterleaveIphoneClick_RetriesARefusedBlockInPlace_ThenStopsWithTheResumeHint()
    {
        string root = Path.Combine(Path.GetTempPath(), "bn-interleave-retry-" + Guid.NewGuid().ToString("N"));
        static string Run(string platform, string kind, string codes) => string.Join("; ",
            $"$script:Platform = '{platform}'; $global:Ran.Clear(); $global:Stops = 0; $global:Codes.Clear()",
            $"foreach ($c in @({codes})) {{ $global:Codes.Enqueue($c) }}",
            $"$err = $null; try {{ Invoke-Collector $script:Head $script:Base '{kind}' 2 }} catch {{ $err = $_.Exception.Message }}",
            "[pscustomobject]@{ Ran = $global:Ran.ToArray(); Stops = $global:Stops; Error = $err }");
        try
        {
            JsonElement[] r = await RunAsync("interleave",
                new Call("Invoke-Command", Block(InterleaveStub)),
                new Call("Invoke-Command", Block($"$script:Out = {Ps(root)}; $script:Resume = $false")),
                new Call("Invoke-Command", Block(Run("ios-device", "click", "3, 0"))),
                new Call("Invoke-Command", Block(Run("ios-device", "click", "3, 3, 3"))),
                new Call("Invoke-Command", Block(Run("ios-device", "boot", "3"))),
                new Call("Invoke-Command", Block(Run("android", "click", "3"))),
                // Exit 1 is not a refused block, such as a log that already exists: never retried with -Force.
                new Call("Invoke-Command", Block(Run("ios-device", "click", "1, 0"))));

            string[] once = Strings(r[2].GetProperty("Ran"));
            Assert.Equal(2, once.Length);
            Assert.DoesNotContain("-Force", once[0]);
            Assert.EndsWith("-Run 2 -Clicks 10 -Force", once[1]);
            Assert.Equal(2, r[2].GetProperty("Stops").GetInt32());
            Assert.Equal(JsonValueKind.Null, r[2].GetProperty("Error").ValueKind);

            string[] thrice = Strings(r[3].GetProperty("Ran"));
            Assert.Equal(3, thrice.Length);
            Assert.EndsWith("-Force", thrice[2]);
            Assert.Equal("head click run 2 failed with exit 3 after 2 retries in place; to continue, run the same interleave.ps1 command again with -Resume added", r[3].GetProperty("Error").GetString());

            Assert.Single(Strings(r[4].GetProperty("Ran")));
            Assert.Equal("head boot run 2 failed with exit 3", r[4].GetProperty("Error").GetString());
            Assert.Single(Strings(r[5].GetProperty("Ran")));
            Assert.Equal("head click run 2 failed with exit 3", r[5].GetProperty("Error").GetString());
            string[] notRetried = Strings(r[6].GetProperty("Ran"));
            Assert.Single(notRetried);
            Assert.DoesNotContain("-Force", notRetried[0]);
            Assert.Equal("head click run 2 failed with exit 1", r[6].GetProperty("Error").GetString());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private const string FakeName = "Test Phone (2)";
    private const string FakeUdid = "00008110-000000000000001E";
    private const string FakeCoreDeviceId = "1A2B3C4D-0000-4000-8000-00000000000A";
    private const string FakeHostname = "Test-Phone-2.coredevice.local";

    // Finding 4: the CoreDevice identifier the kit passes as -Device, and the phone's coredevice.local hostname,
    // are as identifying as its name and UDID, so files and messages redact them too.
    [Fact]
    public async Task DeviceIdentity_RedactsTheCoreDeviceIdentifierAndHostname()
    {
        string details = JsonSerializer.Serialize(new
        {
            result = new
            {
                identifier = FakeCoreDeviceId,
                connectionProperties = new { potentialHostnames = new[] { FakeUdid + ".coredevice.local", FakeHostname } },
                deviceProperties = new { name = FakeName },
                hardwareProperties = new { udid = FakeUdid },
            },
        });
        string root = Path.Combine(Path.GetTempPath(), "bn-device-alias-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string facts = Path.Combine(root, "facts.txt");
        File.WriteAllText(facts, "model: iPhone 13\nios: 17.2\nsigning: free\ncharging: battery\n");
        string log = Path.Combine(root, "boot-0.log");
        object ctx = new { Name = FakeName, Udid = FakeUdid, Aliases = new[] { FakeCoreDeviceId, FakeHostname }, OutDir = root, FactsFile = facts };
        try
        {
            JsonElement[] r = await RunAsync("ios-device",
                new Call("Get-DeviceIdentity", details),
                new Call("Write-RedactedLines", log,
                    Arr("tunnel to " + FakeHostname + " up", "device " + FakeCoreDeviceId.ToLowerInvariant() + " paired", "host " + FakeUdid + ".coredevice.local"), ctx),
                new Call("Test-DeviceIdentityFree", Arr("tunnel to " + FakeHostname.ToUpperInvariant()), FakeName, FakeUdid, new[] { FakeHostname }),
                new Call("Test-DeviceIdentityFree", Arr("tunnel to <device> up"), FakeName, FakeUdid, new[] { FakeHostname }),
                new Call("Invoke-Command", Block(
                    $"$script:Device = '{FakeCoreDeviceId}'; $script:Ctx = [pscustomobject]@{{ Name = '{FakeName}'; Udid = '{FakeUdid}'; Aliases = @('{FakeHostname}') }}; "
                    + $"Format-Redacted 'no tunnel to {FakeHostname} for {FakeCoreDeviceId}'")));

            Assert.Equal([FakeCoreDeviceId, FakeUdid + ".coredevice.local", FakeHostname], Strings(r[0].GetProperty("Aliases")));
            Assert.Equal(["tunnel to <device> up", "device <device> paired", "host <udid>.coredevice.local"], File.ReadAllLines(log));
            Assert.False(r[2].GetBoolean());
            Assert.True(r[3].GetBoolean());
            Assert.Equal("no tunnel to <device> for <device>", r[4].GetString());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // Finding 3: from iOS 16 a phone's default name is "iPhone", which is also the start of every model. A fact
    // that redaction would change is refused, naming the rename, never written as "<device-name> 15".
    [Fact]
    public async Task DeviceFacts_RefuseAFactTheRedactionWouldChange_AndNameTheRename()
    {
        string root = Path.Combine(Path.GetTempPath(), "bn-device-facts-" + Guid.NewGuid().ToString("N"));
        string renamed = Path.Combine(root, "renamed");
        string defaultName = Path.Combine(root, "default");
        Directory.CreateDirectory(renamed);
        Directory.CreateDirectory(defaultName);
        string facts = Path.Combine(root, "facts.txt");
        File.WriteAllText(facts, "model: iPhone 15\nios: 17.5\nsigning: free\ncharging: charging\n");
        try
        {
            (JsonElement Value, string? Error)[] r = await RunCatchingAsync("ios-device",
                new Call("Write-RedactedLines", Path.Combine(defaultName, "q1-head-default.txt"), Arr("quiet"),
                    new { Name = "iPhone", Udid = FakeUdid, OutDir = defaultName, FactsFile = facts }),
                new Call("Write-RedactedLines", Path.Combine(renamed, "q1-head-default.txt"), Arr("quiet"),
                    new { Name = "BnTest", Udid = FakeUdid, OutDir = renamed, FactsFile = facts }));

            Assert.NotNull(r[0].Error);
            Assert.Contains("the model fact holds the phone's name or one of its identifiers", r[0].Error);
            Assert.Contains("Settings > General > About > Name", r[0].Error);
            Assert.DoesNotContain("iPhone 15", r[0].Error);
            Assert.False(File.Exists(Path.Combine(defaultName, "device.txt")));
            Assert.False(File.Exists(Path.Combine(defaultName, "q1-head-default.txt")));
            Assert.Null(r[1].Error);
            Assert.Equal(["model: iPhone 15", "ios: 17.5", "signing: free", "charging: charging"], File.ReadAllLines(Path.Combine(renamed, "device.txt")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // Finding 6: devicectl may list an executable under /var where the app URL says /private/var, or
    // percent-encode a character the other leaves plain. Either would make the matcher see no process, and a
    // stop would then read as done.
    [Fact]
    public async Task DeviceAppPids_MatchAcrossThePrivatePrefixAndPercentEncoding()
    {
        string processes = JsonSerializer.Serialize(new
        {
            result = new
            {
                runningProcesses = new object[]
                {
                    new { executable = "file:///var/containers/Bundle/Application/0A0A0A0A-1111-4111-8111-111111111111/BnHost.app/BnHost", processIdentifier = 412 },
                    new { executable = "file:///private/var/containers/Bundle/Application/0C0C0C0C/Bn%20Host.app/Bn%20Host", processIdentifier = 600 },
                },
            },
        });

        JsonElement[] r = await RunAsync("ios-device",
            new Call("Get-AppPids", processes, ContainerHead),
            new Call("Get-AppPids", processes, "file:///var/containers/Bundle/Application/0C0C0C0C/Bn Host.app/"),
            new Call("ConvertTo-PlainPath", "file:///private/var/a%20b/"),
            new Call("ConvertTo-PlainPath", "/private/tmp/x"));

        Assert.Equal([412], Ints(r[0]));
        Assert.Equal([600], Ints(r[1]));
        Assert.Equal("/var/a b/", r[2].GetString());
        Assert.Equal("/tmp/x", r[3].GetString());
    }

    // Finding 6: Stop-App confirms the stop on both transports, and its device check has a positive control. A
    // boot whose marks just arrived is certainly running, so on a device the pid lookup must find it.
    [Fact]
    public async Task DeviceStopApp_ConfirmsTheSimulatorStop_AndABootNeedsThePidMatcherToSeeTheApp()
    {
        string side = Path.Combine(Path.GetTempPath(), "bn-device-boot-" + Guid.NewGuid().ToString("N"));
        const string Xcrun = """
            $global:X = New-Object System.Collections.Generic.List[string]
            function script:Invoke-Xcrun {
                param([string[]]$XcrunArgs, [int]$TimeoutSeconds = 30, [switch]$AllowFail)
                $global:X.Add(($XcrunArgs -join ' '))
                if ($XcrunArgs[1] -eq 'terminate' -and $global:TerminateHangs) { throw "xcrun $($XcrunArgs -join ' ') timed out after 15s" }
                if ($XcrunArgs[1] -eq 'spawn') {
                    $global:Lists++
                    if ($global:Lists -le $global:RunningFor) { return , @("PID`tStatus`tLabel", "412`t0`tUIKitApplication:io.blazornative.bnhost[1a2b][rb-legacy]") }
                    return , @("PID`tStatus`tLabel")
                }
                return , @()
            }
            'stubbed'
            """;
        static string StopCase(int runningFor, int grace, bool hangs = false) => string.Join("; ",
            $"$global:X.Clear(); $global:Lists = 0; $global:RunningFor = {runningFor}; $global:TerminateHangs = ${hangs.ToString().ToLowerInvariant()}",
            $"$err = $null; try {{ Stop-App simulator S1 io.blazornative.bnhost {grace} }} catch {{ $err = $_.Exception.Message }}",
            "[pscustomobject]@{ Calls = $global:X.ToArray(); Error = $err }");
        const string BootStubs = """
            $script:Bundle = 'io.blazornative.bnhost'; $script:Ctx = $null
            $global:Written = 0
            function script:Stop-App { }
            function script:Start-ConsoleCapture { [pscustomobject]@{ Process = $null; Buffer = $null; Transport = $script:Transport; Device = 'D1'; Bundle = 'io.blazornative.bnhost' } }
            function script:Wait-ConsoleCapture { , [string[]]@('BNPERF boot.start t=1', 'BNPERF boot.content t=2') }
            function script:Get-RunningAppPids { $global:Pids }
            function script:Write-RedactedLines { $global:Written++ }
            'stubbed'
            """;
        string BootCase(string transport, string pids) => string.Join("; ",
            $"$script:Transport = '{transport}'; $script:Device = 'D1'; $global:Pids = @({pids}); $global:Written = 0",
            $"$err = $null; try {{ Invoke-BootRun {Ps(side)} 0 }} catch {{ $err = $_.Exception.Message }}",
            "[pscustomobject]@{ Written = $global:Written; Error = $err }");

        // A capture whose process records its kill, so the order against Stop-App is seen.
        static string CaptureOrder(string transport) => string.Join("\n",
            "$global:Order = New-Object System.Collections.Generic.List[string]",
            "function script:Stop-App { $global:Order.Add('stop-app') }",
            "$proc = [pscustomobject]@{ HasExited = $false }",
            "$proc | Add-Member -MemberType ScriptMethod -Name Kill -Value { param($tree) $global:Order.Add('kill-capture') }",
            "$proc | Add-Member -MemberType ScriptMethod -Name WaitForExit -Value { param($ms) $true }",
            $"Stop-ConsoleCapture ([pscustomobject]@{{ Process = $proc; Buffer = $null; Transport = '{transport}'; Device = 'D1'; Bundle = 'io.blazornative.bnhost' }})",
            ",$global:Order.ToArray()");

        JsonElement[] r = await RunAsync("ios-device",
            new Call("Invoke-Command", Block(Xcrun)),
            new Call("Invoke-Command", Block(StopCase(runningFor: 1, grace: 5))),
            new Call("Invoke-Command", Block(StopCase(runningFor: 1000, grace: 1))),
            // 3-4, finding 18: a terminate that times out decides nothing; the job list afterwards does.
            new Call("Invoke-Command", Block(StopCase(runningFor: 0, grace: 5, hangs: true))),
            new Call("Invoke-Command", Block(StopCase(runningFor: 1000, grace: 1, hangs: true))),
            // 5-6: the order of the stop and the capture's kill, per transport. These replace Stop-App.
            new Call("Invoke-Command", Block(CaptureOrder("simulator"))),
            new Call("Invoke-Command", Block(CaptureOrder("device"))),
            new Call("Invoke-Command", Block(BootStubs)),
            new Call("Invoke-Command", Block(BootCase("device", ""))),
            new Call("Invoke-Command", Block(BootCase("device", "412"))),
            new Call("Invoke-Command", Block(BootCase("simulator", ""))));

        // The simulator stop: terminate, then the launchd job list until the app's job is gone.
        Assert.Equal(JsonValueKind.Null, r[1].GetProperty("Error").ValueKind);
        Assert.Equal(["simctl terminate S1 io.blazornative.bnhost", "simctl spawn S1 launchctl list", "simctl spawn S1 launchctl list"], Strings(r[1].GetProperty("Calls")));
        Assert.StartsWith("io.blazornative.bnhost still running after terminate: pids 412", r[2].GetProperty("Error").GetString());

        // Finding 18: the terminate timed out and the app is gone: stopped. Still running: the throw says both.
        Assert.Equal(JsonValueKind.Null, r[3].GetProperty("Error").ValueKind);
        Assert.Equal(["simctl terminate S1 io.blazornative.bnhost", "simctl spawn S1 launchctl list"], Strings(r[3].GetProperty("Calls")));
        string hung = r[4].GetProperty("Error").GetString()!;
        Assert.StartsWith("io.blazornative.bnhost still running after terminate: pids 412", hung);
        Assert.Contains("timed out after 15s", hung);
        // On the simulator the app is terminated while simctl's console is still attached, then the capture is
        // killed; on a device the capture goes first, as before.
        Assert.Equal(["stop-app", "kill-capture"], Strings(r[5]));
        Assert.Equal(["kill-capture", "stop-app"], Strings(r[6]));

        Assert.StartsWith("pid matcher found no process for a running app", r[8].GetProperty("Error").GetString());
        Assert.Equal(0, r[8].GetProperty("Written").GetInt32());
        Assert.Equal(JsonValueKind.Null, r[9].GetProperty("Error").ValueKind);
        Assert.Equal(1, r[9].GetProperty("Written").GetInt32());
        // The simulator has no device pid lookup to control.
        Assert.Equal(JsonValueKind.Null, r[10].GetProperty("Error").ValueKind);
        Assert.Equal(1, r[10].GetProperty("Written").GetInt32());
    }

    // Re-review: interleave retries a click block in place only on exit 3, so the collector gives 3 to a click
    // refusal or tap timeout alone, and 1 to every other failure, including a run log that already exists.
    [Fact]
    public async Task DeviceExitCode_IsThreeOnlyForARefusedOrTimedOutClickBlock()
    {
        JsonElement[] r = await RunAsync("ios-device",
            new Call("Get-CollectorExitCode", "click", "click capture: 11 dispatch.post marks for 10 clicks; rerun this block with -Run 4 -Force"),
            new Call("Get-CollectorExitCode", "click", "click capture: timed out after 120s waiting for 10 of each dispatch mark; seen 9 dispatch.post"),
            new Call("Get-CollectorExitCode", "click", "refusing to overwrite /x/head/click-4.log: the parser rejects duplicate run numbers."),
            new Call("Get-CollectorExitCode", "click", "the console capture ended with exit 1 before 10 of each dispatch mark"),
            new Call("Get-CollectorExitCode", "boot", "click capture: 11 dispatch.post marks for 10 clicks"),
            new Call("Get-CollectorExitCode", "click", ""),
            // A refusal whose app stop also failed, as Stop-ConsoleCapture joins them: the stop is a tool failure.
            new Call("Get-CollectorExitCode", "click", "click capture: 11 dispatch.post marks for 10 clicks; rerun this block with -Run 4 -Force\nand stopping the app afterwards failed: io.blazornative.bnhost still running after terminate: pids 412"),
            // The entrypoint's last words: the redacted line and the code it exits with.
            new Call("Invoke-Command", Block("$script:Device = 'DEV-123'; Get-CollectorFailure 'click' 'click capture: 11 dispatch.post marks on dev-123'")),
            new Call("Invoke-Command", Block("Get-CollectorFailure 'click' 'refusing to overwrite x on DEV-123'")));

        Assert.Equal([3, 3, 1, 1, 1, 1, 1], r[..7].Select(x => x.GetInt32()).ToArray());
        Assert.Equal("ios-device-collect: click capture: 11 dispatch.post marks on <device>", r[7].GetProperty("Text").GetString());
        Assert.Equal(3, r[7].GetProperty("Code").GetInt32());
        Assert.Equal("ios-device-collect: refusing to overwrite x on <device>", r[8].GetProperty("Text").GetString());
        Assert.Equal(1, r[8].GetProperty("Code").GetInt32());
    }

    // Finding 19: the simulator capture is one bounded `simctl launch` that prints "<bundle>: <pid>" and two
    // host files the collector tails, each stream's lines whole and an unterminated tail dropped.
    [Fact]
    public async Task SimulatorCapture_ParsesTheLaunchPid_AndTailsBothFilesAsWholeLines()
    {
        string dir = Path.Combine(Path.GetTempPath(), "bn-sim-tail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string outFile = Path.Combine(dir, "stdout.txt");
        string errFile = Path.Combine(dir, "stderr.txt");
        File.WriteAllText(outFile, "");
        File.WriteAllText(errFile, "");
        string tail = string.Join("\n",
            $"$b = New-FileConsoleBuffer {Ps(outFile)} {Ps(errFile)}",
            $"[System.IO.File]::AppendAllText({Ps(outFile)}, \"one`ntw\")",
            $"[System.IO.File]::AppendAllText({Ps(errFile)}, \"err`n\")",
            "Start-Sleep -Milliseconds 600",
            "$mid = $b.Snapshot()",
            $"[System.IO.File]::AppendAllText({Ps(outFile)}, \"o`nBNPERF dispatch.po\")",
            "Start-Sleep -Milliseconds 600",
            "$b.Stop()",
            "if (-not $b.WaitPumps(5000)) { throw 'the tails did not stop' }",
            "[pscustomobject]@{ Mid = $mid; Text = $b.Snapshot(); Lines = @(Get-ConsoleLines $b.Snapshot()) }");
        // Finding 20: simctl creates the files itself and may replace one already at the path. A tail waits for
        // a path with no file yet, reopens a path that names another file, and rereads a file cut shorter.
        string lateOut = Path.Combine(dir, "late-out.txt");
        string lateErr = Path.Combine(dir, "late-err.txt");
        string reopen = string.Join("\n",
            $"$b = New-FileConsoleBuffer {Ps(lateOut)} {Ps(lateErr)}",
            "Start-Sleep -Milliseconds 400",
            $"[System.IO.File]::WriteAllText({Ps(lateOut)}, \"late`n\")",
            $"[System.IO.File]::WriteAllText({Ps(lateErr)}, \"aaaa`n\")",
            "Start-Sleep -Milliseconds 600",
            $"Remove-Item -LiteralPath {Ps(lateOut)}",
            $"[System.IO.File]::WriteAllText({Ps(lateOut)}, \"fresh`n\")",
            $"$fs = [System.IO.File]::Open({Ps(lateErr)}, 'Open', 'Write', 'ReadWrite'); $fs.SetLength(0); $w = [System.IO.StreamWriter]::new($fs); $w.Write(\"b`n\"); $w.Dispose()",
            "Start-Sleep -Milliseconds 600",
            "$b.Stop()",
            "if (-not $b.WaitPumps(5000)) { throw 'the tails did not stop' }",
            "[pscustomobject]@{ Lines = @(Get-ConsoleLines $b.Snapshot()) }");
        try
        {
            JsonElement[] r = await RunAsync("ios-device",
                new Call("Get-SimctlLaunchPid", Arr("Launching...", "io.blazornative.bnhost: 4242"), "io.blazornative.bnhost"),
                new Call("Get-SimctlLaunchPid", Arr("io.blazornative.bnhost.v015: 77"), "io.blazornative.bnhost"),
                new Call("Get-SimctlLaunchPid", Arr("io.blazornative.bnhost: pending"), "io.blazornative.bnhost"),
                new Call("Invoke-Command", Block(tail)),
                new Call("Invoke-Command", Block(reopen)));

            Assert.Equal(4242, r[0].GetInt32());
            Assert.Equal(JsonValueKind.Null, r[1].ValueKind);
            Assert.Equal(JsonValueKind.Null, r[2].ValueKind);
            // While the app runs, what it wrote is read; the half line is not.
            string mid = r[3].GetProperty("Mid").GetString()!;
            Assert.Contains("one\n", mid);
            Assert.Contains("err\n", mid);
            Assert.DoesNotContain("tw", mid);
            Assert.Equal(["err", "one", "two"], Strings(r[3].GetProperty("Lines")).Order(StringComparer.Ordinal).ToArray());
            Assert.DoesNotContain("dispatch.po", r[3].GetProperty("Text").GetString());
            // Finding 20: the file that appeared late, its replacement and the truncated file's new text are read.
            Assert.Equal(["aaaa", "b", "fresh", "late"], Strings(r[4].GetProperty("Lines")).Order(StringComparer.Ordinal).ToArray());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // Finding 19: a tool call that times out says which simctl, devicectl, app and CoreSimulator processes
    // were alive, bounded, so the next hang on CI explains itself. Other failures are left as they are. Each
    // kept line is cut to pid, ppid, stat, elapsed time and a name from a fixed list, or <other>: a command's
    // path and arguments can name the host account's home, spaces and all, and another simulator's UDID, which
    // redaction does not know. Round 4: a home with a space once printed its first word.
    [Fact]
    public async Task XcrunTimeout_AppendsAFilteredProcessSnapshot()
    {
        string[] ps = ["  PID  PPID STAT ELAPSED COMMAND", "    1     0 Ss   01:00 /sbin/launchd",
            "   42     1 S    00:10 xcrun simctl spawn S1 launchctl list",
            "   43     1 S    00:10 /Users/alice/Library/Developer/CoreSimulator/Devices/9F1E2D3C-4B5A-4C6D-8E7F-0A1B2C3D4E5F/data/Containers/Bundle/Application/7A7A/BnHost.app/BnHost -NSDocumentRevisionsDebugMode YES",
            "   44     1 Ss   01:02:03 /Library/Developer/PrivateFrameworks/CoreSimulator.framework/Versions/A/XPCServices/com.apple.CoreSimulator.CoreSimulatorService.xpc/Contents/MacOS/com.apple.CoreSimulator.CoreSimulatorService",
            "   45     1 S    00:09 /Users/alice smith/Library/Developer/CoreSimulator/Devices/9F1E2D3C-4B5A-4C6D-8E7F-0A1B2C3D4E5F/data/Containers/Bundle/Application/7A7A/BnHost.app/BnHost",
            "   46     1 S    00:08 /Users/alice smith/bin/watcher simctl"];
        string stub = string.Join("\n",
            "function script:Invoke-BoundedProcess {",
            "  param([string]$File, [string[]]$ArgumentList, [int]$TimeoutSeconds = 30, [hashtable]$EnvVars = @{})",
            "  if ($File -eq 'ps') { if ($global:PsFails) { throw 'ps: not found' }; return [pscustomobject]@{ ExitCode = 0; Stdout = ($global:Ps -join \"`n\"); Stderr = '' } }",
            "  if ($global:XcrunFails) { throw $global:XcrunFails }",
            "  return [pscustomobject]@{ ExitCode = 0; Stdout = 'ok'; Stderr = '' }",
            "}",
            "'stubbed'");
        string Case(string fail, bool psFails, bool noSnapshot = false) =>
            $"$global:XcrunFails = '{fail}'; $global:PsFails = ${psFails.ToString().ToLowerInvariant()}; try {{ Invoke-Xcrun @('simctl', 'spawn', 'S1', 'launchctl', 'list') 30 -NoSnapshot:${noSnapshot.ToString().ToLowerInvariant()}; 'no error' }} catch {{ $_.Exception.Message }}";
        JsonElement[] r = await RunAsync("ios-device",
            new Call("Select-ToolProcessLines", (object)ps),
            new Call("Invoke-Command", Block("(Select-ToolProcessLines @(1..50 | ForEach-Object { \"$_ 1 S 00:01 simctl list\" })).Count")),
            new Call("Invoke-Command", Block("$global:Ps = @('" + string.Join("', '", ps) + "')")),
            new Call("Invoke-Command", Block(stub)),
            new Call("Invoke-Command", Block(Case("xcrun simctl spawn S1 launchctl list timed out after 30s", psFails: false))),
            new Call("Invoke-Command", Block(Case("xcrun simctl spawn S1 launchctl list timed out after 30s", psFails: true))),
            new Call("Invoke-Command", Block(Case("cannot start xcrun", psFails: false))),
            new Call("Invoke-Command", Block(Case("xcrun simctl spawn S1 launchctl list timed out after 30s", psFails: false, noSnapshot: true))));

        string[] picked = Strings(r[0]);
        Assert.Equal(["42 1 S 00:10 xcrun", "43 1 S 00:10 BnHost", "44 1 Ss 01:02:03 com.apple.CoreSimulator.CoreSimulatorService",
            "45 1 S 00:09 BnHost", "46 1 S 00:08 <other>"], picked);
        string all = string.Join("\n", picked);
        Assert.DoesNotContain("alice", all);
        Assert.DoesNotContain("smith", all);
        Assert.DoesNotContain("watcher", all);
        Assert.DoesNotContain("9F1E2D3C", all);
        Assert.Equal(40, r[1].GetInt32());
        Assert.Equal("xcrun simctl spawn S1 launchctl list timed out after 30s\nprocesses at the timeout:\n" + all, r[4].GetString());
        Assert.Equal("xcrun simctl spawn S1 launchctl list timed out after 30s\nprocesses at the timeout: unavailable: ps: not found", r[5].GetString());
        Assert.Equal("cannot start xcrun", r[6].GetString());
        // Round 5: -NoSnapshot leaves a timeout's message as it is, with no ps call behind it.
        Assert.Equal("xcrun simctl spawn S1 launchctl list timed out after 30s", r[7].GetString());
    }

    // Re-review round 3: the simulator capture's wiring through a fake xcrun, a pwsh script BN_PERF_XCRUN puts
    // in xcrun's place, so it runs on every OS. The launch gets the SIMCTL_CHILD_ environment, a null level
    // removed even when the collector's own environment sets it; the app's output reaches the capture through
    // the --stdout file, which the fake deletes and creates anew; the pid is kept; the stop reads the tails to
    // their end and removes the temp folder; a launch that prints no pid throws and leaves no folder. The pure
    // end-of-app decision reads the launchd pids.
    // Round 6: pwsh -File splits an argument that starts with a dash at its first colon, so a fake reading
    // $args saw --stdout=C on Windows, whose temp path has a drive colon, and the app's line never reached the
    // capture. The fake reads its arguments from the command line, and on other OSes the capture's temp folder
    // gets a colon of its own, so the trap is exercised everywhere. Real xcrun is not pwsh.
    // Round 8, finding 23: the capture's folder is a dot-folder of the run's -Out folder, never under
    // GetTempPath(), where on macOS simctl created neither file and every capture read nothing. The fact's -Out
    // folder sits under the test's own output folder, outside the temp folder, and holds the colon. A launch
    // that leaves both files missing fails the start with a message naming the folder, and stops the app.
    [Fact]
    public async Task SimulatorStart_PassesTheEnvironment_KeepsThePid_AndCleansUp()
    {
        string outRoot = Path.Combine(BnRepo.TestBinaryDirectory(), "bn-sim-out-" + Guid.NewGuid().ToString("N"));
        // A colon in the capture's own path, as a Windows drive letter gives it.
        string root = OperatingSystem.IsWindows() ? outRoot : Path.Combine(outRoot, "out:colon");
        string body = """
            $dir = Join-Path ([System.IO.Path]::GetTempPath()) ('bn-fake-simctl-' + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $dir | Out-Null
            $log = Join-Path $dir 'calls.txt'; $logLit = $log.Replace("'", "''")
            $fake = Join-Path $dir 'xcrun.ps1'
            Set-Content -LiteralPath $fake -Encoding utf8 -Value @(
                '# pwsh -File splits an argument that starts with a dash at its first colon, so $args would hold',
                '# --stdout=C for a Windows path, and the path after the colon as one more argument. Read them as given.',
                '$cl = [Environment]::GetCommandLineArgs()',
                '$k = [Array]::IndexOf($cl, ''-File'')',
                'if ($k -lt 0) { throw ''the fake xcrun must be started with -File'' }',
                '$a = @($cl | Select-Object -Skip ($k + 2))',
                "Add-Content -LiteralPath '$logLit' -Encoding utf8 -Value (`$a -join ' ')",
                'if (($a -join '' '') -like ''* launch *'') {',
                "  @(Get-ChildItem env: | Where-Object { `$_.Name -like 'SIMCTL_CHILD_*' } | Sort-Object Name | ForEach-Object { `"`$(`$_.Name)=`$(`$_.Value)`" }) | Add-Content -LiteralPath '$logLit' -Encoding utf8",
                '  foreach ($x in $a) { if ($x -like ''--stdout=*'' -and -not $env:FAKE_NOFILE) { $f = $x.Substring(9); Remove-Item -LiteralPath $f -ErrorAction SilentlyContinue; [System.IO.File]::WriteAllText($f, "hello from the app`n") } }',
                '  if ($env:FAKE_NOPID) { ''launch said nothing useful'' } else { "$($a[-1]): 1" }',
                '}',
                'exit 0')
            $root = '__ROOT__'
            New-Item -ItemType Directory -Path $root | Out-Null
            try {
                # No temp-folder check here: -Out is under the test's output folder, which is under /tmp when the checkout is.
                $env:BN_PERF_XCRUN = ConvertTo-Json -Compress -InputObject @('pwsh', '-NoProfile', '-File', $fake)
                $env:SIMCTL_CHILD_BN_LOG_LEVEL = 'Verbose'
                $cap = Start-ConsoleCapture simulator S1 io.blazornative.bnhost (Get-DeviceLaunchEnv $false) $root
                $lines = [string[]]@()
                for ($i = 0; $i -lt 30 -and $lines.Count -eq 0; $i++) { Start-Sleep -Milliseconds 100; $lines = Read-ConsoleCapture $cap }
                $capDir = $cap.Dir
                Stop-ConsoleCapture $cap
                $ended = $cap.Buffer.WaitPumps(0)
                $env:FAKE_NOPID = '1'
                $err = ''
                try { Start-SimulatorCapture S1 io.blazornative.bnhost (Get-DeviceLaunchEnv $true) $root | Out-Null } catch { $err = $_.Exception.Message }
                $env:FAKE_NOPID = $null
                $noRoot = ''
                try { Start-SimulatorCapture S1 io.blazornative.bnhost (Get-DeviceLaunchEnv $true) '' | Out-Null } catch { $noRoot = $_.Exception.Message }
                # Round 8: a launch that prints its pid but leaves both files missing, under a 1 s Files bound.
                $calls = @(Get-Content -LiteralPath $log -Encoding utf8).Count
                $env:FAKE_NOFILE = '1'
                $global:R8Bounds = Get-TransportBounds simulator
                $global:R8Bounds.Files = 1
                function script:Get-TransportBounds { param([string]$Transport) $global:R8Bounds }
                $missing = ''
                try { Start-ConsoleCapture simulator S1 io.blazornative.bnhost (Get-DeviceLaunchEnv $true) $root | Out-Null } catch { $missing = $_.Exception.Message }
                $left = @(Get-ChildItem -LiteralPath $root -Force -Directory -Filter '.bn-sim-console-*').Count
                [pscustomobject]@{
                    Log = @(Get-Content -LiteralPath $log -Encoding utf8); Lines = $lines; AppPid = $cap.AppPid; DirGone = -not (Test-Path -LiteralPath $capDir); Ended = $ended; Error = $err; Leftover = $left; ColonPath = $capDir.Contains(':')
                    Parent = [System.IO.Path]::GetDirectoryName($capDir); Leaf = [System.IO.Path]::GetFileName($capDir); Root = $root
                    NoRoot = $noRoot; Missing = $missing; MissingCalls = @(Get-Content -LiteralPath $log -Encoding utf8 | Select-Object -Skip $calls) }
            }
            finally { $env:BN_PERF_XCRUN = $null; $env:FAKE_NOPID = $null; $env:FAKE_NOFILE = $null; $env:SIMCTL_CHILD_BN_LOG_LEVEL = $null; Remove-Item -LiteralPath $dir -Recurse -Force }
            """.Replace("__ROOT__", root.Replace("'", "''", StringComparison.Ordinal), StringComparison.Ordinal);
        JsonElement[] r;
        try
        {
            r = await RunAsync("ios-device",
            new Call("Invoke-Command", Block(body)),
            new Call("Get-SimulatorAppState", 7, new[] { "9", "7" }, false),
            new Call("Get-SimulatorAppState", 7, new[] { "9" }, true),
            new Call("Get-SimulatorAppState", 7, Array.Empty<string>(), false));
        }
        finally { if (Directory.Exists(outRoot)) Directory.Delete(outRoot, true); }

        // Round 8, finding 23: the capture's folder is a dot-folder of the run's -Out folder, not the temp folder.
        // Round 12: the parent check below is the whole check; a capture made under GetTempPath() fails it wherever the checkout is.
        Assert.Equal(r[0].GetProperty("Root").GetString(), r[0].GetProperty("Parent").GetString());
        Assert.Matches("^\\.bn-sim-console-[0-9a-f]{32}$", r[0].GetProperty("Leaf").GetString());
        Assert.Equal("the simulator capture needs the run's -Out folder for its files", r[0].GetProperty("NoRoot").GetString());

        string[] log = Strings(r[0].GetProperty("Log"));
        // Round 9, finding 24: the launch is the first call; round 7's log config step is gone, since the shell
        // writes its marks to fd 2 and needs nothing enabled on the simulator.
        Assert.StartsWith("simctl launch --terminate-running-process --stdout=", log[0]);
        Assert.EndsWith(" S1 io.blazornative.bnhost", log[0]);
        Assert.Equal(["SIMCTL_CHILD_BN_LAUNCH_COMPONENT=PerfProbe", "SIMCTL_CHILD_OS_ACTIVITY_DT_MODE=YES"], log[1..3]);
        Assert.StartsWith("simctl terminate S1 io.blazornative.bnhost", log[3]);
        Assert.Contains("SIMCTL_CHILD_BN_LOG_LEVEL=Verbose", log[^4..]);
        Assert.True(r[0].GetProperty("ColonPath").GetBoolean(), "the capture's path must hold a colon, so the fake's argument reading is exercised");
        Assert.Equal(["hello from the app"], Strings(r[0].GetProperty("Lines")));
        Assert.Equal(1, r[0].GetProperty("AppPid").GetInt32());
        Assert.True(r[0].GetProperty("Ended").GetBoolean(), "the stop must read the tails to their end and stop them");
        Assert.True(r[0].GetProperty("DirGone").GetBoolean());
        Assert.StartsWith("simctl launch printed no pid for io.blazornative.bnhost", r[0].GetProperty("Error").GetString());
        // Round 8: both files missing a second after a launch that printed its pid fails the start, naming the
        // folder; the app is stopped, and the folder removed, which Leftover below counts too. Round 9, M1: the
        // folder is named by its leaf alone, so no host path reaches the message.
        Assert.Matches("^simctl wrote no --stdout/--stderr file under \\.bn-sim-console-[0-9a-f]{32} in the run's -Out folder within 1 s of a launch that printed pid 1: "
            + "the simulated app could not create them there, so the capture would read nothing$", r[0].GetProperty("Missing").GetString());
        string[] missingCalls = Strings(r[0].GetProperty("MissingCalls"));
        Assert.StartsWith("simctl launch ", missingCalls[0], StringComparison.Ordinal);
        Assert.Contains(missingCalls, c => c.StartsWith("simctl terminate S1 io.blazornative.bnhost", StringComparison.Ordinal));
        Assert.Equal(0, r[0].GetProperty("Leftover").GetInt32());

        Assert.Equal("running", r[1].GetString());
        Assert.Equal("ended", r[2].GetString());
        Assert.Equal("starting", r[3].GetString());
    }

    // Round 4: the simulator wait's end-of-app wiring. A pid seen running and then gone stops the tails and
    // throws "the app, pid N, exited"; before the pid is first seen an empty job list does not end the wait;
    // a launchctl poll that fails is unknown, so it neither fails the wait nor ends it; and each poll is
    // bounded by what is left of the wait rather than a fixed 30 s, a bound the real poll hands to xcrun.
    [Fact]
    public async Task SimulatorWait_EndsOnASeenPidLeaving_AndReadsAFailedPollAsUnknown()
    {
        const string Stubs = """
            function script:Get-RunningAppPids {
                param([string]$Transport, [string]$Device, [string]$Bundle, [int]$TimeoutSeconds = 30, [switch]$NoSnapshot)
                $global:PollTimeouts.Add($TimeoutSeconds)
                $global:PollSnapshots.Add(-not $NoSnapshot)
                $global:Polls++
                $step = $(if ($global:Polls -le $global:Steps.Count) { $global:Steps[$global:Polls - 1] } else { $global:Steps[-1] })
                if ($step -eq 'fail') { throw 'xcrun simctl spawn S1 launchctl list timed out after 1s' }
                if ($step -eq 'run') { 7 }
            }
            'stubbed'
            """;
        static string WaitCase(string steps, int seconds) => string.Join("\n",
            "$global:Steps = @(" + steps + "); $global:Polls = 0; $global:Stops = 0",
            "$global:PollTimeouts = New-Object System.Collections.Generic.List[int]; $global:PollSnapshots = New-Object System.Collections.Generic.List[bool]",
            "$buf = [pscustomobject]@{ }",
            "$buf | Add-Member -MemberType ScriptMethod -Name Stop -Value { $global:Stops++ }",
            "$buf | Add-Member -MemberType ScriptMethod -Name WaitPumps -Value { param($ms) $true }",
            "$buf | Add-Member -MemberType ScriptMethod -Name Snapshot -Value { \"app said hi`n\" }",
            "$cap = [pscustomobject]@{ Process = $null; Buffer = $buf; Transport = 'simulator'; Device = 'S1'; Bundle = 'io.blazornative.bnhost'; AppPid = 7; AppSeen = $false }",
            $"$err = $null; try {{ Wait-ConsoleCapture $cap {{ param($l) $false }} 'the marks' {seconds} | Out-Null }} catch {{ $err = $_.Exception.Message }}",
            "[pscustomobject]@{ Error = $err; Stops = $global:Stops; Polls = $global:Polls; Seen = $cap.AppSeen; Timeouts = $global:PollTimeouts.ToArray(); Snapshots = $global:PollSnapshots.ToArray() }");

        // The real launchctl poll passes its bound to xcrun; the stubs below then replace the poll.
        const string RealPoll = """
            function script:Invoke-Xcrun {
                param([string[]]$XcrunArgs, [int]$TimeoutSeconds = 30, [switch]$AllowFail, [switch]$NoSnapshot)
                $global:PollBound = $TimeoutSeconds
                $global:PollNoSnapshot = [bool]$NoSnapshot
                , @("PID`tStatus`tLabel", "412`t0`tUIKitApplication:io.blazornative.bnhost[1a2b][rb-legacy]")
            }
            $pids = @(Get-RunningAppPids simulator S1 io.blazornative.bnhost 3 -NoSnapshot)
            $passed = $global:PollNoSnapshot
            [void]@(Get-RunningAppPids simulator S1 io.blazornative.bnhost 3)
            [pscustomobject]@{ Pids = $pids; Bound = $global:PollBound; NoSnapshot = $passed; Default = $global:PollNoSnapshot }
            """;
        JsonElement[] r = await RunAsync("ios-device",
            new Call("Invoke-Command", Block(RealPoll)),
            new Call("Invoke-Command", Block(Stubs)),
            new Call("Invoke-Command", Block(WaitCase("'run', 'gone'", 20))),
            new Call("Invoke-Command", Block(WaitCase("'gone'", 2))),
            new Call("Invoke-Command", Block(WaitCase("'run', 'fail', 'fail', 'gone'", 20))),
            new Call("Invoke-Command", Block(WaitCase("'run', 'fail'", 2))),
            new Call("Invoke-Command", Block("Get-SimulatorAppState 7 @(7) $false $true")),
            new Call("Invoke-Command", Block("Get-SimulatorAppState 7 @() $true $true")),
            // Round 6: a long wait's poll is capped at the simulator's 90 s Query bound.
            new Call("Invoke-Command", Block(WaitCase("'run', 'gone'", 200))));

        // Seen running, then gone: the tails are stopped and the wait fails as an exit, with the console's lines.
        Assert.Equal("the app, pid 7, exited before the marks\napp said hi", r[2].GetProperty("Error").GetString());
        Assert.Equal(1, r[2].GetProperty("Stops").GetInt32());
        Assert.Equal(2, r[2].GetProperty("Polls").GetInt32());
        // Never seen: an empty job list is "starting", so the wait runs to its own timeout.
        Assert.Equal("timed out after 2s waiting for the marks", r[3].GetProperty("Error").GetString());
        Assert.Equal(0, r[3].GetProperty("Stops").GetInt32());
        Assert.False(r[3].GetProperty("Seen").GetBoolean());
        Assert.True(r[3].GetProperty("Polls").GetInt32() >= 2, "the wait must keep polling while the app is starting");
        // Failed polls in between change nothing: the app was seen, and its later absence still ends the wait.
        Assert.Equal("the app, pid 7, exited before the marks\napp said hi", r[4].GetProperty("Error").GetString());
        Assert.Equal(4, r[4].GetProperty("Polls").GetInt32());
        // Only failed polls after the app was seen: no poll error escapes and the app is not called ended.
        Assert.Equal("timed out after 2s waiting for the marks", r[5].GetProperty("Error").GetString());
        Assert.Equal(0, r[5].GetProperty("Stops").GetInt32());
        Assert.True(r[5].GetProperty("Seen").GetBoolean());
        // Each poll's bound is the wait's remaining seconds, not 30.
        Assert.Equal(2, r[3].GetProperty("Timeouts").EnumerateArray().Max(t => t.GetInt32()));
        Assert.Equal(20, r[2].GetProperty("Timeouts").EnumerateArray().Max(t => t.GetInt32()));
        // The poll is bounded by what it is given, not a fixed 30 s.
        Assert.Equal(3, r[0].GetProperty("Bound").GetInt32());
        Assert.Equal([412], r[0].GetProperty("Pids").EnumerateArray().Select(p => p.GetInt32()).ToArray());
        // Round 5: the wait's poll asks for no process snapshot, whose own 10 s would carry a timed-out poll
        // past the deadline, and the real poll hands that on to xcrun; other callers keep the snapshot.
        Assert.Equal(2, r[2].GetProperty("Snapshots").GetArrayLength());
        Assert.All(r[2].GetProperty("Snapshots").EnumerateArray(), s => Assert.False(s.GetBoolean(), "the wait's poll must pass -NoSnapshot"));
        Assert.All(r[4].GetProperty("Snapshots").EnumerateArray(), s => Assert.False(s.GetBoolean(), "the wait's poll must pass -NoSnapshot"));
        Assert.True(r[0].GetProperty("NoSnapshot").GetBoolean(), "Get-RunningAppPids must hand -NoSnapshot to xcrun");
        Assert.False(r[0].GetProperty("Default").GetBoolean());
        // The pure decision: a failed poll is unknown whatever the pids and the seen flag say.
        Assert.Equal("unknown", r[6].GetString());
        Assert.Equal("unknown", r[7].GetString());
        // Round 6, finding 21: in a 200 s wait each poll may take up to 90 s, not 30, since a launchctl call took
        // 14 s while a Verbose app flooded the log.
        Assert.Equal(90, r[8].GetProperty("Timeouts").EnumerateArray().Max(t => t.GetInt32()));
    }

    // Round 6, finding 21: simctl answers slowly while a Verbose app floods the log. CI run 47674339222 measured
    // launchctl list at 14 s and terminate at 26 s, so every simulator call is bounded at 90 s and every wait
    // that polls through one at 180 s, two whole polls. A device keeps its bounds. Each call site is checked
    // through the real function with xcrun or the capture stubbed, so a site that keeps its old literal reds.
    [Fact]
    public async Task SimulatorBounds_OutlastTheMeasuredSlowSimctl_AndTheDeviceKeepsItsOwn()
    {
        // Records each xcrun call as "<tool> <verb> <bound>": a launch prints a pid, a device list throws.
        const string Xcrun = """
            $global:Xc = New-Object System.Collections.Generic.List[string]
            function script:Invoke-Xcrun {
                param([string[]]$XcrunArgs, [int]$TimeoutSeconds = -1, [switch]$AllowFail, [hashtable]$EnvVars = @{}, [switch]$NoSnapshot)
                $global:Xc.Add("$($XcrunArgs[0]) $($XcrunArgs[1]) $TimeoutSeconds")
                if ($XcrunArgs[1] -eq 'launch') { return , @("$($XcrunArgs[-1]): 5") }
                if ($XcrunArgs[1] -eq 'list') { throw 'no device list here' }
                , @()
            }
            $global:Xc.Clear()
            $root = Join-Path ([System.IO.Path]::GetTempPath()) ('bn-sim-root-' + [guid]::NewGuid().ToString('N'))
            $cap = Start-SimulatorCapture S1 io.blazornative.bnhost (Get-DeviceLaunchEnv $true) $root
            Stop-ConsoleCapture $cap
            Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
            try { Get-TargetIdentity simulator S1 | Out-Null } catch { }
            [void]@(Get-RunningAppPids simulator S1 io.blazornative.bnhost)
            ,$global:Xc.ToArray()
            """;
        // Stop-App's grace, read by its own poll: the stub runs in Stop-App's call, so $GraceSeconds is the
        // value Stop-App bound when its caller passed none, as Stop-ConsoleCapture and interleave do.
        const string Grace = """
            function script:Get-RunningAppPids { $global:Grace = $GraceSeconds }
            Stop-App simulator S1 io.blazornative.bnhost
            $sim = $global:Grace
            Stop-App device D1 io.blazornative.bnhost
            ,@($sim, $global:Grace)
            """;
        // The boot, click and q1 Verbose waits with the capture stubbed, recording the seconds each wait gets.
        static string Waits(string transport) => string.Join("\n",
            $"$script:Transport = '{transport}'; $script:Device = 'D1'; $script:Bundle = 'io.blazornative.bnhost'; $script:Clicks = 10; $script:Q1Clicks = 0; $script:Ctx = $null",
            "$global:Waits = New-Object System.Collections.Generic.List[int]",
            "function script:Stop-App { }",
            "function script:Stop-ConsoleCapture { }",
            "function script:Start-ConsoleCapture { [pscustomobject]@{ Process = $null; Buffer = $null; Transport = $script:Transport; Device = 'D1'; Bundle = 'io.blazornative.bnhost' } }",
            "function script:Wait-ConsoleCapture { param($Cap, $Test, $What, $Seconds) $global:Waits.Add($Seconds); , [string[]]@() }",
            "function script:Wait-ConsoleQuiet { $true }",
            "function script:Read-ConsoleCapture { , [string[]]@() }",
            "function script:Complete-ClickCapture { , [string[]]@() }",
            "function script:Assert-AppPidsFound { }",
            "function script:Get-RunningAppPids { 412 }",
            "function script:Write-RedactedLines { }",
            "$side = Join-Path ([System.IO.Path]::GetTempPath()) ('bn-bounds-' + [guid]::NewGuid().ToString('N'))",
            "Invoke-BootRun $side 0",
            "Invoke-ClickRun $side 0",
            "$old = [Console]::Error; [Console]::SetError([System.IO.TextWriter]::Null)",
            "try { try { Invoke-Q1 $side 'head' } catch { } } finally { [Console]::SetError($old) }",
            ",$global:Waits.ToArray()");

        JsonElement[] r = await RunAsync("ios-device",
            new Call("Get-TransportBounds", "simulator"),
            new Call("Get-TransportBounds", "device"),
            new Call("Invoke-Command", Block(Xcrun)),
            // Before the waits, which replace Stop-App.
            new Call("Invoke-Command", Block(Grace)),
            new Call("Invoke-Command", Block(Waits("simulator"))),
            new Call("Invoke-Command", Block(Waits("device"))));

        // The table: 90 s calls and 180 s waits on the simulator, the earlier values on a device.
        int Bound(int i, string name) => r[i].GetProperty(name).GetInt32();
        Assert.Equal([90, 90, 90, 180, 180, 180],
            new[] { "Launch", "Terminate", "Query", "StopGrace", "MarkWait", "ClickWait" }.Select(n => Bound(0, n)).ToArray());
        Assert.Equal([30, 60, 10, 60, 120],
            new[] { "Terminate", "Query", "StopGrace", "MarkWait", "ClickWait" }.Select(n => Bound(1, n)).ToArray());
        Assert.Equal(JsonValueKind.Null, r[1].GetProperty("Launch").ValueKind);
        // The simulator's calls: the launch, the stop's terminate and job list, the device list, a default job list.
        Assert.Equal(["simctl launch 90", "simctl terminate 90", "simctl spawn 90", "simctl list 90", "simctl spawn 90"], Strings(r[2]));
        // The waits: boot, click (10 clicks, so the floor decides), then q1's Verbose launch.
        Assert.Equal([180, 180, 180], Ints(r[4]));
        Assert.Equal([60, 120, 60], Ints(r[5]));
        // Stop-App's default grace per transport.
        Assert.Equal([180, 10], Ints(r[3]));
    }

    // Finding 20: the q1 violations reach stderr as plain lines, not as ErrorRecords that bury the message. Each
    // is redacted and on one line, at most 20, then a count of the rest.
    [Fact]
    public async Task Q1Violations_PrintOneRedactedLineEach()
    {
        // Round 5: the call site. Invoke-Q1 with the transport stubbed and stderr captured: a mark at the default
        // level and a timed-out Verbose wait each reach stderr as their own redacted line before the throw.
        const string Q1Run = """
            $script:Transport = 'device'; $script:Device = 'DEV-123'; $script:Bundle = 'io.blazornative.bnhost'; $script:Q1Clicks = 0; $script:Ctx = $null
            function script:Stop-App { }
            function script:Start-ConsoleCapture { [pscustomobject]@{ Process = $null; Buffer = $null; Transport = 'device'; Device = 'DEV-123'; Bundle = 'io.blazornative.bnhost' } }
            function script:Wait-ConsoleQuiet { $true }
            function script:Get-RunningAppPids { 412 }
            function script:Read-ConsoleCapture { , [string[]]@('BnHost[412:9a3] [io.blazornative:Perf] BNPERF boot.start seq=1 t=5 on dev-123') }
            function script:Wait-ConsoleCapture { throw "timed out after 60s waiting for boot.content on dev-123`nlast line" }
            function script:Write-RedactedLines { }
            function script:Stop-ConsoleCapture { }
            $old = [Console]::Error
            $sw = New-Object System.IO.StringWriter
            [Console]::SetError($sw)
            try { try { Invoke-Q1 'OUT' 'head'; $err = 'no error' } catch { $err = $_.Exception.Message } }
            finally { [Console]::SetError($old) }
            [pscustomobject]@{ Stderr = @($sw.ToString() -split '\r?\n' | Where-Object { $_ -ne '' }); Error = $err }
            """;
        JsonElement[] r = await RunAsync("ios-device",
            new Call("Invoke-Command", Block("$script:Device = 'DEV-123'; $script:Ctx = $null; ,(Get-Q1ViolationLines @(\"timed out after 60s waiting for boot.start on dev-123`nlast console line\", 'no BNPERF boot.start at Verbose'))")),
            new Call("Invoke-Command", Block("(Get-Q1ViolationLines @(1..23 | ForEach-Object { \"violation $_\" }))")),
            new Call("Invoke-Command", Block(Q1Run)));

        Assert.Equal(["ios-device-collect: q1: timed out after 60s waiting for boot.start on <device> | last console line",
            "ios-device-collect: q1: no BNPERF boot.start at Verbose"], Strings(r[0]));
        string[] many = Strings(r[1]);
        Assert.Equal(21, many.Length);
        Assert.Equal("ios-device-collect: q1: violation 20", many[19]);
        Assert.Equal("ios-device-collect: q1: 3 more violation(s) not shown", many[20]);
        // The call site: each violation of a real Invoke-Q1 run reaches stderr as its own line.
        Assert.Equal(["ios-device-collect: q1: BNPERF line at the default level: BnHost[412:9a3] [io.blazornative:Perf] BNPERF boot.start seq=1 t=5 on <device>",
            "ios-device-collect: q1: timed out after 60s waiting for boot.content on <device> | last line",
            "ios-device-collect: q1: no BNPERF boot.content at Verbose",
            "ios-device-collect: q1: no BNPERF frame.recv at Verbose",
            "ios-device-collect: q1: no BNPERF frame.applied at Verbose"], Strings(r[2].GetProperty("Stderr")));
        Assert.Equal("q1 failed with 5 violation(s)", r[2].GetProperty("Error").GetString());
    }

    // Round 9, finding 24: under OS_ACTIVITY_DT_MODE the shell writes its marks straight to fd 2, so a q1 whose
    // Verbose launch shows no BNPERF mark at all names the likely cause among its violations. When .NET's Debug or
    // Verbose lines arrived, the level and the console work, and the app predates the fd-2 mark write; when they
    // did not, the launch environment did not reach the app. Each cause is worded for its transport.
    [Fact]
    public async Task Q1NoMarks_NamesTheLikelyCauseForTheFd2Route()
    {
        const string Why = "no BNPERF mark arrived at all at Verbose. Under OS_ACTIVITY_DT_MODE the shell writes each mark straight to fd 2, which the console carries. ";
        static string Build(string then) => Why + "The app's .NET Debug or Verbose lines did arrive, so the level and the console work: the likely cause is an app built before the shell wrote its marks to fd 2. "
            + $"Rebuild the side, HEAD from phase 19.7 on and v015 from perf/v0.15.0-marks with its third 19.7 commit, {then}.";
        static string Env(string how) => Why + "No .NET Debug or Verbose line arrived either, so the likely cause is the launch environment: "
            + $"OS_ACTIVITY_DT_MODE=YES and BN_LOG_LEVEL=Verbose did not reach the app through {how}.";
        string deviceBuild = Build("with scripts/ios-device/build.sh, then run q1 again");
        string simulatorBuild = Build("and run the dry run again");
        string deviceEnv = Env("devicectl's --environment-variables");
        string simulatorEnv = Env("the SIMCTL_CHILD_ variables of simctl launch");
        const string Mark = "BNPERF boot.start seq=1 t=5";
        const string UiKit = "BnHost[412:9a3] [com.apple.UIKit:Default] a launch line";
        // Invoke-Q1 with the transport stubbed: the console holds one UIKit line, so the default launch's controls
        // pass, and the Verbose wait times out.
        static string Q1Run(string transport) => $$"""
            $script:Transport = '{{transport}}'; $script:Device = 'DEV-123'; $script:Bundle = 'io.blazornative.bnhost'; $script:Q1Clicks = 0; $script:Ctx = $null
            function script:Stop-App { }
            function script:Start-ConsoleCapture { [pscustomobject]@{ Process = $null; Buffer = $null; Transport = '{{transport}}'; Device = 'DEV-123'; Bundle = 'io.blazornative.bnhost' } }
            function script:Wait-ConsoleQuiet { $true }
            function script:Get-RunningAppPids { 412 }
            function script:Read-ConsoleCapture { , [string[]]@('{{UiKit}}') }
            function script:Wait-ConsoleCapture { throw 'timed out after 180s waiting for boot marks' }
            function script:Write-RedactedLines { }
            function script:Stop-ConsoleCapture { }
            $old = [Console]::Error
            $sw = New-Object System.IO.StringWriter
            [Console]::SetError($sw)
            try { try { Invoke-Q1 'OUT' 'head'; $err = 'no error' } catch { $err = $_.Exception.Message } }
            finally { [Console]::SetError($old) }
            [pscustomobject]@{ Stderr = @($sw.ToString() -split '\r?\n' | Where-Object { $_ -ne '' }); Error = $err }
            """;
        JsonElement[] r = await RunAsync("ios-device",
            new Call("Get-NoMarksHint", "device", Arr(UiKit, "[BN|V|Renderer] patch applied")),
            new Call("Get-NoMarksHint", "simulator", Arr("[BN|D|Renderer] diff ready")),
            new Call("Get-NoMarksHint", "device", Arr()),
            new Call("Get-NoMarksHint", "simulator", Arr(UiKit, "[BN|W|Renderer] a warning", "[BN|I|BnRuntime] mounted")),
            new Call("Get-NoMarksHint", "simulator", Arr(Mark)),
            new Call("Get-NoMarksHint", "device", Arr(Mark)),
            new Call("Invoke-Command", Block(Q1Run("device"))),
            new Call("Invoke-Command", Block(Q1Run("simulator"))));

        Assert.Equal(deviceBuild, r[0].GetString());
        Assert.Equal(simulatorBuild, r[1].GetString());
        Assert.Equal(deviceEnv, r[2].GetString());
        // Warn and Info .NET lines arrive at any level, so only a Debug or Verbose line says the level reached the app.
        Assert.Equal(simulatorEnv, r[3].GetString());
        // One mark is enough to say the route works; a partial set is Test-Q1Verbose's to report.
        Assert.Equal(JsonValueKind.Null, r[4].ValueKind);
        Assert.Equal(JsonValueKind.Null, r[5].ValueKind);
        // The call site: the hint is the last violation, after the wait's and the four missing points'.
        string[] device = Strings(r[6].GetProperty("Stderr"));
        Assert.Equal("ios-device-collect: q1: " + deviceEnv, device[^1]);
        Assert.Equal(6, device.Length);
        Assert.Equal("q1 failed with 6 violation(s)", r[6].GetProperty("Error").GetString());
        Assert.Equal("ios-device-collect: q1: " + simulatorEnv, Strings(r[7].GetProperty("Stderr"))[^1]);
    }

    // Round 9, review I2: q1's default launch passes as quiet only when its console read something from the app.
    // Test-Q1DefaultConsole passes an empty console, so Invoke-Q1 adds a control: an empty default console is a
    // violation on both transports, and one line, the UIKit line the OS mirrors at launch, passes. Round 10, R9-1:
    // on a device the console also holds devicectl's own lines, so there only a line with the os_log mirror's
    // <process>[<pid>:<tid>] counts, and a console of devicectl's lines alone reds. The simulator's files hold
    // only the app's streams, so any line still counts there. The UIKit line is the one the simulator dry runs
    // measured; the devicectl lines are the canned capture's, which no phone has confirmed.
    [Fact]
    public async Task Q1DefaultControl_RedsAnEmptyDefaultConsole_OnBothTransports()
    {
        const string Control = "control failed: the default launch's console held no line at all, so its quietness proves nothing: the capture read nothing";
        const string DeviceControl = "control failed: no line of the default launch's console came from the app, none holds the os_log mirror's <process>[<pid>:<tid>], so its quietness proves nothing: devicectl's own lines are not the app's";
        // Invoke-Q1 with the transport stubbed: the default console holds the given lines, and the Verbose wait
        // returns all four boot marks.
        static string Q1Run(string transport, string defaultLines) => $$"""
            $script:Transport = '{{transport}}'; $script:Device = 'DEV-123'; $script:Bundle = 'io.blazornative.bnhost'; $script:Q1Clicks = 0; $script:Ctx = $null
            function script:Stop-App { }
            function script:Start-ConsoleCapture { [pscustomobject]@{ Process = $null; Buffer = $null; Transport = '{{transport}}'; Device = 'DEV-123'; Bundle = 'io.blazornative.bnhost' } }
            function script:Wait-ConsoleQuiet { $true }
            function script:Get-RunningAppPids { 412 }
            function script:Read-ConsoleCapture { , [string[]]@({{defaultLines}}) }
            function script:Wait-ConsoleCapture { , [string[]]@('BNPERF boot.start seq=1 t=1', 'BNPERF frame.recv seq=1 t=2', 'BNPERF frame.applied seq=1 t=3', 'BNPERF boot.content seq=1 t=4') }
            function script:Write-RedactedLines { }
            function script:Stop-ConsoleCapture { }
            $old = [Console]::Error
            $sw = New-Object System.IO.StringWriter
            [Console]::SetError($sw)
            try { try { Invoke-Q1 'OUT' 'head' 6>$null; $err = 'no error' } catch { $err = $_.Exception.Message } }
            finally { [Console]::SetError($old) }
            [pscustomobject]@{ Stderr = @($sw.ToString() -split '\r?\n' | Where-Object { $_ -ne '' }); Error = $err }
            """;
        const string OneLine = "'2026-12-07 05:56:28.779689+0000 BnHost[5017:19983] [UIKit App Config] `UIScene` lifecycle will soon be required.'";
        const string Devicectl = "'Acquired tunnel connection to device.', 'Enabling developer disk image services.', 'Acquired usage assertion.', "
            + "'Launched application with io.blazornative.bnhost bundle identifier.', 'Waiting for the application to terminate'";
        JsonElement[] r = await RunAsync("ios-device",
            new Call("Invoke-Command", Block(Q1Run("device", ""))),
            new Call("Invoke-Command", Block(Q1Run("simulator", ""))),
            new Call("Invoke-Command", Block(Q1Run("device", Devicectl))),
            new Call("Invoke-Command", Block(Q1Run("device", Devicectl + ", " + OneLine))),
            new Call("Invoke-Command", Block(Q1Run("simulator", OneLine))),
            new Call("Invoke-Command", Block(Q1Run("simulator", "'a line in no mirror shape'"))));

        foreach ((int i, string control) in new[] { (0, DeviceControl), (1, Control), (2, DeviceControl) })
        {
            Assert.Equal(["ios-device-collect: q1: " + control], Strings(r[i].GetProperty("Stderr")));
            Assert.Equal("q1 failed with 1 violation(s)", r[i].GetProperty("Error").GetString());
        }
        foreach (int i in new[] { 3, 4, 5 })
        {
            Assert.Empty(Strings(r[i].GetProperty("Stderr")));
            Assert.Equal("no error", r[i].GetProperty("Error").GetString());
        }
    }

    // Round 9, review I3: Stop-App's confirmation, as Wait-ConsoleCapture's poll. A launchctl poll that fails or
    // times out is unknown: the stop goes on polling, and fails only when the grace is spent, naming what the last
    // poll said. Each simulator poll is bounded by the grace left, at most the Query bound, at least 1 s, and takes
    // no process snapshot, so one slow poll cannot carry the stop far past its grace. DOES NOT COVER: a device,
    // whose polls keep the devicectl queries' own bound.
    [Fact]
    public async Task SimulatorStopApp_BoundsEachPollByTheGraceLeft_AndReadsAFailedPollAsUnknown()
    {
        const string Stubs = """
            $global:Polls = New-Object System.Collections.Generic.List[string]
            function script:Invoke-Xcrun { param([string[]]$XcrunArgs, [int]$TimeoutSeconds = -1, [switch]$AllowFail, [hashtable]$EnvVars = @{}, [switch]$NoSnapshot) , @() }
            function script:Get-RunningAppPids {
                param([string]$Transport, [string]$Device, [string]$Bundle, [int]$TimeoutSeconds = -1, [switch]$NoSnapshot)
                $global:Polls.Add("$TimeoutSeconds $(if ($NoSnapshot) { 'nosnapshot' } else { 'snapshot' })")
                $o = $global:Outcomes[[math]::Min($global:Polls.Count, $global:Outcomes.Count) - 1]
                if ($o -eq 'throw') { throw 'xcrun simctl spawn S1 launchctl list timed out after 90s' }
                if ($o -eq 'running') { 412 }
            }
            'stubbed'
            """;
        static string StopCase(int grace, params string[] outcomes) => string.Join("; ",
            $"$global:Polls.Clear(); $global:Outcomes = @({string.Join(", ", outcomes.Select(o => $"'{o}'"))})",
            $"$err = $null; try {{ Stop-App simulator S1 io.blazornative.bnhost {grace} }} catch {{ $err = $_.Exception.Message }}",
            "[pscustomobject]@{ Polls = $global:Polls.ToArray(); Error = $err }");
        JsonElement[] r = await RunAsync("ios-device",
            new Call("Invoke-Command", Block(Stubs)),
            new Call("Invoke-Command", Block(StopCase(180, "throw", "gone"))),
            new Call("Invoke-Command", Block(StopCase(2, "throw"))),
            new Call("Invoke-Command", Block(StopCase(0, "throw"))),
            new Call("Invoke-Command", Block(StopCase(2, "running"))));

        // A failed poll is unknown: the next poll finds the app gone, and the stop succeeds. Each poll is bounded by
        // the Query bound while the grace is longer, and takes no snapshot.
        Assert.Equal(JsonValueKind.Null, r[1].GetProperty("Error").ValueKind);
        Assert.Equal(["90 nosnapshot", "90 nosnapshot"], Strings(r[1].GetProperty("Polls")));
        // Every poll fails: the stop fails once the grace is spent, with what the last poll said. The first poll gets
        // the whole 2 s grace, not the 90 s Query bound, no poll gets more, and the last, started with under a second
        // of grace left, gets 1 s: the bound follows the grace left, not the grace.
        string[] polls = Strings(r[2].GetProperty("Polls"));
        Assert.Equal("2 nosnapshot", polls[0]);
        Assert.All(polls, p => Assert.True(int.Parse(p.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture) is >= 1 and <= 2, $"a poll bound outside the grace left: {p}"));
        Assert.Equal("1 nosnapshot", polls[^1]);
        Assert.Equal("io.blazornative.bnhost not confirmed stopped within 2 s of terminate: the last poll failed: "
            + "xcrun simctl spawn S1 launchctl list timed out after 90s", r[2].GetProperty("Error").GetString());
        // No grace left: one poll, bounded at the 1 s floor rather than 0.
        Assert.Equal(["1 nosnapshot"], Strings(r[3].GetProperty("Polls")));
        Assert.StartsWith("io.blazornative.bnhost not confirmed stopped within 0 s of terminate", r[3].GetProperty("Error").GetString());
        // A poll that succeeds and still lists the app is the existing failure.
        Assert.StartsWith("io.blazornative.bnhost still running after terminate: pids 412", r[4].GetProperty("Error").GetString());
    }

    // Round 8, finding 23: a simulator launch into a folder the simulated app cannot write still prints its pid,
    // and the capture then reads nothing. Wait-SimulatorCaptureFiles waits within its bound for either file and
    // otherwise names the folder; each kind hands Start-ConsoleCapture the run's -Out folder for the files; and
    // the simulator's Files bound is 30 s, while a device, which writes no file, has none.
    [Fact]
    public async Task SimulatorCaptureFiles_AreWaitedFor_AndEachKindPutsThemInTheOutFolder()
    {
        // Wait-SimulatorCaptureFiles on a real folder: none, only stderr, only stdout, and stdout appearing late.
        const string Files = """
            $dir = Join-Path ([System.IO.Path]::GetTempPath()) ('bn-sim-files-' + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $dir | Out-Null
            try {
                $cap = [pscustomobject]@{ Dir = $dir; AppPid = 7 }
                $none = ''
                $clock = [System.Diagnostics.Stopwatch]::StartNew()
                try { Wait-SimulatorCaptureFiles $cap 1 } catch { $none = $_.Exception.Message }
                $noneSeconds = $clock.Elapsed.TotalSeconds
                Set-Content -LiteralPath (Join-Path $dir 'stderr.txt') -Value 'x'
                $errOnly = 'returned'
                try { Wait-SimulatorCaptureFiles $cap 1 } catch { $errOnly = $_.Exception.Message }
                Remove-Item -LiteralPath (Join-Path $dir 'stderr.txt')
                Set-Content -LiteralPath (Join-Path $dir 'stdout.txt') -Value 'x'
                $outOnly = 'returned'
                try { Wait-SimulatorCaptureFiles $cap 1 } catch { $outOnly = $_.Exception.Message }
                Remove-Item -LiteralPath (Join-Path $dir 'stdout.txt')
                $job = Start-ThreadJob -ArgumentList (Join-Path $dir 'stdout.txt') -ScriptBlock { param($f) Start-Sleep -Milliseconds 1500; Set-Content -LiteralPath $f -Value 'x' }
                $late = 'returned'
                try { Wait-SimulatorCaptureFiles $cap 20 } catch { $late = $_.Exception.Message }
                Wait-Job $job | Remove-Job
                [pscustomobject]@{ None = $none; NoneSeconds = $noneSeconds; Dir = $dir; ErrOnly = $errOnly; OutOnly = $outOnly; Late = $late }
            }
            finally { Remove-Item -LiteralPath $dir -Recurse -Force }
            """;
        // The boot, click and both q1 launches with the capture stubbed, recording the folder each one passes.
        const string Sites = """
            $script:Transport = 'simulator'; $script:Device = 'S1'; $script:Bundle = 'io.blazornative.bnhost'; $script:Clicks = 1; $script:Q1Clicks = 0; $script:Ctx = $null
            $global:Roots = New-Object System.Collections.Generic.List[string]
            function script:Stop-App { }
            function script:Stop-ConsoleCapture { }
            function script:Start-ConsoleCapture {
                param([string]$Transport, [string]$Device, [string]$Bundle, [System.Collections.IDictionary]$EnvVars, [string]$CaptureRoot)
                $global:Roots.Add($CaptureRoot)
                [pscustomobject]@{ Process = $null; Buffer = $null; Transport = 'simulator'; Device = 'S1'; Bundle = 'io.blazornative.bnhost' }
            }
            function script:Wait-ConsoleCapture { , [string[]]@() }
            function script:Wait-ConsoleQuiet { $true }
            function script:Read-ConsoleCapture { , [string[]]@() }
            function script:Complete-ClickCapture { , [string[]]@() }
            function script:Assert-AppPidsFound { }
            function script:Get-RunningAppPids { 412 }
            function script:Write-RedactedLines { }
            $out = Join-Path ([System.IO.Path]::GetTempPath()) 'bn-run-out'
            Invoke-BootRun (Join-Path $out 'head') 0
            Invoke-ClickRun (Join-Path $out 'v015') 0
            $old = [Console]::Error; [Console]::SetError([System.IO.TextWriter]::Null)
            try { try { Invoke-Q1 $out 'head' } catch { } } finally { [Console]::SetError($old) }
            [pscustomobject]@{ Out = $out; Roots = $global:Roots.ToArray() }
            """;
        JsonElement[] r = await RunAsync("ios-device",
            new Call("Invoke-Command", Block(Files)),
            new Call("Invoke-Command", Block(Sites)),
            new Call("Get-TransportBounds", "simulator"),
            new Call("Get-TransportBounds", "device"));

        // Neither file within the bound: the message names the folder, the bound and the pid, after the bound.
        // Round 9, M1: the folder by its leaf only, so the host's path stays out of a CI log or a bundle.
        string dir = r[0].GetProperty("Dir").GetString()!;
        Assert.Equal($"simctl wrote no --stdout/--stderr file under {Path.GetFileName(dir)} in the run's -Out folder within 1 s of a launch that printed pid 7: "
            + "the simulated app could not create them there, so the capture would read nothing", r[0].GetProperty("None").GetString());
        Assert.True(r[0].GetProperty("NoneSeconds").GetDouble() >= 1, "the wait must last its whole bound before it fails");
        // Either file is enough, and one that appears during the wait ends it.
        Assert.Equal("returned", r[0].GetProperty("ErrOnly").GetString());
        Assert.Equal("returned", r[0].GetProperty("OutOnly").GetString());
        Assert.Equal("returned", r[0].GetProperty("Late").GetString());
        // Each launch's capture folder is the run's -Out folder: boot and click from their side folder's parent,
        // and both q1 launches.
        string outDir = r[1].GetProperty("Out").GetString()!;
        Assert.Equal([outDir, outDir, outDir, outDir], Strings(r[1].GetProperty("Roots")));
        // The Files bound: 30 s on a simulator, none on a device.
        Assert.Equal(30, r[2].GetProperty("Files").GetInt32());
        Assert.Equal(JsonValueKind.Null, r[3].GetProperty("Files").ValueKind);
    }

    // ── Round 12: CodeRabbit's review of a029c24c ───────────────────────────────

    // PerfReport pairs each click with one frame.recv after its dispatch.handler and before the next click's
    // dispatch.post, and a frame.applied in [recv.t, next post.t); a click without them is a dropped sample. Its 5%
    // limit is over a side's measured clicks, 30 in session 2, so two drops anywhere in a side fail the report after
    // the session. So Complete-ClickCapture refuses a block in which any click would drop, naming the click, with
    // the rerun command that makes it exit 3 and interleave ask for the block again. Each planted gap is one of
    // PerfReport's drop reasons in Pairing.PairClicks; the last two pin the windows' lower bounds.
    [Fact]
    public async Task ClickFrames_RefuseAClickPerfReportWouldDrop_AndAcceptEveryPairedFrame()
    {
        string[] lines = CaptureLines();
        string Without(params string[] marks) => TempCapture(lines.Where(l => !marks.Any(m => l.Contains(m, StringComparison.Ordinal))));
        string Retimed(string mark, string from, string to) => TempCapture(lines.Select(l => l.Contains(mark, StringComparison.Ordinal) ? l.Replace(from, to, StringComparison.Ordinal) : l));
        string[] files =
        [
            Without("BNPERF frame.recv seq=11 "),
            Without("BNPERF frame.applied seq=3 "),
            Without("BNPERF frame.recv seq=6 "),
            // Click 2's applied and click 3's recv both gone: click 3's applied comes after click 3's post, so it is not click 2's.
            Without("BNPERF frame.applied seq=3 ", "BNPERF frame.recv seq=4 "),
            // A second frame.recv in click 3's window.
            TempCapture(lines.SelectMany(l => l.Contains("BNPERF frame.applied seq=4 ", StringComparison.Ordinal)
                ? new[] { l, "BnHost[412:9a3] [io.blazornative:Perf] BNPERF frame.recv seq=40 t=9600000000" } : [l])),
            // The last handler carries another id, so click 10 has no handler of its own id.
            TempCapture(lines.Select(l => l.Contains("BNPERF dispatch.handler seq=10 ", StringComparison.Ordinal) ? l.Replace("id=3", "id=4", StringComparison.Ordinal) : l)),
            // Click 4's frame.recv stamped after its post but before its handler.
            Retimed("BNPERF frame.recv seq=5 ", "t=11001500000", "t=11000500000"),
            // Click 5's frame.applied stamped after its handler but before its frame.recv.
            Retimed("BNPERF frame.applied seq=6 ", "t=12502100000", "t=12501000000"),
        ];
        try
        {
            (JsonElement Value, string? Error)[] r = await RunCatchingAsync("ios-device",
                [OnCapture(ClickCapture, "Complete-ClickCapture", "10 4"), .. files.Select(f => OnCapture(f, "Complete-ClickCapture", "10 4"))]);

            Assert.Null(r[0].Error);
            Assert.Equal(lines.Where(l => l.Length > 0).ToArray(), Strings(r[0].Value));
            string[] gaps =
            [
                "click 10: no frame.recv after its dispatch.handler and before the next click",
                "click 2: no frame.applied for its frame.recv",
                "click 5: no frame.recv after its dispatch.handler and before the next click",
                "click 2: no frame.applied for its frame.recv",
                "click 3: 2 frame.recv marks after its dispatch.handler and before the next click",
                "click 10: no dispatch.handler with its id",
                "click 4: no frame.recv after its dispatch.handler and before the next click",
                "click 5: no frame.applied for its frame.recv",
            ];
            for (int i = 0; i < gaps.Length; i++)
                Assert.True($"click capture: {gaps[i]}, so PerfReport would drop its sample; rerun this block with -Run 4 -Force" == r[i + 1].Error, $"case {i}: {r[i + 1].Error}");
        }
        finally
        {
            foreach (string f in files) File.Delete(f);
        }
    }

    // q1's default-level quietness is the measurement, so a console that never goes quiet for 20 s within 60 s is a
    // violation: it was read before it settled. The click block's quiet window is a drain, and its expiry is not
    // a failure: DeviceRuns_PublishTheLogOnlyAfterTheStop_AndLeaveNoneWhenTheStopFails runs its clicks with an
    // expired wait. "q1 passed" is printed only after the final stop, so a stop that fails after both checks passed
    // shows its error alone.
    [Fact]
    public async Task Q1DefaultQuiet_IsEnforced_AndANeverQuietConsoleIsAViolation()
    {
        static string Q1Run(bool quiet, bool failFinalStop = false) => $$"""
            $script:Transport = 'simulator'; $script:Device = 'S1'; $script:Bundle = 'io.blazornative.bnhost'; $script:Q1Clicks = 0; $script:Ctx = $null
            function script:Stop-App { }
            function script:Start-ConsoleCapture { [pscustomobject]@{ Process = $null; Buffer = $null; Transport = 'simulator'; Device = 'S1'; Bundle = 'io.blazornative.bnhost' } }
            function script:Wait-ConsoleQuiet { param($Cap, $QuietSeconds, $MaxSeconds) $global:QuietArgs = "$QuietSeconds $MaxSeconds"; ${{quiet.ToString().ToLowerInvariant()}} }
            function script:Get-RunningAppPids { 412 }
            function script:Read-ConsoleCapture { , [string[]]@('2026-12-07 05:56:28.779689+0000 BnHost[5017:19983] [UIKit App Config] a line') }
            function script:Wait-ConsoleCapture { , [string[]]@('BNPERF boot.start seq=1 t=1', 'BNPERF frame.recv seq=1 t=2', 'BNPERF frame.applied seq=1 t=3', 'BNPERF boot.content seq=1 t=4') }
            function script:Write-RedactedLines { }
            $script:capStops = 0
            function script:Stop-ConsoleCapture { $script:capStops++; if (${{failFinalStop.ToString().ToLowerInvariant()}} -and $script:capStops -gt 1) { throw 'io.blazornative.bnhost still running after terminate: pids 412' } }
            $old = [Console]::Error
            $sw = New-Object System.IO.StringWriter
            [Console]::SetError($sw)
            $info = New-Object System.Collections.Generic.List[string]
            try { try { Invoke-Q1 'OUT' 'head' 6>&1 | ForEach-Object { $info.Add([string]$_) }; $err = 'no error' } catch { $err = $_.Exception.Message } }
            finally { [Console]::SetError($old) }
            [pscustomobject]@{ Stderr = @($sw.ToString() -split '\r?\n' | Where-Object { $_ -ne '' }); Error = $err; Quiet = $global:QuietArgs; Info = @($info) }
            """;
        JsonElement[] r = await RunAsync("ios-device",
            new Call("Invoke-Command", Block(Q1Run(quiet: false))),
            new Call("Invoke-Command", Block(Q1Run(quiet: true))),
            new Call("Invoke-Command", Block(Q1Run(quiet: true, failFinalStop: true))));

        Assert.Equal(["ios-device-collect: q1: the default launch's console never went quiet: lines kept arriving for 60 s with no 20 s gap, "
            + "so it was read before it settled; q1-head-default.txt shows what kept arriving"], Strings(r[0].GetProperty("Stderr")));
        Assert.Equal("q1 failed with 1 violation(s)", r[0].GetProperty("Error").GetString());
        Assert.Empty(Strings(r[1].GetProperty("Stderr")));
        Assert.Equal("no error", r[1].GetProperty("Error").GetString());
        Assert.Equal("20 60", r[1].GetProperty("Quiet").GetString());
        const string Passed = "q1 passed: quiet at the default level, all four boot marks at Verbose";
        Assert.Contains(Passed, Strings(r[1].GetProperty("Info")));
        Assert.DoesNotContain(Passed, Strings(r[0].GetProperty("Info")));
        Assert.Equal("io.blazornative.bnhost still running after terminate: pids 412", r[2].GetProperty("Error").GetString());
        Assert.DoesNotContain(Passed, Strings(r[2].GetProperty("Info")));
    }

    // A phone named like a mark's token, or a -Device alias found in a t= value, would turn a mark into one
    // PerfReport cannot read once redacted: a boot log without its boot.start, or a malformed mark. Such a file is
    // refused, naming the rename, and nothing is written. Only the mark's own text, from BNPERF on, must survive:
    // the os_log mirror's prefix names the process, BnHost, and a phone of that name is redacted there as anywhere.
    [Fact]
    public async Task DeviceWrite_RefusesARedactionThatChangesAMark_AndRedactsAroundIt()
    {
        string dir = Path.Combine(Path.GetTempPath(), "bn-device-mark-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        const string Boot = "BnHost[412:9a3] [io.blazornative:Perf] BNPERF boot.start seq=1 t=1000000000";
        const string Enter = "[BN|V|perf] BNPERF dispatch.enter seq=1 t=6500412000 id=3";
        string Write(string name, string alias, string[] lines) => string.Join("; ",
            $"$ctx = [pscustomobject]@{{ Name = '{name}'; Udid = '00008110-000000000000001E'; Aliases = [string[]]@({alias}); OutDir = {Ps(dir)}; FactsFile = '' }}",
            $"$p = Join-Path {Ps(dir)} ([guid]::NewGuid().ToString('N') + '.log')",
            "$lines = [string[]]@(" + string.Join(", ", lines.Select(l => "'" + l.Replace("'", "''", StringComparison.Ordinal) + "'")) + ")",
            "try { Write-RedactedFile $p $lines $ctx; $e = $null } catch { $e = $_.Exception.Message }",
            "[pscustomobject]@{ Error = $e; Text = $(if (Test-Path -LiteralPath $p) { [System.IO.File]::ReadAllText($p) } else { $null }); Staged = (Test-Path -LiteralPath \"$p.tmp\") }");
        try
        {
            JsonElement[] r = await RunAsync("ios-device",
                new Call("Invoke-Command", Block(Write("boot", "", [Boot]))),
                new Call("Invoke-Command", Block(Write("Test Phone", "'12'", [Enter]))),
                new Call("Invoke-Command", Block(Write("BnHost", "", [Boot]))),
                new Call("Invoke-Command", Block(Write("Test Phone", "", ["paired with Test Phone", Boot]))));

            string refused = r[0].GetProperty("Error").GetString()!;
            Assert.StartsWith("refusing to write " + dir, refused, StringComparison.Ordinal);
            Assert.EndsWith(": redaction changed a BNPERF mark, which PerfReport then could not read: 'BnHost[412:9a3] [io.blazornative:Perf] BNPERF <device-name>.start seq=1 t=1000000000'. "
                + "The phone's name or another of its identifiers, the -Device value included, occurs in the mark. Rename the phone under Settings > General > About > Name, "
                + "for example to BnTest, or pass its CoreDevice identifier as -Device, then collect this run again.", refused, StringComparison.Ordinal);
            Assert.EndsWith(": redaction changed a BNPERF mark, which PerfReport then could not read: '[BN|V|perf] BNPERF dispatch.enter seq=1 t=65004<device>000 id=3'. "
                + "The phone's name or another of its identifiers, the -Device value included, occurs in the mark. Rename the phone under Settings > General > About > Name, "
                + "for example to BnTest, or pass its CoreDevice identifier as -Device, then collect this run again.", r[1].GetProperty("Error").GetString(), StringComparison.Ordinal);
            foreach (int i in new[] { 0, 1 })
            {
                Assert.Equal(JsonValueKind.Null, r[i].GetProperty("Text").ValueKind);
                Assert.False(r[i].GetProperty("Staged").GetBoolean());
            }
            Assert.Equal(JsonValueKind.Null, r[2].GetProperty("Error").ValueKind);
            Assert.Equal("<device-name>[412:9a3] [io.blazornative:Perf] BNPERF boot.start seq=1 t=1000000000\n", r[2].GetProperty("Text").GetString());
            Assert.Equal(JsonValueKind.Null, r[3].GetProperty("Error").ValueKind);
            Assert.Equal("paired with <device-name>\n" + Boot + "\n", r[3].GetProperty("Text").GetString());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // interleave's -Resume counts a run as collected by its <kind>-<n>.log alone, so a run that exits non-zero must
    // leave none. A boot or click log is staged and moved into place only after the capture and the app have
    // stopped: a run whose stop fails exits 1 with no log and no .tmp, and the run before it keeps its log. The
    // click runs' quiet wait expires, as on a console that never goes quiet: a drain, so the block is still kept.
    [Fact]
    public async Task DeviceRuns_PublishTheLogOnlyAfterTheStop_AndLeaveNoneWhenTheStopFails()
    {
        string root = Path.Combine(Path.GetTempPath(), "bn-device-publish-" + Guid.NewGuid().ToString("N"));
        string side = Path.Combine(root, "head");
        Directory.CreateDirectory(side);
        File.WriteAllText(Path.Combine(root, "device.txt"), "model: iPhone 13\n");
        string body = $$"""
            $script:Transport = 'device'; $script:Device = 'D1'; $script:Bundle = 'io.blazornative.bnhost'; $script:Clicks = 10; $script:Force = $false
            $script:Ctx = [pscustomobject]@{ Name = 'Test Phone'; Udid = '00008110-000000000000001E'; Aliases = [string[]]@(); OutDir = {{Ps(root)}}; FactsFile = '' }
            function script:Stop-App { $script:stops++; if ($script:failStop -and $script:stops -gt 1) { throw 'io.blazornative.bnhost still running after terminate: pids 412' } }
            function script:Start-ConsoleCapture { [pscustomobject]@{ Process = $null; Buffer = $null; Transport = 'device'; Device = 'D1'; Bundle = 'io.blazornative.bnhost' } }
            function script:Wait-ConsoleCapture { , [string[]]$script:canned }
            function script:Assert-AppPidsFound { }
            function script:Wait-ConsoleQuiet { $false }
            function script:Read-ConsoleCapture { , [string[]]$script:canned }
            function Run([string]$Kind, [int]$N, [bool]$Fail) {
                $script:stops = 0; $script:failStop = $Fail; $err = $null
                try { if ($Kind -eq 'boot') { Invoke-BootRun {{Ps(side)}} $N 6>$null } else { Invoke-ClickRun {{Ps(side)}} $N 6>$null } } catch { $err = $_.Exception.Message }
                [pscustomobject]@{ Error = $err; Files = @(Get-ChildItem -LiteralPath {{Ps(side)}} -Force -Name | Sort-Object) }
            }
            $script:canned = @('BnHost[412:9a3] [io.blazornative:Perf] BNPERF boot.start seq=1 t=1000000000', 'BnHost[412:9a3] [io.blazornative:Perf] BNPERF boot.content seq=1 t=2400000000')
            $b1 = Run 'boot' 1 $false
            $b2 = Run 'boot' 2 $true
            $script:canned = @(Get-ConsoleLines (Get-Content -Raw -Encoding utf8 -LiteralPath {{Ps(ClickCapture)}}))
            $c1 = Run 'click' 1 $false
            $c2 = Run 'click' 2 $true
            ,@($b1, $b2, $c1, $c2)
            """;
        try
        {
            JsonElement[] r = await RunAsync("ios-device", new Call("Invoke-Command", Block(body)));
            JsonElement[] runs = [.. r[0].EnumerateArray()];
            const string StopFailed = "io.blazornative.bnhost still running after terminate: pids 412";

            Assert.Equal(JsonValueKind.Null, runs[0].GetProperty("Error").ValueKind);
            Assert.Equal(["boot-1.log"], Strings(runs[0].GetProperty("Files")));
            Assert.Equal(StopFailed, runs[1].GetProperty("Error").GetString());
            Assert.Equal(["boot-1.log"], Strings(runs[1].GetProperty("Files")));
            Assert.Equal(JsonValueKind.Null, runs[2].GetProperty("Error").ValueKind);
            Assert.Equal(["boot-1.log", "click-1.log"], Strings(runs[2].GetProperty("Files")));
            Assert.Equal(StopFailed, runs[3].GetProperty("Error").GetString());
            Assert.Equal(["boot-1.log", "click-1.log"], Strings(runs[3].GetProperty("Files")));
            Assert.Equal(CaptureLines().Where(l => l.Length > 0), File.ReadAllLines(Path.Combine(side, "click-1.log")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // A capture folder a killed collector left in -Out would read to PerfReport as a side without meta.json, which
    // fails the report. The next simulator capture into that -Out folder removes every .bn-sim-console-<guid> folder
    // before it makes its own, and nothing else: another dot-folder, a side directory and a folder that only shares
    // the prefix stay.
    [Fact]
    public async Task SimulatorStart_RemovesCaptureFoldersAKilledRunLeft_AndNothingElse()
    {
        string root = Path.Combine(Path.GetTempPath(), "bn-sim-orphans-" + Guid.NewGuid().ToString("N"));
        foreach (string d in new[] { ".bn-sim-console-0123456789abcdef0123456789abcdef", ".bn-sim-console-fedcba9876543210fedcba9876543210", ".bn-sim-console-notes", ".other", "head" })
        {
            Directory.CreateDirectory(Path.Combine(root, d));
            File.WriteAllText(Path.Combine(root, d, "stderr.txt"), "x\n");
        }
        string body = $$"""
            function script:Invoke-Xcrun { , [string[]]@('io.blazornative.bnhost: 7') }
            $cap = Start-SimulatorCapture S1 io.blazornative.bnhost (Get-DeviceLaunchEnv $true) {{Ps(root)}}
            $left = @(Get-ChildItem -LiteralPath {{Ps(root)}} -Force -Directory -Name)
            $cap.Buffer.Stop(); [void]$cap.Buffer.WaitPumps(2000)
            [pscustomobject]@{ Left = $left; Own = (Split-Path -Leaf $cap.Dir) }
            """;
        try
        {
            JsonElement[] r = await RunAsync("ios-device", new Call("Invoke-Command", Block(body)));
            string own = r[0].GetProperty("Own").GetString()!;
            Assert.Matches("^\\.bn-sim-console-[0-9a-f]{32}$", own);
            Assert.Equal(new[] { ".bn-sim-console-notes", ".other", own, "head" }.Order(StringComparer.Ordinal), Strings(r[0].GetProperty("Left")).Order(StringComparer.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // -Resume skips a run by its log alone, before the collector compares the side's meta.json with -Sdk and
    // -Commit, so it compares each side's meta.json in -Out with the build it is given first, and refuses another
    // build. A side with run logs but no meta.json is refused too, as the collector refuses it: when every run is
    // saved no collector runs to write one. And the printed command drops q1 only when q1's collector ran and
    // failed: Invoke-Collector records the failed kind only after the collector, so a stop that failed before it
    // leaves q1 in.
    [Fact]
    public async Task InterleaveResume_RefusesAnotherBuildsRuns_AndRecordsOnlyAFailedCollectorsKind()
    {
        string root = Path.Combine(Path.GetTempPath(), "bn-interleave-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "head"));
        File.WriteAllText(Path.Combine(root, "head", "meta.json"), "{ \"sdk\": \"11.0.100\", \"commit\": \"abc123\" }");
        Directory.CreateDirectory(Path.Combine(root, "logs"));
        File.WriteAllText(Path.Combine(root, "logs", "boot-0.log"), "x\n");
        Directory.CreateDirectory(Path.Combine(root, "nolog"));
        File.WriteAllText(Path.Combine(root, "nolog", "notes.txt"), "x\n");
        // build.sh labels a build from uncommitted changes <sha12>-dirty-<hash of the diff>: a rebuild from other
        // changes of the same commit is another build, and the same changes the same one.
        Directory.CreateDirectory(Path.Combine(root, "dirty"));
        File.WriteAllText(Path.Combine(root, "dirty", "meta.json"), "{ \"sdk\": \"11.0.100\", \"commit\": \"0123456789ab-dirty-1a2b3c4d\" }");
        static string Other(string sdk, string commit, string side = "head") => $"Get-ResumeMetaError ([pscustomobject]@{{ Name = '{side}'; Meta = [pscustomobject]@{{ sdk = '{sdk}'; commit = '{commit}' }} }})";
        try
        {
            JsonElement[] r = await RunAsync("interleave",
                new Call("Invoke-Command", Block(InterleaveStub)),
                new Call("Invoke-Command", Block($"$script:Out = {Ps(root)}; $script:Resume = $false; 'set'")),
                new Call("Invoke-Command", Block("Get-ResumeMetaError $script:Head")),
                new Call("Invoke-Command", Block("Get-ResumeMetaError $script:Base")),
                new Call("Invoke-Command", Block(Other("11.0.100", "def456"))),
                new Call("Invoke-Command", Block(Other("11.0.101", "abc123"))),
                new Call("Invoke-Command", Block(string.Join("; ",
                    "$script:FailedKind = $null; function script:Stop-Side { throw 'stopping the v015 side failed' }",
                    "try { Invoke-Collector $script:Head $script:Base 'q1' } catch { }",
                    "[string]$script:FailedKind + '|' + $global:Ran.Count"))),
                new Call("Invoke-Command", Block(string.Join("; ",
                    "$script:FailedKind = $null; function script:Stop-Side { }; $global:Codes.Enqueue(1)",
                    "try { Invoke-Collector $script:Head $script:Base 'q1' } catch { }",
                    "[string]$script:FailedKind + '|' + $global:Ran.Count"))),
                new Call("Invoke-Command", Block(Other("11.0.100", "abc123", "logs"))),
                new Call("Invoke-Command", Block(Other("11.0.100", "abc123", "nolog"))),
                new Call("Invoke-Command", Block(Other("11.0.100", "0123456789ab-dirty-5e6f7a8b", "dirty"))),
                new Call("Invoke-Command", Block(Other("11.0.100", "0123456789ab-dirty-1a2b3c4d", "dirty"))));

            Assert.Equal(JsonValueKind.Null, r[2].ValueKind);
            Assert.Equal(JsonValueKind.Null, r[3].ValueKind);
            string meta = Path.Combine(root, "head", "meta.json");
            Assert.Equal($"-Resume refused: {meta} records sdk '11.0.100' and commit 'abc123', but the head side's build is now sdk '11.0.100' and commit 'def456'. "
                + "-Resume continues only the build whose runs are already there; collect this build into a fresh -Out.", r[4].GetString());
            Assert.Equal($"-Resume refused: {meta} records sdk '11.0.100' and commit 'abc123', but the head side's build is now sdk '11.0.101' and commit 'abc123'. "
                + "-Resume continues only the build whose runs are already there; collect this build into a fresh -Out.", r[5].GetString());
            Assert.Equal("|0", r[6].GetString());
            Assert.Equal("q1|1", r[7].GetString());
            Assert.Equal($"-Resume refused: {Path.Combine(root, "logs")} holds 1 run log(s) but no meta.json, so they cannot be shown to come from the logs side's build, "
                + "sdk '11.0.100' and commit 'abc123'; collect this build into a fresh -Out.", r[8].GetString());
            Assert.Equal(JsonValueKind.Null, r[9].ValueKind);
            Assert.Equal($"-Resume refused: {Path.Combine(root, "dirty", "meta.json")} records sdk '11.0.100' and commit '0123456789ab-dirty-1a2b3c4d', but the dirty side's build is now "
                + "sdk '11.0.100' and commit '0123456789ab-dirty-5e6f7a8b'. -Resume continues only the build whose runs are already there; collect this build into a fresh -Out.", r[10].GetString());
            Assert.Equal(JsonValueKind.Null, r[11].ValueKind);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // interleave.ps1 run whole, as the kit runs it, with a fake xcrun. A stop that fails before q1's collector runs
    // keeps q1 in the printed command; a -Resume into an -Out whose side holds another build's meta.json is refused
    // before any tool call, with no command to continue; and a q1 whose collector ran and failed is dropped from it.
    // The fake answers a simulator's terminate and launchctl list when FAKE_STOP is ok and fails every other call.
    private const string InterleaveMainFake = """
        $dir = Join-Path ([System.IO.Path]::GetTempPath()) ('bn-interleave-main-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $dir | Out-Null
        $log = Join-Path $dir 'calls.txt'; $logLit = $log.Replace("'", "''")
        $fake = Join-Path $dir 'xcrun.ps1'
        Set-Content -LiteralPath $fake -Encoding utf8 -Value @(
            '$cl = [Environment]::GetCommandLineArgs()',
            '$k = [Array]::IndexOf($cl, ''-File'')',
            '$a = @($cl | Select-Object -Skip ($k + 2))',
            "Add-Content -LiteralPath '$logLit' -Encoding utf8 -Value (`$a -join ' ')",
            'if ($env:FAKE_STOP -eq ''ok'' -and $a[0] -eq ''simctl'' -and ($a[1] -eq ''terminate'' -or ($a[1] -eq ''spawn'' -and $a[3] -eq ''launchctl''))) { exit 0 }',
            'Write-Output "the fake xcrun fails this call"',
            'exit 1')
        $meta = Join-Path $dir 'meta.json'
        Set-Content -LiteralPath $meta -Encoding utf8 -Value '{ "sdk": "11.0.100", "commit": "abc123" }'
        $xcrun = ConvertTo-Json -Compress -InputObject @('pwsh', '-NoProfile', '-File', $fake)
        function Run-Interleave([string]$Stop, [string[]]$Extra) {
            $out = Join-Path $dir ('out-' + [guid]::NewGuid().ToString('N'))
            $calls = $(if (Test-Path -LiteralPath $log) { @(Get-Content -LiteralPath $log).Count } else { 0 })
            if ($Extra -contains '-Resume') {
                New-Item -ItemType Directory -Path (Join-Path $out 'head') | Out-Null
                Set-Content -LiteralPath (Join-Path $out 'head/meta.json') -Encoding utf8 -Value '{ "sdk": "11.0.100", "commit": "old999" }'
            }
            $r = Invoke-BoundedProcess 'pwsh' (@('-NoProfile', '-File', '__INTERLEAVE__', '-Platform', 'ios-device', '-Out', $out, '-HeadMeta', $meta, '-BaseMeta', $meta) + $Extra) 50 @{ BN_PERF_XCRUN = $xcrun; FAKE_STOP = $Stop }
            $after = $(if (Test-Path -LiteralPath $log) { @(Get-Content -LiteralPath $log).Count } else { 0 })
            [pscustomobject]@{ Exit = $r.ExitCode; Stderr = @($r.Stderr -split '\r?\n' | Where-Object { $_ -ne '' }); Calls = $after - $calls }
        }
        """;

    // The resume line interleave.ps1 prints when it stops. The script is the path relative to the current directory,
    // through Format-ShellArg: bare when every character is in its safe set, as on Unix, else single-quoted, as a
    // Windows path is for its backslashes. A bare-word-only pattern was red on Windows in run 47896172698.
    private static void AssertResumeLine(string lead, string phases, string line)
    {
        string pattern = $"^interleave: {lead}, run: pwsh -NoProfile -File (?:[^\\s']*interleave\\.ps1|'[^']*interleave\\.ps1') .*-Phases {phases} .*-Resume$";
        // The whole line on failure: Assert.Matches cuts the value short, which hid this cause on Windows.
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(line, pattern), $"the resume line does not match {pattern}:\n{line}");
    }

    private static string InterleaveMain(string scenarios) =>
        InterleaveMainFake.Replace("__INTERLEAVE__", Path.Combine(BnRepo.Root(), "scripts", "perf", "interleave.ps1").Replace("'", "''", StringComparison.Ordinal), StringComparison.Ordinal)
        + "\ntry {\n" + scenarios + "\n}\nfinally { Remove-Item -LiteralPath $dir -Recurse -Force }";

    [Fact]
    public async Task InterleaveMain_KeepsQ1WhenItsSetupFailed_AndRefusesAResumeAcrossBuilds()
    {
        JsonElement[] r = await RunAsync("common", new Call("Invoke-Command", Block(InterleaveMain("""
            $setup = Run-Interleave 'fail' @('-Transport', 'device', '-Device', 'D1', '-Phases', 'q1')
            $resume = Run-Interleave 'fail' @('-Transport', 'device', '-Device', 'D1', '-Phases', 'q1,boot', '-Resume')
            ,@($setup, $resume)
            """))));
        JsonElement[] runs = [.. r[0].EnumerateArray()];

        // Stopping the other side failed before q1's collector ran, so the command keeps q1.
        Assert.Equal(1, runs[0].GetProperty("Exit").GetInt32());
        string[] setup = Strings(runs[0].GetProperty("Stderr"));
        Assert.Contains(setup, l => l.StartsWith("interleave: stopping the v015 side (io.blazornative.bnhost.v015) failed", StringComparison.Ordinal));
        AssertResumeLine("to continue where this stopped", "q1", setup[^1]);
        Assert.DoesNotContain(setup, l => l.Contains("q1 itself failed", StringComparison.Ordinal));

        // Another build's meta.json in the side directory: refused before any tool call, with no resume command.
        Assert.Equal(1, runs[1].GetProperty("Exit").GetInt32());
        string[] resume = Strings(runs[1].GetProperty("Stderr"));
        Assert.Single(resume);
        Assert.Matches("^interleave: -Resume refused: .* records sdk '11\\.0\\.100' and commit 'old999', but the head side's build is now sdk '11\\.0\\.100' and commit 'abc123'\\.", resume[0]);
        Assert.Equal(0, runs[1].GetProperty("Calls").GetInt32());
    }

    [Fact]
    public async Task InterleaveMain_DropsQ1OnlyAfterItsCollectorFailed()
    {
        JsonElement[] r = await RunAsync("common", new Call("Invoke-Command", Block(InterleaveMain("""
            ,@(Run-Interleave 'ok' @('-Transport', 'simulator', '-Device', 'S1', '-Phases', 'q1,boot'))
            """))));
        JsonElement run = r[0].EnumerateArray().Single();

        // The stops succeed, and q1's collector fails at its first xcrun call, the simulator's identity. The resume
        // drops q1, so the other side's q1 still runs before the script stops: both collectors fail, and the stop
        // line names both.
        Assert.Equal(1, run.GetProperty("Exit").GetInt32());
        string[] lines = Strings(run.GetProperty("Stderr"));
        Assert.Equal(2, lines.Count(l => l.StartsWith("ios-device-collect: xcrun simctl list devices --json failed with exit 1", StringComparison.Ordinal)));
        Assert.Equal("interleave: head q1 failed with exit 1; v015 q1 failed with exit 1", lines[^3]);
        Assert.Equal("interleave: q1 itself failed: send its message above with the bundle, then collect the rest without it.", lines[^2]);
        AssertResumeLine("to continue without q1", "boot", lines[^1]);
    }

    // A value as a single-quoted PowerShell literal, for a path the generated script must take as given: a
    // temp folder or checkout under a profile such as O'Neil holds an apostrophe.
    private static string Ps(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
}
