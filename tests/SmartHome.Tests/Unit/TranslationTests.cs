using SmartHome.Host;
using SmartHome.Tests.Infrastructure;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SmartHome.Tests.Unit;

/// <summary> The texts of the bot in the language of the real home: none is forgotten, none is left from an older version. </summary>
public class TranslationTests
{
    private static readonly string[] marks = ["⚠️", "🚨", "✅"];

    [Test]
    public void RealHome_EveryTextIsTranslated()
    {
        House.Real.EnsureAvailable();
        var translated = ConfigFiles.LoadTexts(Path.Combine(House.Real.HomeDirectory, ConfigFiles.Texts));
        var texts = TextsOfTheCode().Concat(Words()).ToHashSet();

        Assert.Multiple(() =>
        {
            Assert.That(texts.Except(translated.Keys), Is.Empty, $"not translated:\n{string.Join("\n", texts.Except(translated.Keys))}");
            Assert.That(translated.Keys.Except(texts), Is.Empty, "no longer in the code");
            // The marks are what the log tells a problem by.
            Assert.That(translated.Where(x => marks.Any(m => x.Key.Contains(m) != x.Value.Contains(m))).Select(x => x.Value), Is.Empty, "another mark");
        });
    }

    [TestCase("{0} of {1}", "{1}: {0}", true)]
    [TestCase("{0} of {1}", "{0}", true)]
    [TestCase("only {0}", "{0} {1}", false)]
    [TestCase("only {0}", "{0", false)]
    public void Translation_WithAValueTheTextDoesNotHave_Refused(string text, string translation, bool isGood)
    {
        var directory = TempDirectory.Create();
        var file = Path.Combine(directory, ConfigFiles.Texts);
        File.WriteAllText(file, $$"""{ "{{text}}": "{{translation}}" }""");

        Assert.That(() => ConfigFiles.LoadTexts(file), isGood ? Throws.Nothing : Throws.TypeOf<InvalidDataException>());
        TempDirectory.Delete(directory);
    }

    /// <summary> What the code puts together: the names of days and months, of the categories, and the errors that come from outside. </summary>
    private static IEnumerable<string> Words()
    {
        var format = CultureInfo.InvariantCulture.DateTimeFormat;
        return format.AbbreviatedDayNames.Concat(format.MonthNames).Concat(format.AbbreviatedMonthNames).Where(x => x != "")
                     .Concat(Enum.GetNames<Core.Notifications.NotificationCategory>())
                     .Concat(["m³", "kWh", "the state of the switches", "the automations", "the choice of the notifications", "the readings of the meters",
                              "An error occurred while sending the request."]);
    }

    /// <summary> <c>T($"…{value:0.#}…")</c> → <c>…{0:0.#}…</c>; a text of values and signs alone has nothing to translate. </summary>
    private static IEnumerable<string> TextsOfTheCode()
    {
        var files = Directory.GetFiles(Path.Combine(House.RepositoryDirectory(), "src"), "*.cs", SearchOption.AllDirectories)
                             .Where(x => !x.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));
        foreach (var code in files.Select(File.ReadAllText))
        {
            foreach (Match match in Regex.Matches(code, @"(?<![\w>])T\(\$"""))
            {
                var text = Read(code, match.Index + match.Length);
                if (Regex.Replace(text, @"\{[^}]*\}", "").Any(char.IsLetter))
                    yield return text;
            }
        }
    }

    private static string Read(string code, int at)
    {
        var text = new StringBuilder();
        for (var values = 0; code[at] != '"'; at++)
        {
            if (code[at] != '{')
            {
                text.Append(code[at]);
                continue;
            }

            // The end of the value and its format; a value may have strings and braces of its own.
            var (depth, start, inString, format) = (1, ++at, false, "");
            for (; depth > 0; at++)
            {
                if (code[at] == '"')
                    inString = !inString;
                else if (!inString && code[at] is '(' or '[' or '{')
                    depth++;
                else if (!inString && code[at] is ')' or ']' or '}')
                    depth--;
                else if (!inString && code[at] == ':' && depth == 1)
                    format = code[at..code.IndexOf('}', at)];
            }

            Assert.That(at, Is.GreaterThan(start));
            text.Append($"{{{values++}{format}}}");
            at--;
        }

        return text.ToString();
    }
}
