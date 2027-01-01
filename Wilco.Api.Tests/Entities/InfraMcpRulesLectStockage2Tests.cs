using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Texts of the MCP reads of storage and nodes: one line per object, "no result" if empty, cut at the limit.</summary>
[TestFixture]
public sealed class InfraMcpRulesLectStockage2Tests
{
    [Test]
    public void NodeReport_WhenAMaintenancePreviewOrScheduleIsRead_ShouldUseLabelsAndTranslatedValues()
    {
        var preview = InfraMcpRules.NodeReport(new MaintenancePreviewDto
        {
            Datacenter = new DatacenterRef("dc", "Labo", DatacenterProtection.Test), Node = "pve1", NodeOnline = true, HostBackupEnabled = true, HiddenStuck = 2,
            PackagesPending = 3, MaxParallelism = 4, UpdateMode = MaintenanceUpdateMode.Ssh, HaShutdownPolicy = "conditional"
        }, 50);
        var scheduled = InfraMcpRules.NodeReport(new ScheduledMaintenanceDto
        {
            Id = 1, DatacenterId = "dc", Node = "pve1", State = ScheduledMaintenanceState.Done,
            Maintenance = new MaintenanceRequest { Reboot = MaintenanceRebootMode.Always, NonMigratable = MaintenanceNonMigratable.Cancel }
        }, 50);

        Assert.Multiple(() =>
        {
            foreach (var broken in new[] { "node online", "host backup enabled", "hidden stuck", "packages pending", "max parallelism", "update mode", "ha shutdown policy" })
                Assert.That(preview, Does.Not.Contain(broken), "clé cassée en minuscules");
            Assert.That(preview, Does.Contain(Messages.Mcp_Prop_NodeOnline).And.Contain(Messages.Mcp_Prop_HiddenStuck).And.Contain(Messages.Mcp_Code_HaShutdownPolicy_conditional));
            Assert.That(scheduled, Does.Contain(Messages.Mcp_Val_ScheduledMaintenanceState_Done).And.Not.Contain("Done"));
        });
    }

    /// <summary>"Done" only means that it left: the state is that of its job, and "Started" when nothing is known about it.</summary>
    [Test]
    public void MaintenanceSchedules_WhenOneWasStarted_ShouldGiveTheStateOfItsJob()
    {
        static string Said(ScheduledMaintenanceState state, JobState? job, bool passed = false) => InfraMcpRules.MaintenanceSchedules(
            [new ScheduledMaintenanceDto { Id = 1, DatacenterId = "dc", Node = "pve1", State = state, LastJobState = job, LastJobOnlyPassed = passed }], 50);

        Assert.Multiple(() =>
        {
            Assert.That(Said(ScheduledMaintenanceState.Done, JobState.Error), Does.Contain("État : Erreur").And.Not.Contain("Lancée"));
            Assert.That(Said(ScheduledMaintenanceState.Done, JobState.Ok), Does.Contain("État : OK"));
            Assert.That(Said(ScheduledMaintenanceState.Done, JobState.Ok, passed: true), Does.Not.Contain("OK"), "a person skipped everything");
            Assert.That(Said(ScheduledMaintenanceState.Done, null), Does.Contain("État : Lancée").And.Not.Contain("Terminée"));
            Assert.That(Said(ScheduledMaintenanceState.Pending, null), Does.Contain("État : En attente"));
        });
    }

    [Test]
    public void StorageDisabledItem_WhenListEmptyOrOverTheLimit_ShouldSayNoneOrCutAtTheLimit()
    {
        var rows = new[] { "a", "b", "c" }.Select(n => new StorageSummary { DatacenterId = "d", Storage = n, Node = "pve1", Type = "nfs", Content = "iso", Target = "10.0.0.5:/x" }).ToList();

        var empty = InfraMcpRules.Lines(Array.Empty<StorageSummary>(), InfraMcpRules.StorageDisabledItem, 10);
        var cut = InfraMcpRules.Lines(rows, InfraMcpRules.StorageDisabledItem, 2);

        Assert.Multiple(() =>
        {
            Assert.That(empty, Is.EqualTo(Messages.Mcp_List_Empty));
            Assert.That(cut, Does.Contain("a (pve1)").And.Contain("b (pve1)").And.Not.Contain("c (pve1)"));
            Assert.That(cut, Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_List_More, 1)));
        });
    }

    [Test]
    public void StoragePurgePreview_WhenTheRuleRemovesBackups_ShouldCountThemAndNameTheVms()
    {
        var preview = new StoragePurgePreviewDto
        {
            Storage = "nas", RuleText = "garder 3 dernières", Nodes = ["pve1"], BackupCount = 10, BackupBytes = 10L << 30, RemoveCount = 4, RemoveBytes = 4L << 30,
            Vms = [new StoragePurgeVmDto { VmId = 101, Name = "web", RemoveCount = 4 }]
        };

        var text = InfraMcpRules.StoragePurgePreview(preview, 10);

        Assert.That(text, Does.StartWith("nas").And.Contain("garder 3 dernières").And.Contain("pve1").And.Contain("VM 101 : web"));
    }

    [Test]
    public void StorageEditForm_WhenTheStorageHasUsers_ShouldListThemUnderTheSettings()
    {
        var form = new StorageEditFormDto
        {
            Id = "nas", Type = "nfs", Target = "10.0.0.5:/x", Content = ["iso", "backup"], Uses = [new StorageUseDto { VmId = 100, Name = "db", Node = "pve2", Disks = ["scsi0"] }]
        };

        var text = InfraMcpRules.StorageEditForm(form, 10);

        Assert.That(text, Does.Contain("nas").And.Contain("nfs").And.Contain("iso, backup").And.Contain("100 db").And.Contain("scsi0"));
    }

    [Test]
    public void NodeReport_WhenTheReportHoldsASecretNamedField_ShouldWriteItMasked()
    {
        var text = InfraMcpRules.NodeReport(new { Node = "pve1", Password = "hunter2", ManagementToken = "abc" }, 10);

        Assert.That(text, Does.Not.Contain("hunter2").And.Not.Contain("abc"));
    }

    [Test]
    public void NodeReachable_WhenTheNodeAnswersOrNot_ShouldSayYesOrNo()
    {
        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.NodeReachable(true), Does.Contain(Messages.Mcp_Lect_Yes));
            Assert.That(InfraMcpRules.NodeReachable(false), Does.Contain(Messages.Mcp_Lect_No));
        });
    }
}
