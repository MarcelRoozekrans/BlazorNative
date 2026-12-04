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
    /// Shipped baselines change only on the drained release PR. A null list means the diff
    /// could not be read, which fails closed.
    /// </summary>
    public static GuardResult Evaluate(IReadOnlyList<string>? changedPaths, bool isReleasePr, bool releaseBranchDrained)
    {
        if (changedPaths is null)
            return new GuardResult(false, "cannot see the diff: the changed-files list is unavailable, so the Shipped baseline guard cannot run");

        // git quotes non-ASCII and special paths by default; a quoted line would slip past the match.
        if (changedPaths.Any(p => p.TrimStart().StartsWith('"')))
            return new GuardResult(false, "the changed-files list contains a quoted path, which cannot be matched reliably; produce it with git -c core.quotePath=false diff --name-only --no-renames");

        if (isReleasePr)
        {
            return releaseBranchDrained
                ? new GuardResult(true, "release PR: the API baselines are drained")
                : new GuardResult(false, "release PR: the API baselines are not drained; run the drain job (BlazorNative.ApiDrain apply) and push the result");
        }

        List<string> shipped = changedPaths.Select(Normalize).Where(IsShippedBaseline).Distinct(StringComparer.Ordinal).ToList();
        return shipped.Count == 0
            ? new GuardResult(true, "ordinary PR: no Shipped baseline changed")
            : new GuardResult(false, "PublicAPI.Shipped.txt changes only on the release PR; remove these from this PR and edit PublicAPI.Unshipped.txt instead: " + string.Join(", ", shipped));
    }

    internal static string Normalize(string path) => path.Trim().Replace('\\', '/');

    /// <summary>Exactly <c>src/&lt;one segment&gt;/PublicAPI.Shipped.txt</c>, ordinal and case-sensitive.</summary>
    internal static bool IsShippedBaseline(string normalizedPath)
    {
        string[] parts = normalizedPath.Split('/');
        return parts.Length == 3 && parts[0] == "src" && parts[1].Length > 0 && parts[2] == FileName;
    }
}
