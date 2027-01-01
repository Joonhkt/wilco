using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Vulnerabilities page: Object, VM, datacenter and OS filters, search, VMs read, link of a VM, "Fix" greyed out, current mutes.</summary>
[TestFixture]
public sealed class VulnerabilitiesReportRulesTests
{
    private static GuestRefDto Guest(string dc, int id, string name = "vm", string? node = null, string? os = null, GuestFamily family = GuestFamily.Vm) =>
        new() { DatacenterId = dc, VmId = id, Name = name, Node = node, Os = os, Family = family };

    private static VulnerableGuestDto Fixing(bool windows, params string[] fixes) => new() { Guest = Guest("lab", 1), Windows = windows, Fixes = fixes };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("KindMatches_WhenVmNodeOrAny_ShouldKeepTheRightSide", KindMatches_WhenVmNodeOrAny_ShouldKeepTheRightSide),
            ("InScope_WhenAVmIsInTheAddress_ShouldKeepOnlyThatVm", InScope_WhenAVmIsInTheAddress_ShouldKeepOnlyThatVm),
            ("KeepsBase_WhenDatacenterKindOsAndVmAreSet_ShouldRequireAll", KeepsBase_WhenDatacenterKindOsAndVmAreSet_ShouldRequireAll),
            ("ParseVm_WhenWellFormedOrNot_ShouldGiveTheVmOrNull", ParseVm_WhenWellFormedOrNot_ShouldGiveTheVmOrNull),
            ("GuestHref_WhenVmOrNode_ShouldOpenSoftwareOrVulnerabilitiesTab", GuestHref_WhenVmOrNode_ShouldOpenSoftwareOrVulnerabilitiesTab),
            ("ReadCount_WhenDatacenterOrMine_ShouldCountTheReadVms", ReadCount_WhenDatacenterOrMine_ShouldCountTheReadVms),
            ("FlawedMachineCount_WhenDatacenterGivenOrNot_ShouldCountItsMachines", FlawedMachineCount_WhenDatacenterGivenOrNot_ShouldCountItsMachines),
            ("MatchesSoftware_WhenSearching_ShouldLookAtNameCategoryIdsAndVms", MatchesSoftware_WhenSearching_ShouldLookAtNameCategoryIdsAndVms),
            ("MatchesGuest_WhenSearching_ShouldLookAtNameAndSoftware", MatchesGuest_WhenSearching_ShouldLookAtNameAndSoftware),
            ("RowKey_ShouldJoinKeyAndVersion", RowKey_ShouldJoinKeyAndVersion),
            ("SystemPackages_ShouldListDistinctSortedPackagesOfThatSystem", SystemPackages_ShouldListDistinctSortedPackagesOfThatSystem),
            ("HasUpdate_WhenPackageAndKnownVersionOrKbs_ShouldBeTrue", HasUpdate_WhenPackageAndKnownVersionOrKbs_ShouldBeTrue),
            ("UpdateLabel_WhenLinuxOrWindowsAndOneOrManyVms_ShouldNameTheTarget", UpdateLabel_WhenLinuxOrWindowsAndOneOrManyVms_ShouldNameTheTarget),
            ("SoftwareUpdatePlan_WhenRowsOverlap_ShouldUnionAndDedupe", SoftwareUpdatePlan_WhenRowsOverlap_ShouldUnionAndDedupe),
            ("SoftwareUpdatePlan_WhenRowsHaveNoFix_ShouldIgnoreThemAndBlockWhenNothingLeft", SoftwareUpdatePlan_WhenRowsHaveNoFix_ShouldIgnoreThemAndBlockWhenNothingLeft),
            ("SoftwareUpdatePlan_WhenWindowsAndLinuxMixedViewingAsOrTooMany_ShouldBlock", SoftwareUpdatePlan_WhenWindowsAndLinuxMixedViewingAsOrTooMany_ShouldBlock),
            ("NoFixYet_WhenUnfixedAndNotEndOfLife_ShouldBeTrue", NoFixYet_WhenUnfixedAndNotEndOfLife_ShouldBeTrue),
            ("Percent_WhenNothingToReadOrOver_ShouldStayBetweenZeroAndHundred", Percent_WhenNothingToReadOrOver_ShouldStayBetweenZeroAndHundred),
            ("FreshText_WhenTodayOrBefore_ShouldGiveTimeOrDay", FreshText_WhenTodayOrBefore_ShouldGiveTimeOrDay),
            ("AwaitingTitle_WhenOneOrMany_ShouldCountTheMachinesAndNeverSpeakForTheWholeReport", AwaitingTitle_WhenOneOrMany_ShouldCountTheMachinesAndNeverSpeakForTheWholeReport),
            ("Targets_WhenNodesAndDuplicates_ShouldKeepEachVmOnce", Targets_WhenNodesAndDuplicates_ShouldKeepEachVmOnce),
            ("Hosts_WhenVmsAndNodes_ShouldKeepEachHostOnceAndNoVm", Hosts_WhenVmsAndNodes_ShouldKeepEachHostOnceAndNoVm),
            ("ResolveBlocked_WhenViewingNothingFixableMixedOrTooMany_ShouldGiveTheReason", ResolveBlocked_WhenViewingNothingFixableMixedOrTooMany_ShouldGiveTheReason),
            ("ActiveMutes_WhenReviewIsPast_ShouldDropItAndSortByReviewDate", ActiveMutes_WhenReviewIsPast_ShouldDropItAndSortByReviewDate),
            ("VmName_WhenInSoftwareGuestsOrUnread_ShouldFindIt", VmName_WhenInSoftwareGuestsOrUnread_ShouldFindIt));
    }

    private static void KindMatches_WhenVmNodeOrAny_ShouldKeepTheRightSide()
    {
        var vm = Guest("lab", 1);
        var node = Guest("lab", 0, node: "pve1");
        Assert.That(VulnerabilitiesReportRules.KindMatches("vm", vm), Is.True);
        Assert.That(VulnerabilitiesReportRules.KindMatches("vm", node), Is.False);
        Assert.That(VulnerabilitiesReportRules.KindMatches("node", node), Is.True);
        Assert.That(VulnerabilitiesReportRules.KindMatches("node", vm), Is.False);
        Assert.That(VulnerabilitiesReportRules.KindMatches(null, node), Is.True);
        Assert.That(VulnerabilitiesReportRules.KindMatches("autre", vm), Is.True);
    }

    private static void InScope_WhenAVmIsInTheAddress_ShouldKeepOnlyThatVm()
    {
        Assert.That(VulnerabilitiesReportRules.InScope(null, null, Guest("lab", 1)), Is.True);
        Assert.That(VulnerabilitiesReportRules.InScope(null, ("lab", 1), Guest("lab", 1)), Is.True);
        Assert.That(VulnerabilitiesReportRules.InScope(null, ("lab", 1), Guest("lab", 2)), Is.False);
        Assert.That(VulnerabilitiesReportRules.InScope(null, ("lab", 1), Guest("prod", 1)), Is.False);
        Assert.That(VulnerabilitiesReportRules.InScope("node", ("lab", 1), Guest("lab", 1)), Is.False);
    }

    private static void KeepsBase_WhenDatacenterKindOsAndVmAreSet_ShouldRequireAll()
    {
        var debian = Guest("lab", 1, os: "Debian 12");
        Assert.That(VulnerabilitiesReportRules.KeepsBase(debian, "", null, null, null), Is.True);
        Assert.That(VulnerabilitiesReportRules.KeepsBase(debian, "lab", null, null, null), Is.True);
        Assert.That(VulnerabilitiesReportRules.KeepsBase(debian, "prod", null, null, null), Is.False);
        Assert.That(VulnerabilitiesReportRules.KeepsBase(debian, "", "node", null, null), Is.False);
        Assert.That(VulnerabilitiesReportRules.KeepsBase(debian, "", null, "Debian 12", null), Is.True);
        Assert.That(VulnerabilitiesReportRules.KeepsBase(debian, "", null, "Ubuntu 24.04", null), Is.False);
        Assert.That(VulnerabilitiesReportRules.KeepsBase(Guest("lab", 2), "", null, OsMajorRules.Unknown, null), Is.True);
        Assert.That(VulnerabilitiesReportRules.KeepsBase(debian, "", null, null, ("lab", 2)), Is.False);
    }

    private static void ParseVm_WhenWellFormedOrNot_ShouldGiveTheVmOrNull()
    {
        Assert.That(VulnerabilitiesReportRules.ParseVm("lab:101"), Is.EqualTo(("lab", 101)));
        Assert.That(VulnerabilitiesReportRules.ParseVm("a:b:7"), Is.EqualTo(("a:b", 7)));
        Assert.That(VulnerabilitiesReportRules.ParseVm("lab"), Is.Null);
        Assert.That(VulnerabilitiesReportRules.ParseVm(":5"), Is.Null);
        Assert.That(VulnerabilitiesReportRules.ParseVm("lab:x"), Is.Null);
        Assert.That(VulnerabilitiesReportRules.ParseVm("lab:-1"), Is.Null);
        Assert.That(VulnerabilitiesReportRules.ParseVm(null), Is.Null);
    }

    private static void GuestHref_WhenVmOrNode_ShouldOpenSoftwareOrVulnerabilitiesTab()
    {
        Assert.That(VulnerabilitiesReportRules.GuestHref(Guest("lab", 101)), Is.EqualTo($"{AppLinks.Guest("lab", 101)}?tab=software"));
        Assert.That(VulnerabilitiesReportRules.GuestHref(Guest("la b", 0, node: "pve 1")), Is.EqualTo("/datacenters/la%20b/nodes/pve%201?tab=vulnerabilities"));
    }

    private static void FlawedMachineCount_WhenDatacenterGivenOrNot_ShouldCountItsMachines()
    {
        var report = new VulnerabilityReportDto
        {
            Guests = [new() { Guest = Guest("a", 1) }, new() { Guest = Guest("a", 2) }, new() { Guest = Guest("b", 1) }, new() { Guest = Guest("a", 0, node: "n1") }]
        };

        Assert.That(VulnerabilitiesReportRules.FlawedMachineCount(report, ""), Is.EqualTo(4));
        Assert.That(VulnerabilitiesReportRules.FlawedMachineCount(report, "a"), Is.EqualTo(3));
        Assert.That(VulnerabilitiesReportRules.FlawedMachineCount(report, "b"), Is.EqualTo(1));
        Assert.That(VulnerabilitiesReportRules.FlawedMachineCount(report, "c"), Is.Zero);
    }

    private static void ReadCount_WhenDatacenterOrMine_ShouldCountTheReadVms()
    {
        var report = new VulnerabilityReportDto
        {
            Read = 10,
            ReadByDatacenter = new Dictionary<string, int> { ["lab"] = 6, ["prod"] = 4 },
            Unread = [new UnreadGuestDto { Guest = Guest("lab", 2) }, new UnreadGuestDto { Guest = Guest("prod", 9) }]
        };
        IReadOnlySet<(string, int)> mine = new HashSet<(string, int)> { ("lab", 1), ("lab", 2), ("prod", 5) };
        Assert.That(VulnerabilitiesReportRules.ReadCount(report, "", false, null), Is.EqualTo(10));
        Assert.That(VulnerabilitiesReportRules.ReadCount(report, "lab", false, null), Is.EqualTo(6));
        Assert.That(VulnerabilitiesReportRules.ReadCount(report, "autre", false, null), Is.Zero);
        Assert.That(VulnerabilitiesReportRules.ReadCount(report, "", true, null), Is.EqualTo(10), "Mes VM pas encore lues : toute la liste");
        Assert.That(VulnerabilitiesReportRules.ReadCount(report, "", true, mine), Is.EqualTo(2), "3 VM à moi, dont 1 non lue");
        Assert.That(VulnerabilitiesReportRules.ReadCount(report, "lab", true, mine), Is.EqualTo(1));
        Assert.That(VulnerabilitiesReportRules.ReadCount(report, "prod", true, mine), Is.EqualTo(1), "la non lue de prod n'est pas à moi");
    }

    private static void MatchesSoftware_WhenSearching_ShouldLookAtNameCategoryIdsAndVms()
    {
        var row = new VulnerableSoftwareDto { Name = "OpenSSL", Version = "3.0.2", Ids = ["CVE-2026-0001"], Guests = [Guest("lab", 1, "web01")] };
        Assert.That(VulnerabilitiesReportRules.MatchesSoftware(row, "", "Paquet"), Is.True);
        Assert.That(VulnerabilitiesReportRules.MatchesSoftware(row, "openssl 3", "Paquet"), Is.True);
        Assert.That(VulnerabilitiesReportRules.MatchesSoftware(row, "paq", "Paquet"), Is.True);
        Assert.That(VulnerabilitiesReportRules.MatchesSoftware(row, "cve-2026", "Paquet"), Is.True);
        Assert.That(VulnerabilitiesReportRules.MatchesSoftware(row, "WEB0", "Paquet"), Is.True);
        Assert.That(VulnerabilitiesReportRules.MatchesSoftware(row, "nginx", "Paquet"), Is.False);
    }

    private static void MatchesGuest_WhenSearching_ShouldLookAtNameAndSoftware()
    {
        var guest = new VulnerableGuestDto { Guest = Guest("lab", 1, "web01"), Software = ["openssl", "nginx"] };
        Assert.That(VulnerabilitiesReportRules.MatchesGuest(guest, ""), Is.True);
        Assert.That(VulnerabilitiesReportRules.MatchesGuest(guest, "WEB"), Is.True);
        Assert.That(VulnerabilitiesReportRules.MatchesGuest(guest, "ngi"), Is.True);
        Assert.That(VulnerabilitiesReportRules.MatchesGuest(guest, "mysql"), Is.False);
    }

    private static void RowKey_ShouldJoinKeyAndVersion() =>
        Assert.That(VulnerabilitiesReportRules.RowKey(new VulnerableSoftwareDto { Key = "pkg:openssl", Version = "3.0.2" }), Is.EqualTo("pkg:openssl|3.0.2"));

    private static void SystemPackages_ShouldListDistinctSortedPackagesOfThatSystem()
    {
        var system = new VulnerableSoftwareDto { Name = "Ubuntu", Version = "20.04", Category = SoftwareCategory.System };
        VulnerableSoftwareDto Pkg(string name, string on, SoftwareCategory category = SoftwareCategory.Package) =>
            new() { Name = name, Category = category, Support = new SupportDto { System = on } };
        var rows = new[] { Pkg("sudo", "Ubuntu 20.04"), Pkg("openssl", "Ubuntu 20.04"), Pkg("sudo", "Ubuntu 20.04"), Pkg("curl", "Debian 12"), Pkg("php", "Ubuntu 20.04", SoftwareCategory.Language), system };
        Assert.That(VulnerabilitiesReportRules.SystemPackages(rows, system), Is.EqualTo(new[] { "openssl", "sudo" }));
    }

    private static void NoFixYet_WhenUnfixedAndNotEndOfLife_ShouldBeTrue()
    {
        Assert.That(VulnerabilitiesReportRules.NoFixYet(new VulnerableSoftwareDto { Fix = new FixDto { Unfixed = 2 } }), Is.True);
        Assert.That(VulnerabilitiesReportRules.NoFixYet(new VulnerableSoftwareDto { Fix = new FixDto { Unfixed = 0 } }), Is.False);
        Assert.That(VulnerabilitiesReportRules.NoFixYet(new VulnerableSoftwareDto { Fix = new FixDto { Version = "3.1", Unfixed = 2 } }), Is.False);
        Assert.That(VulnerabilitiesReportRules.NoFixYet(new VulnerableSoftwareDto { Fix = new FixDto { Unfixed = 2 }, Support = new SupportDto { State = SupportState.EndOfLife } }), Is.False);
        Assert.That(VulnerabilitiesReportRules.NoFixYet(new VulnerableSoftwareDto()), Is.False);
    }

    private static void Percent_WhenNothingToReadOrOver_ShouldStayBetweenZeroAndHundred()
    {
        Assert.That(VulnerabilitiesReportRules.Percent(0, 0), Is.EqualTo(100));
        Assert.That(VulnerabilitiesReportRules.Percent(1, 3), Is.EqualTo(33));
        Assert.That(VulnerabilitiesReportRules.Percent(2, 3), Is.EqualTo(67));
        Assert.That(VulnerabilitiesReportRules.Percent(9, 3), Is.EqualTo(100));
        Assert.That(VulnerabilitiesReportRules.Percent(0, 5), Is.Zero);
    }

    private static void FreshText_WhenTodayOrBefore_ShouldGiveTimeOrDay()
    {
        var now = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Local);
        var today = new DateTimeOffset(new DateTime(2026, 11, 3, 4, 0, 0, DateTimeKind.Local));
        var before = new DateTimeOffset(new DateTime(2026, 10, 20, 4, 0, 0, DateTimeKind.Local));
        Assert.That(VulnerabilitiesReportRules.FreshText(today, now), Does.Contain("04:00"));
        Assert.That(VulnerabilitiesReportRules.FreshText(before, now), Does.Contain("20/10"));
    }

    private static void AwaitingTitle_WhenOneOrMany_ShouldCountTheMachinesAndNeverSpeakForTheWholeReport()
    {
        Assert.That(VulnerabilitiesReportRules.AwaitingTitle(1), Is.EqualTo("1 machine à jour attend un correctif"));
        Assert.That(VulnerabilitiesReportRules.AwaitingTitle(5), Is.EqualTo("5 machines à jour attendent un correctif"));
        Assert.That(VulnerabilitiesReportRules.AwaitingTitle(5), Does.Not.Contain("Aucune"), "le bandeau parle de ces machines, pas de tout le rapport");
    }

    private static void Targets_WhenNodesAndDuplicates_ShouldKeepEachVmOnce()
    {
        var targets = VulnerabilitiesReportRules.Targets([Guest("lab", 1), Guest("lab", 1), Guest("lab", 0, node: "pve1"), Guest("prod", 1)]);
        Assert.That(targets.Select(t => (t.DatacenterId, t.VmId)), Is.EqualTo(new[] { ("lab", 1), ("prod", 1) }));
    }

    private static void Hosts_WhenVmsAndNodes_ShouldKeepEachHostOnceAndNoVm()
    {
        var hosts = VulnerabilitiesReportRules.Hosts([Guest("lab", -2, "pve2", "pve2"), Guest("lab", 1), Guest("lab", -1, "pve1", "pve1"), Guest("lab", -2, "pve2", "pve2"), Guest("site", -1, "pve1", "pve1")]);

        Assert.That(hosts.Select(h => (h.DatacenterId, h.Node)), Is.EqualTo(new[] { ("lab", "pve1"), ("site", "pve1"), ("lab", "pve2") }));
        Assert.That(VulnerabilitiesReportRules.Hosts([Guest("lab", 1)]), Is.Empty);
    }

    private static VulnerableSoftwareDto Soft(string name, FixDto? fix, params GuestRefDto[] guests) => new() { Key = name.ToLowerInvariant(), Name = name, Version = "1", Fix = fix, Guests = guests };

    private static FixDto LinuxFix(params string[] packages) => new() { Package = packages[0], Packages = packages, Version = "2.0", Fixed = 1, Total = 1 };

    private static void HasUpdate_WhenPackageAndKnownVersionOrKbs_ShouldBeTrue()
    {
        Assert.That(VulnerabilitiesReportRules.HasUpdate(Soft("openssl", LinuxFix("openssl"))), Is.True);
        Assert.That(VulnerabilitiesReportRules.HasUpdate(Soft("openssl", null)), Is.False, "sans fix");
        Assert.That(VulnerabilitiesReportRules.HasUpdate(Soft("nuget", new FixDto { Version = "2.0" })), Is.False, "pas un paquet");
        Assert.That(VulnerabilitiesReportRules.HasUpdate(Soft("openssl", new FixDto { Package = "openssl", Unfixed = 2 })), Is.False, "pas encore de correctif");
        Assert.That(VulnerabilitiesReportRules.HasUpdate(Soft("win", new FixDto { Package = "KB1", Packages = ["KB1"], Windows = true })), Is.True, "KB sans version");
    }

    private static void UpdateLabel_WhenLinuxOrWindowsAndOneOrManyVms_ShouldNameTheTarget()
    {
        Assert.That(VulnerabilitiesReportRules.UpdateLabel(Soft("openssl", LinuxFix("openssl")), 1), Is.EqualTo("Mettre à jour openssl"));
        Assert.That(VulnerabilitiesReportRules.UpdateLabel(Soft("openssl", LinuxFix("openssl")), 2), Is.EqualTo("Mettre à jour openssl sur 2 VM"));
        var kb = new FixDto { Package = "KB1", Packages = ["KB1"], Windows = true };
        Assert.That(VulnerabilitiesReportRules.UpdateLabel(Soft("win", kb), 1), Is.EqualTo("Installer KB1"));
        Assert.That(VulnerabilitiesReportRules.UpdateLabel(Soft("win", kb with { Packages = ["KB1", "KB2"] }), 3), Is.EqualTo("Installer les 2 KB sur 3 VM"));
    }

    private static void SoftwareUpdatePlan_WhenRowsOverlap_ShouldUnionAndDedupe()
    {
        var plan = VulnerabilitiesReportRules.SoftwareUpdatePlan(
            [Soft("openssl", LinuxFix("openssl", "libssl3"), Guest("lab", 1), Guest("lab", 2), Guest("lab", 0, node: "pve1")), Soft("sudo", LinuxFix("sudo", "openssl"), Guest("lab", 2), Guest("prod", 1))], false);
        Assert.That(plan.Blocked, Is.Null);
        Assert.That(plan.Guests.Select(g => (g.DatacenterId, g.VmId)), Is.EqualTo(new[] { ("lab", 1), ("lab", 2), ("prod", 1) }));
        Assert.That(plan.Packages, Is.EqualTo(new[] { "openssl", "libssl3", "sudo" }));
    }

    private static void SoftwareUpdatePlan_WhenRowsHaveNoFix_ShouldIgnoreThemAndBlockWhenNothingLeft()
    {
        var plan = VulnerabilitiesReportRules.SoftwareUpdatePlan([Soft("a", LinuxFix("a"), Guest("lab", 1)), Soft("b", null, Guest("lab", 9)), Soft("c", new FixDto { Package = "c", Unfixed = 1 }, Guest("lab", 8))], false);
        Assert.That(plan.Guests.Select(g => g.VmId), Is.EqualTo(new[] { 1 }));
        Assert.That(plan.Packages, Is.EqualTo(new[] { "a" }));
        Assert.That(VulnerabilitiesReportRules.SoftwareUpdatePlan([Soft("b", null, Guest("lab", 9))], false).Blocked, Does.Contain("Rien de corrigeable"));
        Assert.That(VulnerabilitiesReportRules.SoftwareUpdatePlan([], false).Blocked, Does.Contain("Rien de corrigeable"));
    }

    private static void SoftwareUpdatePlan_WhenWindowsAndLinuxMixedViewingAsOrTooMany_ShouldBlock()
    {
        var win = new FixDto { Package = "KB1", Packages = ["KB1"], Windows = true };
        Assert.That(VulnerabilitiesReportRules.SoftwareUpdatePlan([Soft("a", LinuxFix("a"), Guest("lab", 1)), Soft("w", win, Guest("lab", 2))], false).Blocked, Does.Contain("Windows et Linux"));
        Assert.That(VulnerabilitiesReportRules.SoftwareUpdatePlan([Soft("a", LinuxFix("a"), Guest("lab", 1))], true).Blocked, Does.Contain("Lecture seule"));
        var many = Enumerable.Range(0, NodeSshRules.PackagesMax + 1).Select(i => $"p{i}").ToArray();
        Assert.That(VulnerabilitiesReportRules.SoftwareUpdatePlan([Soft("a", LinuxFix(many), Guest("lab", 1))], false).Blocked, Does.Contain(NodeSshRules.PackagesMax.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(VulnerabilitiesReportRules.SoftwareUpdatePlan([Soft("a", LinuxFix(many.Take(NodeSshRules.PackagesMax).ToArray()), Guest("lab", 1))], false).Blocked, Is.Null);
    }

    private static void ResolveBlocked_WhenViewingNothingFixableMixedOrTooMany_ShouldGiveTheReason()
    {
        Assert.That(VulnerabilitiesReportRules.ResolveBlocked([Fixing(false, "openssl")], true), Is.Not.Null);
        Assert.That(VulnerabilitiesReportRules.ResolveBlocked([Fixing(false)], false), Does.Contain("Rien de corrigeable"));
        Assert.That(VulnerabilitiesReportRules.ResolveBlocked([Fixing(false, "openssl"), Fixing(true, "KB1")], false), Does.Contain("Windows et Linux"));
        var many = Enumerable.Range(0, NodeSshRules.PackagesMax + 1).Select(i => $"p{i}").ToArray();
        Assert.That(VulnerabilitiesReportRules.ResolveBlocked([Fixing(false, many)], false), Does.Contain(NodeSshRules.PackagesMax.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(VulnerabilitiesReportRules.ResolveBlocked([Fixing(false, "openssl"), Fixing(false, "sudo", "openssl")], false), Is.Null);
        Assert.That(VulnerabilitiesReportRules.ResolveBlocked([Fixing(false, many.Take(NodeSshRules.PackagesMax).ToArray())], false), Is.Null, "pile à la limite");
    }

    private static void ActiveMutes_WhenReviewIsPast_ShouldDropItAndSortByReviewDate()
    {
        var today = new DateOnly(2026, 11, 3);
        var mutes = new[]
        {
            new VulnerabilityMuteDto { Value = "b", ReviewOn = today.AddDays(5) }, new VulnerabilityMuteDto { Value = "old", ReviewOn = today.AddDays(-1) },
            new VulnerabilityMuteDto { Value = "a", ReviewOn = today.AddDays(5) }, new VulnerabilityMuteDto { Value = "now", ReviewOn = today }
        };
        Assert.That(VulnerabilitiesReportRules.ActiveMutes(mutes, today).Select(m => m.Value), Is.EqualTo(new[] { "now", "a", "b" }));
    }

    private static void VmName_WhenInSoftwareGuestsOrUnread_ShouldFindIt()
    {
        var report = new VulnerabilityReportDto
        {
            Software = [new VulnerableSoftwareDto { Guests = [Guest("lab", 1, "web01")] }],
            Guests = [new VulnerableGuestDto { Guest = Guest("lab", 2, "db01") }],
            Unread = [new UnreadGuestDto { Guest = Guest("prod", 3, "old03") }]
        };
        Assert.That(VulnerabilitiesReportRules.VmName(report, ("lab", 1)), Is.EqualTo("web01"));
        Assert.That(VulnerabilitiesReportRules.VmName(report, ("lab", 2)), Is.EqualTo("db01"));
        Assert.That(VulnerabilitiesReportRules.VmName(report, ("prod", 3)), Is.EqualTo("old03"));
        Assert.That(VulnerabilitiesReportRules.VmName(report, ("prod", 9)), Is.Null);
        Assert.That(VulnerabilitiesReportRules.VmName(null, ("lab", 1)), Is.Null);
    }
}
