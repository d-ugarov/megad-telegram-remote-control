using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmartHome.ScenarioDoc;

/// <summary> The words of the document; another language is a JSON file with the same names. </summary>
internal sealed record ScenarioLabels
{
    public string Notice { get; init; } = "Generated from the house files, do not edit by hand.";
    public string Buttons { get; init; } = "Buttons";
    public string Automations { get; init; } = "Automations";
    public string Schedules { get; init; } = "Schedules";
    public string AutoOff { get; init; } = "Auto-off";
    public string AutoOffAfter { get; init; } = "Left on for";
    public string Devices { get; init; } = "What controls each device";
    public string Device { get; init; } = "Device";
    public string ByButtons { get; init; } = "Buttons";
    public string ByAutomations { get; init; } = "Automations and schedules";
    public string Press { get; init; } = "press";
    public string Click { get; init; } = "click";
    public string Release { get; init; } = "release";
    public string DoubleClick { get; init; } = "double click";
    public string LongPress { get; init; } = "long press";
    public string Yes { get; init; } = "yes";
    public string No { get; init; } = "no";
    public string On { get; init; } = "on";
    public string Off { get; init; } = "off";
    public string TurnOn { get; init; } = "turn on";
    public string TurnOff { get; init; } = "turn off";
    public string Toggle { get; init; } = "switch over";
    public string AllAre { get; init; } = "all are {0}";
    public string AnyIs { get; init; } = "any is {0}";
    public string NoneIs { get; init; } = "none is {0}";
    public string AllSame { get; init; } = "all in the same state";
    public string Mixed { get; init; } = "some on, some off";
    public string OneIs { get; init; } = "is {0}";
    public string Pause { get; init; } = "pause {0}";
    public string ControllerActs { get; init; } = "and the controller runs its own scenario";
    public string Became { get; init; } = "{0}: {1}";
    public string Held { get; init; } = "{0}: {1} for {2}";
    public string LongerThan { get; init; } = "it was {0} for more than {1}";
    public string NotLongerThan { get; init; } = "it was {0} for {1} or less";
    public string NotScheduled { get; init; } = "the timer is not running: {0}";
    public string Timer { get; init; } = "timer {0}, then";
    public string CancelTimer { get; init; } = "stop the timer";
    public string EveryDay { get; init; } = "every day";
    public string Hours { get; init; } = "h";
    public string Minutes { get; init; } = "min";
    public string Seconds { get; init; } = "s";
    public string[] Days { get; init; } = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

    /// <summary> A misspelled name is an error, not a silent English word. </summary>
    private static readonly JsonSerializerOptions options = new() {UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow};

    public static ScenarioLabels Load(string? file) => file == null ? new ScenarioLabels() : JsonSerializer.Deserialize<ScenarioLabels>(File.ReadAllText(file), options)!;
}
