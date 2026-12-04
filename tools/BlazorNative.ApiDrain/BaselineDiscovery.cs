namespace BlazorNative.ApiDrain;

/// <summary>One package's baseline files. <paramref name="Package"/> is the directory name under src/.</summary>
public sealed record BaselinePair(string Package, string ShippedPath, string UnshippedPath);

public sealed class BaselineDrainException(string message) : Exception(message);

public static class BaselineDiscovery
{
    /// <summary>Every src/*/PublicAPI.Unshipped.txt with a sibling PublicAPI.Shipped.txt, ordered by package (ordinal).</summary>
    public static IReadOnlyList<BaselinePair> Find(string repoRoot)
    {
        string src = Path.Combine(repoRoot, "src");
        var pairs = new List<BaselinePair>();
        if (Directory.Exists(src))
        {
            foreach (string dir in Directory.GetDirectories(src))
            {
                string unshipped = Path.Combine(dir, "PublicAPI.Unshipped.txt");
                string shipped = Path.Combine(dir, "PublicAPI.Shipped.txt");
                if (File.Exists(unshipped) && File.Exists(shipped))
                    pairs.Add(new BaselinePair(Path.GetFileName(dir), shipped, unshipped));
            }
        }

        if (pairs.Count == 0)
            throw new BaselineDrainException($"No src/*/PublicAPI.Unshipped.txt with a sibling PublicAPI.Shipped.txt found under '{repoRoot}'.");

        pairs.Sort((a, b) => string.CompareOrdinal(a.Package, b.Package));
        return pairs;
    }
}
