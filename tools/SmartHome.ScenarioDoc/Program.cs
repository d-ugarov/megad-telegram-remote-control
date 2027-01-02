using System.Text;

namespace SmartHome.ScenarioDoc;

// Draws the scenarios of the house files as Mermaid diagrams: what depends on what and what turns what on. The part of the document
// between the markers is replaced, the rest is written by hand. Run after every change of the house files; a test fails when the
// document is out of date.
//
//   dotnet run --project tools/SmartHome.ScenarioDoc -- <directory of the house files> <document.md> [labels.json]
internal static class Cli
{
    public static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: <directory of the house files> <document.md> [labels.json]");
            return 2;
        }

        var generated = ScenarioDocument.Generate(args[0], ScenarioLabels.Load(args.ElementAtOrDefault(2)));
        var old = File.Exists(args[1]) ? File.ReadAllText(args[1]) : $"{ScenarioDocument.Begin}\n{ScenarioDocument.End}\n";
        File.WriteAllText(args[1], ScenarioDocument.Replace(old, generated), new UTF8Encoding(false));

        Console.WriteLine($"Written to {Path.GetFullPath(args[1])}");
        return 0;
    }
}
