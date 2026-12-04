using System.Text;
using BlazorNative.ApiDrain;
using Xunit;

namespace BlazorNative.Runtime.Tests;

/// <summary>Phase 19.8: the Shipped-baseline guard (tools/BlazorNative.ApiDrain, guard mode).</summary>
public sealed class ApiDrainGuardTests : IDisposable
{
    private const string ShippedCore = "src/BlazorNative.Core/PublicAPI.Shipped.txt";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "apiguard-" + Guid.NewGuid().ToString("N"));

    public ApiDrainGuardTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("release-please--branches--main", "github-actions[bot]", "o/r", "o/r", true)]
    [InlineData("feature/x", "github-actions[bot]", "o/r", "o/r", false)]
    [InlineData("release-please--branches--main", "marcel", "o/r", "o/r", false)]
    [InlineData("release-please--branches--main", "github-actions[bot]", "fork/r", "o/r", false)]
    public void IsReleasePr_RequiresBranchAuthorAndSameRepo(string head, string author, string headRepo, string baseRepo, bool expected) =>
        Assert.Equal(expected, ReleasePrIdentity.IsReleasePr(head, author, headRepo, baseRepo));

    [Fact]
    public void Guard_OrdinaryPr_ShippedChange_Fails()
    {
        GuardResult r = ShippedGuard.Evaluate(["README.md", ShippedCore], isReleasePr: false, releaseBranchDrained: true);
        Assert.False(r.Ok);
        Assert.Contains(ShippedCore, r.Message);
        Assert.DoesNotContain("README.md", r.Message);
    }

    [Fact]
    public void Guard_OrdinaryPr_DeletedShipped_Fails()
    {
        // A deletion appears in `git diff --name-only --no-renames` like any other change.
        GuardResult r = ShippedGuard.Evaluate(["src/Gone/PublicAPI.Shipped.txt"], false, true);
        Assert.False(r.Ok);
        Assert.Contains("src/Gone/PublicAPI.Shipped.txt", r.Message);
    }

    [Fact]
    public void Guard_OrdinaryPr_BackslashPath_StillCaught()
    {
        Assert.False(ShippedGuard.Evaluate(["src\\BlazorNative.Core\\PublicAPI.Shipped.txt"], false, true).Ok);
    }

    [Theory]
    [InlineData("src/BlazorNative.Core/PublicAPI.Unshipped.txt")]
    [InlineData("src/BlazorNative.Core/Sub/PublicAPI.Shipped.txt")]
    [InlineData("tests/x/PublicAPI.Shipped.txt")]
    [InlineData("src/BlazorNative.Core/publicapi.shipped.txt")]
    [InlineData("src/PublicAPI.Shipped.txt")]
    public void Guard_OrdinaryPr_NonBaselinePaths_Pass(string path) =>
        Assert.True(ShippedGuard.Evaluate([path], false, true).Ok);

    [Fact]
    public void Guard_OrdinaryPr_UnshippedChangeOnly_Passes()
    {
        Assert.True(ShippedGuard.Evaluate(["src/BlazorNative.Core/PublicAPI.Unshipped.txt", "src/A.cs"], false, false).Ok);
        Assert.True(ShippedGuard.Evaluate([], false, false).Ok);
    }

    [Fact]
    public void Guard_ReleasePr_ShippedChange_Drained_Passes() =>
        Assert.True(ShippedGuard.Evaluate([ShippedCore], isReleasePr: true, releaseBranchDrained: true).Ok);

    [Fact]
    public void Guard_ReleasePr_Undrained_Fails()
    {
        GuardResult r = ShippedGuard.Evaluate([ShippedCore], isReleasePr: true, releaseBranchDrained: false);
        Assert.False(r.Ok);
        Assert.Contains("drain", r.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Guard_NullChangedList_Fails()
    {
        GuardResult r = ShippedGuard.Evaluate(null, isReleasePr: true, releaseBranchDrained: true);
        Assert.False(r.Ok);
        Assert.Contains("diff", r.Message);
    }

    private void WritePair(string package, string shipped, string unshipped)
    {
        string dir = Path.Combine(_root, "src", package);
        Directory.CreateDirectory(dir);
        var enc = new UTF8Encoding(false);
        File.WriteAllText(Path.Combine(dir, "PublicAPI.Shipped.txt"), shipped, enc);
        File.WriteAllText(Path.Combine(dir, "PublicAPI.Unshipped.txt"), unshipped, enc);
    }

    private string Changed(string? content)
    {
        string path = Path.Combine(_root, "changed.txt");
        if (content is not null) File.WriteAllText(path, content);
        return path;
    }

    private static (int Code, string Out, string Err) RunCli(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        int code = Program.Run(args, o, e);
        return (code, o.ToString(), e.ToString());
    }

    private string[] GuardArgs(string changedFile, string head, string author, string headRepo = "o/r") =>
        ["guard", _root, "--changed-files", changedFile, "--head-ref", head, "--author", author, "--head-repo", headRepo, "--base-repo", "o/r"];

    [Fact]
    public void Cli_Guard_ExitsOneOnShippedEdit()
    {
        var (code, output, err) = RunCli(GuardArgs(Changed("README.md\r\nsrc\\Core\\PublicAPI.Shipped.txt\r\n"), "feature/x", "marcel"));
        Assert.Equal(1, code);
        Assert.StartsWith("::error::", output);
        Assert.Contains("src/Core/PublicAPI.Shipped.txt", output);
        Assert.Equal("", err);
    }

    [Fact]
    public void Cli_Guard_EmptyChangedFile_Passes()
    {
        var (code, output, _) = RunCli(GuardArgs(Changed(""), "feature/x", "marcel"));
        Assert.Equal(0, code);
        Assert.DoesNotContain("::error::", output);
        Assert.NotEqual("", output.Trim());
    }

    [Fact]
    public void Cli_Guard_MissingChangedFile_Fails()
    {
        var (code, output, _) = RunCli(GuardArgs(Path.Combine(_root, "nope.txt"), "feature/x", "marcel"));
        Assert.Equal(1, code);
        Assert.StartsWith("::error::", output);
    }

    [Fact]
    public void Cli_Guard_ReleasePr_UndrainedTree_Fails_DrainedTree_Passes()
    {
        WritePair("P", "#nullable enable\nA\n", "#nullable enable\nB\n");
        string changed = Changed("src/P/PublicAPI.Shipped.txt\n");
        var args = GuardArgs(changed, "release-please--branches--main", "github-actions[bot]");
        Assert.Equal(1, RunCli(args).Code);
        Assert.Equal(0, Program.Run(["apply", _root], TextWriter.Null, TextWriter.Null));
        var (code, output, _) = RunCli(args);
        Assert.Equal(0, code);
        Assert.DoesNotContain("::error::", output);
    }

    [Fact]
    public void Cli_Guard_OrdinaryPr_DoesNotNeedAReadableTree()
    {
        // No baselines exist under _root; an ordinary PR must not depend on the drain check.
        var (code, _, _) = RunCli(GuardArgs(Changed("src/A.cs\n"), "feature/x", "marcel"));
        Assert.Equal(0, code);
    }

    [Fact]
    public void Cli_Guard_MissingOption_ExitsTwoWithUsage()
    {
        var (code, output, err) = RunCli("guard", _root, "--changed-files", Changed(""));
        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains("usage:", err);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Guard_QuotedPath_FailsClosed(bool isReleasePr)
    {
        GuardResult r = ShippedGuard.Evaluate(["\"src/F\\303\\266/PublicAPI.Shipped.txt\""], isReleasePr, releaseBranchDrained: true);
        Assert.False(r.Ok);
        Assert.Contains("core.quotePath=false", r.Message);
    }

    [Fact]
    public void Cli_Guard_QuotedPathLine_ExitsOneWithAnnotation()
    {
        var (code, output, _) = RunCli(GuardArgs(Changed("\"src/F\\303\\266/PublicAPI.Shipped.txt\"\n"), "feature/x", "marcel"));
        Assert.Equal(1, code);
        Assert.StartsWith("::error::", output);
        Assert.Contains("core.quotePath=false", output);
    }

    [Fact]
    public void Cli_Guard_DuplicateOption_ExitsTwoWithUsage()
    {
        var (code, output, err) = RunCli("guard", _root, "--changed-files", Changed(""), "--head-ref", "a", "--author", "b", "--head-repo", "o/r", "--head-repo", "o/r");
        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains("usage:", err);
    }

    [Fact]
    public void Cli_Guard_UnknownOption_ExitsTwoWithUsage()
    {
        var (code, output, err) = RunCli("guard", _root, "--changed-files", Changed(""), "--head-ref", "a", "--author", "b", "--head-repo", "o/r", "--bogus", "o/r");
        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains("usage:", err);
    }

    [Fact]
    public void Cli_Guard_ReleaseBranchWithWrongAuthor_ShippedEdit_ExitsOne()
    {
        var (code, output, _) = RunCli(GuardArgs(Changed("src/P/PublicAPI.Shipped.txt\n"), "release-please--branches--main", "marcel"));
        Assert.Equal(1, code);
        Assert.StartsWith("::error::", output);
        Assert.Contains("src/P/PublicAPI.Shipped.txt", output);
    }

    [Fact]
    public void Cli_Guard_ReleaseBranchFromFork_ShippedEdit_ExitsOne()
    {
        var (code, output, _) = RunCli(GuardArgs(Changed("src/P/PublicAPI.Shipped.txt\n"), "release-please--branches--main", "github-actions[bot]", headRepo: "fork/r"));
        Assert.Equal(1, code);
        Assert.StartsWith("::error::", output);
        Assert.Contains("src/P/PublicAPI.Shipped.txt", output);
    }
}
