using Microsoft.Extensions.Configuration;
using SmartHome.Core.Automations;
using SmartHome.Core.Configuration;
using SmartHome.Core.Entities;
using SmartHome.Core.Home;
using SmartHome.Core.Rules;
using System.Globalization;
using System.Text;

namespace SmartHome.ScenarioDoc;

/// <summary>
/// The scenarios of the house as text: a diagram per button and per automation, a table of the devices. The house is read by the
/// same model the server runs on, so the document cannot say anything else than the server does.
/// </summary>
internal sealed class ScenarioDocument
{
    public const string Begin = "<!-- generated:begin -->";
    public const string End = "<!-- generated:end -->";

    private readonly HomeModel home;
    private readonly ScenarioLabels labels;
    private readonly StringBuilder text = new();

    private ScenarioDocument(HomeModel home, ScenarioLabels labels)
    {
        this.home = home;
        this.labels = labels;
    }

    public static string Generate(string homeDirectory, ScenarioLabels labels)
    {
        var config = new ConfigurationBuilder();
        foreach (var file in new[] {"entities.json", "automations.json"})
            config.AddJsonFile(Path.GetFullPath(Path.Combine(homeDirectory, file)), optional: false);

        var options = config.Build().GetSection(HomeOptions.Section).Get<HomeOptions>()!;
        if (new HomeOptionsValidator().Validate(null, options) is {Failed: true} errors)
            throw new InvalidDataException(string.Join("\n", errors.Failures));

        return new ScenarioDocument(new HomeModel(options), labels).Write();
    }

    /// <summary> Puts the generated part between the markers. </summary>
    public static string Replace(string document, string generated)
    {
        var (begin, end) = (document.IndexOf(Begin, StringComparison.Ordinal), document.IndexOf(End, StringComparison.Ordinal));
        if (begin < 0 || end < begin)
            throw new InvalidDataException($"The document has no {Begin} ... {End}");

        return $"{document[..(begin + Begin.Length)]}\n{generated}{document[end..]}";
    }

    private string Write()
    {
        text.Append($"\n> {labels.Notice}\n");

        text.Append($"\n## {labels.Buttons}\n");
        foreach (var button in home.Entities.Where(x => home.RulesOf(x.Id).Count > 0))
            WriteButton(button);

        WriteAutomations(labels.Automations, home.Automations.Where(x => !x.IsSchedule));
        WriteAutomations(labels.Schedules, home.Automations.Where(x => x.IsSchedule));
        WriteAutoOff();
        WriteDevices();
        text.Append('\n');
        return text.ToString();
    }

    private void WriteButton(Entity button)
    {
        text.Append($"\n### {button.Name}\n\n`{button.Id}`\n\n");
        var chart = new Chart();

        foreach (var (presses, rules) in RulesByPress(button))
        {
            var from = new List<(string Node, string? Label)> {(chart.Start(Presses(presses)), null)};
            var isExclusive = IsExclusive(rules);

            foreach (var rule in rules)
            {
                var actions = chart.Box(Commands(rule));
                if (rule.Condition is { } condition)
                {
                    var question = chart.Question(Condition(condition));
                    chart.Link(from, question);
                    chart.Link([(question, labels.Yes)], actions);
                    from = [(question, labels.No)];
                }
                else
                {
                    chart.Link(from, actions);
                    from = [];
                }

                // The next rules are checked as well; not drawn when they cannot fire together with this one.
                if (!rule.IsFinal && !isExclusive)
                    from.Add((actions, null));
                if (from.Count == 0)
                    break;
            }
        }

        text.Append(chart);
    }

    /// <summary> The kinds of a press with the same rules are one line. </summary>
    private IEnumerable<(IReadOnlyList<PressKind> Presses, IReadOnlyList<InputRule> Rules)> RulesByPress(Entity button)
    {
        var rules = home.RulesOf(button.Id);
        return Enum.GetValues<PressKind>()
                   .Select(x => (Press: x, Rules: rules.Where(r => r.Presses.Contains(x)).ToList()))
                   .Where(x => x.Rules.Count > 0)
                   .GroupBy(x => string.Join(',', x.Rules.Select(r => rules.ToList().IndexOf(r))))
                   .Select(x => ((IReadOnlyList<PressKind>)x.Select(y => y.Press).ToList(), (IReadOnlyList<InputRule>)x.First().Rules));
    }

    /// <summary> Whatever the switches are, one rule at most fires: found out by trying all their states. </summary>
    private static bool IsExclusive(IReadOnlyList<InputRule> rules)
    {
        var switches = rules.SelectMany(x => x.Condition?.Switches ?? []).Distinct().ToList();
        if (switches.Count > 12)
            return false;

        for (var states = 0; states < 1 << switches.Count; states++)
        {
            var snapshot = switches.Select((x, i) => (x.Id, Value: (EntityValue)new OnOffValue((states >> i & 1) == 1 ? OnOff.On : OnOff.Off)))
                                   .ToDictionary(x => x.Id, x => x.Value);
            var fired = rules.Where(x => x.Condition?.IsMet(snapshot) != false).ToList();
            if (fired.Count > 1 && !fired[0].IsFinal)
                return false;
        }

        return true;
    }

