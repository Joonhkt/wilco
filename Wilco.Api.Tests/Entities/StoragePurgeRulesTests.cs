using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Prune according to the rule": Proxmox dry run read, preview counted, rule in plain words, refusal.</summary>
[TestFixture]
public sealed class StoragePurgeRulesTests
{
    private const string Rule = "keep-last=3,keep-daily=7,keep-weekly=4";

    private static readonly Dictionary<int, string> _Names = new() { [101] = "app-demo1", [102] = "db-demo1" };

    private static IReadOnlyList<StoragePruneEntry> Entries() => StoragePurgeRules.Parse("pve1", JsonDocument.Parse("""
        [
          { "volid": "nas:backup/vzdump-qemu-101-1.vma.zst", "vmid": 101, "mark": "keep", "ctime": 3 },
          { "volid": "nas:backup/vzdump-qemu-101-0.vma.zst", "vmid": 101, "mark": "remove", "ctime": 1 },
          { "volid": "nas:backup/vzdump-qemu-102-2.vma.zst", "vmid": "102", "mark": "keep" },
          { "volid": "nas:backup/vzdump-qemu-102-1.vma.zst", "vmid": 102, "mark": "protected" },
          { "volid": "nas:backup/vzdump-qemu-102-0.vma.zst", "vmid": 102, "mark": "remove" },
          { "volid": "nas:backup/vzdump-qemu-102-x.vma.zst", "vmid": 102, "mark": "remove" },
          { "vmid": 103, "mark": "remove" }
        ]
        """).RootElement);

    private static readonly Dictionary<string, long> _Sizes = new()
    {
        ["pve1/nas:backup/vzdump-qemu-101-0.vma.zst"] = 10, ["pve1/nas:backup/vzdump-qemu-102-0.vma.zst"] = 20,
        ["pve1/nas:backup/vzdump-qemu-102-x.vma.zst"] = 30, ["pve1/nas:backup/vzdump-qemu-101-1.vma.zst"] = 5
    };

    [Test]
    public void Preview_WhenTheRuleRemovesBackups_ShouldCountThemPerVmMostFirst()
    {
        var preview = StoragePurgeRules.Preview("nas", Rule, ["pve1"], Entries(), _Sizes, _Names);

        Assert.That((preview.BackupCount, preview.RemoveCount, preview.RemoveBytes, preview.ProtectedCount, preview.BackupBytes), Is.EqualTo((6, 3, 60L, 1, 65L)));
        Assert.That(preview.Vms.Select(v => (v.Name, v.RemoveCount, v.RemoveBytes, v.ProtectedCount)),
            Is.EqualTo(new[] { ("db-demo1", 2, 50L, 1), ("app-demo1", 1, 10L, 0) }));
        Assert.That(preview.Refusal, Is.Null);
    }

    [Test]
    public void Changed_WhenTheRuleOrTheCountShownDiffersFromTheReadPreview_ShouldRefuseSoNothingMoreThanShownIsPurged()
    {
        var preview = StoragePurgeRules.Preview("nas", Rule, ["pve1"], Entries(), _Sizes, _Names);
        var shown = preview.RemoveVolumes;
        var oneMore = StoragePurgeRules.Select(shown, preview with { RemoveVolumes = [.. shown, new StoragePurgeVolumeDto("pve1", "nas:backup/vzdump-qemu-101-9.vma.zst")] });

        Assert.Multiple(() =>
        {
            Assert.That(StoragePurgeRules.Changed(preview, Rule), Is.False);
            Assert.That(oneMore.Delete, Is.EqualTo(shown), "une sauvegarde de plus : jamais supprimée");
            Assert.That(oneMore.Left, Is.EqualTo(1));
            Assert.That(StoragePurgeRules.Changed(preview, "keep-last=1"), Is.True, "règle changée");
            Assert.That(StoragePurgeRules.Changed(preview, null), Is.True, "appel sans aperçu montré : refusé");
        });
    }

