using System.Reflection;

namespace SmartHome.Core.Health;

/// <summary> The version of the running server: <c>2.0.0+8c8a286</c>, the commit it was built from after the plus. </summary>
public static class AppVersion
{
    private const int CommitLength = 7;

    public static string Current { get; } =
        Short(typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown");

    private static string Short(string version) =>
        version.Split('+') is [var number, {Length: > CommitLength} commit] ? $"{number}+{commit[..CommitLength]}" : version;
}
