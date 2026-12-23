using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Free IPs of the new VM: VMs and nodes of all datacenters, UniFi devices, the reason an address is taken,
///     the list of free ones.
/// </summary>
[TestFixture]
public sealed class NewVmIpRulesTests
{
    private static readonly NewVmVnetDto _Vnet = new() { Name = "vnet-prod", Prefix = "172.21.0", Gateway = 1 };

    private static readonly NetworkDatacenterFacts _Lyon = new()
    {
        Id = "lyon", Name = "Lyon",
        Nodes = [new NetworkHostFacts { Name = "pve-ly1", ManagementIp = "172.21.0.2" }]
    };

    private static readonly NetworkDatacenterFacts _Paris = new()
    {
        Id = "paris", Name = "Paris",
        Guests = [new NetworkGuestFacts { DatacenterId = "paris", VmId = 25049, Name = "crm-prod", Ips = ["172.21.0.49"] }]
    };

    private static readonly UnifiReadingDto _Unifi = new()
    {
        ControllerId = "u1",
        Devices = [new UnifiDeviceReading { Id = "d1", Name = "switch-rdc", Ip = "172.21.0.3" }],
        Clients = [new UnifiClientReading { Mac = "aa:bb:cc:dd:ee:ff", Ip = "172.21.0.50", Name = "imprimante-rdc" }, new UnifiClientReading { Mac = "11:22:33:44:55:66", Ip = "172.21.0.51" }]
    };

