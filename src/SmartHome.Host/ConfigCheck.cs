using Microsoft.Extensions.Options;
using NLog;
using NLog.Config;
using NLog.Targets;
using SmartHome.Clients.Telegram;
using SmartHome.Core.Automations;
using SmartHome.Core.Events;
using SmartHome.Core.Health;
using SmartHome.Core.Home;
using SmartHome.Core.Meters;
using SmartHome.Core.Notifications;
using SmartHome.Core.Valves;
using SmartHome.Integrations.Keenetic;
using SmartHome.Integrations.MegaD;
using SmartHome.Persistence;

namespace SmartHome.Host;

/// <summary>
/// <c>dotnet SmartHome.Host.dll --check</c>: would this version start with these files? Run in the directory of a new version
/// before it replaces the working one. Nothing is started: no port is opened, the controllers and Telegram are not contacted,
/// the database is not touched. Writes to the console, not to the log: the log files of the server belong to its user.
/// </summary>
public static class ConfigCheck
{
    public const string Argument = "--check";

    /// <summary> What stands for a secret in the template of appsettings.json. </summary>
    private const string Placeholder = "<secret>";

    /// <returns> The exit code: 0 - the server would start. </returns>
    public static async Task<int> RunAsync(Func<WebApplication> build, TextWriter output)
    {
        output.WriteLine($"Smart Home {AppVersion.Current}, .NET {Environment.Version}, directory {Environment.CurrentDirectory}");

        var errors = new List<string>();

        await CheckAsync("settings and house files", async () =>
        {
            await using var app = build();

            errors.AddRange(app.Configuration.AsEnumerable().Where(x => x.Value == Placeholder).Select(x => $"{x.Key} is not filled in: {Placeholder}"));
            await app.Services.GetRequiredService<IAsyncStartupValidator>().ValidateAsync();
            output.WriteLine(app.Services.GetRequiredService<HomeModel>().Describe());

            output.WriteLine(Features(app.Services));
            if (app.Environment.IsProduction())
                errors.AddRange(Fakes(app.Services));

            // Created, not started: constructors only build what they need.
            _ = app.Services.GetServices<IHostedService>().ToList();
            _ = app.Services.GetServices<IHomeEventHandler>().ToList();

            await CheckAsync("database", () => output.WriteLineAsync($"Database: {app.Services.GetRequiredService<DatabaseProbe>().Describe()}"));
        });

        await CheckAsync("nlog.config", () =>
        {
            using var factory = new LogFactory {ThrowConfigExceptions = true};
            // Loaded into the factory: its targets are known only then. Nothing is written, so no log file is created.
            factory.Configuration = new XmlLoggingConfiguration(ConfigFiles.NLog, factory);
            var directories = factory.Configuration.AllTargets.OfType<FileTarget>()
                                     .Select(x => Path.GetDirectoryName(Path.GetFullPath(x.FileName.Render(LogEventInfo.CreateNullEvent())))!)
                                     .Distinct()
                                     .ToList();
            if (directories.Count == 0)
                throw new InvalidDataException("no log files are configured");

            foreach (var directory in directories)
                output.WriteLine($"Logs: {DirectoryProbe.Describe(directory)}");
            return Task.CompletedTask;
        });

        foreach (var error in errors)
            output.WriteLine($"ERROR {error}");
        output.WriteLine(errors.Count == 0 ? "OK: the server would start" : "FAILED: the server would not start or would not work fully");

        return errors.Count == 0 ? 0 : 1;

        async Task CheckAsync(string what, Func<Task> check)
        {
            try
            {
                await check();
            }
            catch (Exception e)
            {
                errors.AddRange(Messages(e).Distinct().Select(x => $"{what}: {x}"));
            }
        }
    }

    /// <summary> What is turned on, to compare with the step of the rollout. </summary>
    private static string Features(IServiceProvider services)
    {
        var automation = Get<AutomationSettings>();
        var notifications = Get<NotificationSettings>();
        (string Name, bool IsOn)[] features =
        [
            ("automations", automation.Enabled), ("schedules", automation.Enabled && automation.SchedulesEnabled), ("cleaning", Get<CleaningSettings>().Enabled),
            ("meters", Get<MeterSettings>().Enabled), ("notification categories", notifications.CategoriesEnabled), ("health notifications", notifications.HealthEnabled),
            ("network", Get<KeeneticOptions>().Enabled),
        ];
        return $"On: {string.Join(", ", features.Where(x => x.IsOn).Select(x => x.Name).DefaultIfEmpty("nothing"))}; off: {string.Join(", ", features.Where(x => !x.IsOn).Select(x => x.Name).DefaultIfEmpty("nothing"))}";

        T Get<T>() where T : class => services.GetRequiredService<IOptions<T>>().Value;
    }

    /// <summary> The example settings of the repository copied to the server: it would answer every press and switch nothing. </summary>
    private static IEnumerable<string> Fakes(IServiceProvider services)
    {
        if (services.GetRequiredService<IOptions<MegaDOptions>>().Value.UseSimulator)
            yield return "MegaD:UseSimulator is on: the controllers are not real, no light would be switched";
        if (services.GetRequiredService<IOptions<TelegramOptions>>().Value.UseFakeBot)
            yield return "Telegram:UseFakeBot is on: neither the bot nor the notifications would work";
    }

    private static IEnumerable<string> Messages(Exception error) => error switch
    {
        AggregateException aggregate => aggregate.InnerExceptions.SelectMany(Messages),
        OptionsValidationException invalid => invalid.Failures,
        _ => [error.Message],
    };
}
