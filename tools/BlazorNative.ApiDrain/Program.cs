using System.Text;

namespace BlazorNative.ApiDrain;

public static class Program
{
    static int Main(string[] args) => Run(args);

    /// <summary>"apply &lt;repoRoot&gt;" writes the drained files; "check &lt;repoRoot&gt;" writes nothing and exits 1 if any pair would change. Exit 2 on a drain error.</summary>
    public static int Run(string[] args) => Run(args, Console.Out, Console.Error);

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length != 2 || (args[0] != "apply" && args[0] != "check"))
        {
            stderr.WriteLine("usage: BlazorNative.ApiDrain apply|check <repoRoot>");
            return 2;
        }

        try
        {
            var evaluated = BaselineDrain.Evaluate(args[1]);
            bool anyChanged = evaluated.Any(e => e.Result.Changed);
            if (args[0] == "check") return anyChanged ? 1 : 0;

            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            foreach (var (pair, result) in evaluated)
            {
                if (!result.Changed) continue;
                File.WriteAllText(pair.ShippedPath, result.ShippedText, utf8);
                File.WriteAllText(pair.UnshippedPath, result.UnshippedText, utf8);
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
}
