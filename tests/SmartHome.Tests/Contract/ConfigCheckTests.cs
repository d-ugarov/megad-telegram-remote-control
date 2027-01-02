using SmartHome.Host;
using SmartHome.Tests.Infrastructure;
using System.Diagnostics;

namespace SmartHome.Tests.Contract;

/// <summary>
/// <c>dotnet SmartHome.Host.dll --check</c> before a deployment, as a real process in a directory of a new version. The
/// addresses of the example flat belong to nobody; the bot is real for the config and must not be contacted.
/// </summary>
public class ConfigCheckTests
{
    private string directory = null!;

    [SetUp]
    public void SetUp()
    {
        directory = TempDirectory.Create();
        Directory.CreateDirectory(Path.Combine(directory, ConfigFiles.DefaultDirectory));
        foreach (var file in House.Example.Files)
            File.Copy(file, Path.Combine(directory, ConfigFiles.DefaultDirectory, Path.GetFileName(file)));
        File.WriteAllText(Path.Combine(directory, ConfigFiles.DefaultDirectory, ConfigFiles.Settings), "{}");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "repo-nlog.config"), Path.Combine(directory, ConfigFiles.DefaultDirectory, "nlog.config"));
        Directory.CreateDirectory(Path.Combine(directory, "data"));
    }

    [TearDown]
    public void TearDown() => TempDirectory.Delete(directory);

    [Test]
    public async Task GoodConfig_Ok_NothingStartedNothingWritten()
    {
        var (exitCode, output) = await RunAsync(Settings());

        Assert.Multiple(() =>
        {
            Assert.That(output, Does.Contain("OK: the server would start").And.Contain("Logs: ").And.Contain("26 entities").And.Contain("home.db, will be created"));
            Assert.That(exitCode, Is.Zero);
            Assert.That(Directory.GetFileSystemEntries(Path.Combine(directory, "data")), Is.Empty, "the database is not created");
            Assert.That(Directory.GetFileSystemEntries(directory).Select(Path.GetFileName), Is.EquivalentTo(new[] {ConfigFiles.DefaultDirectory, "data"}), "no logs");
        });
    }

    /// <summary> As on the server: the files of the home as they are in the repository, the secrets apart. </summary>
    [Test]
    public async Task RealHome_WithTheSecrets_Ok()
    {
        House.Real.EnsureAvailable();
        foreach (var file in House.Real.Files.Append(House.Real.SettingsFile))
            File.Copy(file, Path.Combine(directory, ConfigFiles.DefaultDirectory, Path.GetFileName(file)), overwrite: true);
        var settings = Settings();
        foreach (var (id, _, _) in House.Real.Devices)
            settings[$"MegaD__Controllers__{id}__Password"] = House.TestPassword;
        settings["Keenetic__Password"] = House.TestPassword;

        var (exitCode, output) = await RunAsync(settings);

        Assert.Multiple(() =>
        {
            Assert.That(output, Does.Contain("OK: the server would start"));
            Assert.That(exitCode, Is.Zero);
        });
    }

    [Test]
    public async Task BrokenConfig_AllReasons_ExitCodeForTheScript()
    {
        var settings = Settings();
        settings["Home__TimeZone"] = "Mars/Olympus";
        settings["Telegram__BotToken"] = "";
        settings["Storage__DatabasePath"] = "";

        var (exitCode, output) = await RunAsync(settings);

        Assert.Multiple(() =>
        {
            Assert.That(output, Does.Contain("unknown time zone 'Mars/Olympus'").And.Contain("Telegram:BotToken is required").And.Contain("Storage:DatabasePath is required"));
            Assert.That(output, Does.Contain("FAILED"));
            Assert.That(exitCode, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task ExampleSettingsOnTheServer_Failed()
    {
        // The appsettings.json of the repository copied to the server: the server would answer the presses and switch nothing.
        var settings = Settings();
        settings["MegaD__UseSimulator"] = "true";
        settings["Telegram__UseFakeBot"] = "true";
        settings["Automation__Enabled"] = "true";

        var (exitCode, output) = await RunAsync(settings);

        Assert.Multiple(() =>
        {
            Assert.That(output, Does.Contain("ERROR MegaD:UseSimulator is on").And.Contain("ERROR Telegram:UseFakeBot is on").And.Contain("On: automations; off: schedules, cleaning"));
            Assert.That(exitCode, Is.EqualTo(1));
        });
    }

    /// <summary> A password left as it is in the template is a password for the validation. </summary>
    [Test]
    public async Task PlaceholderLeftInTheSecrets_Failed()
    {
        var settings = Settings();
        settings["MegaD__Controllers__2__Password"] = "<secret>";

        var (exitCode, output) = await RunAsync(settings);

        Assert.Multiple(() =>
        {
            Assert.That(output, Does.Contain("ERROR MegaD:Controllers:2:Password is not filled in"));
            Assert.That(exitCode, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task HouseFileMissing_Failed()
    {
        File.Delete(Path.Combine(directory, ConfigFiles.DefaultDirectory, "devices.json"));

        var (exitCode, output) = await RunAsync(Settings());

        Assert.Multiple(() =>
        {
            Assert.That(output, Does.Contain("ERROR").And.Contain("devices.json"));
            Assert.That(exitCode, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task DatabaseDirectoryCannotBeCreated_Failed()
    {
        // On the server it is /var, closed for the user of the service; here - a file in the way.
        await File.WriteAllTextAsync(Path.Combine(directory, "closed"), "");
        var settings = Settings();
        settings["Storage__DatabasePath"] = "closed/data/home.db";

        var (exitCode, output) = await RunAsync(settings);

        Assert.Multiple(() =>
        {
            Assert.That(output, Does.Contain("ERROR database:"));
            Assert.That(exitCode, Is.EqualTo(1));
        });
    }

    private static Dictionary<string, string> Settings() => new()
                                                            {
                                                                ["MegaD__Controllers__1__Password"] = House.TestPassword,
                                                                ["MegaD__Controllers__2__Password"] = House.TestPassword,
                                                                ["Telegram__BotToken"] = "123456:TEST-TOKEN",
                                                                ["Telegram__AllowedUsers__0"] = "111",
                                                                ["Telegram__NotificationChatId"] = "555",
                                                                ["Storage__DatabasePath"] = "data/home.db",
                                                            };

    private async Task<(int ExitCode, string Output)> RunAsync(Dictionary<string, string> settings)
    {
        var start = new ProcessStartInfo("dotnet", [typeof(ConfigCheck).Assembly.Location, ConfigCheck.Argument])
                    {
                        WorkingDirectory = directory,
                        RedirectStandardOutput = true,
                        StandardOutputEncoding = System.Text.Encoding.UTF8,
                        Environment = {["DOTNET_ENVIRONMENT"] = "Production", ["ASPNETCORE_ENVIRONMENT"] = "Production"},
                    };
        foreach (var (key, value) in settings)
            start.Environment[key] = value;

        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, output);
    }
}
