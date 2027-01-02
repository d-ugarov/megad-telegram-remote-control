namespace SmartHome.Persistence;

/// <summary> For the check before a deployment: can this user write where the server writes. </summary>
public static class DirectoryProbe
{
    /// <summary> Throws when the directory cannot be written to, or is not there and cannot be created. </summary>
    public static string Describe(string directory)
    {
        var existing = directory;
        while (!Path.Exists(existing))
            existing = Path.GetDirectoryName(existing) ?? throw new DirectoryNotFoundException($"{directory} does not exist");

        using (File.Create(Path.Combine(existing, $".check-{Guid.NewGuid():N}"), bufferSize: 1, FileOptions.DeleteOnClose))
        {
        }

        return existing == directory ? $"{directory}, writable" : $"{directory}, will be created";
    }
}

/// <summary> The database is not opened. </summary>
public sealed class DatabaseProbe
{
    private readonly DatabaseLocation location;

    internal DatabaseProbe(DatabaseLocation location) => this.location = location;

    /// <summary> Throws when the server could not write the database. </summary>
    public string Describe()
    {
        // SQLite writes its journal next to the database, so the rights to the directory matter, not only to the file.
        var directory = DirectoryProbe.Describe(Path.GetDirectoryName(location.DatabaseFile)!);

        if (!File.Exists(location.DatabaseFile))
            return $"{location.DatabaseFile}, will be created; {directory}";

        using var database = new FileStream(location.DatabaseFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        return $"{location.DatabaseFile}, {database.Length / 1024} KB; {directory}";
    }
}
