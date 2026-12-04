using System.Text;

namespace BlazorNative.ApiDrain;

public static class Program
{
    static int Main(string[] args) => Run(args);

    /// <summary>"apply &lt;repoRoot&gt;" writes the drained files; "check &lt;repoRoot&gt;" writes nothing and exits 1 if any pair would change. Exit 2 on a drain error.</summary>
    public static int Run(string[] args)
    {
        if (args.Length != 2 || (args[0] != "apply" && args[0] != "check"))
        {
            Console.Error.WriteLine("usage: BlazorNative.ApiDrain apply|check <repoRoot>");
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
                Console.WriteLine($"{result.Package}: +{result.Added} -{result.Removed}");
            }

            return 0;
        }
        catch (BaselineDrainException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }
}