    private void WriteAutomations(string title, IEnumerable<Automation> automations)
    {
        var list = automations.ToList();
        if (list.Count == 0)
            return;

        text.Append($"\n## {title}\n");
        foreach (var automation in list)
        {
            text.Append($"\n### {automation.Name}\n\n`{automation.Id}`\n\n");
            var chart = new Chart();

            foreach (var rule in automation.Rules)
            {
                var from = chart.Start(Trigger(rule.Trigger));
                var actions = chart.Box(rule.Actions.Select(Action));
                if (rule.Conditions.Count == 0)
                {
                    chart.Link([(from, null)], actions);
                    continue;
                }

                var question = chart.Question(string.Join("\n", rule.Conditions.Select(x => Condition(x, rule.Trigger))));
                chart.Link([(from, null)], question);
                chart.Link([(question, labels.Yes)], actions);
            }

            text.Append(chart);
        }
    }

    private void WriteAutoOff()
    {
        if (home.AutoOffSwitches.Count == 0)
            return;

        text.Append($"\n## {labels.AutoOff}\n\n| {labels.AutoOffAfter} | {labels.Device} |\n|---|---|\n");
        foreach (var group in home.AutoOffSwitches.GroupBy(x => x.AutoOffAfter!.Value).OrderBy(x => x.Key))
            text.Append($"| {Duration(group.Key)} | {string.Join(", ", group.Select(x => x.Name))} |\n");
    }

    private void WriteDevices()
    {
        text.Append($"\n## {labels.Devices}\n\n| {labels.Device} | {labels.ByButtons} | {labels.ByAutomations} | {labels.AutoOff} |\n|---|---|---|---|\n");

        foreach (var device in home.Switches)
        {
            var buttons = home.Entities.SelectMany(b => RulesByPress(b).Where(x => x.Rules.Any(r => r.Actions.Any(a => a.Target == device)))
                                                                      .Select(x => (Button: b, Press: Presses(x.Presses))))
                              .GroupBy(x => x.Button)
                              .Select(x => $"{x.Key.Name} ({string.Join(", ", x.Select(y => y.Press))})");
            var automations = home.Automations.Where(x => x.Rules.Any(r => r.Targets.Contains(device))).Select(x => x.Name);

            text.Append($"| {device.Name} | {Cell(buttons)} | {Cell(automations)} | {(device.AutoOffAfter is { } limit ? Duration(limit) : "—")} |\n");
        }

        static string Cell(IEnumerable<string> values) => string.Join("<br/>", values) is {Length: > 0} joined ? joined : "—";
    }

    private string Presses(IReadOnlyList<PressKind> presses) =>
        // A contact either reports a press or, in the click mode, a click: for a person it is one and the same.
        string.Join(", ", presses.Where(x => x != PressKind.Press || !presses.Contains(PressKind.Click)).Select(x => x switch
        {
            PressKind.Press => labels.Press,
            PressKind.Release => labels.Release,
            PressKind.Click => labels.Click,
            PressKind.DoubleClick => labels.DoubleClick,
            PressKind.LongPress => labels.LongPress,
            _ => x.ToString(),
        }));

    /// <summary> The same command for several devices is one paragraph. </summary>
    private IEnumerable<string> Commands(InputRule rule)
    {
        var lines = new List<string>();
        SwitchCommand? last = null;
        foreach (var action in rule.Actions)
        {
            if (action.DelayBefore > TimeSpan.Zero)
                AddPause(action.DelayBefore);

            if (last != action.Command)
                lines.Add($"{Command(action.Command)}:");
            lines.Add(action.Target.Name);
            last = action.Command;

            if (action.DelayAfter > TimeSpan.Zero)
                AddPause(action.DelayAfter);
        }

        if (rule.Response == RuleResponse.ControllerActs)
            lines.Add($"({labels.ControllerActs})");
        return lines;

        void AddPause(TimeSpan pause)
        {
            lines.Add(Format(labels.Pause, Duration(pause)));
            last = null;
        }
    }

    private string Condition(RuleCondition condition)
    {
        var state = condition.State is { } value ? State(value) : "";
        var kind = condition.Switches.Count == 1 && condition.Type is ConditionType.AllAre or ConditionType.AnyIs && condition.Switches.Count == 1
            ? Format(labels.OneIs, state)
            : condition.Type switch
            {
                ConditionType.AllAre => Format(labels.AllAre, state),
                ConditionType.AnyIs => Format(labels.AnyIs, state),
                ConditionType.NoneIs => Format(labels.NoneIs, state),
                ConditionType.AllSame => labels.AllSame,
                ConditionType.Mixed => labels.Mixed,
                _ => condition.Type.ToString(),
            };
        return $"{string.Join("\n", condition.Switches.Select(x => x.Name))}\n{kind}?";
    }

