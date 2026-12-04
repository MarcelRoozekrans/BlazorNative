using System.Text.RegularExpressions;
using BlazorNative.Tests.Shared;
using Xunit;

namespace BlazorNative.Runtime.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// ApiDrainWorkflowPinTests — Phase 19.8, Task 5. The `api-drain` job in
// release-please.yml adds the drain commit to the open release PR on every run,
// so every release diff shows the API it ships.
//
// The job fires only while a release PR is open, and every way it can go wrong
// is silent: a job gated on the wrong output never runs, a PR looked up through
// the action's own output misses every run that did not touch the PR, a stray
// secret widens what a bot push can reach, and a commit pushed before the build
// or the parse check ships baselines nobody proved. So each of those is a pin.
//
// The workflow is read as text, located the way ReleaseWorkflowPinTests locates
// it. Every pin first proves it can see its subject: the file exists, has a
// `jobs:` key, and the `api-drain` job's block is found and non-empty. A pin over
// a missing job must red, never pass.
// ─────────────────────────────────────────────────────────────────────────────

public sealed class ApiDrainWorkflowPinTests
{
    private const string Workflow = ".github/workflows/release-please.yml";
    private const string JobKey = "api-drain";
    private const string ReleaseBranch = "release-please--branches--main";

    /// <summary>The drain job has one constant concurrency group that never
    /// cancels in progress: every drain targets the one release branch, whatever
    /// ref started the run, and a drain cancelled between its commit and its push
    /// is worse than one that waits its turn. The group is on the JOB, and there is no
    /// workflow-level group: GitHub replaces a pending group member, and a
    /// workflow-level group could replace a pending release-merge run, the one run
    /// that publishes.</summary>
    [Fact]
    public void TheApiDrainJob_HasAConcurrencyGroup_ThatDoesNotCancelInProgress()
    {
        string source = ReadWorkflow();
        Assert.False(Regex.IsMatch(source, @"^concurrency:", RegexOptions.Multiline),
            $"{Workflow} has a workflow-level `concurrency:` key. GitHub keeps only the newest pending run "
            + "in a group, so a later push could cancel a pending release-merge run before it publishes. "
            + $"The group belongs on the `{JobKey}` job.");

        string[] lines = [.. ApiDrainJob().Split('\n')];
        int at = Array.FindIndex(lines, l => l == "    concurrency:");
        Assert.True(at >= 0, $"the `{JobKey}` job has no `concurrency:` key (a line reading `    concurrency:`).");
        int end = at + 1;
        while (end < lines.Length && lines[end].StartsWith("      ", StringComparison.Ordinal)) end++;
        string block = string.Join("\n", lines[(at + 1)..end]);

        Assert.True(Regex.IsMatch(block, @"^      group: release-please-api-drain\s*$", RegexOptions.Multiline),
            $"the `{JobKey}` job's concurrency block does not set exactly `group: release-please-api-drain`. "
            + "Every drain pushes to the one release branch, so a group keyed on the ref (or anything else) "
            + "lets two runs started from different refs drain it at once.\n"
            + $"  block:\n{block}");
        Assert.Matches(new Regex(@"^      cancel-in-progress:\s*false\s*$", RegexOptions.Multiline), block);
        Assert.DoesNotMatch(new Regex(@"cancel-in-progress:\s*true"), source);
    }

    /// <summary>The job needs release-please and skips on the run that cut a
    /// release: that run merged the release PR, so there is no PR left to drain.</summary>
    [Fact]
    public void TheApiDrainJob_NeedsReleasePlease_AndSkipsWhenAReleaseWasCreated()
    {
        string job = ApiDrainJob();

        Assert.Matches(new Regex(@"^    needs:\s*release-please\s*$", RegexOptions.Multiline), job);
        Assert.True(
            Regex.IsMatch(job, @"^    if:.*needs\.release-please\.outputs\.release_created != 'true'", RegexOptions.Multiline),
            $"the `{JobKey}` job's `if:` must contain `needs.release-please.outputs.release_created != 'true'`. "
            + "The release run merged the PR it would drain; any other gate either drains a closed PR or never runs.\n"
            + $"  job:\n{job}");
    }

