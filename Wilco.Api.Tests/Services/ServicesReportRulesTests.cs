using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Cores of the Reports › Services page: view from the address, flags, ports, VMs shown, links, lines of the Reading view.</summary>
[TestFixture]
public sealed class ServicesReportRulesTests
{
    private static GuestServiceDto Svc(int port = 80, bool review = false, bool exposed = false, bool isNew = false, IReadOnlyList<string>? databases = null) =>
        new() { Port = port, Review = review, Exposed = exposed, New = isNew, Databases = databases ?? [] };

    private static GuestLinkDto Link(string fromDc, int from, string toDc, int to, string? database = null) => new()
    {
        From = new LinkEndDto { Kind = LinkEndKind.Vm, DatacenterId = fromDc, VmId = from },
        To = new LinkEndDto { Kind = LinkEndKind.Vm, DatacenterId = toDc, VmId = to },
        Database = database
    };

    private static void ServiceCount_WhenDatacenterGivenOrNot_ShouldAddTheServicesOfItsVms()
    {
        var a = new DatacenterServicesDto { DatacenterId = "a", Guests = [new() { VmId = 1, Services = [Svc(80), Svc(443)] }, new() { VmId = 2, Services = [Svc(22)] }] };
        var b = new DatacenterServicesDto { DatacenterId = "b", Guests = [new() { VmId = 1, Services = [Svc(80)] }] };

        Assert.That(ServicesReportRules.ServiceCount([a, b], ""), Is.EqualTo(4));
        Assert.That(ServicesReportRules.ServiceCount([a, b], "a"), Is.EqualTo(3));
        Assert.That(ServicesReportRules.ServiceCount([a, b], "b"), Is.EqualTo(1));
        Assert.That(ServicesReportRules.ServiceCount([a, b], "c"), Is.Zero);
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ReadingRows_WhenRereadOrStopped_ShouldUseTheFreshReadAndAddStoppedLast", ReadingRows_WhenRereadOrStopped_ShouldUseTheFreshReadAndAddStoppedLast),
            ("PortsByGuest_WhenTwoDatacentersShareAVmId_ShouldKeepThemApart", PortsByGuest_WhenTwoDatacentersShareAVmId_ShouldKeepThemApart),
            ("Shows_WhenVmFilterAndSearch_ShouldFollowTheFilters", Shows_WhenVmFilterAndSearch_ShouldFollowTheFilters),
            ("FlagKeeps_WhenTileOrOnlyToTreat_ShouldKeepMatchingServices", FlagKeeps_WhenTileOrOnlyToTreat_ShouldKeepMatchingServices),
            ("LinkRules_WhenLinksGiven_ShouldSplitUsesUsedByAndUnusedDatabases", LinkRules_WhenLinksGiven_ShouldSplitUsesUsedByAndUnusedDatabases),
            ("IsVm_WhenKindOrIdsDiffer_ShouldBeFalse", IsVm_WhenKindOrIdsDiffer_ShouldBeFalse),
            ("ReadingRows_WhenTheGuestHasARecognisedSystem_ShouldKeepItsLabelForTheIcon", ReadingRows_WhenTheGuestHasARecognisedSystem_ShouldKeepItsLabelForTheIcon),
            ("PortCss_WhenReviewOrExposed_ShouldTintThePill", PortCss_WhenReviewOrExposed_ShouldTintThePill),
            ("PortIcon_WhenKindOrReview_ShouldPickTheIcon", PortIcon_WhenKindOrReview_ShouldPickTheIcon),
            ("QueryOf_WhenViewKnown_ShouldRoundTripAndKeepTheDefaultOutOfTheAddress", QueryOf_WhenViewKnown_ShouldRoundTripAndKeepTheDefaultOutOfTheAddress),
            ("PortHint_WhenTitleAndFlags_ShouldJoinThemWithADot", PortHint_WhenTitleAndFlags_ShouldJoinThemWithADot),
            ("ViewOf_WhenQueryGiven_ShouldPickTheView (null, ServicesView.ByService)", () => ViewOf_WhenQueryGiven_ShouldPickTheView(null, ServicesView.ByService)),
            ("""ViewOf_WhenQueryGiven_ShouldPickTheView ("vm", ServicesView.ByVm)""", () => ViewOf_WhenQueryGiven_ShouldPickTheView("vm", ServicesView.ByVm)),
            ("""ViewOf_WhenQueryGiven_ShouldPickTheView ("links", ServicesView.Links)""", () => ViewOf_WhenQueryGiven_ShouldPickTheView("links", ServicesView.Links)),
            ("""ViewOf_WhenQueryGiven_ShouldPickTheView ("reading", ServicesView.Reading)""", () => ViewOf_WhenQueryGiven_ShouldPickTheView("reading", ServicesView.Reading)),
            ("""ViewOf_WhenQueryGiven_ShouldPickTheView ("autre", ServicesView.ByService)""", () => ViewOf_WhenQueryGiven_ShouldPickTheView("autre", ServicesView.ByService)),
            ("Percent_WhenTotalGiven_ShouldStayBetween0And100 (0, 0, 0)", () => Percent_WhenTotalGiven_ShouldStayBetween0And100(0, 0, 0)),
            ("Percent_WhenTotalGiven_ShouldStayBetween0And100 (1, 4, 25)", () => Percent_WhenTotalGiven_ShouldStayBetween0And100(1, 4, 25)),
            ("Percent_WhenTotalGiven_ShouldStayBetween0And100 (9, 4, 100)", () => Percent_WhenTotalGiven_ShouldStayBetween0And100(9, 4, 100)),
            ("Percent_WhenTotalGiven_ShouldStayBetween0And100 (1, 3, 33)", () => Percent_WhenTotalGiven_ShouldStayBetween0And100(1, 3, 33)),
            ("PortHint_WhenNothingToSay_ShouldBeNull", PortHint_WhenNothingToSay_ShouldBeNull),
            ("ServiceCount_WhenDatacenterGivenOrNot_ShouldAddTheServicesOfItsVms", ServiceCount_WhenDatacenterGivenOrNot_ShouldAddTheServicesOfItsVms),
            ("PollDelay_WhenReadRunsOrIdle_ShouldBeTwoSecondsOrTheSetting", PollDelay_WhenReadRunsOrIdle_ShouldBeTwoSecondsOrTheSetting));

