using System.Text.RegularExpressions;
using BlazorNative.Tests.Shared;
using Xunit;

namespace BlazorNative.Runtime.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// ApiBaselineGuardStepPinTests — Phase 19.8, final review. ci.yml's step
// "API baselines: Shipped is release-only, the release PR is drained" is what
// keeps PublicAPI.Shipped.txt release-only. ApiDrainGuardTests prove the guard
// decides correctly from its inputs; nothing proved the step hands it the right
// inputs, runs where it must, or reports its exit code. Every one of those
// fails silently: a step moved out of the required job, a widened `if:`, an
// env value read from the wrong event field, a `continue-on-error`, a dropped
// `exit $LASTEXITCODE` or a quoted diff each turn the guard into a green no-op.
//
// The workflow is read as text, located the way ReleaseWorkflowPinTests and
// ApiDrainWorkflowPinTests locate theirs. Every pin first proves it can see its
// subject: the file exists, has a `jobs:` key, the build-test job is found, and
// the step is found inside it with a non-empty `run:` block. A pin over a
// missing step must red, never pass.
// ─────────────────────────────────────────────────────────────────────────────

public sealed class ApiBaselineGuardStepPinTests
{
    private const string Workflow = ".github/workflows/ci.yml";
    private const string JobKey = "build-test";
    private const string StepNameLine = "      - name: \"API baselines: Shipped is release-only, the release PR is drained\"";

    /// <summary>The step sits in build-test, the required job, and exactly once in
    /// the workflow: a copy elsewhere could be the one that is edited.</summary>
    [Fact]
    public void TheGuardStep_IsInTheBuildTestJob()
    {
        string source = ReadWorkflow();
        int count = source.Split('\n').Count(l => l == StepNameLine);
        Assert.True(count == 1, $"{Workflow} has {count} lines reading `{StepNameLine.Trim()}`; expected exactly one.");
        Assert.True(BuildTestJob().Split('\n').Contains(StepNameLine),
            $"the API baseline guard step is not inside the `{JobKey}` job. build-test is the required lane; "
            + "anywhere else the guard can red without blocking a merge.");
    }

    /// <summary>The step runs on every pull request and only there: the guard
    /// needs a PR's base, head and author. A narrower `if:` skips PRs.</summary>
    [Fact]
    public void TheGuardStep_RunsOnEveryPullRequest()
    {
        string[] ifs = [.. StepKeys().Where(l => l.StartsWith("        if:", StringComparison.Ordinal))];
        Assert.True(ifs.Length == 1, $"the guard step has {ifs.Length} `if:` keys; expected one.\n{GuardStep()}");
        Assert.Equal("        if: github.event_name == 'pull_request'", ifs[0]);
    }

    /// <summary>Each value the guard decides by comes from the event field that
    /// names it. Read from the wrong field, an ordinary PR could pass as the
    /// release PR. The map is compared whole, so an added key reds too.</summary>
    [Fact]
    public void TheGuardStep_EnvMapsEachInputFromItsSource()
    {
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BASE_REF"] = "${{ github.base_ref }}",
            ["HEAD_REF"] = "${{ github.head_ref }}",
            ["PR_AUTHOR"] = "${{ github.event.pull_request.user.login }}",
            ["HEAD_REPO"] = "${{ github.event.pull_request.head.repo.full_name }}",
            ["BASE_REPO"] = "${{ github.repository }}",
            ["PR_REF"] = "${{ github.ref }}",
        };

