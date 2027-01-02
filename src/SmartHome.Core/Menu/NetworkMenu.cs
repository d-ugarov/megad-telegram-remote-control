using Microsoft.Extensions.Logging;
using SmartHome.Core.Network;
using System.Net.NetworkInformation;
using static SmartHome.Core.Common.Texts;

namespace SmartHome.Core.Menu;

/// <summary>
/// The clients of the router in the menu: who is in the network, a page per client with the policies of the router. Read from the
/// router every time. A press on a policy sets it at once: the button says which one, so a repeated press does no harm.
/// </summary>
public sealed class NetworkMenu(INetworkGateway network, ILogger<NetworkMenu> logger)
{
    /// <summary> Telegram takes 100 buttons at most, the footer included. </summary>
    private const int MaxHosts = 90;

    private static string DefaultPolicy => T($"Default");

    public bool IsAvailable => network.IsEnabled;

    public async Task<MenuPage> RenderAsync(bool connected, CancellationToken cancellationToken)
    {
        var read = await network.ReadAsync(cancellationToken);
        if (read.Data is not { } data)
            return Failed(T($"The router has not been read: {read.Error}"));

        var hosts = data.Hosts.Where(x => x.IsConnected == connected).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var others = data.Hosts.Count - hosts.Count;

        var buttons = hosts.Take(MaxHosts).Select(x => new MenuButton(ButtonText(x, data), new MenuAction.NetworkHost(x.Mac))).ToList();
        buttons.Add(connected
                        ? new MenuButton(T($"Not in the network: {others}") + MenuTexts.SubPageMark, new MenuAction.Network(Connected: false))
                        : new MenuButton(T($"In the network: {others}") + MenuTexts.SubPageMark, new MenuAction.Network(Connected: true)));

        return new MenuPage(MenuTexts.Network, [connected ? T($"In the network: {hosts.Count}") : T($"Not in the network: {hosts.Count}")], buttons,
                            [new MenuButton(MenuTexts.DashboardButton, new MenuAction.Dashboard())]);
    }

    /// <param name="result"> What the last press has done. </param>
    public async Task<MenuPage> RenderHostAsync(string mac, CancellationToken cancellationToken, string? result = null)
    {
        var read = await network.ReadAsync(cancellationToken);
        if (read.Data is not { } data)
            return Failed(T($"The router has not been read: {read.Error}"), result);

        if (data.Hosts.FirstOrDefault(x => x.Mac == mac) is not { } host)
            return new MenuPage(MenuTexts.Network, [T($"The router does not know this client any more.")], [], Footer());

        List<string> text = result == null ? [] : [result];
        text.Add(host.IsConnected ? T($"In the network, {host.Ip}") : T($"Not in the network"));
        text.Add(T($"Policy: {PolicyName(host, data) ?? DefaultPolicy}"));

        List<MenuButton> buttons = [];
        if (WhyFixed(host) is { } reason)
        {
            text.Add(reason);
        }
        else
        {
            buttons.Add(PolicyButton(null, DefaultPolicy));
            buttons.AddRange(data.Policies.Select(x => PolicyButton(x.Id, x.Name)));
        }

        return new MenuPage(host.Name, text, buttons, Footer());

        // The current policy only draws the page again.
        MenuButton PolicyButton(string? policy, string name) => policy == host.Policy
            ? new MenuButton($"✓ {name}", new MenuAction.NetworkHost(mac))
            : new MenuButton(name, new MenuAction.SetNetworkPolicy(mac, policy));
    }

    /// <summary>
    /// The page shows what the router says after the change, not what was asked for. After a failure it is not asked again: the bot
    /// would wait for a dead router twice.
    /// </summary>
    public async Task<MenuPage> SetPolicyAsync(string mac, string? policy, CancellationToken cancellationToken)
    {
        var set = await network.SetPolicyAsync(mac, policy, cancellationToken);
        logger.LogInformation("Menu: network policy {Policy} for {Mac}: {Result}", policy ?? DefaultPolicy, mac, set.Report());

        return set.IsSuccess ? await RenderHostAsync(mac, cancellationToken, T($"✅ Changed")) : Failed(set.Error!);
    }

    private static string ButtonText(NetworkHost host, NetworkSnapshot data) => PolicyName(host, data) is { } policy ? $"{host.Name} — {policy}" : host.Name;

    /// <summary> Null - the default one. </summary>
    private static string? PolicyName(NetworkHost host, NetworkSnapshot data) => host switch
    {
        {IsBlocked: true} => T($"no internet"),
        {Policy: { } id} => data.Policies.FirstOrDefault(x => x.Id == id)?.Name ?? id,
        _ => null,
    };

    /// <returns> Why the policy cannot be changed from here; null - it can. </returns>
    private static string? WhyFixed(NetworkHost host) => host switch
    {
        {IsRegistered: false} => T($"Not registered on the router: it has no policies for such a client."),
        {IsBlocked: true} => T($"The internet is forbidden to it on the router: allow it in the Keenetic app."),
        _ when IsThisMachine(host) => T($"This is the server itself: without the internet the bot would go silent, and there would be nothing to change it back with."),
        _ => null,
    };

    private static bool IsThisMachine(NetworkHost host) => NetworkInterface.GetAllNetworkInterfaces().Any(x => x.GetPhysicalAddress().ToString() == host.Mac);

    private static MenuPage Failed(string problem, string? result = null) =>
        new(MenuTexts.Network, result == null ? [$"⚠️ {problem}"] : [result, $"⚠️ {problem}"], [], Footer());

    private static IReadOnlyList<MenuButton> Footer() =>
        [new MenuButton(MenuTexts.BackButton, new MenuAction.Network(Connected: true)), new MenuButton(MenuTexts.DashboardButton, new MenuAction.Dashboard())];
}