        void ReadingRows_WhenRereadOrStopped_ShouldUseTheFreshReadAndAddStoppedLast()
        {
            var stored = new GuestServicesDto { VmId = 1, Name = "a", Type = GuestType.Qemu, Error = "ancien" };
            var fresh = stored with { Error = null };
            var dc = new DatacenterServicesDto
            {
                DatacenterId = "dc", DatacenterName = "DC", Guests = [stored], Stopped = [new StoppedGuestDto { VmId = 2, Name = "b", Type = GuestType.Qemu }]
            };
            var refreshed = new Dictionary<(string DatacenterId, int VmId), GuestServicesDto> { [("dc", 1)] = fresh };

            var plain = ServicesReadingRows.Of([dc], new Dictionary<(string DatacenterId, int VmId), GuestServicesDto>());
            var rows = ServicesReadingRows.Of([dc], refreshed);

            Assert.Multiple(() =>
            {
                Assert.That(rows.Select(r => r.VmId), Is.EqualTo(new[] { 1, 2 }));
                Assert.That(rows[0].Read, Is.SameAs(fresh));
                Assert.That(plain[0].Read, Is.SameAs(stored));
                Assert.That(rows[1].Read, Is.Null);
                Assert.That(rows[1].Reading.State, Is.EqualTo(ReadingState.Stopped));
                Assert.That(rows[0].Reading.State, Is.EqualTo(ReadingState.Ok));
            });
        }

        void PortsByGuest_WhenTwoDatacentersShareAVmId_ShouldKeepThemApart()
        {
            var a = new GuestServicesDto { VmId = 100, Name = "a" };
            var b = new GuestServicesDto { VmId = 100, Name = "b" };
            var read = new[]
            {
                new DatacenterServicesDto { DatacenterId = "dc1", Guests = [a] }, new DatacenterServicesDto { DatacenterId = "dc2", Guests = [b] }
            };
            var ports = new[]
            {
                new GuestPortsSoftwareDto { DatacenterId = "dc1", VmId = 100, Ports = [new PortSoftwareDto { Port = 80, Engine = "nginx" }] },
                new GuestPortsSoftwareDto { DatacenterId = "dc2", VmId = 100, Ports = [new PortSoftwareDto { Port = 443, Engine = "apache" }] }
            };

            var result = ServicesReportRules.PortsByGuest(read, ports);

            Assert.Multiple(() =>
            {
                Assert.That(result[a][80].Engine, Is.EqualTo("nginx"));
                Assert.That(result[b][443].Engine, Is.EqualTo("apache"));
                Assert.That(result[a].ContainsKey(443), Is.False);
            });
        }

