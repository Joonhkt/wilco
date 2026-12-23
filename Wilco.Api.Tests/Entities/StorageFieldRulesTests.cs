using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Field rules of storages and ISO moving (U24 qualification): content, NFS share, folder, target, texts.</summary>
[TestFixture]
public sealed class StorageFieldRulesTests
{
    private static readonly string[] _Allowed = ["iso", "backup", "images"];

    [Test]
    public void StorageContents_WhenAContentIsUnknownOrTwice_ShouldNameIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxValidator.StorageContents(["iso", "backup"], _Allowed), Is.Null);
            Assert.That(ProxmoxValidator.StorageContents([], _Allowed), Does.Contain("au moins un"));
            Assert.That(ProxmoxValidator.StorageContents(["zzz"], _Allowed), Does.Contain("zzz").And.Contain("inconnu"));
            Assert.That(ProxmoxValidator.StorageContents(["iso", "iso"], _Allowed), Does.Contain("iso").And.Contain("double"));
        });
    }

    [Test]
    public void StorageEditValidate_WhenTheContentIsUnknownOrTwice_ShouldNameItInsteadOfAskingForOne()
    {
        var current = new StorageEditFormDto { Id = "nas", Type = "nfs", AllowedContent = _Allowed };
        var request = new StorageEditRequest { Content = ["zzz"] };

        Assert.Multiple(() =>
        {
            Assert.That(StorageEditRules.Validate(current, request), Does.Contain("zzz"));
            Assert.That(StorageEditRules.Validate(current, request with { Content = ["iso", "iso"] }), Does.Contain("double"));
        });
    }

    [Test]
    public void NfsExportAndDirPath_WhenTheyClimbOrAreTheRoot_ShouldRefuseWithAReason()
    {
        var nfs = new StorageAddRequest { Type = StorageAddType.Nfs, Id = "nas2", Server = "nas.example.org", Export = "/../etc", Content = ["backup"], NfsVersion = "4.2" };
        var dir = new StorageAddRequest { Type = StorageAddType.Dir, Id = "racine", Path = "/", Content = ["backup"], Shared = true };

        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxValidator.NfsExport("/export/iso"), Is.Null);
            Assert.That(ProxmoxValidator.NfsExport("/../etc"), Is.Not.Null);
            Assert.That(ProxmoxValidator.NfsExport("/a/.."), Is.Not.Null);
            Assert.That(StorageAddRules.Validate(nfs, []), Is.Not.Null, "même règle « .. » que le dossier");
            Assert.That(StorageAddRules.Validate(nfs with { Export = "/export/iso" }, []), Is.Null);
            Assert.That(ProxmoxValidator.StoragePath("/"), Does.Contain("racine"));
            Assert.That(StorageAddRules.Validate(dir, []), Does.Contain("racine"));
            Assert.That(StorageAddRules.Validate(dir with { Path = "/mnt/archives" }, []), Is.Null);
        });
    }

    [Test]
    public void IsoMove_WhenNoTargetOrTheSameIsoComesFromAnotherNodeOrTheCopyFails_ShouldSayItPlainly()
    {
        IsoFileDto Iso(string node) => new() { Storage = "local", Node = node, Name = "a.iso", VolId = "local:iso/a.iso", Size = 1, Shared = false };
        IsoStorageDto[] storages = [new("nas-iso", "pve1", true, 100, 0), new("nas-iso", "pve2", true, 100, 0)];
        IsoFileDto[] chosen = [Iso("pve1"), Iso("pve2")];
        var plan = IsoMoveRules.Plan(chosen, chosen, storages, IsoMoveRules.FindTarget(storages, "nas-iso", null)!, false, 5);

        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxValidator.IsoMoveTarget(""), Does.Contain("Choisissez"));
            Assert.That(ProxmoxValidator.IsoMoveTarget(null), Does.Contain("Choisissez"));
            Assert.That(ProxmoxValidator.IsoMoveTarget("nas-iso"), Is.Null);
            Assert.That(plan.Steps[1].Reason, Is.EqualTo(IsoMoveReason.SameBatch), "rien n'existe encore sur la cible");
            Assert.That(plan.Steps[1].PlannedFrom, Is.EqualTo("pve1"));
            Assert.That(IsoMoveRules.CopyFailed("a.iso", "pve1", "Aucune clé : installez-la."), Does.Not.Contain(".."));
        });
    }
}