    private string Condition(AutomationCondition condition, AutomationTrigger trigger) => condition switch
    {
        AutomationCondition.StateIs x => $"{x.Entity.Name} {Format(labels.OneIs, State(x.State))}?",
        AutomationCondition.NotScheduled x => $"{Format(labels.NotScheduled, Timer(x.Key))}?",
        AutomationCondition.PreviousStateLongerThan x => $"{Format(labels.LongerThan, Previous(trigger), Duration(x.Duration))}?",
        AutomationCondition.PreviousStateNotLongerThan x => $"{Format(labels.NotLongerThan, Previous(trigger), Duration(x.Duration))}?",
        _ => throw new NotSupportedException(condition.GetType().Name),
    };

    private string Previous(AutomationTrigger trigger) => State(((AutomationTrigger.StateChange)trigger).To == OnOff.On ? OnOff.Off : OnOff.On);

    private string Trigger(AutomationTrigger trigger) => trigger switch
    {
        AutomationTrigger.StateChange {For: { } hold} x => Format(labels.Held, x.Entity.Name, State(x.To), Duration(hold)),
        AutomationTrigger.StateChange x => Format(labels.Became, x.Entity.Name, State(x.To)),
        AutomationTrigger.TimeOfDay x => $"{x.At:HH\\:mm} {(x.Days.Count == 0 ? labels.EveryDay : string.Join(", ", x.Days.OrderBy(d => ((int)d + 6) % 7).Select(d => labels.Days[(int)d])))}",
        _ => throw new NotSupportedException(trigger.GetType().Name),
    };

    private string Action(AutomationAction action) => action switch
    {
        AutomationAction.Command x => $"{TurnTo(x.State)}: {x.Target.Name}",
        AutomationAction.Schedule x => $"{Format(labels.Timer, Duration(x.Delay))}\n{TurnTo(x.State)}: {x.Target.Name}",
        AutomationAction.Cancel x => $"{labels.CancelTimer}: {Timer(x.Key)}",
        _ => throw new NotSupportedException(action.GetType().Name),
    };

    private string Timer(string key) =>
        home.Automations.SelectMany(x => x.Rules).SelectMany(x => x.Actions).OfType<AutomationAction.Schedule>().First(x => x.Key == key) is var timer
            ? $"{TurnTo(timer.State)} {timer.Target.Name}"
            : key;

    private string Command(SwitchCommand command) => command switch
    {
        SwitchCommand.On => labels.TurnOn,
        SwitchCommand.Off => labels.TurnOff,
        _ => labels.Toggle,
    };

    private string TurnTo(OnOff state) => state == OnOff.On ? labels.TurnOn : labels.TurnOff;

    private string State(OnOff state) => state == OnOff.On ? labels.On : labels.Off;

    private string Duration(TimeSpan time) =>
        time < TimeSpan.FromMinutes(1)
            ? $"{time.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture)} {labels.Seconds}"
            : string.Join(" ", new[] {(Value: (int)time.TotalHours, Unit: labels.Hours), (Value: time.Minutes, Unit: labels.Minutes)}
                               .Where(x => x.Value > 0).Select(x => $"{x.Value} {x.Unit}"));

    private static string Format(string format, params object[] values) => string.Format(CultureInfo.InvariantCulture, format, values);

    /// <summary> A Mermaid flowchart; equal starts are one node. </summary>
    private sealed class Chart
    {
        private readonly List<string> lines = [];
        private readonly Dictionary<string, string> starts = [];
        private int count;

        public string Start(string caption)
        {
            if (!starts.TryGetValue(caption, out var id))
                starts[caption] = id = Add(caption, "([", "])");
            return id;
        }

        public string Question(string caption) => Add(caption, "{{", "}}");

        public string Box(IEnumerable<string> caption) => Add(string.Join("\n", caption), "[", "]");

        public void Link(IEnumerable<(string Node, string? Label)> from, string to)
        {
            foreach (var (node, label) in from)
                lines.Add(label == null ? $"  {node} --> {to}" : $"  {node} -->|{label}| {to}");
        }

        public override string ToString() => $"```mermaid\nflowchart LR\n{string.Join("\n", lines)}\n```\n";

        private string Add(string caption, string open, string close)
        {
            var id = $"n{++count}";
            lines.Add($"  {id}{open}\"{caption.Replace("#", "#35;").Replace("\"", "#quot;").Replace("\n", "<br/>")}\"{close}");
            return id;
        }
    }
}
