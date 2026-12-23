using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Files of a PBS backup read through MCP: one line per item, cut at the limit, "none" if empty.</summary>
[TestFixture]
[SetCulture("fr-FR")]
[SetUICulture("fr-FR")]
public sealed class InfraMcpRulesBackupFilesTests
{
    [Test]
    public void BackupFilesLines_WhenEmptyOrOverTheLimit_ShouldSayNoneOrCutAtTheLimit()
    {
        var entries = new List<BackupFileEntry>
        {
            new() { Path = "/drive-scsi0.img.fidx", Name = "drive-scsi0.img.fidx", Kind = BackupFileKind.Disk },
            new() { Path = "/drive-scsi0.img.fidx/part/2/etc/hosts", Name = "hosts", Kind = BackupFileKind.File, Size = 2048 },
            new() { Path = "/drive-scsi0.img.fidx/part/2/etc", Name = "etc", Kind = BackupFileKind.Directory }
        };

        var cut = InfraMcpRules.BackupFilesLines(entries, 2).Split(Environment.NewLine);
        var empty = InfraMcpRules.BackupFilesLines([], 10);
        var capped = InfraMcpRules.BackupFilesSearch(new BackupFileSearchDto { Results = entries, Truncated = true }, 10);

        Assert.Multiple(() =>
        {
            Assert.That(cut, Has.Length.EqualTo(3), "deux lignes puis « et 1 de plus »");
            Assert.That(cut[0], Is.EqualTo("/drive-scsi0.img.fidx : disque"));
            Assert.That(cut[1], Does.StartWith("/drive-scsi0.img.fidx/part/2/etc/hosts : fichier, 2"));
            Assert.That(cut[2], Does.Contain("1"));
            Assert.That(empty, Is.EqualTo(global::Entities.Resources.Messages.Mcp_List_Empty));
            Assert.That(capped, Does.EndWith(global::Entities.Resources.Messages.Mcp_SRestauration_Truncated));
        });
    }
}
