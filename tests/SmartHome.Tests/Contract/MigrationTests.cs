using Microsoft.Data.Sqlite;
using SmartHome.Tests.Infrastructure;

namespace SmartHome.Tests.Contract;

/// <summary> A new version of the server on the database of the old one: copied first, then upgraded. </summary>
[NonParallelizable]
public class MigrationTests
{
    private string data = null!;

    private string Database => Path.Combine(data, "home.db");
    private string Backups => Path.Combine(data, "backup");

    [SetUp]
    public void SetUp() => data = TempDirectory.Create();

    [TearDown]
    public void TearDown() => TempDirectory.Delete(data);

    [Test]
    public async Task OldDatabase_CopiedBeforeTheUpgrade()
    {
        await StartAndStopAsync();
        // As if the last migration has not been here yet.
        Execute("DROP TABLE Meters", "DROP TABLE MeterDays", "DELETE FROM __EFMigrationsHistory WHERE MigrationId LIKE '%_Meters'");

        await StartAndStopAsync();

        var copy = Directory.GetFiles(Backups, "before-migration-*.db").Single();
        Assert.Multiple(() =>
        {
            Assert.That(Tables(copy), Does.Contain("EntityStates").And.Not.Contain("Meters"), "the copy is the database of the old version");
            Assert.That(Tables(Database), Does.Contain("Meters"));
        });
    }

    [Test]
    public async Task NewDatabase_NothingToCopy()
    {
        await StartAndStopAsync();
        await StartAndStopAsync();

        Assert.That(Directory.GetFiles(Backups, "before-migration-*.db"), Is.Empty);
    }

    [TestCase(false, TestName = "Lock of a killed migration, nothing to upgrade")]
    [TestCase(true, TestName = "Lock of a killed migration, upgrade")]
    public async Task PowerCutDuringAMigration_ServerStillStarts(bool upgrade)
    {
        await StartAndStopAsync();
        Execute("CREATE TABLE IF NOT EXISTS __EFMigrationsLock (Id INTEGER NOT NULL CONSTRAINT PK___EFMigrationsLock PRIMARY KEY, Timestamp TEXT NOT NULL)",
                "INSERT INTO __EFMigrationsLock (Id, Timestamp) VALUES (1, '2026-10-12 00:00:00+00:00')");
        if (upgrade)
            Execute("DROP TABLE Meters", "DROP TABLE MeterDays", "DELETE FROM __EFMigrationsHistory WHERE MigrationId LIKE '%_Meters'");

        // EF Core waits for the lock forever: the house would be left without the server.
        await StartAndStopAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(Tables(Database), Does.Contain("Meters"));
    }

    [Test]
    public async Task PowerCutDuringTheVeryFirstStart_ServerStillStarts()
    {
        Execute("CREATE TABLE __EFMigrationsLock (Id INTEGER NOT NULL CONSTRAINT PK___EFMigrationsLock PRIMARY KEY, Timestamp TEXT NOT NULL)",
                "INSERT INTO __EFMigrationsLock (Id, Timestamp) VALUES (1, '2026-10-12 00:00:00+00:00')");

        await StartAndStopAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(Tables(Database), Does.Contain("Meters"));
    }

    private async Task StartAndStopAsync()
    {
        await using var factory = new HomeServerFactory(House.Example, new Dictionary<string, string?> {["Storage:DatabasePath"] = Database});
        using var client = await Task.Run(() => factory.CreateClient());
        await factory.WaitForBotAsync();
    }

    private void Execute(params string[] commands)
    {
        using var connection = Open(Database);
        foreach (var text in commands)
        {
            using var command = connection.CreateCommand();
            command.CommandText = text;
            command.ExecuteNonQuery();
        }
    }

    private static List<string> Tables(string file)
    {
        using var connection = Open(file);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
        using var reader = command.ExecuteReader();

        var tables = new List<string>();
        while (reader.Read())
            tables.Add(reader.GetString(0));
        return tables;
    }

    private static SqliteConnection Open(string file)
    {
        var connection = new SqliteConnection($"Data Source={file};Pooling=False");
        connection.Open();
        return connection;
    }
}
