using System.Text;
using BlazorNative.ApiDrain;
using BlazorNative.Tests.Shared;
using Xunit;

namespace BlazorNative.Runtime.Tests;

/// <summary>Phase 19.8: the per-release API baseline drain (tools/BlazorNative.ApiDrain).</summary>
public sealed class ApiDrainTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "apidrain-" + Guid.NewGuid().ToString("N"));

    public ApiDrainTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void WritePair(string package, string? shipped, string? unshipped, Encoding? enc = null)
    {
        string dir = Path.Combine(_root, "src", package);
        Directory.CreateDirectory(dir);
        enc ??= new UTF8Encoding(false);
        if (shipped is not null) File.WriteAllText(Path.Combine(dir, "PublicAPI.Shipped.txt"), shipped, enc);
        if (unshipped is not null) File.WriteAllText(Path.Combine(dir, "PublicAPI.Unshipped.txt"), unshipped, enc);
    }

    [Fact]
    public void Drain_AddsUnshippedLinesToShipped()
    {
        DrainResult r = BaselineDrain.Drain("P", "#nullable enable\nA.B() -> void\n", "#nullable enable\nA.C() -> void\n");
        Assert.Equal("#nullable enable\nA.B() -> void\nA.C() -> void\n", r.ShippedText);
        Assert.Equal(1, r.Added);
        Assert.Equal(0, r.Removed);
        Assert.True(r.Changed);
    }

    [Fact]
    public void Drain_RemovesShippedLineNamedByRemovedEntry()
    {
        DrainResult r = BaselineDrain.Drain("P", "#nullable enable\nA.B() -> void\nA.C() -> void\n", "#nullable enable\n*REMOVED*A.B() -> void\n");
        Assert.Equal("#nullable enable\nA.C() -> void\n", r.ShippedText);
        Assert.Equal(1, r.Removed);
        Assert.Equal(0, r.Added);
    }

    [Fact]
    public void Drain_RemovedEntryMatchesTextExactly_IncludingTilde()
    {
        var ex = Assert.Throws<BaselineDrainException>(() =>
            BaselineDrain.Drain("PkgX", "#nullable enable\n~A.B() -> void\n", "#nullable enable\n*REMOVED*A.B() -> void\n"));
        Assert.Contains("PkgX", ex.Message);
        Assert.Contains("A.B() -> void", ex.Message);
    }

    [Fact]
    public void Drain_OrphanRemovedEntry_Throws()
    {
        var ex = Assert.Throws<BaselineDrainException>(() =>
            BaselineDrain.Drain("PkgY", "#nullable enable\n", "#nullable enable\n*REMOVED*Gone.Thing -> int\n"));
        Assert.Contains("PkgY", ex.Message);
        Assert.Equal(1, ex.Message.Split("Gone.Thing -> int").Length - 1);
    }

    [Fact]
    public void Drain_LineAlreadyInShipped_ThrowsAsDuplicate()
    {
        var ex = Assert.Throws<BaselineDrainException>(() =>
            BaselineDrain.Drain("PkgZ", "#nullable enable\nA.B() -> void\n", "#nullable enable\nA.B() -> void\n"));
        Assert.Contains("PkgZ", ex.Message);
        Assert.Contains("A.B() -> void", ex.Message);
        Assert.Contains("duplicate", ex.Message);
    }

    [Fact]
    public void Drain_KeepsObliviousTildeLinesVerbatim()
    {
        DrainResult r = BaselineDrain.Drain("P", "#nullable enable\n", "#nullable enable\n~A.D -> object\n");
        Assert.Equal("#nullable enable\n~A.D -> object\n", r.ShippedText);
    }

    [Fact]
    public void Drain_SkipsBlankLines()
    {
        DrainResult r = BaselineDrain.Drain("P", "#nullable enable\n", "#nullable enable\n\n   \nA.X -> int\n\t\n");
        Assert.Equal("#nullable enable\nA.X -> int\n", r.ShippedText);
        Assert.Equal(1, r.Added);
    }

    [Fact]
    public void Drain_WritesHeaderFirst_SortedOrdinal_LfTrailingNewline()
    {
        DrainResult r = BaselineDrain.Drain("P", "#nullable enable\nb\nB\n", "#nullable enable\na\n");
        Assert.Equal("#nullable enable\nB\na\nb\n", r.ShippedText);
        Assert.Equal("#nullable enable\n", r.UnshippedText);
    }

    [Fact]
    public void Drain_SecondRun_ChangesNothing()
    {
        DrainResult first = BaselineDrain.Drain("P", "#nullable enable\nA\n", "#nullable enable\nC\n*REMOVED*A\n");
        DrainResult second = BaselineDrain.Drain("P", first.ShippedText, first.UnshippedText);
        Assert.False(second.Changed);
        Assert.Equal(0, second.Added);
        Assert.Equal(0, second.Removed);
    }

    [Fact]
    public void Check_IgnoresCrlfAndBom_OnInput()
    {
        string shipped = "\uFEFF#nullable enable\r\nA\r\nB\r\n";
        string unshipped = "\uFEFF#nullable enable\r\n";
        Assert.False(BaselineDrain.Drain("P", shipped, unshipped).Changed);
    }

    [Fact]
    public void Discover_FindsEveryPairUnderSrc()
    {
        WritePair("P2", "#nullable enable\n", "#nullable enable\n");
        WritePair("P1", "#nullable enable\n", "#nullable enable\n");
        Directory.CreateDirectory(Path.Combine(_root, "src", "NoBaselines"));
        IReadOnlyList<BaselinePair> pairs = BaselineDiscovery.Find(_root);
        Assert.Equal(new[] { "P1", "P2" }, pairs.Select(p => p.Package));
        Assert.EndsWith("PublicAPI.Shipped.txt", pairs[0].ShippedPath);
        Assert.EndsWith("PublicAPI.Unshipped.txt", pairs[0].UnshippedPath);
    }

    /// <summary>A package directory with only one of the two baselines is broken, not
    /// "not a package": skipping it would leave its API undrained with no error.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Discover_LoneBaselineFile_ThrowsNamingTheDirectory(bool shippedOnly)
    {
        WritePair("P1", "#nullable enable\n", "#nullable enable\n");
        WritePair("PLone", shippedOnly ? "#nullable enable\n" : null, shippedOnly ? null : "#nullable enable\n");
        var ex = Assert.Throws<BaselineDrainException>(() => BaselineDiscovery.Find(_root));
        Assert.Contains("PLone", ex.Message);
        Assert.Contains(shippedOnly ? "PublicAPI.Unshipped.txt" : "PublicAPI.Shipped.txt", ex.Message);
    }

    [Fact]
    public void Discover_ZeroPairs_Throws()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src", "Empty"));
        Assert.Throws<BaselineDrainException>(() => BaselineDiscovery.Find(_root));
    }

    [Fact]
    public void Cli_Check_ExitsOneWhenUndrained_ZeroWhenDrained()
    {
        WritePair("P", "#nullable enable\nA\n", "#nullable enable\nB\n");
        Assert.Equal(1, Program.Run(["check", _root]));
        Assert.Equal("#nullable enable\nB\n", File.ReadAllText(Path.Combine(_root, "src", "P", "PublicAPI.Unshipped.txt")));
        Assert.Equal(0, Program.Run(["apply", _root]));
        Assert.Equal(0, Program.Run(["check", _root]));
    }

    [Fact]
    public void Cli_Apply_WritesNoBom()
    {
        WritePair("P", "#nullable enable\nA\n", "#nullable enable\nB\n", new UTF8Encoding(true));
        Assert.Equal(0, Program.Run(["apply", _root]));
        foreach (string name in new[] { "PublicAPI.Shipped.txt", "PublicAPI.Unshipped.txt" })
        {
            byte[] bytes = File.ReadAllBytes(Path.Combine(_root, "src", "P", name));
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, name);
            Assert.DoesNotContain((byte)'\r', bytes);
        }
        Assert.Equal("#nullable enable\nA\nB\n", File.ReadAllText(Path.Combine(_root, "src", "P", "PublicAPI.Shipped.txt")));
    }

    [Fact]
    public void Cli_Apply_ExitsTwoOnDrainError_WithMessageOnStderr()
    {
        WritePair("PkgE", "#nullable enable\n", "#nullable enable\n*REMOVED*Nope\n");
        var (code, _, err) = RunCli("apply", _root);
        Assert.Equal(2, code);
        Assert.Contains("PkgE", err);
        Assert.Contains("Nope", err);
    }

    [Fact]
    public void Cli_Apply_PrintsOneExactLinePerChangedPackage()
    {
        WritePair("P1", "#nullable enable\nA\nB\n", "#nullable enable\nC\nD\n*REMOVED*A\n");
        WritePair("P2", "#nullable enable\nX\n", "#nullable enable\n");
        WritePair("P3", "#nullable enable\n", "#nullable enable\nY\n");
        var (code, output, err) = RunCli("apply", _root);
        Assert.Equal(0, code);
        Assert.Equal("P1: +2 -1\nP3: +1 -0\n", output.Replace("\r\n", "\n"));
        Assert.Equal("", err);
    }

    [Theory]
    [InlineData]
    [InlineData("apply")]
    [InlineData("frobnicate", "x")]
    [InlineData("apply", "a", "b")]
    public void Cli_UsageError_ExitsTwoWithUsageOnStderr(params string[] args)
    {
        var (code, output, err) = RunCli(args);
        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains("usage:", err);
    }

    [Fact]
    public void Cli_Apply_IoFailure_ExitsTwoWithMessageOnStderr()
    {
        WritePair("PkgW", "#nullable enable\nA\n", "#nullable enable\nB\n");
        string shipped = Path.Combine(_root, "src", "PkgW", "PublicAPI.Shipped.txt");
        // An exclusive hold makes the drain's access to the file fail with an IOException
        // on every platform (Windows share modes; .NET emulates FileShare.None with flock on Unix).
        using var hold = new FileStream(shipped, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var (code, _, err) = RunCli("apply", _root);
        Assert.Equal(2, code);
        Assert.Contains("PublicAPI.Shipped.txt", err);
    }

    [Fact]
    public void Cli_Apply_WriteFailure_LeavesPairIntactAndRetrySucceeds()
    {
        WritePair("PkgT", "#nullable enable\nA\n", "#nullable enable\nB\n");
        string shipped = Path.Combine(_root, "src", "PkgT", "PublicAPI.Shipped.txt");
        string unshipped = Path.Combine(_root, "src", "PkgT", "PublicAPI.Unshipped.txt");
        byte[] shippedBefore = File.ReadAllBytes(shipped);
        byte[] unshippedBefore = File.ReadAllBytes(unshipped);

        // A shared read hold does not block a write on Linux (.NET takes only a shared flock for it),
        // so the failing write is injected: Shipped is written, then Unshipped throws.
        var o = new StringWriter();
        var e = new StringWriter();
        int code = Program.Run(["apply", _root], o, e, (path, text) =>
        {
            if (path == unshipped) throw new IOException("injected write failure: " + path);
            File.WriteAllText(path, text);
        });
        Assert.Equal(2, code);
        Assert.Contains("PublicAPI.Unshipped.txt", e.ToString());

        Assert.Equal(shippedBefore, File.ReadAllBytes(shipped));
        Assert.Equal(unshippedBefore, File.ReadAllBytes(unshipped));

        var (retryCode, retryOut, _) = RunCli("apply", _root);
        Assert.Equal(0, retryCode);
        Assert.Equal("PkgT: +1 -0\n", retryOut.Replace("\r\n", "\n"));
        Assert.Equal("#nullable enable\nA\nB\n", File.ReadAllText(shipped));
        Assert.Equal("#nullable enable\n", File.ReadAllText(unshipped));
    }

    [Fact]
    public void Drain_DuplicateLineInShipped_Throws()
    {
        var ex = Assert.Throws<BaselineDrainException>(() =>
            BaselineDrain.Drain("PkgD", "#nullable enable\nA.B\nA.B\n", "#nullable enable\n"));
        Assert.Contains("PkgD", ex.Message);
        Assert.Contains("A.B", ex.Message);
    }

    private static (int Code, string Out, string Err) RunCli(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        int code = Program.Run(args, o, e);
        return (code, o.ToString(), e.ToString());
    }

    [Fact]
    public void IsDrained_FalseWhenAnyPairWouldChange_TrueAfterApply()
    {
        WritePair("P1", "#nullable enable\nA\n", "#nullable enable\n");
        WritePair("P2", "#nullable enable\nA\n", "#nullable enable\nB\n");
        Assert.False(BaselineDrain.IsDrained(_root));
        Assert.Equal(0, Program.Run(["apply", _root]));
        Assert.True(BaselineDrain.IsDrained(_root));
    }

    [Fact]
    public void RealTree_DrainsWithoutError()
    {
        IReadOnlyList<BaselinePair> pairs = BaselineDiscovery.Find(BnRepo.Root());
        Assert.True(pairs.Count >= 7, $"found {pairs.Count} pairs");
        foreach (BaselinePair pair in pairs)
            BaselineDrain.Drain(pair.Package, File.ReadAllText(pair.ShippedPath), File.ReadAllText(pair.UnshippedPath));
    }
}