    /// <summary>The PR is found by its head branch. The action's PR output is set
    /// only on a run that created or updated the PR, so reading it would skip the
    /// drain on every other run. The lookup also keeps the rest of the release PR
    /// identity: opened by github-actions, and not from a fork whose branch shares
    /// the name. Commands only: a comment naming them proves nothing.</summary>
    [Fact]
    public void TheApiDrainJob_FindsThePrByHeadBranch()
    {
        string commands = string.Join("\n", CommandLines());

        foreach (string needle in new[]
                 {
                     $"gh pr list --head {ReleaseBranch}",
                     ".author.login == \"app/github-actions\"",
                     ".isCrossRepository == false",
                 })
        {
            Assert.True(commands.Contains(needle, StringComparison.Ordinal),
                $"no command in the `{JobKey}` job contains `{needle}`. The job finds the release PR with "
                + $"`gh pr list --head {ReleaseBranch}` and keeps only a PR opened by github-actions from this "
                + "repository; without that filter a fork PR whose branch shares the name counts as the release PR.");
        }
        Assert.False(ApiDrainJob().Contains("steps.release.outputs.pr", StringComparison.Ordinal),
            $"the `{JobKey}` job reads the release-please action's `pr` output. That output is empty on every "
            + "run that did not create or update the PR, so the drain would silently skip those runs.");
    }

    /// <summary>The job pushes with the workflow's own token and nothing else.
    /// The count must be at least one (the gh step's GH_TOKEN), so a reworded
    /// detector cannot pass over zero matches.</summary>
    [Fact]
    public void TheApiDrainJob_UsesNoSecretButGithubToken()
    {
        string job = ApiDrainJob();
        var refs = Regex.Matches(job, @"secrets\.([A-Za-z0-9_]+)").Select(m => m.Groups[1].Value).ToList();

        Assert.True(refs.Count > 0,
            $"found no `secrets.` reference in the `{JobKey}` job. The gh step reads GH_TOKEN from "
            + "secrets.GITHUB_TOKEN, so zero means the job changed shape or this detector went blind.");
        var others = refs.Where(r => r != "GITHUB_TOKEN").Distinct().ToList();
        Assert.True(others.Count == 0,
            $"the `{JobKey}` job references a secret other than GITHUB_TOKEN: {string.Join(", ", others)}. "
            + "The drain must not need a PAT, an App key or any stored secret.");
    }

    /// <summary>In order, over command lines only: apply, then collect every
    /// src/*/PublicAPI.Shipped.txt and fail on none, then build each one's
    /// library, then the release-notes parse check, then push, without force.
    /// Each needle must START a command line, so a step name, an echo string or a
    /// comment that mentions it cannot stand in for it.</summary>
    [Fact]
    public void TheApiDrainJob_BuildsAndParseChecksBeforePushing()
    {
        string[] lines = CommandLines();

        int First(string needle)
        {
            int at = Array.FindIndex(lines, l => l.StartsWith(needle, StringComparison.Ordinal));
            Assert.True(at >= 0, $"no command line in the `{JobKey}` job starts with `{needle}`.");
            return at;
        }

        int apply = First("dotnet run --no-build --project tools/BlazorNative.ApiDrain -c Release -- apply .");
        int glob = First("baselines=(src/*/PublicAPI.Shipped.txt)");
        int none = First("if [ \"${#baselines[@]}\" -eq 0 ]; then");
        int build = First("dotnet build \"$csproj\" -c Release");
        int parse = First("node scripts/commit-parse-check/check.js --title");
        int push = First("git push");

        Assert.True(lines[none].EndsWith("exit 1; fi", StringComparison.Ordinal),
            $"the `{JobKey}` job's empty-list check `{lines[none]}` does not end with `exit 1; fi`; "
            + "a drain that finds no baseline must fail, not build nothing and push.");
        Assert.True(apply < glob && glob < none && none < build && build < parse && parse < push,
            $"the `{JobKey}` job's steps are out of order: apply command {apply + 1}, baseline list command {glob + 1}, "
            + $"empty-list check command {none + 1}, dotnet build command {build + 1}, "
            + $"commit-parse-check command {parse + 1}, git push command {push + 1} (counted over the job's command lines). "
            + "The push must come after the drained baselines build and the commit message survives release-please's parser.");

        Assert.True(lines[push] == $"git push origin HEAD:{ReleaseBranch}",
            $"the `{JobKey}` job's push is `{lines[push]}`; it must be exactly `git push origin HEAD:{ReleaseBranch}`, "
            + "with no force: a forced push could overwrite a release-please rebuild that landed under the job.");
    }

