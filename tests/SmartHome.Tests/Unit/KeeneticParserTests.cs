using SmartHome.Core.Network;
using SmartHome.Integrations.Keenetic;

namespace SmartHome.Tests.Unit;

/// <summary> The layout of the answers is of KeeneticOS 5.2.2, the clients are made up. </summary>
public class KeeneticParserTests
{
    private const string Hotspot = """
        show ip hotspot

                     host:
                          mac: 02:00:00:00:00:0a
                          via: 02:00:00:00:00:0a
                           ip: 192.168.0.30
                          ip6:
                     hostname: phone-of-guest
                         name: Phone (2)
                 mws-backhaul: no

                    interface:
                               id: Bridge0
                             name: Home
                      description: Home VLAN

                         dhcp:
                          expires: 23950

                   registered: yes
                       access: permit
                     schedule:
                       policy:
                     priority: 6
                       active: yes
                         link: up

                          _11: k

                          _11: v

                       uptime: 1251

                traffic-shape:
                               rx: 0
                             mode: mac
                         schedule:

                     host:
                          mac: 02:00:00:00:00:0b
                           ip: 0.0.0.0
                     hostname:
                         name: TV
                   registered: yes
                       access: permit
                       policy: Policy2
                       active: no

                     host:
                          mac: 02:00:00:00:00:0c
                           ip: 0.0.0.0
                     hostname: tablet
                         name:
                   registered: no
                       access: deny
                       policy:
                       active: no

        """;

    [Test]
    public void Hosts_FieldsOfTheClient_NotOfItsBlocks()
    {
        Assert.That(KeeneticParser.Hosts(Hotspot), Is.EqualTo(new[]
                                                              {
                                                                  new NetworkHost("02000000000A", "Phone (2)", "192.168.0.30", IsConnected: true, IsRegistered: true, IsBlocked: false, null),
                                                                  new NetworkHost("02000000000B", "TV", "0.0.0.0", IsConnected: false, IsRegistered: true, IsBlocked: false, "Policy2"),
                                                                  new NetworkHost("02000000000C", "tablet", "0.0.0.0", IsConnected: false, IsRegistered: false, IsBlocked: true, null),
                                                              }));
    }

    [TestCase("")]
    [TestCase("show ip hotspot\n\n")]
    [TestCase("host:\n  something: else\n")]
    public void Hosts_UnexpectedAnswer_ErrorNotAnEmptyNetwork(string answer)
    {
        Assert.That(() => KeeneticParser.Hosts(answer), Throws.TypeOf<InvalidDataException>());
    }

    [Test]
    public void Policies_NameOrId()
    {
        const string answer = """
            show ip policy

                       policy, name = Policy0, description = VPN, abroad (fast): all:
                             mark: ffffaaa
                           table4: 4096

                            route:
                                  destination: 0.0.0.0/0

                       policy, name = Policy2, description = :
                             mark: ffffaac

            """;

        Assert.That(KeeneticParser.Policies(answer), Is.EqualTo(new[] {new NetworkPolicy("Policy0", "VPN, abroad (fast): all"), new NetworkPolicy("Policy2", "Policy2")}));
    }
}
