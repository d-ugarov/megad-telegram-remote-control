using SmartHome.ScenarioDoc;
using SmartHome.Tests.Infrastructure;

namespace SmartHome.Tests.Unit;

/// <summary> The diagrams of the scenarios are drawn from the house files; the document of the real flat is kept up to date with them. </summary>
public class ScenarioDocTests
{
    [Test]
    public void Example_MatchesGolden() =>
        Golden.AssertMatches(House.Example, "scenarios.golden.md", ScenarioDocument.Generate(House.Example.HomeDirectory, new ScenarioLabels()).TrimEnd('\n').Split('\n'));

    [Test]
    public void RealHome_DocumentIsUpToDate()
    {
        House.Real.EnsureAvailable();
        var configs = Path.GetFullPath(Path.Combine(House.Real.HomeDirectory, "..", ".."));
        var document = File.ReadAllText(Directory.GetFiles(Path.Combine(configs, "docs"), "11 *.md").Single()).ReplaceLineEndings("\n");
        var labels = ScenarioLabels.Load(Path.Combine(configs, "config", "scenario-labels.json"));

        Assert.That(document, Is.EqualTo(ScenarioDocument.Replace(document, ScenarioDocument.Generate(House.Real.HomeDirectory, labels))),
                    "the house files have changed, draw the diagrams again: dotnet run --project tools/SmartHome.ScenarioDoc -- <config/home> <docs/11 ....md> <config/scenario-labels.json>");
    }
}