        string[] lines = GuardStep().Split('\n');
        int at = Array.IndexOf(lines, "        env:");
        Assert.True(at >= 0, $"the guard step has no `env:` key (a line reading `        env:`).\n{GuardStep()}");
        var actual = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = at + 1; i < lines.Length && lines[i].StartsWith("          ", StringComparison.Ordinal); i++)
        {
            Match m = Regex.Match(lines[i], @"^          ([A-Za-z_][A-Za-z0-9_]*):\s*(.*?)\s*$");
            Assert.True(m.Success, $"the guard step's env line `{lines[i]}` is not a `NAME: value` pair.");
            actual.Add(m.Groups[1].Value, m.Groups[2].Value);
        }

        string Show(Dictionary<string, string> d) => string.Join("\n", d.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"  {p.Key}: {p.Value}"));
        Assert.True(actual.Count == expected.Count && expected.All(p => actual.TryGetValue(p.Key, out string? v) && v == p.Value),
            $"the guard step's env differs from the pinned sources.\nexpected:\n{Show(expected)}\nactual:\n{Show(actual)}");
    }

    /// <summary>Every `${{ }}` value reaches the script through env. Expanded
    /// into the script text, a branch name becomes PowerShell code.</summary>
    [Fact]
    public void TheGuardStep_RunBlockHasNoExpressions()
    {
        string run = RunBlock();
        Assert.False(run.Contains("${{", StringComparison.Ordinal),
            $"the guard step's `run:` block contains `${{{{`. A head ref or login expanded into the script is a script injection; pass it through `env:`.\n{run}");
    }

    /// <summary>A failing guard fails the job.</summary>
    [Fact]
    public void TheGuardStep_HasNoContinueOnError()
    {
        Assert.False(StepKeys().Any(l => l.TrimStart().StartsWith("continue-on-error:", StringComparison.Ordinal)),
            $"the guard step sets `continue-on-error`; a red guard would then leave the job green.\n{GuardStep()}");
    }

    /// <summary>pwsh does not fail a step on a native command's exit code, so the
    /// script must end by returning the guard's own.</summary>
    [Fact]
    public void TheGuardStep_EndsByReturningTheGuardsExitCode()
    {
        string[] run = [.. RunBlock().Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)];
        Assert.Equal("exit $LASTEXITCODE", run[^1]);
        Assert.StartsWith("dotnet run --project tools/BlazorNative.ApiDrain -c Release -- guard .", run[^2]);
    }

    /// <summary>git quotes a non-ASCII path unless told not to, and the guard
    /// rejects a quoted path; so every diff the step runs (a command line that
    /// starts with git, or assigns its output) disables the quoting.</summary>
    [Fact]
    public void TheGuardStep_EveryDiffDisablesPathQuoting()
    {
        string[] diffs = [.. RunCommands().Where(l => Regex.IsMatch(l, @"^(\$\w+\s*=\s*)?git\s.*\sdiff\s"))];
        Assert.True(diffs.Length >= 2, $"found {diffs.Length} git diff commands in the guard step; expected the changed list and the added list.\n{RunBlock()}");
        foreach (string diff in diffs)
            Assert.True(diff.Contains("git -c core.quotePath=false diff --name-only --no-renames", StringComparison.Ordinal),
                $"this git diff in the guard step does not start with `git -c core.quotePath=false diff --name-only --no-renames`: {diff}");
    }

    /// <summary>The added list is the PR's added paths and reaches the guard,
    /// which admits a header-only Shipped baseline only when it was added.</summary>
    [Fact]
    public void TheGuardStep_PassesTheAddedPathsToTheGuard()
    {
        string[] cmds = RunCommands();
        Assert.Contains(cmds, l => l.StartsWith("$addedFiles = git -c core.quotePath=false diff --name-only --no-renames --diff-filter=A \"$base...HEAD\"", StringComparison.Ordinal));
        Assert.Contains("Set-Content -Path $added -Value $addedFiles -Encoding utf8NoBOM", cmds);
        Assert.Contains(cmds, l => l.StartsWith("dotnet run ", StringComparison.Ordinal)
            && l.Contains(" --changed-files $changed --added-files $added ", StringComparison.Ordinal));
    }

    // ── Readers (non-vacuity asserted) ───────────────────────────────────────

    private static string ReadWorkflow()
    {
        string file = Path.Combine(BnRepo.Root(), Workflow.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(file), $"{Workflow} not found at {file}; every pin here would pass over nothing.");
        string source = File.ReadAllText(file).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.True(Regex.IsMatch(source, @"^jobs:\s*$", RegexOptions.Multiline),
            $"{Workflow} has no top-level `jobs:` key; it is not the workflow these pins were written for.");
        return source;
    }

    /// <summary>From `  build-test:` up to the next line at the jobs' two-space indent.</summary>
    private static string BuildTestJob()
    {
        string[] lines = ReadWorkflow().Split('\n');
        int start = Array.FindIndex(lines, l => l == $"  {JobKey}:");
        Assert.True(start >= 0, $"{Workflow} has no `{JobKey}` job (no line reading `  {JobKey}:`).");
        int end = start + 1;
        while (end < lines.Length && !Regex.IsMatch(lines[end], @"^  \S")) end++;
        string job = string.Join("\n", lines[start..end]);
        Assert.True(job.Contains("runs-on:", StringComparison.Ordinal),
            $"the `{JobKey}` job block has no `runs-on:`; the slice is wrong or the job is empty.");
        return job;
    }

    /// <summary>The step's lines, from its `- name:` line up to the next line at
    /// the steps' six-space indent (the next step or the comment above it).</summary>
    private static string GuardStep()
    {
        string[] lines = BuildTestJob().Split('\n');
        int start = Array.IndexOf(lines, StepNameLine);
        Assert.True(start >= 0, $"the `{JobKey}` job has no line reading `{StepNameLine.Trim()}`.");
        int end = start + 1;
        while (end < lines.Length && !Regex.IsMatch(lines[end], @"^ {0,6}\S")) end++;
        return string.Join("\n", lines[start..end]);
    }

    /// <summary>The step's own keys: lines at the eight-space key indent.</summary>
    private static string[] StepKeys() =>
        [.. GuardStep().Split('\n').Where(l => Regex.IsMatch(l, @"^ {8}\S"))];

    /// <summary>The body of `run: |`, every line indented deeper than the key.</summary>
    private static string RunBlock()
    {
        string[] lines = GuardStep().Split('\n');
        int at = Array.IndexOf(lines, "        run: |");
        Assert.True(at >= 0, $"the guard step has no `        run: |` block.\n{GuardStep()}");
        int end = at + 1;
        while (end < lines.Length && (lines[end].Length == 0 || lines[end].StartsWith("          ", StringComparison.Ordinal))) end++;
        string run = string.Join("\n", lines[(at + 1)..end]);
        Assert.True(run.Contains("guard .", StringComparison.Ordinal),
            $"the guard step's `run:` block does not invoke the guard; the slice is wrong.\n{run}");
        return run;
    }

    /// <summary>The run block's lines with whole-line comments dropped, trimmed.</summary>
    private static string[] RunCommands() =>
        [.. RunBlock().Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'))];
}
