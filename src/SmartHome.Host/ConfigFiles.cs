using Microsoft.Extensions.Configuration.Json;
using SmartHome.Core.Common;
using System.Text;
using System.Text.Json;

namespace SmartHome.Host;

/// <summary>
/// Everything the owner sets is in one directory, apart from the files of the program: an update replaces the program and leaves
/// the directory as it is. The house - controllers and port bindings, entities and the menu, rules - and the settings of the server
/// have no secrets in them and are kept in git; the secrets are in appsettings.json, on the server only.
/// </summary>
public static class ConfigFiles
{
    /// <summary> Another directory with the same files, e.g. of the real home for a local run; relative to the working directory. </summary>
    public const string DirectoryKey = "ConfigDirectory";

    public const string DefaultDirectory = "configs";
    public const string Settings = "settings.json";
    public const string Secrets = "appsettings.json";

    public static readonly string[] House = ["devices.json", "entities.json", "automations.json"];

    /// <summary> Needed before the other files are read, so always in <see cref="DefaultDirectory"/>. </summary>
    public static string NLog => Path.GetFullPath(Path.Combine(DefaultDirectory, "nlog.config"));

    /// <summary> The texts of the bot in the language of the house (see <see cref="Core.Common.Texts"/>); English without it. </summary>
    public const string Texts = "texts.json";

    private static readonly JsonSerializerOptions textsFormat = new() {ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true};

    public static void UseTexts(IConfiguration configuration) =>
        Core.Common.Texts.Use(LoadTexts(Path.Combine(configuration[DirectoryKey] ?? DefaultDirectory, Texts)));

    /// <exception cref="InvalidDataException"> A translation has a value its text does not: it would fail when it is shown. </exception>
    public static IReadOnlyDictionary<string, string> LoadTexts(string file)
    {
        if (!File.Exists(file))
            return new Dictionary<string, string>();

        var texts = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file), textsFormat)!;
        foreach (var (text, translated) in texts)
        {
            try
            {
                var values = CompositeFormat.Parse(text).MinimumArgumentCount;
                if (CompositeFormat.Parse(translated).MinimumArgumentCount > values)
                    throw new FormatException($"only {values} values are there");
            }
            catch (FormatException e)
            {
                throw new InvalidDataException($"{Texts}: '{translated}': {e.Message}", e);
            }
        }

        return texts;
    }

    /// <summary>
    /// The secrets override the settings, and the settings - the house. The files go below every other source: environment variables
    /// and the command line override them, never the other way round.
    /// </summary>
    public static IConfigurationBuilder AddConfigFiles(this ConfigurationManager configuration)
    {
        var directory = configuration[DirectoryKey] ?? DefaultDirectory;
        var fileProvider = configuration.GetFileProvider();
        string[] files = [..House, Settings, Secrets];

        for (var i = 0; i < files.Length; i++)
        {
            var source = new JsonConfigurationSource
                         {
                             Path = Path.Combine(directory, files[i]),
                             // Without the secrets the validation of the settings says which ones are missing.
                             Optional = files[i] == Secrets,
                             ReloadOnChange = false,
                             FileProvider = Path.IsPathRooted(directory) ? null : fileProvider,
                         };
            source.ResolveFileProvider();

            configuration.Sources.Insert(i, source);
        }

        return configuration;
    }
}
