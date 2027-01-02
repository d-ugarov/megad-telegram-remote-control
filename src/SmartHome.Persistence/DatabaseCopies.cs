using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Globalization;
using static SmartHome.Core.Common.Texts;

namespace SmartHome.Persistence;

/// <summary>
/// Copies of the database in <see cref="DatabaseLocation.BackupDirectory"/>, made by the online backup of SQLite: consistent
/// while the server writes. Every kind of copies has its own prefix; the last <see cref="StorageOptions.BackupCount"/> of a kind
/// are kept. The caller holds the <see cref="DatabaseGate"/>.
/// </summary>
internal sealed class DatabaseCopies(DatabaseLocation location, IOptions<StorageOptions> options, TimeProvider timeProvider, ILogger<DatabaseCopies> logger)
{
    public const string Daily = "home-";

    /// <summary> Before a new version of the server changes the schema: what to go back to together with the old version. </summary>
    public const string BeforeMigration = "before-migration-";

    /// <summary> Copies of a database that has disappeared: out of the way of the rotation, deleted only by hand. </summary>
    private const string KeptDirectory = "kept-";

    private const string Extension = ".db";
    private const string Temporary = ".tmp";
    private const string TimeFormat = "yyyyMMdd-HHmmss";

    public DateTimeOffset? LastOf(string prefix) => Find(prefix) is [.., var last] ? last.Time : null;

    public void Create(string prefix)
    {
        Directory.CreateDirectory(location.BackupDirectory);
        var file = Path.Combine(location.BackupDirectory, prefix + timeProvider.GetUtcNow().ToString(TimeFormat, CultureInfo.InvariantCulture) + Extension);
        var temporary = file + Temporary;

        // Left by a copy cut short.
        foreach (var old in Directory.GetFiles(location.BackupDirectory, "*" + Extension + Temporary))
            File.Delete(old);

        try
        {
            using (var source = new SqliteConnection(location.ConnectionString))
            using (var target = new SqliteConnection(DatabaseLocation.ConnectionStringOf(temporary)))
            {
                source.Open();
                target.Open();
                source.BackupDatabase(target);
                Check(target);
            }

            File.Move(temporary, file, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
        logger.LogInformation("Database backed up to {File}", file);

        foreach (var old in Find(prefix).SkipLast(options.Value.BackupCount))
        {
            File.Delete(old.File);
            logger.LogInformation("Old backup {File} deleted", old.File);
        }
    }

    /// <summary>
    /// The database is new, but there are copies of an older one: a week of copies of the new one would push them out.
    /// </summary>
    /// <returns> Where they are now; null - there are none. </returns>
    public string? SetAside()
    {
        var files = new[] {Daily, BeforeMigration}.SelectMany(Find).Select(x => x.File).ToList();
        if (files.Count == 0)
            return null;

        var directory = Path.Combine(location.BackupDirectory, KeptDirectory + timeProvider.GetUtcNow().ToString(TimeFormat, CultureInfo.InvariantCulture));
        Directory.CreateDirectory(directory);
        foreach (var file in files)
            File.Move(file, Path.Combine(directory, Path.GetFileName(file)));

        logger.LogWarning("The database is new, {Count} copies of the old one are kept in {Directory}", files.Count, directory);
        return directory;
    }

    /// <summary>
    /// SQLite copies a damaged page as it is: without the check a week of copies of a damaged database would push out the last
    /// good one.
    /// </summary>
    private static void Check(SqliteConnection copy)
    {
        using var command = copy.CreateCommand();
        command.CommandText = "PRAGMA quick_check(1)";
        if (command.ExecuteScalar() is not "ok" and var problem)
            throw new InvalidDataException(T($"the database is damaged ({problem}), the previous copies are kept"));
    }

    /// <summary> Oldest first. </summary>
    private List<(string File, DateTimeOffset Time)> Find(string prefix)
    {
        if (!Directory.Exists(location.BackupDirectory))
            return [];

        return Directory.GetFiles(location.BackupDirectory, prefix + "*" + Extension)
                        .Select(x => (File: x, Name: Path.GetFileNameWithoutExtension(x)[prefix.Length..]))
                        .Select(x => DateTimeOffset.TryParseExact(x.Name, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
                                         ? (x.File, Time: time)
                                         : (x.File, Time: DateTimeOffset.MinValue))
                        .Where(x => x.Time != DateTimeOffset.MinValue)
                        .OrderBy(x => x.Time)
                        .ToList();
    }
}
