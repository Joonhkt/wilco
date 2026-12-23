using Entities.Models;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Health reduced to the scope of a restricted caller: out-of-scope blocks, counters and requester never shown.</summary>
[TestFixture]
public sealed class HealthScopeTests
{
    private static readonly DateTimeOffset _Start = new(2026, 10, 3, 14, 20, 0, TimeSpan.Zero);
    private static readonly HealthViewer _ReaderOfA = new(new HashSet<string>(["dc-a"], StringComparer.Ordinal), "lecture.a@example.com");

    [Test]
    public void Finished_WhenFullRunByAnother_ShouldKeepItButCountOnlyVisibleBlocksAndHideTheRequester()
    {
        var run = Run(null, "admin@example.com") with { Total = 2, Done = 2, Critical = 3, Warnings = 2, Errors = 1 };
        IReadOnlyList<HealthSectionDto> sections = [Section("dc-a", HealthSeverity.Critical, HealthSeverity.Warning), Section("dc-b", HealthSeverity.Critical, HealthSeverity.Critical) with { Error = "x" }];

        var seen = HealthScope.Finished(run, sections, _ReaderOfA)!;

        Assert.Multiple(() =>
        {
            Assert.That(seen.IsFull, Is.True);
            Assert.That(seen.RequestedBy, Is.Null, "la relance complète touchait d'autres datacenters");
            Assert.That((seen.Total, seen.Done, seen.Critical, seen.Warnings, seen.Errors), Is.EqualTo((1, 1, 1, 1, 0)));
        });
    }

    [Test]
    public void Finished_WhenAFindingNamesAWallTheViewerDoesNotSee_ShouldNotCountIt()
    {
        var hidden = new HealthFindingDto
        {
            Severity = HealthSeverity.Warning, Category = "Sécurité", Title = "Liens", Check = HealthCheckIds.WallLinkCreatorIdle,
            Items = [new HealthItemDto { Label = "Mur admin", Link = "/reports/walls/mur-admin" }]
        };
        var section = Section("dc-a", HealthSeverity.Warning);
        section = section with { Findings = [.. section.Findings, hidden] };
        var viewer = _ReaderOfA with { SeesWall = name => name == "principal" };

        var seen = HealthScope.Finished(Run(null, "admin@example.com"), [section], viewer)!;

        Assert.That((seen.Warnings, HealthScope.Finished(Run(null, "admin@example.com"), [section], _ReaderOfA)!.Warnings), Is.EqualTo((1, 2)));
    }

    [Test]
    public void Finished_WhenRunTargetedOnlyHiddenBlocks_ShouldBeHidden() =>
        Assert.That(HealthScope.Finished(Run([Target("dc-b")], "admin@example.com"), [Section("dc-b")], _ReaderOfA), Is.Null);

    [Test]
    public void History_WhenTheViewerSeesNoWholeBlockOfAFullRun_ShouldDropItInsteadOfAZeroLine()
    {
        // Account limited to VMs (no whole block): "no history" (docs/sante.md), no "All" lines at zero.
        var vmsOnly = new HealthViewer(new HashSet<string>(StringComparer.Ordinal), "vm.only@example.com");
        IReadOnlyList<HealthSectionDto> sections = [Section("dc-a"), Section("dc-b")];
        (HealthRunDto, IReadOnlyList<HealthSectionDto>)[] runs = [(Run(null, "admin@example.com"), sections)];

        Assert.Multiple(() =>
        {
            Assert.That(HealthScope.History(runs, vmsOnly), Is.Empty);
            Assert.That(HealthScope.History(runs, _ReaderOfA).Single().Total, Is.EqualTo(1), "qui voit un bloc entier garde la ligne");
        });
    }

    [Test]
    public void Finished_WhenRunTargetedVisibleAndHiddenBlocks_ShouldListOnlyTheVisibleOnes()
    {
        var seen = HealthScope.Finished(Run([Target("dc-a"), Target("dc-b")], "admin@example.com"), [Section("dc-a"), Section("dc-b")], _ReaderOfA)!;

        Assert.Multiple(() =>
        {
            Assert.That(seen.Targets!.Select(t => t.Id), Is.EqualTo(new[] { "dc-a" }));
            Assert.That(seen.RequestedBy, Is.Null);
        });
    }

