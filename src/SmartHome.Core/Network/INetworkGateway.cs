using SmartHome.Core.Common;

namespace SmartHome.Core.Network;

/// <summary>
/// The router of the house, implemented by an integration: its clients and the connection policies they go to the internet by.
/// The router is the only source: nothing is kept here or in the config. Methods do not throw.
/// </summary>
public interface INetworkGateway
{
    bool IsEnabled { get; }

    Task<OperationResult<NetworkSnapshot>> ReadAsync(CancellationToken cancellationToken);

    /// <summary> Assigns the policy and saves the settings of the router: without it the change is lost with a restart of the router. </summary>
    /// <param name="mac"> <see cref="NetworkHost.Mac"/>. </param>
    /// <param name="policy"> <see cref="NetworkPolicy.Id"/>; null - the default one. </param>
    Task<OperationResult> SetPolicyAsync(string mac, string? policy, CancellationToken cancellationToken);
}

public sealed record NetworkSnapshot(IReadOnlyList<NetworkHost> Hosts, IReadOnlyList<NetworkPolicy> Policies);

/// <param name="Mac"> 12 upper-case hex digits without separators. </param>
/// <param name="IsRegistered"> The router assigns policies only to registered clients. </param>
/// <param name="IsBlocked"> The internet is forbidden to the client on the router. </param>
/// <param name="Policy"> <see cref="NetworkPolicy.Id"/>; null - the client has no policy of its own, the default one works. </param>
public sealed record NetworkHost(string Mac, string Name, string Ip, bool IsConnected, bool IsRegistered, bool IsBlocked, string? Policy);

/// <param name="Name"> For people, as set on the router. </param>
public sealed record NetworkPolicy(string Id, string Name);
