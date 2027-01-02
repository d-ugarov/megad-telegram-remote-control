using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartHome.Core.Common;
using SmartHome.Core.Devices;
using SmartHome.Core.Entities;
using SmartHome.Core.Events;
using SmartHome.Core.Home;
using SmartHome.Core.State;
using SmartHome.Core.Storage;
using System.Collections.Concurrent;
using System.Globalization;
using System.Threading.Channels;
using static SmartHome.Core.Common.Texts;

namespace SmartHome.Core.Automations;

/// <summary>
/// Runs the automations, the schedules and the auto-off of forgotten switches. Everything it does goes one by one in its
/// own loop: changes of the state, scheduled actions as they fall due, changes from the menu - so a cancel never
/// overtakes the schedule it cancels.
/// <list type="bullet">
/// <item>Triggers fire on changes of the state in memory (<see cref="HomeState"/>); the first state seen after a start
/// is not a change. A trigger with <c>For</c> schedules a check of its rule and is cancelled when the state goes back.</item>
/// <item>A schedule rule keeps its next run as a scheduled action; when it is done, the next one is scheduled.</item>
/// <item>Conditions are checked on the state in memory; before a command the switch is read from the device, and a
/// command to the state it is already in is skipped.</item>
/// <item>A person wins: a switch changed by anyone but an automation loses everything automations scheduled for it -
/// its scheduled commands and the checks of rules that command it. Schedules stay: they run every day.</item>
/// <item>Nothing is done before the devices have been read once after the start: the saved state may be out of date.</item>
/// <item>Scheduled actions are saved and survive restarts; one missed while the server was down, or cut short by its
/// stop, is done after the start, unless it is late by more than <see cref="MaxLateness"/>.</item>
/// <item>A command that did not get through is sent again every minute, up to the same limit: a heater must not stay on till the
/// next day because its controller was restarting at that moment. The newer command for the switch replaces it.</item>
/// </list>
/// </summary>
public sealed class AutomationEngine(
    HomeModel home,
    HomeState state,
    HouseClock clock,
    IDeviceGateway gateway,
    IHomeStorage storage,
    HomeEventBus events,
    TimeProvider timeProvider,
    IOptions<AutomationSettings> settings,
    ILogger<AutomationEngine> logger) : BackgroundService, IHomeEventHandler
{
    public static string AutoOffName => T($"Auto-off");

    /// <summary>
    /// A scheduled action that is late by more than this - the server was down - is dropped: the house has lived without
    /// it for long. Up to this it is done right after the start. The auto-off is never dropped: the switch is still on.
    /// </summary>
    public static readonly TimeSpan MaxLateness = TimeSpan.FromHours(12);

    /// <summary> How far a run of a schedule can be moved from the menu. </summary>
    public static readonly TimeSpan MaxRunShift = TimeSpan.FromHours(12);

    private const string VacationKey = "vacation_until";

    /// <summary> The clock may be moved forward (corrected by the network after a power cut): what is due is looked at this often. </summary>
    private static readonly TimeSpan maxWait = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan retryDelay = TimeSpan.FromMinutes(1);

    private readonly Channel<Work> work = Channel.CreateUnbounded<Work>(new UnboundedChannelOptions {SingleReader = true});
    private readonly Lock sync = new();
    private readonly Dictionary<string, DelayedAction> pending = [];
    private readonly ConcurrentDictionary<string, bool> switches = new();
    private DateOnly? vacationUntil;

    /// <summary> <see cref="AutomationSettings.Enabled"/>: when off, nothing here runs and the menu has no automations. </summary>
    public bool IsEnabled => settings.Value.Enabled;

    /// <summary> <see cref="AutomationSettings.SchedulesEnabled"/>: when off, the schedules of the house do not run. </summary>
    public bool SchedulesEnabled => IsEnabled && settings.Value.SchedulesEnabled;

    /// <summary> Scheduled actions, the nearest first. </summary>
    public IReadOnlyList<DelayedAction> Pending
    {
        get
        {
            lock (sync)
                return pending.Values.OrderBy(x => x.Due).ToList();
        }
    }

    /// <summary> The next run of a schedule rule. </summary>
    public DelayedAction? NextRun(AutomationRule rule)
    {
        lock (sync)
            return pending.GetValueOrDefault(rule.TimeKey);
    }

    /// <summary> Schedules turn nothing on before the start of this local day; null when there is no vacation. </summary>
    public DateOnly? VacationUntil
    {
        get
        {
            lock (sync)
                return vacationUntil > clock.Today ? vacationUntil : null;
        }
    }

    /// <summary> An automation (or <see cref="Automation.AutoOffId"/>) turned on; on unless turned off from a client. </summary>
    public bool IsOn(string automationId) => switches.GetValueOrDefault(automationId, true);

    public string OriginName(string automationId) =>
        automationId == Automation.AutoOffId ? AutoOffName : home.FindAutomation(automationId)?.Name ?? automationId;

    /// <summary> What the action will do, for people. </summary>
    public static string Describe(DelayedAction action) => action.Work switch
    {
        DelayedWork.Command x => $"{x.Target.Name}: {Texts.Of(x.State)}",
        DelayedWork.Check x => x.Rule.Commands is {Count: > 0} commands ? T($"{Describe(commands)} (if still so)") : T($"rule #{x.Rule.Index + 1} (if still so)"),
        DelayedWork.Run x => Describe(x.Rule.Commands),
        _ => action.Key,
    };

    public static string Describe(IEnumerable<AutomationAction.Command> commands) => string.Join(", ", commands.Select(c => $"{c.Target.Name}: {Texts.Of(c.State)}"));

    public Task HandleAsync(HomeEvent homeEvent, CancellationToken cancellationToken)
    {
        if (IsEnabled && homeEvent is EntityStateChanged change)
            work.Writer.TryWrite(new Work.StateChanged(change));

        return Task.CompletedTask;
    }

    /// <summary> Turns an automation (or the auto-off) on or off; returns when done. </summary>
    public Task SwitchAsync(string automationId, bool isOn, CancellationToken cancellationToken) =>
        InLoopAsync(() => SwitchCoreAsync(automationId, isOn), cancellationToken);

    /// <summary> Null ends the vacation. </summary>
    public Task SetVacationAsync(DateOnly? until, CancellationToken cancellationToken) =>
        InLoopAsync(() => SetVacationCoreAsync(until), cancellationToken);

    /// <summary> Changes the run of the rule at <paramref name="runTime"/>; nothing when that run is over (an old menu). </summary>
    public Task ChangeRunAsync(AutomationRule rule, DateTimeOffset runTime, RunChange change, CancellationToken cancellationToken) =>
        InLoopAsync(() => ChangeRunCoreAsync(rule, runTime, change), cancellationToken);

    /// <summary> At startup, after the saved state is restored and before the loop starts. </summary>
    /// <param name="fromStorage"> False when the storage is unavailable: everything starts from now. </param>
    internal async Task LoadAsync(bool fromStorage, CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            logger.LogInformation("Automations are off ({Section}:{Key})", AutomationSettings.Section, nameof(AutomationSettings.Enabled));
            return;
        }

        if (fromStorage)
            await LoadSavedAsync(cancellationToken);

        // Switches left on before the restart (or before automations were turned on) get their auto-off.
        if (IsOn(Automation.AutoOffId))
            await ArmAutoOffAsync();

        if (SchedulesEnabled)
        {
            // A run saved before the restart stays, missed or not; a new or changed rule starts from now.
            foreach (var automation in home.Automations.Where(x => x.IsSchedule && IsOn(x.Id)))
                await ArmScheduleAsync(automation);
        }
        else
        {
            logger.LogInformation("Schedules are off ({Section}:{Key})", AutomationSettings.Section, nameof(AutomationSettings.SchedulesEnabled));
        }

        logger.LogInformation("Automations are on, {Count} actions scheduled", Pending.Count);
    }

    private async Task LoadSavedAsync(CancellationToken cancellationToken)
    {
        foreach (var (automationId, isOn) in await storage.LoadAutomationSwitchesAsync(cancellationToken))
            switches[automationId] = isOn;

        foreach (var stored in await storage.LoadDelayedActionsAsync(cancellationToken))
        {
            if (Restore(stored) is { } action)
            {
                lock (sync)
                    pending[action.Key] = action;
                continue;
            }

            logger.LogWarning("Scheduled action {Key} dropped: its automation or switch is no longer in the house config, or schedules are off", stored.Key);
            await storage.DeleteDelayedActionAsync(stored.Key, cancellationToken);
        }

        if (SchedulesEnabled && await storage.LoadSettingAsync(VacationKey, cancellationToken) is { } vacation &&
            DateOnly.TryParseExact(vacation, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until))
            vacationUntil = until;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!IsEnabled)
            return;

        await state.FirstReading.WaitAsync(stoppingToken);

        // Until a wait or a due action finds the server stopping: what has queued up by then is still worked off.
        while (true)
        {
            // Changes first: what a person has just switched cancels an action due at the same moment.
            if (work.Reader.TryRead(out var next))
                await ProcessAsync(next, stoppingToken);
            else if (TakeDue() is { } action)
                await RunDueAsync(action, stoppingToken);
            else
                await WaitAsync(stoppingToken);
        }
    }

    private async Task InLoopAsync(Func<Task> action, CancellationToken cancellationToken)
    {
        if (!IsEnabled)
            return;

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        work.Writer.TryWrite(new Work.Call(action, done));
        await done.Task.WaitAsync(cancellationToken);
    }

    private async Task WaitAsync(CancellationToken cancellationToken)
    {
        using var wake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var waits = new List<Task> {work.Reader.WaitToReadAsync(wake.Token).AsTask()};

        if (NextDue() is { } due)
            waits.Add(Task.Delay(Clamp(due - timeProvider.GetUtcNow()), timeProvider, wake.Token));

        await Task.WhenAny(waits);
        await wake.CancelAsync();
        cancellationToken.ThrowIfCancellationRequested();
    }

    private async Task ProcessAsync(Work item, CancellationToken cancellationToken)
    {
        try
        {
            switch (item)
            {
                case Work.StateChanged x:
                    await OnStateChangedAsync(x.Change, cancellationToken);
                    break;
                case Work.Call x:
                    await x.Action();
                    break;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(e, "Automations failed on {Work}", item);
        }
        finally
        {
            (item as Work.Call)?.Done.TrySetResult();
        }
    }

    private async Task OnStateChangedAsync(EntityStateChanged change, CancellationToken cancellationToken)
    {
        if (home.FindEntity(change.EntityId) is not { } entity || change.Current.Value is not OnOffValue current)
            return;

        if (entity.Type == EntityType.Switch && change.Previous != null && change.Current.Source != StateSource.Automation)
            await CancelAsync(x => x.Targets(entity));

        if (entity.AutoOffAfter is { } limit && IsOn(Automation.AutoOffId))
        {
            if (current.State == OnOff.On)
                await ScheduleAsync(AutoOff(entity, change.Current.Since + limit));
            else
                await CancelAsync(DelayedAction.AutoOffKey(entity));
        }

        foreach (var rule in home.RulesTriggeredBy(entity.Id).Where(x => IsOn(x.Automation.Id)))
        {
            if (rule.Trigger is not AutomationTrigger.StateChange trigger)
                continue;

            if (current.State != trigger.To)
            {
                if (trigger.For != null)
                    await CancelAsync(rule.HeldKey);
                continue;
            }

            // Nothing is known about how the first state seen after a start came about.
            if (change.Previous == null)
                continue;

            if (trigger.For is { } hold)
                await ScheduleAsync(new DelayedAction(rule.HeldKey, change.Current.Since + hold, rule.Automation.Id, new DelayedWork.Check(rule)));
            else if (ConditionsHold(rule, change))
                await RunActionsAsync(rule, change.Current.Since, cancellationToken);
        }
    }

    private async Task RunDueAsync(DelayedAction action, CancellationToken cancellationToken)
    {
        // A late auto-off is still right: the switch is still on, and it is read before the command anyway.
        var late = timeProvider.GetUtcNow() - action.Due;
        if (late > MaxLateness && action.AutomationId != Automation.AutoOffId)
        {
            logger.LogWarning("Scheduled action {Key} dropped: late by {Late}", action.Key, late);
            events.Publish(new DelayedActionDropped(OriginName(action.AutomationId), Describe(action), late));
        }
        else
        {
            try
            {
                await RunAsync(action, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogError(e, "Scheduled action {Key} failed", action.Key);
            }
        }

        // Stopped in the middle (a failed command looks the same): the action stays saved and is done again after the
        // start. Again is safe: the commands are On and Off, and the switch is read before each.
        cancellationToken.ThrowIfCancellationRequested();

        // The run after a long downtime may be missed as well: it is done now if it is not too late. The next run
        // replaces the saved one, it has the same key.
        if (action.Work is DelayedWork.Run run && IsOn(run.Rule.Automation.Id))
        {
            var after = Max(run.Time, timeProvider.GetUtcNow() - MaxLateness);
            await ScheduleAsync(NewRun(run.Rule, after));
        }
        else
        {
            // A command that failed again is scheduled again under the same key.
            if (!IsPending(action.Key))
                await DeleteSavedAsync(action.Key);
        }
    }

    private async Task RunAsync(DelayedAction action, CancellationToken cancellationToken)
    {
        switch (action.Work)
        {
            case DelayedWork.Command x:
                await SendCommandAsync(action.AutomationId, x.Target, x.State, action.FailedSince, cancellationToken);
                break;

            case DelayedWork.Check x when IsOn(x.Rule.Automation.Id) && x.Rule.Trigger is AutomationTrigger.StateChange trigger && Holds(trigger):
                if (ConditionsHold(x.Rule, change: null))
                    await RunActionsAsync(x.Rule, action.Due, cancellationToken);
                else
                    logger.LogInformation("Automation {Rule}: conditions do not hold", x.Rule);
                break;

            case DelayedWork.Run x when IsOn(x.Rule.Automation.Id):
                await RunScheduleAsync(x, action.Due, cancellationToken);
                break;
        }
    }

    private async Task RunScheduleAsync(DelayedWork.Run run, DateTimeOffset due, CancellationToken cancellationToken)
    {
        var origin = run.Rule.Automation.Name;

        if (run.Skip)
        {
            logger.LogInformation("Schedule {Rule}: the run at {Time:yyyy-MM-dd HH:mm zzz} is skipped once", run.Rule, clock.ToLocal(run.Time));
            Withhold(WithheldReason.SkippedOnce, run.Rule.Commands);
            return;
        }

        if (!ConditionsHold(run.Rule, change: null))
        {
            logger.LogInformation("Schedule {Rule}: conditions do not hold", run.Rule);
            return;
        }

        logger.LogInformation("Schedule {Rule} fired", run.Rule);
        var isVacation = IsVacation(due);

        foreach (var command in run.Rule.Commands)
        {
            if (isVacation && command.State == OnOff.On)
                Withhold(WithheldReason.Vacation, [command]);
            else
                await SendCommandAsync(run.Rule.Automation.Id, command.Target, command.State, failedSince: null, cancellationToken);
        }

        void Withhold(WithheldReason reason, IEnumerable<AutomationAction.Command> commands)
        {
            foreach (var command in commands)
                events.Publish(new AutomationCommandExecuted(origin, command.Target, command.State, new CommandOutcome.Withheld(reason)));
        }
    }

    /// <param name="at"> When the trigger fired: scheduled delays count from it. </param>
    private async Task RunActionsAsync(AutomationRule rule, DateTimeOffset at, CancellationToken cancellationToken)
    {
        logger.LogInformation("Automation {Rule} fired", rule);

        foreach (var action in rule.Actions)
        {
            switch (action)
            {
                case AutomationAction.Command x:
                    await SendCommandAsync(rule.Automation.Id, x.Target, x.State, failedSince: null, cancellationToken);
                    break;
                case AutomationAction.Schedule x:
                    await ScheduleAsync(new DelayedAction(x.Key, at + x.Delay, rule.Automation.Id, new DelayedWork.Command(x.Target, x.State)));
                    break;
                case AutomationAction.Cancel x:
                    await CancelAsync(x.Key);
                    break;
            }
        }
    }

    /// <param name="failedSince"> The command is sent again after a failure. </param>
    private async Task SendCommandAsync(string automationId, Entity target, OnOff desired, DateTimeOffset? failedSince, CancellationToken cancellationToken)
    {
        var origin = OriginName(automationId);
        await CancelAsync(DelayedAction.RetryKey(target));

        // A repeat does not wait for a controller known to be down: the rest of the automations go on.
        var read = await state.ReadAsync(gateway, [target], cancellationToken, skipUnavailable: failedSince != null);

        CommandOutcome outcome;
        if (read.GetValueOrDefault(target.Id) is OnOffValue known && known.State == desired)
        {
            outcome = new CommandOutcome.Skipped(known.State);
        }
        else if (failedSince != null && !read.ContainsKey(target.Id))
        {
            outcome = new CommandOutcome.Sent(OperationResult.Failed(T($"the controller still does not answer")));
        }
        else
        {
            var result = await gateway.SwitchAsync(target, desired == OnOff.On ? SwitchCommand.On : SwitchCommand.Off, cancellationToken);
            if (result.IsSuccess)
                state.Set(target.Id, new OnOffValue(desired), StateSource.Automation);
            outcome = new CommandOutcome.Sent(result);
        }

        // Stopped in the middle: the action itself stays saved.
        cancellationToken.ThrowIfCancellationRequested();

        logger.LogInformation("{Origin}: {Command} {Target}: {Outcome}", origin, desired, target.Id, outcome);

        var isFailed = outcome is CommandOutcome.Sent {Result.IsSuccess: false};

        // The owner hears of the failure once and of the end of it.
        if (!isFailed || failedSince == null)
            events.Publish(new AutomationCommandExecuted(origin, target, desired, outcome));

        if (isFailed)
            await RetryAsync(automationId, target, desired, failedSince ?? timeProvider.GetUtcNow());
    }

    private async Task RetryAsync(string automationId, Entity target, OnOff desired, DateTimeOffset failedSince)
    {
        var now = timeProvider.GetUtcNow();
        var late = now - failedSince;

        // As with the lateness: a switch left on is still to be turned off, however long it takes.
        if (late > MaxLateness && automationId != Automation.AutoOffId)
        {
            logger.LogError("{Command} {Target} given up after {Late}", desired, target.Id, late);
            events.Publish(new AutomationGaveUp(OriginName(automationId), target, desired, late));
            return;
        }

        await ScheduleAsync(new DelayedAction(DelayedAction.RetryKey(target), now + retryDelay, automationId, new DelayedWork.Command(target, desired), failedSince));
    }

    private async Task SwitchCoreAsync(string automationId, bool isOn)
    {
        var automation = home.FindAutomation(automationId);
        if (automation is {IsSchedule: true} && !SchedulesEnabled)
            return;

        // Pressed twice, or by two people: turning on once more would bring back what a person has cancelled since.
        if (IsOn(automationId) == isOn)
            return;

        switches[automationId] = isOn;
        logger.LogInformation("Automation {Automation} turned {State}", automationId, isOn ? "on" : "off");
        await InvokeOperations.InvokeAsync(logger, $"Save switch of {automationId}", () => storage.SaveAutomationSwitchAsync(automationId, isOn, CancellationToken.None));

        if (!isOn)
        {
            await CancelAsync(x => x.AutomationId == automationId);
            return;
        }

        if (automationId == Automation.AutoOffId)
        {
            await ArmAutoOffAsync();
            return;
        }

        if (automation is {IsSchedule: true})
        {
            await ArmScheduleAsync(automation);
            return;
        }

        // A trigger that already holds starts counting from when it came.
        foreach (var rule in automation?.Rules ?? [])
        {
            if (rule.Trigger is AutomationTrigger.StateChange {For: { } hold} trigger && Holds(trigger) && state.Get(trigger.Entity.Id) is { } since)
                await ScheduleAsync(new DelayedAction(rule.HeldKey, since.Since + hold, automationId, new DelayedWork.Check(rule)));
        }
    }

    private async Task SetVacationCoreAsync(DateOnly? until)
    {
        if (!SchedulesEnabled)
            return;

        lock (sync)
            vacationUntil = until;

        logger.LogInformation("Vacation of the schedules: {Until}", until?.ToString("O", CultureInfo.InvariantCulture) ?? "none");
        await InvokeOperations.InvokeAsync(logger, "Save the vacation",
                                           () => storage.SaveSettingAsync(VacationKey, until?.ToString("O", CultureInfo.InvariantCulture), CancellationToken.None));
    }

    private async Task ChangeRunCoreAsync(AutomationRule rule, DateTimeOffset runTime, RunChange change)
    {
        if (NextRun(rule) is not {Work: DelayedWork.Run run} current || run.Time != runTime)
            return;

        var changed = change switch
        {
            RunChange.Skip => current with {Work = run with {Skip = true}},
            RunChange.Unskip => current with {Work = run with {Skip = false}},
            RunChange.Reset => current with {Due = run.Time, Work = run with {Skip = false}},
            RunChange.EarlierHour => Move(TimeSpan.FromHours(-1)),
            RunChange.EarlierQuarter => Move(TimeSpan.FromMinutes(-15)),
            RunChange.LaterQuarter => Move(TimeSpan.FromMinutes(15)),
            RunChange.LaterHour => Move(TimeSpan.FromHours(1)),
            _ => current,
        };

        if (changed != current)
            await ScheduleAsync(changed);

        // Not into the past, where it would run at once, and at most MaxRunShift from the time of the schedule.
        DelayedAction Move(TimeSpan delta) =>
            current.Due + delta is var due && due > timeProvider.GetUtcNow() && (due - run.Time).Duration() <= MaxRunShift ? current with {Due = due} : current;
    }

    private async Task ArmAutoOffAsync()
    {
        foreach (var entity in home.AutoOffSwitches)
        {
            if (state.Get(entity.Id) is {Value: OnOffValue {State: OnOff.On}} on)
                await ScheduleAsync(AutoOff(entity, on.Since + entity.AutoOffAfter!.Value));
        }
    }

    /// <summary> The next run of every rule of the schedule that has none. </summary>
    private async Task ArmScheduleAsync(Automation automation)
    {
        foreach (var rule in automation.Rules.Where(x => NextRun(x) == null))
            await ScheduleAsync(NewRun(rule, timeProvider.GetUtcNow()));
    }

    private DelayedAction NewRun(AutomationRule rule, DateTimeOffset after)
    {
        var time = clock.Next((AutomationTrigger.TimeOfDay)rule.Trigger, after);
        return new DelayedAction(rule.TimeKey, time, rule.Automation.Id, new DelayedWork.Run(rule, time, Skip: false));
    }

    private bool IsVacation(DateTimeOffset time) => VacationUntil is { } until && time < clock.StartOf(until);

    private bool Holds(AutomationTrigger.StateChange trigger) => state.Get(trigger.Entity.Id)?.Value is OnOffValue value && value.State == trigger.To;

    private bool ConditionsHold(AutomationRule rule, EntityStateChanged? change)
    {
        var previous = change?.Previous is { } p ? change.Current.Since - p.Since : (TimeSpan?)null;

        return rule.Conditions.All(x => x switch
        {
            AutomationCondition.StateIs c => state.Get(c.Entity.Id)?.Value is OnOffValue value && value.State == c.State,
            AutomationCondition.NotScheduled c => !IsPending(c.Key),
            AutomationCondition.PreviousStateLongerThan c => previous > c.Duration,
            AutomationCondition.PreviousStateNotLongerThan c => previous <= c.Duration,
            _ => false,
        });
    }

    private async Task ScheduleAsync(DelayedAction action)
    {
        lock (sync)
            pending[action.Key] = action;

        logger.LogInformation("Scheduled {Key} at {Due:yyyy-MM-dd HH:mm:ss zzz}: {Action}", action.Key, clock.ToLocal(action.Due), Describe(action));
        await InvokeOperations.InvokeAsync(logger, $"Save scheduled {action.Key}", () => storage.SaveDelayedActionAsync(ToStored(action), CancellationToken.None));
    }

    private async Task CancelAsync(string key)
    {
        bool removed;
        lock (sync)
            removed = pending.Remove(key);

        if (!removed)
            return;

        logger.LogInformation("Scheduled {Key} cancelled", key);
        await DeleteSavedAsync(key);
    }

    private async Task CancelAsync(Func<DelayedAction, bool> predicate)
    {
        List<string> keys;
        lock (sync)
            keys = pending.Values.Where(predicate).Select(x => x.Key).ToList();

        foreach (var key in keys)
            await CancelAsync(key);
    }

    // Writes are not cancelled by the stop of the server: the stop waits for them, so a schedule made just before a
    // restart is not lost.
    private Task DeleteSavedAsync(string key) =>
        InvokeOperations.InvokeAsync(logger, $"Delete scheduled {key}", () => storage.DeleteDelayedActionAsync(key, CancellationToken.None));

    private DelayedAction? TakeDue()
    {
        var now = timeProvider.GetUtcNow();

        lock (sync)
        {
            var due = pending.Values.Where(x => x.Due <= now).MinBy(x => x.Due);
            if (due != null)
                pending.Remove(due.Key);
            return due;
        }
    }

    private bool IsPending(string key)
    {
        lock (sync)
            return pending.ContainsKey(key);
    }

    private DateTimeOffset? NextDue()
    {
        lock (sync)
            return pending.Count > 0 ? pending.Values.Min(x => x.Due) : null;
    }

    private static TimeSpan Clamp(TimeSpan delay) => delay < TimeSpan.Zero ? TimeSpan.Zero : delay > maxWait ? maxWait : delay;

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private static DelayedAction AutoOff(Entity entity, DateTimeOffset due) =>
        new(DelayedAction.AutoOffKey(entity), due, Automation.AutoOffId, new DelayedWork.Command(entity, OnOff.Off));

    private static StoredDelayedAction ToStored(DelayedAction action) => action.Work switch
    {
        DelayedWork.Command x => new StoredDelayedAction(action.Key, action.Due, action.AutomationId, x.Target.Id, x.State, null),
        DelayedWork.Check x => new StoredDelayedAction(action.Key, action.Due, action.AutomationId, null, null, x.Rule.Index),
        DelayedWork.Run x => new StoredDelayedAction(action.Key, action.Due, action.AutomationId, null, null, x.Rule.Index, x.Time, x.Skip),
        _ => throw new NotSupportedException(action.Work.GetType().Name),
    };

    private DelayedAction? Restore(StoredDelayedAction stored)
    {
        var rule = stored.RuleIndex is { } index ? home.FindAutomation(stored.AutomationId)?.Rules.ElementAtOrDefault(index) : null;

        // A run of a schedule whose time was changed in the config is dropped; the rule gets a new one.
        if (stored.RunTime is { } runTime)
        {
            return SchedulesEnabled && rule is {Trigger: AutomationTrigger.TimeOfDay trigger} && rule.TimeKey == stored.Key && clock.IsRunOf(trigger, runTime)
                ? new DelayedAction(stored.Key, stored.Due, stored.AutomationId, new DelayedWork.Run(rule, runTime, stored.Skip))
                : null;
        }

        if (stored is {RuleIndex: not null, EntityId: null})
        {
            return rule is {Trigger: AutomationTrigger.StateChange {For: not null}} && rule.HeldKey == stored.Key
                ? new DelayedAction(stored.Key, stored.Due, stored.AutomationId, new DelayedWork.Check(rule))
                : null;
        }

        var known = stored.AutomationId == Automation.AutoOffId || home.FindAutomation(stored.AutomationId) is { } automation && (!automation.IsSchedule || SchedulesEnabled);

        return known && home.FindEntity(stored.EntityId ?? "") is {Type: EntityType.Switch} target && stored.State is { } command
            ? new DelayedAction(stored.Key, stored.Due, stored.AutomationId, new DelayedWork.Command(target, command),
                                stored.Key == DelayedAction.RetryKey(target) ? stored.Due : null)
            : null;
    }

    private abstract record Work
    {
        public sealed record StateChanged(EntityStateChanged Change) : Work;

        /// <summary> A change from the menu; <see cref="Done"/> when it is made. </summary>
        public sealed record Call(Func<Task> Action, TaskCompletionSource Done) : Work;
    }
}
