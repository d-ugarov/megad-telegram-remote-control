using Microsoft.Extensions.DependencyInjection;
using SmartHome.Core.Common;
using SmartHome.Core.Menu;
using SmartHome.Core.Network;
using SmartHome.Tests.Infrastructure;
using System.Net.NetworkInformation;

namespace SmartHome.Tests.Contract;

/// <summary> The clients of the router in the bot: the lists come from the router, a press changes the policy there. </summary>
[NonParallelizable]
public class NetworkTests
{
    private readonly FakeRouter router = new();
    private HomeServerFactory factory = null!;
    private BotSession owner = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        factory = new HomeServerFactory(House.Example, testServices: x => x.AddSingleton<INetworkGateway>(router));
        await factory.WaitForBotAsync();
        owner = new BotSession(factory.Network.Telegram);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await factory.DisposeAsync();

    [SetUp]
    public void SetUp() => router.Reset();

    [Test]
    public async Task Policy_ChangedFromTheBot()
    {
        var network = await OpenAsync();
        var tv = await owner.PressAsync(network, "TV — VPN");
        var changed = await owner.PressAsync(tv, "Second VPN");
        var byDefault = await owner.PressAsync(changed, "Default");

        Assert.Multiple(() =>
        {
            Assert.That(network.Describe(), Is.EqualTo(new[] {"# 🌐 Network\n\nIn the network: 2", "  [Phone]", "  [TV — VPN]", "  [Not in the network: 3 ▶]", "  [🔼 Dashboard]"}));
            Assert.That(tv.Describe(), Is.EqualTo(new[]
                                                  {
                                                      "# TV\n\nIn the network, 192.168.0.40\n\nPolicy: VPN", "  [Default]", "  [✓ VPN]", "  [Second VPN]", "  [↩ Back] | [🔼 Dashboard]",
                                                  }));
            Assert.That(changed.Text, Is.EqualTo("TV\n\n✅ Changed\n\nIn the network, 192.168.0.40\n\nPolicy: Second VPN"));
            Assert.That(byDefault.Text, Does.EndWith("Policy: Default"));
        });
    }

    [Test]
    public async Task NotChanged_TheReason_TheRouterIsNotAskedAgain()
    {
        var tv = await owner.PressAsync(await OpenAsync(), "TV — VPN");
        router.SetError = "the router refused";
        router.ReadError = "asked again";

        var page = await owner.PressAsync(tv, "Second VPN");

        Assert.That(page.Text, Is.EqualTo("🌐 Network\n\n⚠️ the router refused"));
    }

    [TestCase("Tablet — no internet", "The internet is forbidden")]
    [TestCase("Guest", "Not registered")]
    [TestCase("Server", "This is the server itself")]
    public async Task PolicyIsNotForThisClient_NoButtons(string client, string reason)
    {
        var others = await owner.PressAsync(await OpenAsync(), "Not in the network: 3 ▶");

        var page = await owner.PressAsync(others, client);

        Assert.That(page.Text, Does.Contain(reason));
        Assert.That(page.Buttons, Is.Empty);
    }

    [Test]
    public async Task RouterDoesNotAnswer_SaidOnThePage()
    {
        router.ReadError = "no answer in 10 s";

        var page = await OpenAsync();

        Assert.That(page.Text, Does.Contain("⚠️ The router has not been read: no answer in 10 s"));
    }

    [Test]
    public async Task TurnedOff_NoPage()
    {
        await using var plain = new HomeServerFactory(House.Example);
        await plain.WaitForBotAsync();

        var dashboard = await new BotSession(plain.Network.Telegram).SendTextAsync();

        Assert.That(dashboard.Buttons.Select(x => x.Text), Has.None.EqualTo(MenuTexts.NetworkButton));
    }

    private async Task<BotPage> OpenAsync() => await owner.PressAsync(await owner.SendTextAsync(), MenuTexts.NetworkButton);

    private sealed class FakeRouter : INetworkGateway
    {
        private static readonly NetworkPolicy[] policies = [new("Policy0", "VPN"), new("Policy1", "Second VPN")];

        private List<NetworkHost> hosts = [];

        public string? ReadError { get; set; }
        public string? SetError { get; set; }

        public bool IsEnabled => true;

        public void Reset()
        {
            ReadError = SetError = null;
            var server = NetworkInterface.GetAllNetworkInterfaces().Select(x => x.GetPhysicalAddress().ToString()).First(x => x.Length == 12);
            hosts =
            [
                new NetworkHost("02000000000A", "TV", "192.168.0.40", IsConnected: true, IsRegistered: true, IsBlocked: false, "Policy0"),
                new NetworkHost("02000000000B", "Phone", "192.168.0.41", IsConnected: true, IsRegistered: true, IsBlocked: false, null),
                new NetworkHost("02000000000C", "Tablet", "0.0.0.0", IsConnected: false, IsRegistered: true, IsBlocked: true, null),
                new NetworkHost("02000000000D", "Guest", "0.0.0.0", IsConnected: false, IsRegistered: false, IsBlocked: false, null),
                new NetworkHost(server, "Server", "0.0.0.0", IsConnected: false, IsRegistered: true, IsBlocked: false, null),
            ];
        }

        public Task<OperationResult<NetworkSnapshot>> ReadAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ReadError == null ? OperationResult<NetworkSnapshot>.Ok(new NetworkSnapshot(hosts, policies)) : OperationResult<NetworkSnapshot>.Failed(ReadError));

        public Task<OperationResult> SetPolicyAsync(string mac, string? policy, CancellationToken cancellationToken)
        {
            if (SetError != null)
                return Task.FromResult(OperationResult.Failed(SetError));

            hosts = hosts.Select(x => x.Mac == mac ? x with {Policy = policy} : x).ToList();
            return Task.FromResult(OperationResult.Ok());
        }
    }
}
