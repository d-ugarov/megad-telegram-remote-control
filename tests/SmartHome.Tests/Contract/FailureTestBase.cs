using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SmartHome.Core.Automations;
using SmartHome.Core.Devices;
using SmartHome.Core.Entities;
using SmartHome.Core.Home;
using SmartHome.Core.Menu;
using SmartHome.Core.Meters;
using SmartHome.Core.State;
using SmartHome.Core.Valves;
using SmartHome.Tests.Fakes;
using SmartHome.Tests.Infrastructure;

namespace SmartHome.Tests.Contract;

/// <summary> The server that is stopped and started again on the same database, with a clock of its own. </summary>
[NonParallelizable]
public abstract class FailureTestBase
{
    protected const string Leak = "/megad/1?pt=6&cnt=4";
    protected static readonly MegaDCommand closeValves = new("1", 6, "d");
    protected static readonly MenuAction openValves = new MenuAction.AskValve("bathroom_water", "valve.bathroom", ValveCommand.Open);
    protected static readonly DateTimeOffset start = new(2026, 10, 10, 12, 0, 0, TimeSpan.Zero);

    protected FakeTimeProvider time = null!;
    protected HomeServerFactory factory = null!;
    protected HttpClient client = null!;
    protected string data = null!;

    protected IReadOnlyList<MegaDCommand> Commands => factory.Network.Commands;
    protected MenuService Menu => factory.Services.GetRequiredService<MenuService>();
    protected AutomationEngine Engine => factory.Services.GetRequiredService<AutomationEngine>();
    protected FakeMegaD MegaD1 => factory.Network.Devices["1"];
    protected FakeMegaD MegaD2 => factory.Network.Devices["2"];

    [SetUp]
    public void SetUp() => data = TempDirectory.Create();

    [TearDown]
    public async Task TearDown()
    {
        await StopAsync();
        TempDirectory.Delete(data);
    }

    protected Task<MenuPage> CleanAsync(CleaningChange change) =>
        Menu.HandleAsync(new MenuAction.ChangeCleaning("bathroom_water", "valve.bathroom", change), CancellationToken.None);

    protected void Start(DateTimeOffset now, Dictionary<string, string?>? settings = null, Action<HomeServerFactory>? beforeStart = null, House? house = null)
    {
        time = new FakeTimeProvider(now);
        var all = new Dictionary<string, string?> {["Cleaning:Enabled"] = "true", ["Storage:DatabasePath"] = Path.Combine(data, "home.db")};
        foreach (var (key, value) in settings ?? [])
            all[key] = value;
        factory = new HomeServerFactory(house ?? House.Example, all, services => services.AddSingleton<TimeProvider>(time));
        beforeStart?.Invoke(factory);
        client = factory.CreateClient();
    }

    protected void SetCounters(int count)
    {
        for (var port = 0; port < 4; port++)
            MegaD1.SetCounter(port, count);
    }

    protected async Task StopAsync()
    {
        client.Dispose();
        await factory.DisposeAsync();
    }

    protected void Execute(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={Path.Combine(data, "home.db")};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    protected List<string> Sent() => factory.Network.Telegram.Calls.Where(x => x.Method == "sendMessage").Select(x => x.Body["text"]!.GetValue<string>()).ToList();

    protected async Task OutputAsync(string device, int port, bool on)
    {
        factory.Network.Devices[device].Set(port, on);
        await client.GetAsync($"/megad/{device}?pt={port}&mdid=1&v={(on ? 1 : 0)}");
    }

    protected async Task AdvanceAsync(TimeSpan total, TimeSpan step)
    {
        for (var passed = TimeSpan.Zero; passed < total; passed += step)
        {
            await Task.Delay(20, CancellationToken.None);
            time.Advance(step);
        }

        await Task.Delay(300, CancellationToken.None);
    }

    protected static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            if (timeout.IsCancellationRequested)
                Assert.Fail($"Timed out waiting: {what}");
            await Task.Delay(20, CancellationToken.None);
        }
    }
}