        void Shows_WhenVmFilterAndSearch_ShouldFollowTheFilters()
        {
            var withReview = new GuestServicesDto { Name = "web", Services = [Svc(review: true)] };
            var empty = new GuestServicesDto { Name = "vide" };
            var unread = new GuestServicesDto { Name = "x", Error = "boom" };

            bool Show(GuestServicesDto g, bool linked = true, ServicesVmFilter f = ServicesVmFilter.All, bool filtered = false, bool only = false, string search = "") =>
                ServicesReportRules.Shows(g, linked, f, filtered, only, search, _ => true);

            Assert.Multiple(() =>
            {
                Assert.That(Show(unread), Is.False, "VM non lue : jamais montrée ici");
                Assert.That(Show(withReview, f: ServicesVmFilter.Review), Is.True);
                Assert.That(Show(empty, f: ServicesVmFilter.Review), Is.False);
                Assert.That(Show(empty, linked: false, f: ServicesVmFilter.NoLink), Is.True, "sans service, rien de filtré : montrée");
                Assert.That(Show(empty, linked: true, f: ServicesVmFilter.NoLink), Is.False);
                Assert.That(Show(empty, filtered: true), Is.False, "sans service dès qu'un filtre joue : cachée");
                Assert.That(Show(empty, filtered: true, search: " VID "), Is.True, "le nom cherché la montre");
                Assert.That(Show(new GuestServicesDto { Name = "disparue", Gone = [Svc()] }, filtered: true, only: true), Is.True);
            });
        }

        void FlagKeeps_WhenTileOrOnlyToTreat_ShouldKeepMatchingServices()
        {
            var review = Svc(review: true);
            var plain = Svc();
            Assert.Multiple(() =>
            {
                Assert.That(ServicesReportRules.FlagKeeps(plain, null, false), Is.True);
                Assert.That(ServicesReportRules.FlagKeeps(plain, ServicesTile.Review, false), Is.False);
                Assert.That(ServicesReportRules.FlagKeeps(review, ServicesTile.Review, false), Is.True);
                Assert.That(ServicesReportRules.FlagKeeps(Svc(exposed: true), ServicesTile.Exposed, false), Is.True);
                Assert.That(ServicesReportRules.FlagKeeps(Svc(isNew: true), ServicesTile.New, false), Is.True);
                Assert.That(ServicesReportRules.FlagKeeps(plain, null, true), Is.False);
                Assert.That(ServicesReportRules.FlagKeeps(Svc(isNew: true), null, true), Is.True);
                Assert.That(ServicesReportRules.FlagKeeps(review, ServicesTile.Exposed, true), Is.False);
            });
        }

        void LinkRules_WhenLinksGiven_ShouldSplitUsesUsedByAndUnusedDatabases()
        {
            var links = new[] { Link("dc", 1, "dc", 2, "app"), Link("dc", 2, "dc", 3), Link("dc", 4, "dc", 2, "other") };
            var guest = new GuestServicesDto { VmId = 2, Services = [Svc(databases: ["app", "orphan", "other"]), Svc(3306, databases: ["app"])] };

            var usedBy = ServicesReportLinkRules.UsedByOf(links, "dc", 2);

            Assert.Multiple(() =>
            {
                Assert.That(ServicesReportLinkRules.UsesOf(links, "dc", 2), Has.Count.EqualTo(1));
                Assert.That(usedBy, Has.Count.EqualTo(2));
                Assert.That(ServicesReportLinkRules.Linked(links, "dc", 3), Is.True);
                Assert.That(ServicesReportLinkRules.Linked(links, "dc", 9), Is.False);
                Assert.That(ServicesReportLinkRules.UnusedDatabases(guest, usedBy), Is.EqualTo(new[] { "orphan" }));
            });
        }

