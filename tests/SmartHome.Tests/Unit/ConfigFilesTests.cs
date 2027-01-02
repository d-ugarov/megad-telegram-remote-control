using Microsoft.Extensions.Configuration;
using SmartHome.Host;
using SmartHome.Tests.Infrastructure;

namespace SmartHome.Tests.Unit;

/// <summary> The house, the settings over it, the secrets over both; environment variables and the command line override them all. </summary>
public class ConfigFilesTests
{
    private string directory = null!;

    [SetUp]
    public void SetUp()
    {
        directory = Path.Combine(Path.GetTempPath(), "smart-home-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "devices.json"), """{ "MegaD": { "Controllers": { "1": { "Address": "http://10.0.0.1", "Password": "from-house-file" } } } }""");
        File.WriteAllText(Path.Combine(directory, "entities.json"), "{}");
        File.WriteAllText(Path.Combine(directory, "automations.json"), "{}");
        File.WriteAllText(Path.Combine(directory, "settings.json"), """{ "Meters": { "Enabled": true }, "Keenetic": { "User": "from-settings", "Password": "from-settings" } }""");
        File.WriteAllText(Path.Combine(directory, "appsettings.json"), """{ "Keenetic": { "Password": "from-secrets" } }""");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(directory, recursive: true);

    [Test]
    public void Files_EachOverTheOneBefore()
    {
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
                                            {
                                                [ConfigFiles.DirectoryKey] = directory,
                                                ["MegaD:Controllers:1:Password"] = "from-environment",
                                            });

        configuration.AddConfigFiles();

        Assert.Multiple(() =>
        {
            Assert.That(configuration["MegaD:Controllers:1:Password"], Is.EqualTo("from-environment"));
            Assert.That(configuration["MegaD:Controllers:1:Address"], Is.EqualTo("http://10.0.0.1"));
            Assert.That(configuration["Keenetic:User"], Is.EqualTo("from-settings"));
            Assert.That(configuration["Keenetic:Password"], Is.EqualTo("from-secrets"));
            Assert.That(configuration["Meters:Enabled"], Is.EqualTo("True").IgnoreCase);
        });
    }

    /// <summary> These files are kept in git. </summary>
    [TestCaseSource(typeof(House), nameof(House.All))]
    public void Files_NoSecrets(House house)
    {
        house.EnsureAvailable();

        var configuration = new ConfigurationBuilder();
        foreach (var file in house.Files.Append(house.SettingsFile))
            configuration.AddJsonFile(file);

        var secrets = configuration.Build().AsEnumerable().Select(x => x.Key)
                                   .Where(x => x.EndsWith(":Password", StringComparison.OrdinalIgnoreCase) || x.EndsWith(":BotToken", StringComparison.OrdinalIgnoreCase) ||
                                               x.Contains(":Proxy", StringComparison.OrdinalIgnoreCase));
        Assert.That(secrets, Is.Empty);
    }
}
