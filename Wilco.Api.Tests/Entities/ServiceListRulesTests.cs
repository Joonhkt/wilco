using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Services as a list: sort by column; name of a website (page title, otherwise container).</summary>
[TestFixture]
public sealed class ServiceListRulesTests
{
    private static readonly ServiceListRow[] _Rows =
    [
        Row("web-02", "172.21.0.10", 443, "Site B"),
        Row("vm-dc-demo", "172.21.0.9", 3389, "Bureau à distance"),
        Row("web-02", "172.21.0.10", 80, "Site A"),
        Row("adm-cert", "172.21.2.40", 22, "Connexion à distance")
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("WebName_WhenNeitherTitleNorContainerOrNotWeb_ShouldBeNull", WebName_WhenNeitherTitleNorContainerOrNotWeb_ShouldBeNull),
            ("Sort_WhenByVm_ShouldOrderByNameIgnoringCaseThenPort", Sort_WhenByVm_ShouldOrderByNameIgnoringCaseThenPort),
            ("Sort_WhenByAddress_ShouldFollowTheAddressOrderNotTheText", Sort_WhenByAddress_ShouldFollowTheAddressOrderNotTheText),
            ("Sort_WhenByPortDescending_ShouldPutTheHighestFirst", Sort_WhenByPortDescending_ShouldPutTheHighestFirst),
            ("Sort_WhenByService_ShouldOrderByRole", Sort_WhenByService_ShouldOrderByRole),
            ("Group_WhenSeveralServicesPerVm_ShouldWriteEachVmOnceWithItsServicesSortedInside", Group_WhenSeveralServicesPerVm_ShouldWriteEachVmOnceWithItsServicesSortedInside),
            ("Label_WhenTheNameAlreadyCarriesThePort_ShouldNotRepeatIt", Label_WhenTheNameAlreadyCarriesThePort_ShouldNotRepeatIt),
            ("WebName_WhenTheProbeReadATitle_ShouldUseItBeforeTheContainer", WebName_WhenTheProbeReadATitle_ShouldUseItBeforeTheContainer),
            ("WebName_WhenThereIsNoTitle_ShouldUseTheContainerName", WebName_WhenThereIsNoTitle_ShouldUseTheContainerName),
            ("""CompareAddress_WhenAddressesAreMissingOrMixed_ShouldPutReadableIpv4First ("10.0.0.2", "", -1)""", () => CompareAddress_WhenAddressesAreMissingOrMixed_ShouldPutReadableIpv4First("10.0.0.2", "", -1)),
            ("""CompareAddress_WhenAddressesAreMissingOrMixed_ShouldPutReadableIpv4First ("", "10.0.0.2", 1)""", () => CompareAddress_WhenAddressesAreMissingOrMixed_ShouldPutReadableIpv4First("", "10.0.0.2", 1)),
            ("""CompareAddress_WhenAddressesAreMissingOrMixed_ShouldPutReadableIpv4First ("10.0.0.2", "fe80::1", -1)""", () => CompareAddress_WhenAddressesAreMissingOrMixed_ShouldPutReadableIpv4First("10.0.0.2", "fe80::1", -1)),
            ("""CompareAddress_WhenAddressesAreMissingOrMixed_ShouldPutReadableIpv4First ("10.0.0.2", "10.0.0.2", 0)""", () => CompareAddress_WhenAddressesAreMissingOrMixed_ShouldPutReadableIpv4First("10.0.0.2", "10.0.0.2", 0)));