        void IsVm_WhenKindOrIdsDiffer_ShouldBeFalse()
        {
            var end = new LinkEndDto { Kind = LinkEndKind.Vm, DatacenterId = "dc", VmId = 7 };
            Assert.Multiple(() =>
            {
                Assert.That(ServicesReportLinkRules.IsVm(end, "dc", 7), Is.True);
                Assert.That(ServicesReportLinkRules.IsVm(end, "dc", 8), Is.False);
                Assert.That(ServicesReportLinkRules.IsVm(end, "autre", 7), Is.False);
                Assert.That(ServicesReportLinkRules.IsVm(end with { Kind = LinkEndKind.Named }, "dc", 7), Is.False);
            });
        }

        void ReadingRows_WhenTheGuestHasARecognisedSystem_ShouldKeepItsLabelForTheIcon()
        {
            var dc = new DatacenterServicesDto
            {
                DatacenterId = "dc", DatacenterName = "DC",
                Guests = [new GuestServicesDto { VmId = 1, Name = "a", Type = GuestType.Qemu, OsLabel = "pfSense 2.7" }],
                Stopped = [new StoppedGuestDto { VmId = 2, Name = "b", Type = GuestType.Qemu, OsLabel = "TrueNAS" }]
            };

            var rows = ServicesReadingRows.Of([dc], new Dictionary<(string DatacenterId, int VmId), GuestServicesDto>());

            Assert.That(rows.Select(r => r.OsLabel), Is.EqualTo(new[] { "pfSense 2.7", "TrueNAS" }));
        }

        void PortCss_WhenReviewOrExposed_ShouldTintThePill()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ServicesReportRules.PortCss(Svc()), Is.EqualTo("svr-port"));
                Assert.That(ServicesReportRules.PortCss(Svc(review: true)), Is.EqualTo("svr-port svr-port-warn"));
                Assert.That(ServicesReportRules.PortCss(Svc(exposed: true)), Is.EqualTo("svr-port svr-port-bad"));
                Assert.That(ServicesReportRules.PortCss(Svc(review: true, exposed: true)), Is.EqualTo("svr-port svr-port-warn"));
            });
        }

        void PortIcon_WhenKindOrReview_ShouldPickTheIcon()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ServicesReportRules.PortIcon(Svc(review: true)), Is.EqualTo("bi-exclamation-triangle"));
                Assert.That(ServicesReportRules.PortIcon(new GuestServiceDto { Kind = GuestServiceKind.Web }), Is.EqualTo("bi-box-arrow-up-right"));
                Assert.That(ServicesReportRules.PortIcon(new GuestServiceDto { Kind = GuestServiceKind.Rdp }), Is.EqualTo("bi-download"));
            });
        }

        void QueryOf_WhenViewKnown_ShouldRoundTripAndKeepTheDefaultOutOfTheAddress()
        {
            Assert.That(ServicesReportRules.QueryOf(ServicesView.ByService), Is.Null);
            foreach (var view in new[] { ServicesView.ByVm, ServicesView.Links, ServicesView.Reading })
                Assert.That(ServicesReportRules.ViewOf(ServicesReportRules.QueryOf(view)), Is.EqualTo(view));
        }

        void PortHint_WhenTitleAndFlags_ShouldJoinThemWithADot()
        {
            var hint = ServicesReportRules.PortHint(new GuestServiceDto { Title = "Wiki", Review = true });

            Assert.That(hint, Does.StartWith("Wiki").And.Contain(" · "));
        }

        void ViewOf_WhenQueryGiven_ShouldPickTheView(string? query, ServicesView expected) =>
            Assert.That(ServicesReportRules.ViewOf(query), Is.EqualTo(expected));

        void Percent_WhenTotalGiven_ShouldStayBetween0And100(int done, int total, int expected) =>
            Assert.That(ServicesReportRules.Percent(done, total), Is.EqualTo(expected));

        void PortHint_WhenNothingToSay_ShouldBeNull() => Assert.That(ServicesReportRules.PortHint(Svc()), Is.Null);
    }

    private static void PollDelay_WhenReadRunsOrIdle_ShouldBeTwoSecondsOrTheSetting()
    {
        Assert.That(ServicesReportRules.PollDelay(true, 30), Is.EqualTo(TimeSpan.FromSeconds(2)));
        Assert.That(ServicesReportRules.PollDelay(false, 30), Is.EqualTo(TimeSpan.FromSeconds(30)));
        Assert.That(ServicesReportRules.PollDelay(false, 1), Is.EqualTo(TimeSpan.FromSeconds(5)));
    }
}
