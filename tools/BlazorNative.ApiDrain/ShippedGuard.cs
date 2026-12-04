namespace BlazorNative.ApiDrain;

public static class ReleasePrIdentity
{
    public const string Branch = "release-please--branches--main";
    public const string Author = "github-actions[bot]";

    /// <summary>True only when the head ref, the author and the same-repo head all hold.</summary>
    public static bool IsReleasePr(string headRef, string author, string headRepo, string baseRepo) =>
        headRef == Branch
        && author == Author
        && !string.IsNullOrEmpty(headRepo)
        && headRepo == baseRepo;
}

public sealed record GuardResult(bool Ok, string Message);

public static class ShippedGuard
{
    private const string FileName = "PublicAPI.Shipped.txt";

    /// <summary>
    /// Shipped baselines change only on the drained release PR, with one exception: an ordinary
    /// PR may ADD a PublicAPI.Shipped.txt that holds only the header line (a new package's empty
    /// record). <paramref name="addedPaths"/> lists the paths the PR adds; <paramref name="readFile"/>
    /// returns an added path's content in the checkout, or null when it cannot be read. A null
    /// list means that list could not be produced, which fails closed.
    /// </summary>
    public static GuardResult Evaluate(
        IReadOnlyList<string>? changedPaths,
        IReadOnlyList<string>? addedPaths,
        Func<string, string?> readFile,
        bool isReleasePr,
        bool releaseBranchDrained)
    {
        if (changedPaths is null)
            return new GuardResult(false, "cannot see the diff: the changed-files list is unavailable, so the Shipped baseline guard cannot run");
        if (addedPaths is null)
            return new GuardResult(false, "cannot see the diff: the added-files list is unavailable, so the Shipped baseline guard cannot run");

        // git quotes non-ASCII and special paths by default; a quoted line would slip past the match.
        if (changedPaths.Concat(addedPaths).Any(p => p.TrimStart().StartsWith('"')))
            return new GuardResult(false, "the changed-files or added-files list contains a quoted path, which cannot be matched reliably; produce it with git -c core.quotePath=false diff --name-only --no-renames");

        if (isReleasePr)
        {
            return releaseBranchDrained
                ? new GuardResult(true, "release PR: the API baselines are drained")
                : new GuardResult(false, "release PR: the API baselines are not drained; run the drain job (BlazorNative.ApiDrain apply) and push the result");
        }

        var added = new HashSet<string>(addedPaths.Select(Normalize), StringComparer.Ordinal);
        List<string> shipped = changedPaths.Select(Normalize).Where(IsShippedBaseline).Distinct(StringComparer.Ordinal).ToList();
        List<string> admitted = shipped.Where(p => added.Contains(p) && IsHeaderOnly(readFile(p))).ToList();
        List<string> rejected = shipped.Except(admitted, StringComparer.Ordinal).ToList();

        if (rejected.Count > 0)
        {
            return new GuardResult(false,
                "PublicAPI.Shipped.txt changes only on the release PR; remove these from this PR and edit PublicAPI.Unshipped.txt instead "
                + $"(a new package may add a PublicAPI.Shipped.txt holding only the line '{BaselineDrain.Header}'): "
                + string.Join(", ", rejected));
        }

        return admitted.Count == 0
            ? new GuardResult(true, "ordinary PR: no Shipped baseline changed")
            : new GuardResult(true, "ordinary PR: only new header-only Shipped baselines added: " + string.Join(", ", admitted));
    }

    /// <summary>
    /// Exactly the header line, with or without one trailing newline, after a BOM is dropped and
    /// CRLF becomes LF. The analyzer reads both forms alike, and the first drain rewrites the file
    /// to the canonical one.
    /// </summary>
    internal static bool IsHeaderOnly(string? content)
    {
        if (content is null) return false;
        string n = content.TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal);
        return n == BaselineDrain.Header || n == BaselineDrain.Header + "\n";
    }

    internal static string Normalize(string path) => path.Trim().Replace('\\', '/');

    /// <summary>Exactly <c>src/&lt;one segment&gt;/PublicAPI.Shipped.txt</c>, ordinal and case-sensitive.</summary>
    internal static bool IsShippedBaseline(string normalizedPath)
    {
        string[] parts = normalizedPath.Split('/');
        return parts.Length == 3 && parts[0] == "src" && parts[1].Length > 0 && parts[2] == FileName;
    }
}
