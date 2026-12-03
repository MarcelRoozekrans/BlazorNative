using System.Text.RegularExpressions;
using BlazorNative.Tests.Shared;

namespace BlazorNative.Runtime.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// AndroidRecreatingTestsDriftTests — the relaunch allowlist names only tests that exist (#582).
//
// .github/android-recreating-tests.txt lists the instrumented tests allowed to run on more than
// one MainActivity instance. A renamed or deleted test leaves a line that excuses nothing and
// reads as if it still did. The pin: every entry's Class.method is declared in a .kt file under
// src/BlazorNative.Jni/src/androidTest, as `class <Class>` and `fun <method>(` in the same file.
//
// WHAT THIS DOES NOT COVER (Rule 5):
//   - That the test still recreates or relaunches its activity; only that it exists.
//   - A class or fun declaration inside a comment or a string, which counts as found.
//   - A file that declares several classes: the method is matched against the whole file, so
//     a method that belongs to another class in the same file satisfies the entry. Not handled.
//   - The max-instances field, and the reason text; only the first field is read.
//   - An entry with a space in it. Both this parser and scripts/android-relaunch-check.sh split
//     a line on whitespace, so an entry cannot name a backticked method whose name has spaces;
//     such a test cannot be allowlisted at all.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>The relaunch allowlist has no stale entries.</summary>
public sealed class AndroidRecreatingTestsDriftTests
{
    /// <summary>The entries no .kt file backs: no file declares the class and, in the same file, the method.</summary>
    internal static List<string> Stale(IEnumerable<string> entries, IEnumerable<string> fileTexts)
    {
        var texts = fileTexts.ToList();
        return entries.Where(e => !Exists(e, texts)).ToList();
    }

    /// <summary>The first field of each entry line; blank, whitespace-only and # lines are skipped.</summary>
    internal static List<string> Entries(IEnumerable<string> lines) =>
        lines.Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0]).ToList();

    private static bool Exists(string entry, List<string> texts)
    {
        var dot = entry.IndexOf('.');
        if (dot <= 0 || dot == entry.Length - 1) return false;
        var cls = Regex.Escape(entry[..dot]);
        var method = Regex.Escape(entry[(dot + 1)..]);
        var classDecl = new Regex($@"\bclass\s+{cls}\b", RegexOptions.CultureInvariant);
        var funDecl = new Regex($@"\bfun\s+(`{method}`|{method})\s*\(", RegexOptions.CultureInvariant);
        return texts.Any(t => classDecl.IsMatch(t) && funDecl.IsMatch(t));
    }

    /// <summary>Every allowlisted test is still declared.</summary>
    [Fact]
    public void EveryAllowlistedTest_StillExists()
    {
        var root = BnRepo.Root();
        var entries = Entries(File.ReadAllLines(Path.Combine(root, ".github", "android-recreating-tests.txt")));

        Assert.True(entries.Count >= 11, $"only {entries.Count} allowlist entries parsed; the parse may be reading the wrong file.");
        Assert.Contains("RecreationAndroidTest.a_recreated_activity_never_shows_the_old_pages_frame", entries);

        var dir = Path.Combine(root, "src", "BlazorNative.Jni", "src", "androidTest");
        var files = Directory.EnumerateFiles(dir, "*.kt", SearchOption.AllDirectories)
            .Select(File.ReadAllText).ToList();

        var stale = Stale(entries, files);
        Assert.True(stale.Count == 0,
            "these allowlist entries name tests that no longer exist (#582): " + string.Join(", ", stale)
            + ". Rename or remove them in .github/android-recreating-tests.txt.");
    }

    /// <summary>Non-vacuity: a renamed method and a moved class are both reported; a backticked and a plain name are found.</summary>
    [Fact]
    public void Stale_ReportsAPlantedRenamedMethod_AndAMovedClass()
    {
        string[] files =
        [
            "class AAndroidTest {\n  @Test fun renamed_method() {}\n  @Test fun `kept_ticked`() {}\n  @Test fun kept() {}\n}",
            "class BAndroidTest {\n  @Test fun on_another_class() {}\n}",
        ];

        var stale = Stale(
        [
            "AAndroidTest.old_method",
            "AAndroidTest.kept",
            "AAndroidTest.kept_ticked",
            "BAndroidTest.kept",
            "MissingClass.kept",
        ], files);

        Assert.Equal(["AAndroidTest.old_method", "BAndroidTest.kept", "MissingClass.kept"], stale);
    }

    /// <summary>The parser skips comments and blanks and reads the first field through spaces, tabs and CRLF.</summary>
    [Fact]
    public void Entries_SkipsCommentsAndBlanks_AndTakesTheFirstFieldThroughTabsAndCrlf() =>
        Assert.Equal(["Foo.bar", "Baz.qux"],
            Entries(["# Format: Class.method <max>", "", "Foo.bar 2  # reason", "Baz.qux\t2\r", "   \t "]));
}