    private static IReadOnlyDictionary<string, string> Owners() => NewVmIpRules.Owners([_Lyon, _Paris], [_Unifi]);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Owners_WhenTheTargetVmIsExcepted_ShouldNotHoldItsOwnAddressNorItsUnifiEntry", Owners_WhenTheTargetVmIsExcepted_ShouldNotHoldItsOwnAddressNorItsUnifiEntry),
            ("FreeOctets_ShouldSkipHeldAddressesTheGatewayAndTheDhcpRange", FreeOctets_ShouldSkipHeldAddressesTheGatewayAndTheDhcpRange),
            ("FreeOctets_WhenTheRangeIsNarrowed_ShouldStayInsideIt", FreeOctets_WhenTheRangeIsNarrowed_ShouldStayInsideIt),
            ("Owners_WhenTheHolderIsOutsideThePersonsScope_ShouldNotNameIt", Owners_WhenTheHolderIsOutsideThePersonsScope_ShouldNotNameIt),
            ("Refusal_WhenTheAddressIsFreeOrBreaksARule_ShouldUseTheUsualRules", Refusal_WhenTheAddressIsFreeOrBreaksARule_ShouldUseTheUsualRules),
            ("Owners_WhenTwoSourcesHoldTheSameAddress_ShouldKeepTheFirst", Owners_WhenTwoSourcesHoldTheSameAddress_ShouldKeepTheFirst),
            ("""Refusal_WhenTheAddressIsHeldAnywhere_ShouldSayWho (49, "prise par crm-prod sur Paris")""", () => Refusal_WhenTheAddressIsHeldAnywhere_ShouldSayWho(49, "prise par crm-prod sur Paris")),
            ("""Refusal_WhenTheAddressIsHeldAnywhere_ShouldSayWho (2, "prise par le nœud pve-ly1 sur Lyon")""", () => Refusal_WhenTheAddressIsHeldAnywhere_ShouldSayWho(2, "prise par le nœud pve-ly1 sur Lyon")),
            ("""Refusal_WhenTheAddressIsHeldAnywhere_ShouldSayWho (50, "vue par UniFi : imprimante-rdc")""", () => Refusal_WhenTheAddressIsHeldAnywhere_ShouldSayWho(50, "vue par UniFi : imprimante-rdc")),
            ("""Refusal_WhenTheAddressIsHeldAnywhere_ShouldSayWho (51, "vue par UniFi : 11:22:33:44:55:66")""", () => Refusal_WhenTheAddressIsHeldAnywhere_ShouldSayWho(51, "vue par UniFi : 11:22:33:44:55:66")),
            ("""Refusal_WhenTheAddressIsHeldAnywhere_ShouldSayWho (3, "vue par UniFi : switch-rdc")""", () => Refusal_WhenTheAddressIsHeldAnywhere_ShouldSayWho(3, "vue par UniFi : switch-rdc")));

        void Owners_WhenTheTargetVmIsExcepted_ShouldNotHoldItsOwnAddressNorItsUnifiEntry()
        {
            var self = new NetworkDatacenterFacts
            {
                Id = "paris", Name = "Paris",
                Guests =
                [
                    new NetworkGuestFacts
                    {
                        DatacenterId = "paris", VmId = 25057, Name = "web", Ips = ["172.21.120.57"], Nics = [new GuestNetwork { Key = "net0", Mac = "bc:24:11:00:00:57" }]
                    },
                    new NetworkGuestFacts { DatacenterId = "paris", VmId = 25058, Name = "autre", Ips = ["172.21.120.58"] }
                ]
            };
            var unifi = _Unifi with { Clients = [new UnifiClientReading { Mac = "BC:24:11:00:00:57", Ip = "172.21.120.57", Name = "web" }] };

            var withSelf = NewVmIpRules.Owners([self], [unifi]);
            var without = NewVmIpRules.Owners([self], [unifi], except: ("paris", 25057));

            Assert.Multiple(() =>
            {
                Assert.That(withSelf, Does.ContainKey("172.21.120.57"));
                Assert.That(without, Does.Not.ContainKey("172.21.120.57"));
                Assert.That(without, Does.ContainKey("172.21.120.58"), "les autres VM restent des détenteurs");
            });
        }

        void FreeOctets_ShouldSkipHeldAddressesTheGatewayAndTheDhcpRange()
        {
            var free = NewVmIpRules.FreeOctets(_Vnet, VmIpRange.Default, 100, 200, Owners(), new HashSet<int>());

            Assert.Multiple(() =>
            {
                Assert.That(free.Take(3), Is.EqualTo(new[] { 4, 5, 6 }), "2 (nœud) et 3 (UniFi) écartés");
                Assert.That(free, Has.None.AnyOf(1, 49, 50, 51, 150));
                Assert.That(free, Is.Ordered);
            });
        }

        void FreeOctets_WhenTheRangeIsNarrowed_ShouldStayInsideIt()
        {
            var free = NewVmIpRules.FreeOctets(_Vnet, new VmIpRange(50, 149), 100, 200, Owners(), new HashSet<int>());

            Assert.Multiple(() =>
            {
                Assert.That(free[0], Is.EqualTo(52), "50 et 51 vus par UniFi, rien sous 50");
                Assert.That(free, Has.All.InRange(50, 99), "100 à 149 : DHCP, rien au-delà de 149");
                Assert.That(NewVmIpRules.Refusal(_Vnet, 47, new VmIpRange(50, 149), 100, 200, Owners(), new HashSet<int>()), Is.EqualTo("De 50 à 149"), "libre mais hors plage");
            });
        }

        void Owners_WhenTheHolderIsOutsideThePersonsScope_ShouldNotNameIt()
        {
            var owners = NewVmIpRules.Owners([_Lyon, _Paris], [_Unifi], holder => holder.DatacenterId == "lyon");

            Assert.Multiple(() =>
            {
                Assert.That(owners["172.21.0.2"], Is.EqualTo("prise par le nœud pve-ly1 sur Lyon"), "datacenter visible");
                Assert.That(owners["172.21.0.49"], Is.EqualTo("adresse prise"), "VM d'un datacenter qu'elle ne voit pas");
                Assert.That(owners["172.21.0.50"], Is.EqualTo("adresse prise"), "appareil UniFi");
            });
        }

        void Refusal_WhenTheAddressIsFreeOrBreaksARule_ShouldUseTheUsualRules()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NewVmIpRules.Refusal(_Vnet, 47, VmIpRange.Default, 100, 200, Owners(), new HashSet<int>()), Is.Null, "libre");
                Assert.That(NewVmIpRules.Refusal(_Vnet, 150, VmIpRange.Default, 100, 200, Owners(), new HashSet<int>()), Is.EqualTo("Plage DHCP"));
                Assert.That(NewVmIpRules.Refusal(_Vnet, 1, VmIpRange.Default, 100, 200, Owners(), new HashSet<int>()), Is.Not.Null, "passerelle");
            });
        }

        void Owners_WhenTwoSourcesHoldTheSameAddress_ShouldKeepTheFirst()
        {
            var owners = NewVmIpRules.Owners([_Paris], [_Unifi with { Clients = [new UnifiClientReading { Mac = "aa", Ip = "172.21.0.49", Name = "crm" }] }]);

            Assert.That(owners["172.21.0.49"], Is.EqualTo("prise par crm-prod sur Paris"));
        }

        void Refusal_WhenTheAddressIsHeldAnywhere_ShouldSayWho(int octet, string expected) =>
            Assert.That(NewVmIpRules.Refusal(_Vnet, octet, VmIpRange.Default, 100, 200, Owners(), new HashSet<int>()), Is.EqualTo(expected));
    }
}