        void WebName_WhenNeitherTitleNorContainerOrNotWeb_ShouldBeNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuestServiceNaming.WebName(new GuestServiceDto { Port = 80, Kind = GuestServiceKind.Web }), Is.Null);
                Assert.That(GuestServiceNaming.WebName(new GuestServiceDto { Port = 22, Kind = GuestServiceKind.Ssh, Container = "sshd" }), Is.Null);
            });
        }

        void Sort_WhenByVm_ShouldOrderByNameIgnoringCaseThenPort()
        {
            var sorted = ServiceListRules.Sort(_Rows, ServiceListColumn.Vm, descending: false);

            Assert.That(sorted.Select(r => $"{r.Guest.Name}:{r.Service.Port}"), Is.EqualTo(new[] { "adm-cert:22", "vm-dc-demo:3389", "web-02:80", "web-02:443" }));
        }

        void Sort_WhenByAddress_ShouldFollowTheAddressOrderNotTheText()
        {
            var sorted = ServiceListRules.Sort(_Rows, ServiceListColumn.Address, descending: false);

            Assert.That(sorted.Select(r => r.Guest.Address).Distinct(), Is.EqualTo(new[] { "172.21.0.9", "172.21.0.10", "172.21.2.40" }));
        }

        void Sort_WhenByPortDescending_ShouldPutTheHighestFirst()
        {
            var sorted = ServiceListRules.Sort(_Rows, ServiceListColumn.Port, descending: true);

            Assert.That(sorted.Select(r => r.Service.Port), Is.EqualTo(new[] { 3389, 443, 80, 22 }));
        }

        void Sort_WhenByService_ShouldOrderByRole()
        {
            var sorted = ServiceListRules.Sort(_Rows, ServiceListColumn.Service, descending: false);

            Assert.That(sorted.Select(r => r.Role), Is.EqualTo(new[] { "Bureau à distance", "Connexion à distance", "Site A", "Site B" }));
        }

        void Group_WhenSeveralServicesPerVm_ShouldWriteEachVmOnceWithItsServicesSortedInside()
        {
            var rows = new[] { Of("web-02", 7, 443, "Site B"), Of("adm-cert", 3, 22, "Connexion"), Of("web-02", 7, 80, "Site A"), Of("adm-cert", 3, 9, "Zèbre") };

            var byVm = ServiceListRules.Group(rows, ServiceListColumn.Vm, descending: false);
            var byService = ServiceListRules.Group(rows, ServiceListColumn.Service, descending: true);
            var byVmDescending = ServiceListRules.Group(rows, ServiceListColumn.Vm, descending: true);

            Assert.Multiple(() =>
            {
                Assert.That(byVm.Select(g => g.Guest.Name), Is.EqualTo(new[] { "adm-cert", "web-02" }), "une VM, un groupe");
                Assert.That(byVm[0].Rows.Select(r => r.Service.Port), Is.EqualTo(new[] { 9, 22 }));
                Assert.That(byService.Select(g => g.Guest.Name), Is.EqualTo(new[] { "adm-cert", "web-02" }), "les groupes suivent l'ordre des VM");
                Assert.That(byService[0].Rows.Select(r => r.Role), Is.EqualTo(new[] { "Zèbre", "Connexion" }), "services triés dans le groupe");
                Assert.That(byVmDescending.Select(g => g.Guest.Name), Is.EqualTo(new[] { "web-02", "adm-cert" }));
            });
        }

        void Label_WhenTheNameAlreadyCarriesThePort_ShouldNotRepeatIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ServiceListRules.Label(Of("vm", 1, 2049, "Partage NFS")), Is.EqualTo("Partage NFS · 2049"));
                Assert.That(ServiceListRules.Label(Of("vm", 1, 34409, "Port 34409")), Is.EqualTo("Port 34409"));
                Assert.That(ServiceListRules.Label(Of("vm", 1, 80, "Site 8080")), Is.EqualTo("Site 8080 · 80"), "un port plus long qui contient le nombre n'est pas le même port");
            });
        }

        void WebName_WhenTheProbeReadATitle_ShouldUseItBeforeTheContainer()
        {
            var service = new GuestServiceDto { Port = 443, Kind = GuestServiceKind.Web, Title = "SPECTRA - Nouvelle spécification", Container = "spectra-web" };

            Assert.That(GuestServiceNaming.WebName(service), Is.EqualTo("SPECTRA - Nouvelle spécification"));
        }

        void WebName_WhenThereIsNoTitle_ShouldUseTheContainerName()
        {
            var service = new GuestServiceDto { Port = 8080, Kind = GuestServiceKind.Web, Title = " ", Container = "grafana" };

            Assert.That(GuestServiceNaming.WebName(service), Is.EqualTo("grafana"));
        }

        void CompareAddress_WhenAddressesAreMissingOrMixed_ShouldPutReadableIpv4First(string a, string b, int expected)
        {
            Assert.That(Math.Sign(ServiceListRules.CompareAddress(a, b)), Is.EqualTo(expected));
        }
    }

    private static ServiceListRow Of(string vm, int vmId, int port, string role) =>
        new("dc1", "DC 1", new GuestServicesDto { VmId = vmId, Name = vm }, new GuestServiceDto { Port = port }, role);

    private static ServiceListRow Row(string vm, string address, int port, string role) =>
        new("dc1", "DC 1", new GuestServicesDto { VmId = port, Name = vm, Address = address }, new GuestServiceDto { Port = port }, role);
}
