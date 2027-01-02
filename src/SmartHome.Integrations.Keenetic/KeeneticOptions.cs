using Microsoft.Extensions.Options;

namespace SmartHome.Integrations.Keenetic;

/// <summary> The router over SSH in the home network. The clients and the policies are not here: they are read from the router. </summary>
public sealed class KeeneticOptions
{
    public const string Section = "Keenetic";

    public bool Enabled { get; init; }

    /// <summary> <c>192.168.0.1</c>. </summary>
    public string Address { get; init; } = "";

    public int Port { get; init; } = 22;

    /// <summary> A user of the router with access to the command line. </summary>
    public string User { get; init; } = "";

    /// <summary> A secret: appsettings of the server. </summary>
    public string Password { get; init; } = "";

    /// <summary>
    /// SHA256 of the key of the router (<c>show ssh fingerprint</c>): the password goes to no other machine. The router has a key of
    /// each type; the error of a wrong one names the key it was reached with.
    /// </summary>
    public string HostKeyFingerprint { get; init; } = "";
}

internal sealed class KeeneticOptionsValidator : IValidateOptions<KeeneticOptions>
{
    public ValidateOptionsResult Validate(string? name, KeeneticOptions options)
    {
        if (!options.Enabled)
            return ValidateOptionsResult.Success;

        (string Name, string Value)[] required =
        [
            (nameof(options.Address), options.Address), (nameof(options.User), options.User), (nameof(options.Password), options.Password),
            (nameof(options.HostKeyFingerprint), options.HostKeyFingerprint),
        ];
        var errors = required.Where(x => string.IsNullOrWhiteSpace(x.Value)).Select(x => $"Keenetic:{x.Name} is required").ToList();

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
