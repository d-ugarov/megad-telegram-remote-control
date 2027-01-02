using SmartHome.Core.Network;
using System.Text.RegularExpressions;
using static SmartHome.Core.Common.Texts;

namespace SmartHome.Integrations.Keenetic;

/// <summary>
/// Answers of the command line of KeeneticOS: text for people, <c>key: value</c> aligned by the colon. The level of a field is the
/// column of its colon, not the indent: <c>expires</c> inside of <c>dhcp</c> starts right under <c>mac</c> of the client.
/// </summary>
public static partial class KeeneticParser
{
    /// <summary> <c>show ip hotspot</c>. </summary>
    /// <exception cref="InvalidDataException"> No clients: the answer is not what it was, the network is never empty. </exception>
    public static IReadOnlyList<NetworkHost> Hosts(string answer)
    {
        var hosts = HostHeader().Split(answer).Skip(1).Select(Host).ToList();
        return hosts.Count > 0 ? hosts : throw new InvalidDataException(T($"no clients in the answer of the router"));
    }

    /// <summary> <c>show ip policy</c>. </summary>
    public static IReadOnlyList<NetworkPolicy> Policies(string answer) =>
        PolicyHeader().Matches(answer).Select(x => new NetworkPolicy(x.Groups["id"].Value, FirstFilled(x.Groups["name"].Value, x.Groups["id"].Value))).ToList();

    private static NetworkHost Host(string block)
    {
        var lines = block.Split('\n');
        var level = lines.FirstOrDefault(x => x.TrimStart().StartsWith("mac:", StringComparison.Ordinal))?.IndexOf(':')
                    ?? throw new InvalidDataException(T($"a client without a MAC in the answer of the router"));
        var fields = lines.Where(x => x.IndexOf(':') == level).DistinctBy(x => x[..level]).ToDictionary(x => x[..level].Trim(), x => x[(level + 1)..].Trim());

        return new NetworkHost(fields["mac"].Replace(":", "").ToUpperInvariant(),
                               FirstFilled(Field("name"), Field("hostname"), fields["mac"]),
                               Field("ip"),
                               IsConnected: Field("active") == "yes",
                               IsRegistered: Field("registered") == "yes",
                               IsBlocked: Field("access") == "deny",
                               Field("policy") is {Length: > 0} policy ? policy : null);

        string Field(string name) => fields.GetValueOrDefault(name, "");
    }

    private static string FirstFilled(params string[] values) => values.First(x => x != "");

    [GeneratedRegex(@"^ *host: *$", RegexOptions.Multiline)]
    private static partial Regex HostHeader();

    /// <summary> <c>policy, name = Policy0, description = Any text, with (brackets):</c> </summary>
    [GeneratedRegex(@"^ *policy, name = (?<id>[^,:\s]+)(, description = (?<name>.*))?: *$", RegexOptions.Multiline)]
    private static partial Regex PolicyHeader();
}
