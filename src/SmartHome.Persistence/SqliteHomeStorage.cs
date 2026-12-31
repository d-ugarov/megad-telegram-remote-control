using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SmartHome.Core.Events;
using SmartHome.Core.Storage;

namespace SmartHome.Persistence;

internal sealed class SqliteHomeStorage(IDbContextFactory<HomeDbContext> contexts, DatabaseGate gate, DatabaseLocation location, DatabaseCopies copies,
                                        DatabaseHealth health, HomeEventBus events, ILogger<SqliteHomeStorage> logger) : IHomeStorage
{
    private const string MigrationsLockTable = "__EFMigrationsLock";

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(location.DatabaseFile)!);

        using var _ = await gate.EnterAsync(cancellationToken);
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var migrations = (await context.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();

        // Only when there is something to do: EF Core locks the database for a migration with a row in it, and a row left by a
        // power cut makes it wait forever - on every start, with the house left without the server.
        if (migrations.Count > 0)
        {
            // The old version of the server cannot work with the new schema: the copy is what to go back to.
            if ((await context.Database.GetAppliedMigrationsAsync(cancellationToken)).Any())
                copies.Create(DatabaseCopies.BeforeMigration);
            else if (copies.SetAside() is { } kept)
                events.Publish(new ServerProblem("The database was missing or empty, the server has started with a new one: the readings of the meters and the settings are gone. "
                                                 + $"The copies are kept in {kept}: to go back, stop the server and put the last one in place of {location.DatabaseFile}"));

            // The server is the only one here, so a lock found now is a lock left behind.
            if (File.Exists(location.DatabaseFile))
                await context.Database.ExecuteSqlRawAsync($"DROP TABLE IF EXISTS \"{MigrationsLockTable}\"", cancellationToken);

            await context.Database.MigrateAsync(cancellationToken);
        }

        logger.LogInformation("Database {File}: {Migrations}", location.DatabaseFile,
                              migrations.Count == 0 ? "up to date" : $"migrated ({string.Join(", ", migrations)})");
    }

    public async Task<IReadOnlyList<StoredState>> LoadStatesAsync(CancellationToken cancellationToken)
    {
        using var _ = await gate.EnterAsync(cancellationToken);
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        return await context.EntityStates.AsNoTracking()
                            .Select(x => new StoredState(x.EntityId, x.State, x.Since, x.Source))
                            .ToListAsync(cancellationToken);
    }

    public Task SaveStatesAsync(IReadOnlyCollection<StoredState> states, CancellationToken cancellationToken) => WriteAsync(async context =>
    {
        foreach (var state in states)
        {
            var row = await context.EntityStates.FindAsync([state.EntityId], cancellationToken);
            if (row == null)
                context.EntityStates.Add(row = new EntityStateRow {EntityId = state.EntityId});

            row.State = state.State;
            row.Since = state.Since;
            row.Source = state.Source;
        }
    }, cancellationToken);

    public async Task<IReadOnlyList<StoredDelayedAction>> LoadDelayedActionsAsync(CancellationToken cancellationToken)
    {
        using var _ = await gate.EnterAsync(cancellationToken);
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        return await context.DelayedActions.AsNoTracking()
                            .Select(x => new StoredDelayedAction(x.Key, x.Due, x.AutomationId, x.EntityId, x.State, x.RuleIndex, x.RunTime, x.Skip))
                            .ToListAsync(cancellationToken);
    }

    public Task SaveDelayedActionAsync(StoredDelayedAction action, CancellationToken cancellationToken) => WriteAsync(async context =>
    {
        var row = await context.DelayedActions.FindAsync([action.Key], cancellationToken);
        if (row == null)
            context.DelayedActions.Add(row = new DelayedActionRow {Key = action.Key});

        row.Due = action.Due;
        row.AutomationId = action.AutomationId;
        row.EntityId = action.EntityId;
        row.State = action.State;
        row.RuleIndex = action.RuleIndex;
        row.RunTime = action.RunTime;
        row.Skip = action.Skip;
    }, cancellationToken);

    public Task DeleteDelayedActionAsync(string key, CancellationToken cancellationToken) => WriteAsync(async context =>
    {
        if (await context.DelayedActions.FindAsync([key], cancellationToken) is { } row)
            context.DelayedActions.Remove(row);
    }, cancellationToken);

    public async Task<IReadOnlyDictionary<string, bool>> LoadAutomationSwitchesAsync(CancellationToken cancellationToken)
    {
        using var _ = await gate.EnterAsync(cancellationToken);
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        return await context.AutomationSwitches.AsNoTracking().ToDictionaryAsync(x => x.AutomationId, x => x.IsOn, cancellationToken);
    }

    public Task SaveAutomationSwitchAsync(string automationId, bool isOn, CancellationToken cancellationToken) => WriteAsync(async context =>
    {
        var row = await context.AutomationSwitches.FindAsync([automationId], cancellationToken);
        if (row == null)
            context.AutomationSwitches.Add(row = new AutomationSwitchRow {AutomationId = automationId});

        row.IsOn = isOn;
    }, cancellationToken);

    public async Task<string?> LoadSettingAsync(string key, CancellationToken cancellationToken)
    {
        using var _ = await gate.EnterAsync(cancellationToken);
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        return await context.Settings.AsNoTracking().Where(x => x.Key == key).Select(x => x.Value).SingleOrDefaultAsync(cancellationToken);
    }

    public Task SaveSettingAsync(string key, string? value, CancellationToken cancellationToken) => WriteAsync(async context =>
    {
        var row = await context.Settings.FindAsync([key], cancellationToken);
        if (value == null)
        {
            if (row != null)
                context.Settings.Remove(row);
        }
        else
        {
            if (row == null)
                context.Settings.Add(row = new SettingRow {Key = key});
            row.Value = value;
        }
    }, cancellationToken);

    public async Task<IReadOnlyList<StoredMeter>> LoadMetersAsync(CancellationToken cancellationToken)
    {
        using var _ = await gate.EnterAsync(cancellationToken);
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        return await context.Meters.AsNoTracking()
                            .Select(x => new StoredMeter(x.EntityId, x.Reading, x.Counter, x.UpdatedAt, x.EnteredOn))
                            .ToListAsync(cancellationToken);
    }

    public Task SaveMeterAsync(StoredMeter meter, IReadOnlyCollection<StoredMeterDay> days, CancellationToken cancellationToken) => WriteAsync(async context =>
    {
        var row = await context.Meters.FindAsync([meter.EntityId], cancellationToken);
        if (row == null)
            context.Meters.Add(row = new MeterRow {EntityId = meter.EntityId});

        row.Reading = meter.Reading;
        row.Counter = meter.Counter;
        row.UpdatedAt = meter.UpdatedAt;
        row.EnteredOn = meter.EnteredOn;

        foreach (var day in days)
        {
            var dayRow = await context.MeterDays.FindAsync([day.EntityId, day.Date], cancellationToken);
            if (dayRow == null)
                context.MeterDays.Add(dayRow = new MeterDayRow {EntityId = day.EntityId, Date = day.Date});

            dayRow.Reading = day.Reading;
            dayRow.Entered |= day.Entered;
        }
    }, cancellationToken);

    public async Task<IReadOnlyList<StoredMeterDay>> LoadMeterDaysAsync(string entityId, DateOnly from, CancellationToken cancellationToken)
    {
        using var _ = await gate.EnterAsync(cancellationToken);
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var days = context.MeterDays.AsNoTracking().Where(x => x.EntityId == entityId);
        var before = await days.Where(x => x.Date < from).OrderByDescending(x => x.Date).Take(1).ToListAsync(cancellationToken);
        var since = await days.Where(x => x.Date >= from).OrderBy(x => x.Date).ToListAsync(cancellationToken);

        return before.Concat(since).Select(x => new StoredMeterDay(x.EntityId, x.Date, x.Reading, x.Entered)).ToList();
    }

    private async Task WriteAsync(Func<HomeDbContext, Task> change, CancellationToken cancellationToken)
    {
        try
        {
            using var _ = await gate.EnterAsync(cancellationToken);
            await using var context = await contexts.CreateDbContextAsync(cancellationToken);
            await change(context);

            // Nothing to write says nothing about the disk.
            if (await context.SaveChangesAsync(cancellationToken) > 0)
                health.OnSaved();
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            health.OnFailed(e);
            throw;
        }
    }
}