    [Test]
    public void Finished_WhenRunTouchedOnlyVisibleBlocksOrWasRequestedByTheViewer_ShouldShowTheRequester()
    {
        var colleague = HealthScope.Finished(Run([Target("dc-a")], "collegue@example.com"), [Section("dc-a")], _ReaderOfA)!;
        var self = HealthScope.Finished(Run(null, "Lecture.A@example.com"), [Section("dc-a"), Section("dc-b")], _ReaderOfA)!;

        Assert.Multiple(() =>
        {
            Assert.That(colleague.RequestedBy, Is.EqualTo("collegue@example.com"));
            Assert.That(self.RequestedBy, Is.EqualTo("Lecture.A@example.com"), "sa propre demande");
        });
    }

    [Test]
    public void Running_ShouldCountProgressOnVisibleBlocksOnly()
    {
        var run = Run(null, "admin@example.com") with { FinishedAt = null, Total = 3, Done = 2 };

        var seen = HealthScope.Running(run, ["dc-a", "dc-b", "pbs-1"], ["dc-b", "pbs-1"], _ReaderOfA)!;
        var after = HealthScope.Running(run, ["dc-a", "dc-b", "pbs-1"], ["dc-b", "dc-a"], _ReaderOfA)!;

        Assert.Multiple(() =>
        {
            Assert.That((seen.Total, seen.Done), Is.EqualTo((1, 0)));
            Assert.That((after.Total, after.Done), Is.EqualTo((1, 1)));
            Assert.That(seen.RequestedBy, Is.Null);
        });
    }

    [Test]
    public void Running_WhenNoVisibleBlock_ShouldBeHidden() =>
        Assert.That(HealthScope.Running(Run([Target("dc-b")], null) with { FinishedAt = null }, ["dc-b"], [], _ReaderOfA), Is.Null);

    [Test]
    public void Status_ShouldTakeTheLastFinishOfVisibleBlocks()
    {
        var status = new HealthStatusDto
        {
            Current = Run([Target("dc-b")], "admin@example.com") with { FinishedAt = null },
            LastFull = Run(null, null),
            LastFinishedAt = _Start.AddHours(2),
            NextRunAt = _Start.AddDays(1),
            IntervalHours = 24
        };
        IReadOnlyList<HealthSectionDto> sections = [Section("dc-a") with { FinishedAt = _Start.AddMinutes(1) }, Section("dc-b") with { FinishedAt = _Start.AddHours(2) }];

        var seen = HealthScope.Status(status, _ReaderOfA, ["dc-b"], [], sections, sections);

        Assert.Multiple(() =>
        {
            Assert.That(seen.Current, Is.Null, "la relance de B ne le concerne pas");
            Assert.That(seen.LastFinishedAt, Is.EqualTo(_Start.AddMinutes(1)));
            Assert.That(seen.LastFull!.Total, Is.EqualTo(1));
            Assert.That(seen.NextRunAt, Is.EqualTo(status.NextRunAt));
        });
    }

    [Test]
    public void Signal_ShouldCarryNoRunNorRequester()
    {
        var signal = HealthScope.Signal(new HealthStatusDto { Current = Run([Target("dc-b")], "admin@example.com"), LastFull = Run(null, "admin@example.com"), IntervalHours = 24 });

        Assert.Multiple(() =>
        {
            Assert.That(signal.Scoped, Is.True);
            Assert.That(signal.Current, Is.Null);
            Assert.That(signal.LastFull, Is.Null);
            Assert.That(signal.IntervalHours, Is.EqualTo(24));
        });
    }

