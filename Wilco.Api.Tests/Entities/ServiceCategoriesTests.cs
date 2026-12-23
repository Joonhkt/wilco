using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ServiceCategoriesTests
{
    private static readonly IReadOnlyList<CustomServiceType> _Sample = ServiceCategories.ParseTypes("Application : 8443, 8090, application, Tomcat");

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Cards_WhenCustomTypeAndDocker_ShouldPutTheTypeFirstAndSummarizeDocker", Cards_WhenCustomTypeAndDocker_ShouldPutTheTypeFirstAndSummarizeDocker),
            ("Cards_WhenDomainController_ShouldGiveOneRowPerVmWithItsRoles", Cards_WhenDomainController_ShouldGiveOneRowPerVmWithItsRoles),
            ("ParseTypes_WhenSeveralTypes_ShouldReadPortsAndWords", ParseTypes_WhenSeveralTypes_ShouldReadPortsAndWords),
            ("Of_WhenGuestIsADomainController_ShouldGroupItsPortsButRemoteAndFiles", Of_WhenGuestIsADomainController_ShouldGroupItsPortsButRemoteAndFiles),
            ("Cards_WhenTwoCustomTypes_ShouldGiveOneCardEachInTheirOrder", Cards_WhenTwoCustomTypes_ShouldGiveOneCardEachInTheirOrder),
            ("IsDomainController_WhenKerberosAndLdap_ShouldBeTrue", IsDomainController_WhenKerberosAndLdap_ShouldBeTrue),
            ("Of_WhenNoCustomType_ShouldNeverBeCustom", Of_WhenNoCustomType_ShouldNeverBeCustom),
            ("Of_WhenPublishedByAContainer_ShouldBeDocker", Of_WhenPublishedByAContainer_ShouldBeDocker),
            ("""TypesError_WhenAnEntryIsUnreadable_ShouldNameIt ("", null)""", () => TypesError_WhenAnEntryIsUnreadable_ShouldNameIt("", null)),
            ("""TypesError_WhenAnEntryIsUnreadable_ShouldNameIt ("Application : 8443, 8090 ; Supervision : 9100", null)""", () => TypesError_WhenAnEntryIsUnreadable_ShouldNameIt("Application : 8443, 8090 ; Supervision : 9100", null)),
            ("""TypesError_WhenAnEntryIsUnreadable_ShouldNameIt ("Supervision : 70000", "Supervision : 70000")""", () => TypesError_WhenAnEntryIsUnreadable_ShouldNameIt("Supervision : 70000", "Supervision : 70000")),
            ("""TypesError_WhenAnEntryIsUnreadable_ShouldNameIt ("8443, 8090", "8443, 8090")""", () => TypesError_WhenAnEntryIsUnreadable_ShouldNameIt("8443, 8090", "8443, 8090")),
            ("""TypesError_WhenAnEntryIsUnreadable_ShouldNameIt ("Vide :", "Vide :")""", () => TypesError_WhenAnEntryIsUnreadable_ShouldNameIt("Vide :", "Vide :")),
            ("Of_WhenPortIsACustomTypePort_ShouldBeCustomFirst", Of_WhenPortIsACustomTypePort_ShouldBeCustomFirst),
            ("Of_WhenNameHasAWordOfTheType_ShouldBeCustom", Of_WhenNameHasAWordOfTheType_ShouldBeCustom),
            ("""Of_WhenSupervision_ShouldBeSystem (9100, "Exporteur Prometheus")""", () => Of_WhenSupervision_ShouldBeSystem(9100, "Exporteur Prometheus")),
            ("""Of_WhenSupervision_ShouldBeSystem (10050, "Agent Zabbix")""", () => Of_WhenSupervision_ShouldBeSystem(10050, "Agent Zabbix")),
            ("""Of_WhenSupervision_ShouldBeSystem (8428, "Service")""", () => Of_WhenSupervision_ShouldBeSystem(8428, "Service")),
            ("Of_WhenNothingSpecial_ShouldFollowTheFamily (GuestServiceFamily.Web, ServiceCategory.Web)", () => Of_WhenNothingSpecial_ShouldFollowTheFamily(GuestServiceFamily.Web, ServiceCategory.Web)),
            ("Of_WhenNothingSpecial_ShouldFollowTheFamily (GuestServiceFamily.Remote, ServiceCategory.Remote)", () => Of_WhenNothingSpecial_ShouldFollowTheFamily(GuestServiceFamily.Remote, ServiceCategory.Remote)),
            ("Of_WhenNothingSpecial_ShouldFollowTheFamily (GuestServiceFamily.Data, ServiceCategory.Data)", () => Of_WhenNothingSpecial_ShouldFollowTheFamily(GuestServiceFamily.Data, ServiceCategory.Data)),
            ("Of_WhenNothingSpecial_ShouldFollowTheFamily (GuestServiceFamily.Files, ServiceCategory.Files)", () => Of_WhenNothingSpecial_ShouldFollowTheFamily(GuestServiceFamily.Files, ServiceCategory.Files)),
            ("Of_WhenNothingSpecial_ShouldFollowTheFamily (GuestServiceFamily.Other, ServiceCategory.Other)", () => Of_WhenNothingSpecial_ShouldFollowTheFamily(GuestServiceFamily.Other, ServiceCategory.Other)));

        void Cards_WhenCustomTypeAndDocker_ShouldPutTheTypeFirstAndSummarizeDocker()
        {
            var appVm = Guest("cli-acme-app1", 8443, 8090);
            var docker = new GuestServicesDto
            {
                VmId = 7, Name = "docker-demo2",
                Services = [Service(9443, GuestServiceFamily.Web, "Portainer") with { Container = "portainer" }, Service(8080, GuestServiceFamily.Web, "nginx") with { Container = "web" },
                    Service(8081, GuestServiceFamily.Web, "nginx") with { Container = "web" }]
            };
            var cards = ServiceCategories.Cards([.. Uses(docker), .. Uses(appVm)], _Sample);

            Assert.Multiple(() =>
            {
                Assert.That(cards[0].Category, Is.EqualTo(ServiceCategory.Custom));
                Assert.That(cards[0].Name, Is.EqualTo("Application"));
                Assert.That(cards[0].Rows[0].Sub, Is.EqualTo("8090 · 8443"));
                Assert.That(cards.Single(c => c.Category == ServiceCategory.Docker).Rows[0].Sub, Is.EqualTo("2 conteneurs · 3 ports publiés"));
            });
        }

        void Cards_WhenDomainController_ShouldGiveOneRowPerVmWithItsRoles()
        {
            var dc = Guest("ad-dc01", 53, 88, 389, 3268, 3389, 445);
            var web = Guest("web1", 443);
            var cards = ServiceCategories.Cards([.. Uses(dc), .. Uses(web)], _Sample);

            var controllers = cards.Single(c => c.Category == ServiceCategory.DomainController);
            Assert.Multiple(() =>
            {
                Assert.That(cards.Select(c => c.Category),
                    Is.EqualTo(new[] { ServiceCategory.Web, ServiceCategory.Remote, ServiceCategory.DomainController, ServiceCategory.Files }));
                Assert.That(controllers.Rows, Has.Count.EqualTo(1));
                Assert.That(controllers.Count, Is.EqualTo(1));
                Assert.That(controllers.Rows[0].Name, Is.EqualTo("ad-dc01"));
                Assert.That(controllers.Rows[0].Sub, Is.EqualTo("annuaire, DNS, Kerberos, LDAP, catalogue global · 4 ports"));
            });
        }

        void ParseTypes_WhenSeveralTypes_ShouldReadPortsAndWords()
        {
            var types = ServiceCategories.ParseTypes("Application : 8443 8090, Tomcat ; Supervision: 9100, 70000 ; sans deux-points ; : 80");
            Assert.Multiple(() =>
            {
                Assert.That(types.Select(t => t.Name), Is.EqualTo(new[] { "Application", "Supervision" }));
                Assert.That(types[0].Ports, Is.EquivalentTo(new[] { 8443, 8090 }));
                Assert.That(types[0].Words, Is.EqualTo(new[] { "Tomcat" }));
                Assert.That(types[1].Ports, Is.EquivalentTo(new[] { 9100 }), "port hors bornes ignoré à la lecture");
            });
        }

        void Of_WhenGuestIsADomainController_ShouldGroupItsPortsButRemoteAndFiles()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ServiceCategories.Of(Service(135, GuestServiceFamily.Other, "RPC"), _Sample, domainController: true), Is.EqualTo(ServiceCategory.DomainController));
                Assert.That(ServiceCategories.Of(Service(3389, GuestServiceFamily.Remote, "Bureau à distance"), _Sample, domainController: true),
                    Is.EqualTo(ServiceCategory.Remote));
                Assert.That(ServiceCategories.Of(Service(445, GuestServiceFamily.Files, "SMB"), _Sample, domainController: true), Is.EqualTo(ServiceCategory.Files));
            });
        }

        void Cards_WhenTwoCustomTypes_ShouldGiveOneCardEachInTheirOrder()
        {
            var types = ServiceCategories.ParseTypes("Supervision : 9100 ; Application : 8443");
            var cards = ServiceCategories.Cards([.. Uses(Guest("app1", 8443)), .. Uses(Guest("mon1", 9100)), .. Uses(Guest("web1", 443))], types);

            Assert.That(cards.Select(c => (c.Category, c.Name)), Is.EqualTo(new (ServiceCategory, string?)[]
            {
                (ServiceCategory.Custom, "Supervision"), (ServiceCategory.Custom, "Application"), (ServiceCategory.Web, null)
            }));
        }

        void IsDomainController_WhenKerberosAndLdap_ShouldBeTrue()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ServiceCategories.IsDomainController(Guest("dc1", 53, 88, 389)), Is.True);
                Assert.That(ServiceCategories.IsDomainController(Guest("ldap", 389)), Is.False);
            });
        }

        void Of_WhenNoCustomType_ShouldNeverBeCustom() =>
            Assert.That(ServiceCategories.Of(Service(8443, GuestServiceFamily.Web, "Serveur d'application"), ServiceCategories.ParseTypes(""), false),
                Is.EqualTo(ServiceCategory.Web));

        void Of_WhenPublishedByAContainer_ShouldBeDocker() =>
            Assert.That(ServiceCategories.Of(Service(9443, GuestServiceFamily.Web, "Portainer") with { Container = "portainer" }, _Sample, false),
                Is.EqualTo(ServiceCategory.Docker));

        void TypesError_WhenAnEntryIsUnreadable_ShouldNameIt(string setting, string? wrong) =>
            Assert.That(ServiceCategories.TypesError(setting), wrong is null ? Is.Null : Does.Contain(wrong));

        void Of_WhenPortIsACustomTypePort_ShouldBeCustomFirst() =>
            Assert.That(ServiceCategories.Of(Service(8443, GuestServiceFamily.Web, "Site web"), _Sample, domainController: true), Is.EqualTo(ServiceCategory.Custom));

        void Of_WhenNameHasAWordOfTheType_ShouldBeCustom() =>
            Assert.That(ServiceCategories.Of(Service(4000, GuestServiceFamily.Web, "tomcat web"), _Sample, false), Is.EqualTo(ServiceCategory.Custom));

        void Of_WhenSupervision_ShouldBeSystem(int port, string name) =>
            Assert.That(ServiceCategories.Of(Service(port, GuestServiceFamily.Other, name), _Sample, false), Is.EqualTo(ServiceCategory.System));

        void Of_WhenNothingSpecial_ShouldFollowTheFamily(GuestServiceFamily family, ServiceCategory expected) =>
            Assert.That(ServiceCategories.Of(Service(4000, family, "Service"), _Sample, false), Is.EqualTo(expected));
    }

    private static GuestServiceDto Service(int port, GuestServiceFamily family, string name) => new() { Port = port, Family = family, Name = name };

    private static GuestServicesDto Guest(string name, params int[] ports) => new()
    {
        VmId = name.Length, Name = name,
        Services =
        [
            .. ports.Select(p => Service(p, p switch
            {
                443 => GuestServiceFamily.Web,
                3389 => GuestServiceFamily.Remote,
                445 => GuestServiceFamily.Files,
                _ => GuestServiceFamily.Other
            }, $"port {p}"))
        ]
    };

    private static IEnumerable<GuestServiceUse> Uses(GuestServicesDto guest) => guest.Services.Select(s => new GuestServiceUse("dc", "Lyon", guest, s));
}
