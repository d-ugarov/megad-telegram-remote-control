using SmartHome.Core.Entities;
using System.Collections.Frozen;
using System.Globalization;

namespace SmartHome.Core.Common;

/// <summary>
/// Texts for people: the menu and the notifications. The code has them in English; a house may have them in its own language, in
/// texts.json of its settings: the English text with the values as <c>{0}</c> → the translation. What is not there stays English.
/// </summary>
public static class Texts
{
    private static IReadOnlyDictionary<string, string> translation = FrozenDictionary<string, string>.Empty;

    /// <summary> Once, at the start: one house - one language. </summary>
    public static void Use(IReadOnlyDictionary<string, string> texts) => translation = texts.ToFrozenDictionary();

    public static string T(FormattableString text) => string.Format(CultureInfo.InvariantCulture, Word(text.Format), text.GetArguments());

    /// <summary> A word that is not written in the code: a month, a category, a message of an exception. </summary>
    public static string Word(string text) => translation.GetValueOrDefault(text, text);

    public static string Of(OnOff state) => state == OnOff.On ? T($"on") : T($"off");

    /// <summary> Rounded up to a minute: "25 min", "1 h 5 min", "8 h". </summary>
    public static string Duration(TimeSpan value)
    {
        var minutes = (long)Math.Ceiling(value.TotalMinutes);

        return (minutes / 60, minutes % 60) switch
        {
            (0, <= 0) => T($"<1 min"),
            (0, var m) => T($"{m} min"),
            (var h, 0) => T($"{h} h"),
            (var h, var m) => T($"{h} h {m} min"),
        };
    }

    /// <summary> "Mon 12 Oct". </summary>
    public static string Day(DateOnly day) => $"{Word(day.ToString("ddd", CultureInfo.InvariantCulture))} {day.Day} {Word(day.ToString("MMM", CultureInfo.InvariantCulture))}";

    /// <summary> "October 2026". </summary>
    public static string Month(DateOnly day) => $"{Word(day.ToString("MMMM", CultureInfo.InvariantCulture))} {day.Year}";
}