    // Target node of a replication, raw Proxmox error, author of an inflation: never shown to a limited account.
    [Test]
    public void Reduce_WhenAPointNamesAForeignNodeOrAPerson_ShouldMaskThem()
    {
        static Dictionary<string, HealthFindingTexts> En(string title, string label, string? note) =>
            new() { ["en"] = new HealthFindingTexts { Category = "VM", Title = title, Items = [new HealthItemTexts(label, note)] } };
        const string failure = "Échecs consécutifs (3) : command 'ssh root@10.0.0.9 pvesr' failed";
        var section = Section("dc-a") with
        {
            Findings =
            [
                new()
                {
                    Check = HealthCheckIds.ReplicationFailed, Category = "VM", Title = "1 réplication en échec",
                    Items = [new() { Label = "vm-101 (101) → pve9", Link = "/datacenters/dc-a/vms/101", Note = failure }],
                    Texts = En("1 failed replication", "vm-101 (101) → pve9", failure)
                },
                new()
                {
                    Check = HealthCheckIds.RamReclaimInflated, Category = "VM", Title = "1 VM gonflée",
                    Items = [new() { Label = "vm-101", Link = "/datacenters/dc-a/vms/101", Note = "gonflé le 17/11/2026 10:00 par admin@example.com" }],
                    Texts = En("1 inflated VM", "vm-101", "inflated on 17/11/2026 10:00 by admin@example.com")
                }
            ]
        };

        var seen = HealthPerimeter.Reduce(section, new[] { 101 }.Contains, "lecture.a@example.com", 10, GuestMask.Of([], ["pve9", "10.0.0.9"]).Text)!;

        var text = System.Text.Json.JsonSerializer.Serialize(seen);
        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Not.Contain("pve9").And.Not.Contain("10.0.0.9").And.Not.Contain("admin@example.com"));
            Assert.That(seen.Findings[0].Items[0].Label, Is.EqualTo("vm-101 (101) → " + global::Entities.Resources.Messages.Maintenance_Hidden_Node));
            Assert.That(seen.Findings[0].Items[0].Note, Does.Contain("Échecs consécutifs (3)"));
            Assert.That(seen.Findings[1].Items[0].Note, Is.Null);
            Assert.That(seen.Findings[1].Texts!["en"].Items[0].Note, Is.Null);
        });
    }

    // An account that only has a pool sees in Health the items of its VMs, and nothing that reveals the rest.
    [Test]
    public void Reduce_WhenThePersonHasOnlyAPool_ShouldKeepTheFindingsOfHisVmsAndNothingThatRevealsTheRest()
    {
        static HealthItemDto Vm(int id) => new() { Label = $"vm-{id}", Link = $"/datacenters/dc-a/vms/{id}", Note = "pve9" };
        static HealthFindingTexts En(string title, int count) => new() { Category = "Backups", Title = title, Items = [.. Enumerable.Range(0, count).Select(i => new HealthItemTexts($"vm {i}", null))] };
        var section = Section("dc-a") with
        {
            RequestedBy = "admin@example.com",
            Skipped = ["Ceph de pve9 illisible"],
            Findings =
            [
                new() { Check = HealthCheckIds.NodeRam, Category = "Nœud", Title = "pve9 : RAM à 95 %", Subject = "pve9" },
                new()
                {
                    Check = HealthCheckIds.BackupsMissing, Category = "Sauvegardes", Title = "3 VM sans sauvegarde depuis 8 jours", Items = [Vm(101), Vm(102), Vm(103)],
                    InventoryLink = "/inventory?dc=dc-a&ids=101,102,103",
                    Texts = new Dictionary<string, HealthFindingTexts> { ["en"] = En("3 VMs without a backup for 8 days", 3) }
                },
                new() { Check = HealthCheckIds.VmLocked, Category = "VM", Title = "web (102) verrouillée", Link = "/datacenters/dc-a/vms/102" },
                new() { Check = HealthCheckIds.HaError, Severity = HealthSeverity.Critical, Category = "HA", Title = "vm:101 en erreur", Detail = "pve9", Link = "/datacenters/dc-a/vms/101?tab=ha" },
                new() { Check = HealthCheckIds.VmDuplicateName, Category = "VM", Title = "web : 2 VM", Link = "/datacenters/dc-a/vms/101", Items = [Vm(101), Vm(102)] },
                new() { Check = HealthCheckIds.SnapshotOld, Category = "VM", Title = "2 VM avec un snapshot de 8 jours", Items = [Vm(102), Vm(104)] },
                new()
                {
                    Check = HealthCheckIds.VmQemuOutdated, Severity = HealthSeverity.Warning, Category = "VM", Title = "3 VM sur un ancien QEMU",
                    Link = "/tools?dc=dc-a&tool=qemu-refresh", Items = [Vm(101), Vm(102), Vm(103)]
                }
            ]
        };
        int[] mine = [101, 103];

        var seen = HealthPerimeter.Reduce(section, mine.Contains, "lecture.a@example.com", maxItems: 10)!;

        Assert.Multiple(() =>
        {
            Assert.That(seen.Findings.Select(f => f.Check), Is.EqualTo(new[] { HealthCheckIds.BackupsMissing, HealthCheckIds.HaError, HealthCheckIds.VmQemuOutdated }), "ni nœud, ni VM d'ailleurs, ni doublon de nom");
            var backups = seen.Findings[0];
            Assert.That(backups.Title, Is.EqualTo("2 VM sans sauvegarde depuis 8 jours"));
            Assert.That(backups.Texts!["en"].Title, Is.EqualTo("2 VMs without a backup for 8 days"));
            Assert.That(backups.Items.Select(i => i.Label), Is.EqualTo(new[] { "vm-101", "vm-103" }));
            Assert.That(backups.Texts["en"].Items, Has.Count.EqualTo(2));
            Assert.That(backups.InventoryLink, Is.EqualTo("/inventory?dc=dc-a&ids=101,103"));
            Assert.That(seen.Findings[1].Detail, Is.Null, "le nœud du HA n'est pas montré");
            var qemu = seen.Findings[2];
            Assert.That(qemu.Title, Is.EqualTo("2 VM sur un ancien QEMU"), "ses VM seulement");
            Assert.That(qemu.Severity, Is.EqualTo(HealthSeverity.Info), "jamais dérivée des VM d'ailleurs (le ratio les trahirait)");
            Assert.That(qemu.Link, Is.EqualTo(AppLinks.Inventory("dc-a")), "ses VM, pas l'outil d'infrastructure qu'elle n'ouvre pas");
            Assert.That((seen.Critical, seen.Warnings, seen.Infos), Is.EqualTo((1, 0, 2)), "compteurs sur ses seuls points");
            Assert.That(seen.Skipped, Is.Empty);
            Assert.That(seen.RequestedBy, Is.Null);
        });
    }

    [Test]
    public void Reduce_WhenTheCountCannotBeFoundSafelyInTheTitle_ShouldUseANeutralTitle()
    {
        var finding = new HealthFindingDto
        {
            Check = HealthCheckIds.BackupsLate, Category = "Sauvegardes", Title = "2 VM en retard de 2 jours",
            Items = [new() { Label = "a", Link = "/datacenters/dc-a/vms/101" }, new() { Label = "b", Link = "/datacenters/dc-a/vms/102" }]
        };

        var seen = HealthPerimeter.Reduce(finding, "dc-a", id => id == 101, maxItems: 10)!;
        var truncated = HealthPerimeter.Reduce(finding with { Title = "40 VM en retard" }, "dc-a", id => id == 101, maxItems: 2)!;

        Assert.Multiple(() =>
        {
            Assert.That(seen.Title, Does.Not.Contain("2"));
            Assert.That(truncated.Title, Does.Not.Contain("40"), "liste coupée : le titre comptait des VM non listées");
            Assert.That(HealthPerimeter.Reduce(finding, "dc-b", _ => true, 10), Is.Null, "VM d'un autre datacenter");
        });
    }

    private static HealthRunDto Run(IReadOnlyList<HealthTargetDto>? targets, string? requestedBy) => new()
    {
        StartedAt = _Start, FinishedAt = _Start.AddSeconds(42), Trigger = HealthTrigger.Manual, RequestedBy = requestedBy, Targets = targets
    };

    private static HealthTargetDto Target(string id) => new() { Kind = HealthSectionKind.Datacenter, Id = id, Name = id };

    private static HealthSectionDto Section(string id, params HealthSeverity[] severities) => new()
    {
        Id = id,
        Name = id,
        StartedAt = _Start,
        FinishedAt = _Start.AddSeconds(30),
        Findings = severities.Select(s => new HealthFindingDto { Severity = s, Category = "Nœud", Title = $"{id} {s}" }).ToList()
    };
}
