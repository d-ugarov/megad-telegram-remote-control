namespace SmartHome.Persistence;

/// <summary> For the check before a deployment: can this user write where the server writes. </summary>
public static class DirectoryProbe
{
    /// <summary> Throws when the directory is there but cannot be written to. </summary>
    public static string Describe(string directory)
    {
        if (!Directory.Exists(directory))
            return $"{directory} does not exist yet - the server creates it if it has the rights";

        using (File.Create(Path.Combine(directory, $".check-{Guid.NewGuid():N}"), bufferSize: 1, FileOptions.DeleteOnClose))
        {
        }

        return $"{directory}, writable";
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
