using System.Text;

namespace BlazorNative.ApiDrain;

public static class Program
{
    static int Main(string[] args) => Run(args);

    /// <summary>"apply &lt;repoRoot&gt;" writes the drained files; "check &lt;repoRoot&gt;" writes nothing and exits 1 if any pair would change. Exit 2 on a drain error.</summary>
    public static int Run(string[] args) => Run(args, Console.Out, Console.Error);

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr) =>
        Run(args, stdout, stderr, WriteUtf8NoBom);

    /// <summary>The seam for the write phase: tests inject a writer that fails on a chosen path, which no file lock can do portably.</summary>
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, Action<string, string> writeFile)
    {
        if (args.Length > 0 && args[0] == "guard") return Guard(args, stdout, stderr);

        if (args.Length != 2 || (args[0] != "apply" && args[0] != "check"))
        {
            stderr.WriteLine("usage: BlazorNative.ApiDrain apply|check <repoRoot> | guard <repoRoot> " + GuardUsage);
            return 2;
        }

        try
        {
            var evaluated = BaselineDrain.Evaluate(args[1]);
            bool anyChanged = evaluated.Any(e => e.Result.Changed);
            if (args[0] == "check") return anyChanged ? 1 : 0;

            foreach (var (pair, result) in evaluated)
            {
                if (!result.Changed) continue;
                WritePair(pair, result, writeFile);
                stdout.WriteLine($"{result.Package}: +{result.Added} -{result.Removed}");
            }

            return 0;
        }
        catch (Exception ex) when (ex is BaselineDrainException or IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine(ex.Message);
            return 2;
        }
    }

    private static void WriteUtf8NoBom(string path, string text) =>
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

    /// <summary>
    /// Writes Shipped then Unshipped. If either write fails, both files are put back as they were, so a
    /// retry sees the original pair instead of a duplicate-entry error. The restore is best effort and
    /// never replaces the original error.
    /// </summary>
    private static void WritePair(BaselinePair pair, DrainResult result, Action<string, string> writeFile)
    {
        byte[] shippedOriginal = File.ReadAllBytes(pair.ShippedPath);
        byte[] unshippedOriginal = File.ReadAllBytes(pair.UnshippedPath);
        try
        {
            writeFile(pair.ShippedPath, result.ShippedText);
            writeFile(pair.UnshippedPath, result.UnshippedText);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryRestore(pair.ShippedPath, shippedOriginal);
            TryRestore(pair.UnshippedPath, unshippedOriginal);
            throw;
        }
    }

    private static void TryRestore(string path, byte[] original)
    {
        try { File.WriteAllBytes(path, original); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private const string GuardUsage = "--changed-files <path> --added-files <path> --head-ref <ref> --author <login> --head-repo <repo> --base-repo <repo>";

    /// <summary>"guard": exit 0 when Ok, 1 with a GitHub error annotation on stdout when not, 2 on a usage or drain error.</summary>
    private static int Guard(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var opts = new Dictionary<string, string>(StringComparer.Ordinal);
        string[] required = ["--changed-files", "--added-files", "--head-ref", "--author", "--head-repo", "--base-repo"];
        bool valid = args.Length == 2 + required.Length * 2;
        for (int i = 2; valid && i < args.Length; i += 2)
            valid = required.Contains(args[i]) && opts.TryAdd(args[i], args[i + 1]);
        if (!valid)
        {
            stderr.WriteLine("usage: BlazorNative.ApiDrain guard <repoRoot> " + GuardUsage);
            return 2;
        }

        try
        {
            string repoRoot = args[1];
            bool isRelease = ReleasePrIdentity.IsReleasePr(opts["--head-ref"], opts["--author"], opts["--head-repo"], opts["--base-repo"]);
            string[]? changed = ReadList(opts["--changed-files"]);
            string[]? added = ReadList(opts["--added-files"]);
            // Only a release PR needs the tree read; an ordinary PR must not depend on it.
            bool drained = isRelease && BaselineDrain.IsDrained(repoRoot);

            // An added path is read from the checkout, which is the PR's merge result.
            string? ReadFromCheckout(string relative)
            {
                string full = Path.Combine(repoRoot, relative.Replace('/', Path.DirectorySeparatorChar));
                return File.Exists(full) ? File.ReadAllText(full) : null;
            }

            GuardResult result = ShippedGuard.Evaluate(changed, added, ReadFromCheckout, isRelease, drained);
            stdout.WriteLine(result.Ok ? result.Message : "::error::" + result.Message);
            return result.Ok ? 0 : 1;
        }
        catch (Exception ex) when (ex is BaselineDrainException or IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine(ex.Message);
            return 2;
        }
    }

    /// <summary>Non-blank lines of a path list, or null when the file is absent (the guard fails closed on null).</summary>
    private static string[]? ReadList(string path) =>
        File.Exists(path) ? File.ReadAllLines(path).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray() : null;
}