    [Test]
    public void Select_WhenAShownBackupIsSwappedForAnotherWithTheSameCount_ShouldDeleteOnlyShownBackupsStillMatched()
    {
        var preview = StoragePurgeRules.Preview("nas", Rule, ["pve1"], Entries(), _Sizes, _Names);
        var shown = preview.RemoveVolumes;
        var swapped = preview with { RemoveVolumes = [.. shown.Skip(1), new StoragePurgeVolumeDto("pve1", "nas:backup/vzdump-qemu-101-9.vma.zst")] };

        var selection = StoragePurgeRules.Select(shown, swapped);

        Assert.Multiple(() =>
        {
            Assert.That(shown, Has.Count.EqualTo(3));
            Assert.That(selection.Delete, Is.EqualTo(shown.Skip(1)), "jamais une sauvegarde que la fenêtre n'a pas montrée");
            Assert.That(selection.Gone, Is.EqualTo(1), "montrée, disparue : ignorée et dite");
            Assert.That(selection.Left, Is.EqualTo(1), "nouvelle : laissée et dite");
        });
    }

    [Test]
    public void Preview_WhenTheStorageHasNoRuleOrNothingGoes_ShouldRefuse()
    {
        Assert.That(StoragePurgeRules.Preview("nas", "keep-all=1", ["pve1"], Entries(), _Sizes, _Names).Refusal, Does.Contain("nas"));
        Assert.That(StoragePurgeRules.Preview("nas", null, ["pve1"], Entries(), _Sizes, _Names).Refusal, Is.Not.Null);
        var kept = Entries().Select(e => e with { Mark = "keep" }).ToList();
        Assert.That(StoragePurgeRules.Preview("nas", Rule, ["pve1"], kept, _Sizes, _Names).Refusal, Is.Not.Null);
    }

    [Test]
    public void Preview_WhenAVmWouldLoseEveryBackup_ShouldRefuseAndNameIt()
    {
        var entries = Entries().Where(e => e.VmId != 101 || e.Mark == "remove").ToList();

        var preview = StoragePurgeRules.Preview("nas", Rule, ["pve1"], entries, _Sizes, _Names);

        Assert.That(preview.Refusal, Does.Contain("app-demo1"));
    }

    [Test]
    public void Refusal_WhenTheNameIsNotRetyped_ShouldAskForIt()
    {
        var preview = StoragePurgeRules.Preview("nas", Rule, ["pve1"], Entries(), _Sizes, _Names);

        Assert.That(StoragePurgeRules.Refusal(preview, "nas2"), Does.Contain("nas"));
        Assert.That(StoragePurgeRules.Refusal(preview, ""), Is.Not.Null);
        Assert.That(StoragePurgeRules.Refusal(preview, " nas "), Is.Null);
    }

    [Test]
    public void AuditText_WhenOneBackupGoes_ShouldBeSingular()
    {
        using var _ = new CultureScope(CultureInfo.GetCultureInfo("fr-FR"));
        var preview = StoragePurgeRules.Preview("nas", Rule, ["pve1"], Entries(), _Sizes, _Names);

        Assert.Multiple(() =>
        {
            Assert.That(StoragePurgeRules.AuditText(preview with { RemoveCount = 1 }), Does.StartWith("nas : 1 sauvegarde à supprimer"));
            Assert.That(StoragePurgeRules.AuditText(preview with { RemoveCount = 3 }), Does.StartWith("nas : 3 sauvegardes à supprimer"));
        });
    }

    [TestCase("keep-last=3", "keep-last=3", true)]
    [TestCase("keep-last=3", "keep-last=4,keep-daily=2", true)]
    [TestCase("keep-last=3,keep-daily=7", "keep-last=30", false)]
    [TestCase("keep-last=3", "keep-last=2", false)]
    [TestCase("keep-last=3", null, true)]
    [TestCase("keep-last=3", "keep-all=1", true)]
    [TestCase(null, "keep-last=30", false)]
    [TestCase(null, null, true)]
    public void KeepsAtLeast_ShouldCompareEachKindOfBackup(string? before, string? after, bool expected) =>
        Assert.That(StoragePurgeRules.KeepsAtLeast(before, after), Is.EqualTo(expected));

    [Test]
    public void RuleText_ShouldReadTheKeepsInOrder()
    {
        using var _ = new CultureScope(CultureInfo.GetCultureInfo("fr-FR"));

        Assert.That(StoragePurgeRules.RuleText(Rule), Is.EqualTo("garder 3 dernières, 7 par jour, 4 par semaine"));
        Assert.That(StoragePurgeRules.RuleText("keep-all=1"), Is.EqualTo("tout garder"));
        Assert.That(StoragePurgeRules.RuleText("keep-last=1,keep-daily=1"), Is.EqualTo("garder 1 dernière, 1 par jour"), "jamais « 1 dernières »");
        Assert.That(StoragePurgeRules.HasRule("keep-last=0"), Is.False);
    }
}
