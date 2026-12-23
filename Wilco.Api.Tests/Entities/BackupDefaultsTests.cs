using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Preselected storage of a backup (datacenter default, only PBS, first) and validation of the default backup.</summary>
[TestFixture]
public sealed class BackupDefaultsTests
{
    private static readonly BackupStorageDto[] _Storages =
    [
        new() { Storage = "nfs-backup", Type = "nfs" },
        new() { Storage = "cob-pbs1", Type = "pbs" },
        new() { Storage = "local", Type = "dir" }
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("AvailableOnAll_ShouldKeepActiveBackupStoragesPresentOnEveryNode", AvailableOnAll_ShouldKeepActiveBackupStoragesPresentOnEveryNode),
            ("Group_ShouldValidatePathParameters", Group_ShouldValidatePathParameters),
            ("BackupDefaults_ShouldValidateStorageFormatAndKnownValues", BackupDefaults_ShouldValidateStorageFormatAndKnownValues),
            ("SourceLabel_ShouldExplainTheChoice", SourceLabel_ShouldExplainTheChoice),
            ("Choose_WhenNoDefaultAndSeveralPbs_ShouldTakeTheFirst", Choose_WhenNoDefaultAndSeveralPbs_ShouldTakeTheFirst),
            ("Choose_WhenDatacenterDefaultAvailable_ShouldPickIt", Choose_WhenDatacenterDefaultAvailable_ShouldPickIt),
            ("Choose_WhenDefaultMissingOnTheNode_ShouldFallBackToTheOnlyPbs", Choose_WhenDefaultMissingOnTheNode_ShouldFallBackToTheOnlyPbs),
            ("Choose_WhenNoStorage_ShouldSayNone", Choose_WhenNoStorage_ShouldSayNone));

        void AvailableOnAll_ShouldKeepActiveBackupStoragesPresentOnEveryNode()
        {
            StorageSummary Storage(string id, string node, string type = "nfs", string content = "backup", bool active = true) => new()
            {
                DatacenterId = "dc", Storage = id, Node = node, Type = type, Content = content, Active = active
            };

            StorageSummary[] storages =
            [
                Storage("pbs", "pve1", "pbs"), Storage("pbs", "pve2", "pbs"),
                Storage("local", "pve1", "dir", "iso,backup"), Storage("local", "pve2", "dir", "iso,backup", active: false),
                Storage("ceph-vm", "pve1", "rbd", "images"), Storage("ceph-vm", "pve2", "rbd", "images")
            ];

            Assert.Multiple(() =>
            {
                Assert.That(BackupStorageChooser.AvailableOnAll(storages, ["pve1", "pve2"]).Select(s => s.Storage), Is.EqualTo(new[] { "pbs" }));
                Assert.That(BackupStorageChooser.AvailableOnAll(storages, ["pve1"]).Select(s => s.Storage), Is.EqualTo(new[] { "local", "pbs" }));
            });
        }

        void Group_ShouldValidatePathParameters()
        {
            var fautes = new List<string>();
            foreach (var (store, ns, type, id, valid) in Group_ShouldValidatePathParametersCases)
            {
                try { Check(store, ns, type, id, valid); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({store}, {ns}, {type}, {id}, {valid}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string store, string? ns, string type, string id, bool valid)
            {
                Assert.That(PbsValidator.Group(store, ns, type, id) is null, Is.EqualTo(valid));
            }
        }

        void BackupDefaults_ShouldValidateStorageFormatAndKnownValues() =>
            Assert.Multiple(() =>
            {
                Assert.That(PbsValidator.BackupDefaults(null), Is.Null);
                Assert.That(PbsValidator.BackupDefaults(new BackupDefaultsDto()), Is.Null);
                Assert.That(PbsValidator.BackupDefaults(new BackupDefaultsDto { Storage = "cob-pbs1", Mode = BackupMode.Stop, Compression = BackupCompression.None }),
                    Is.Null);
                Assert.That(PbsValidator.BackupDefaults(new BackupDefaultsDto { Storage = "pas valide!" }), Is.Not.Null);
                Assert.That(PbsValidator.BackupDefaults(new BackupDefaultsDto { Mode = (BackupMode)42 }), Is.Not.Null);
                Assert.That(PbsValidator.BackupDefaults(new BackupDefaultsDto { Compression = (BackupCompression)42 }), Is.Not.Null);
            });

        void SourceLabel_ShouldExplainTheChoice() =>
            Assert.Multiple(() =>
            {
                Assert.That(BackupStorageChooser.SourceLabel(BackupDefaultSource.Datacenter), Is.EqualTo("défaut du datacenter"));
                Assert.That(BackupStorageChooser.SourceLabel(BackupDefaultSource.None), Is.Null);
            });

        void Choose_WhenNoDefaultAndSeveralPbs_ShouldTakeTheFirst()
        {
            BackupStorageDto[] storages = [new() { Storage = "nfs", Type = "nfs" }, new() { Storage = "pbs-a", Type = "pbs" }, new() { Storage = "pbs-b", Type = "pbs" }];

            Assert.That(BackupStorageChooser.Choose(storages, null), Is.EqualTo(("nfs", BackupDefaultSource.First)));
        }

        void Choose_WhenDatacenterDefaultAvailable_ShouldPickIt() =>
            Assert.That(BackupStorageChooser.Choose(_Storages, "local"), Is.EqualTo(("local", BackupDefaultSource.Datacenter)));

        void Choose_WhenDefaultMissingOnTheNode_ShouldFallBackToTheOnlyPbs() =>
            Assert.That(BackupStorageChooser.Choose(_Storages, "absent-ici"), Is.EqualTo(("cob-pbs1", BackupDefaultSource.OnlyPbs)));

        void Choose_WhenNoStorage_ShouldSayNone() =>
            Assert.That(BackupStorageChooser.Choose(Array.Empty<BackupStorageDto>(), "pbs"), Is.EqualTo(((string?)null, BackupDefaultSource.None)));
    }

    private static readonly (string store, string? ns, string type, string id, bool valid)[] Group_ShouldValidatePathParametersCases =
    [
        ("backups", null, "vm", "100", true),
        ("backups", "pve-paris/sub", "ct", "103049", true),
        ("backups", "", "host", "fileserver", true),
        ("../etc", null, "vm", "100", false),
        ("backups", "../etc", "vm", "100", false),
        ("backups", "a/b/c/d/e/f/g/h", "vm", "100", false),
        ("backups", null, "lxc", "100", false),
        ("backups", null, "vm", "100/../x", false),
    ];
}
