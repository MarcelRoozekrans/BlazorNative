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
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>The relaunch allowlist has no stale entries.</summary>
public sealed class AndroidRecreatingTestsDriftTests
{
    /// <summary>The entries no .kt file backs: no file declares the class and, in the same file, the method.</summary>
    internal static List<string> Stale(IEnumerable<string> entries, IEnumerable<(string Name, string Text)> files)
    {
        var texts = files.Select(f => f.Text).ToList();
        return entries.Where(e => !Exists(e, texts)).ToList();
    }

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
        var entries = File.ReadAllLines(Path.Combine(root, ".github", "android-recreating-tests.txt"))
            .Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0]).ToList();

        Assert.True(entries.Count >= 11, $"only {entries.Count} allowlist entries parsed; the parse may be reading the wrong file.");
        Assert.Contains("RecreationAndroidTest.a_recreated_activity_never_shows_the_old_pages_frame", entries);

        var dir = Path.Combine(root, "src", "BlazorNative.Jni", "src", "androidTest");
        var files = Directory.EnumerateFiles(dir, "*.kt", SearchOption.AllDirectories)
            .Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f))).ToList();

        var stale = Stale(entries, files);
        Assert.True(stale.Count == 0,
            "these allowlist entries name tests that no longer exist (#582): " + string.Join(", ", stale)
            + ". Rename or remove them in .github/android-recreating-tests.txt.");
    }

    /// <summary>Non-vacuity: a renamed method and a moved class are both reported; a backticked and a plain name are found.</summary>
    [Fact]
    public void Stale_ReportsAPlantedRenamedMethod_AndAMovedClass()
    {
        (string, string)[] files =
        [
            ("A.kt", "class AAndroidTest {\n  @Test fun renamed_method() {}\n  @Test fun `a backticked name`() {}\n  @Test fun kept() {}\n}"),
            ("B.kt", "class BAndroidTest {\n  @Test fun on_another_class() {}\n}"),
        ];

        var stale = Stale(
        [
            "AAndroidTest.old_method",
            "AAndroidTest.kept",
            "AAndroidTest.a backticked name",
            "BAndroidTest.kept",
            "MissingClass.kept",
        ], files);

        Assert.Equal(["AAndroidTest.old_method", "BAndroidTest.kept", "MissingClass.kept"], stale);
    }
}