    /// <summary>The working tree is filtered before the commit: anything but a
    /// modified src/*/PublicAPI baseline fails the job instead of riding along
    /// into a bot commit on the release PR.</summary>
    [Fact]
    public void TheApiDrainJob_FiltersTheWorkingTreeBeforeCommitting()
    {
        string[] lines = CommandLines();
        int filter = Array.FindIndex(lines, l => l.StartsWith(
            "unexpected=$(git status --porcelain --untracked-files=all | grep -v -E '^ M src/[^/]+/PublicAPI\\.(Shipped|Unshipped)\\.txt$'",
            StringComparison.Ordinal));
        int stop = Array.FindIndex(lines, l => l.StartsWith("if [ -n \"$unexpected\" ]; then", StringComparison.Ordinal) && l.EndsWith("exit 1; fi", StringComparison.Ordinal));
        int commit = Array.FindIndex(lines, l => l.StartsWith("git commit", StringComparison.Ordinal));
        Assert.True(filter >= 0 && stop >= 0 && commit >= 0 && filter < stop && stop < commit,
            $"the `{JobKey}` job must run the `git status --porcelain` baseline filter, then stop on anything it "
            + $"leaves, before `git commit`: filter command {filter + 1}, stop command {stop + 1}, commit command {commit + 1} "
            + "(0 means not found).");
    }

    /// <summary>No step and not the job may continue on error: a failed build or
    /// parse check would otherwise fall through to the push.</summary>
    [Fact]
    public void TheApiDrainJob_HasNoContinueOnError()
    {
        string[] hits = [.. CommandLines().Where(l => l.Contains("continue-on-error", StringComparison.Ordinal))];
        Assert.True(hits.Length == 0,
            $"the `{JobKey}` job sets `continue-on-error`: {string.Join(" | ", hits)}. A failed step would then let the push run.");
    }

    /// <summary>Every `if:` of the job runs only on success. always(), failure()
    /// or cancelled() would run a step, the push among them, after an earlier
    /// one failed. The count of `if:` keys proves the scan saw them.</summary>
    [Fact]
    public void TheApiDrainJob_NoIfRunsAfterAFailure()
    {
        string[] ifs = [.. CommandLines().Where(l => Regex.IsMatch(l, @"^(- )?if:"))];
        Assert.True(ifs.Length >= 8,
            $"found {ifs.Length} `if:` keys in the `{JobKey}` job; the job and its gated steps have at least 8. The scan went blind.");
        string[] bad = [.. ifs.Where(l => Regex.IsMatch(l, @"\b(always|failure|cancelled)\s*\("))];
        Assert.True(bad.Length == 0,
            $"the `{JobKey}` job has an `if:` that runs after a failure: {string.Join(" | ", bad)}.");
    }

    /// <summary>The job's lines with comments removed: whole-line comments are
    /// dropped, a trailing ` #...` comment is cut, and each line is trimmed.</summary>
    private static string[] CommandLines() =>
        [.. ApiDrainJob().Split('\n')
            .Where(l => !l.TrimStart().StartsWith('#'))
            .Select(l => Regex.Replace(l, @"\s+#.*$", "").Trim())
            .Where(l => l.Length > 0)];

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

    /// <summary>The `api-drain` job's text: from `  api-drain:` up to the next
    /// line at the jobs' own two-space indent (the next job, or the comment
    /// banner above it).</summary>
    private static string ApiDrainJob()
    {
        string[] lines = ReadWorkflow().Split('\n');
        int start = Array.FindIndex(lines, l => l == $"  {JobKey}:");
        Assert.True(start >= 0, $"{Workflow} has no `{JobKey}` job (no line reading `  {JobKey}:`).");
        int end = start + 1;
        while (end < lines.Length && !Regex.IsMatch(lines[end], @"^  \S")) end++;
        string job = string.Join("\n", lines[start..end]);
        Assert.True(job.Contains("runs-on:", StringComparison.Ordinal),
            $"the `{JobKey}` job block has no `runs-on:`; the slice is wrong or the job is empty.\n{job}");
        return job;
    }
}
