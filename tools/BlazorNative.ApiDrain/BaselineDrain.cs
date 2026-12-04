using System.Text;

namespace BlazorNative.ApiDrain;

public sealed record DrainResult(string Package, string ShippedText, string UnshippedText, int Added, int Removed, bool Changed);

public static class BaselineDrain
{
    public const string Header = "#nullable enable";

    private const string RemovedPrefix = "*REMOVED*";

    /// <summary>
    /// Pure drain of one package. Removals apply first, each needing an exact match in
    /// Shipped (the tilde of an oblivious line is part of the text); then the adds, each
    /// of which must be new. Output: header, entries sorted ordinally, LF, one trailing newline.
    /// </summary>
    public static DrainResult Drain(string package, string shippedText, string unshippedText)
    {
        string normShipped = Normalize(shippedText);
        string normUnshipped = Normalize(unshippedText);

        var shipped = new HashSet<string>(StringComparer.Ordinal);
        foreach (string line in Lines(normShipped))
        {
            if (!shipped.Add(line))
                throw new BaselineDrainException($"{package}: duplicate line in PublicAPI.Shipped.txt: {line}");
        }

        var adds = new List<string>();
        var removes = new List<string>();
        foreach (string line in Lines(normUnshipped))
        {
            if (line.StartsWith(RemovedPrefix, StringComparison.Ordinal)) removes.Add(line[RemovedPrefix.Length..]);
            else adds.Add(line);
        }

        foreach (string removed in removes)
        {
            if (!shipped.Remove(removed))
                throw new BaselineDrainException($"{package}: '{RemovedPrefix}{removed}' names no line in PublicAPI.Shipped.txt (the text must match exactly, including a leading '~')");
        }

        foreach (string add in adds)
        {
            if (!shipped.Add(add))
                throw new BaselineDrainException($"{package}: duplicate entry, already in PublicAPI.Shipped.txt: {add}");
        }

        var sorted = shipped.ToList();
        sorted.Sort(StringComparer.Ordinal);

        var sb = new StringBuilder(Header).Append('\n');
        foreach (string line in sorted)
            sb.Append(line).Append('\n');

        string newShipped = sb.ToString();
        string newUnshipped = Header + "\n";
        bool changed = newShipped != normShipped || newUnshipped != normUnshipped;
        return new DrainResult(package, newShipped, newUnshipped, adds.Count, removes.Count, changed);
    }

    /// <summary>True when no discovered pair would change.</summary>
    public static bool IsDrained(string repoRoot) =>
        Evaluate(repoRoot).All(e => !e.Result.Changed);

    internal static IReadOnlyList<(BaselinePair Pair, DrainResult Result)> Evaluate(string repoRoot)
    {
        var list = new List<(BaselinePair, DrainResult)>();
        foreach (BaselinePair pair in BaselineDiscovery.Find(repoRoot))
            list.Add((pair, Drain(pair.Package, File.ReadAllText(pair.ShippedPath), File.ReadAllText(pair.UnshippedPath))));
        return list;
    }

    private static string Normalize(string text) =>
        text.TrimStart('\uFEFF').Replace("\r\n", "\n");

    private static IEnumerable<string> Lines(string normalized)
    {
        foreach (string raw in normalized.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line) || line == Header) continue;
            yield return line;
        }
    }
}
