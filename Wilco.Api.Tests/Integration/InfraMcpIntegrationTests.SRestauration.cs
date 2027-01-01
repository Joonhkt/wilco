using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>MCP tools "Sensitive: restores and backup files": see InfraMcpIntegrationTests.SPbs.cs.</summary>
public sealed partial class InfraMcpIntegrationTests
{
    private const int BackupVm = 101;

    [Test]
    public async Task BackupFilesReads_WhenTheTokenReads_ShouldAnswerShortLinesLikeTheApi()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var volume = await BrowsableVolumeAsync();

        var root = await TextAsync(mcp, "list_backup_file", Vm(_Test, BackupVm, ("volume", volume)));
        var api = (await _Client.GetFromJsonAsync<ApiResponse<BackupFileListDto>>(
            $"/api/datacenters/{_Test.Id}/guests/{BackupVm}/backup-files?volume={Uri.EscapeDataString(volume)}", ApiFactory.Json))!.Data!;
        var found = await TextAsync(mcp, "get_backup_file_search", Vm(_Test, BackupVm, ("volume", volume), ("query", "hosts")));
        var access = await TextAsync(mcp, "get_backup_file_access", Vm(_Test, BackupVm));
        var refused = await reader.CallToolAsync("list_backup_file", Vm(_Test, BackupVm, ("volume", volume)));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(root.Split(Environment.NewLine), Has.Length.EqualTo(api.Entries.Count), "une ligne par élément, comme l'API");
            Assert.That(root, Does.Contain(api.Entries[0].Path + " : disque"));
            Assert.That(found, Does.Contain("hosts"));
            Assert.That(access, Is.Not.Empty);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP list_backup_file"), Is.True);
        });
    }

    [Test]
    public async Task BackupFilesWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var volume = await BrowsableVolumeAsync();
        (string, object?)[] file = [("volume", volume), ("path", "/drive-scsi0.img.fidx/part/2/etc/hosts"), ("targetDirectory", "/etc")];

        var done = await mcp.CallToolAsync("restore_backup_file", Vm(_Test, BackupVm, file));
        var unconfirmed = await mcp.CallToolAsync("restore_backup_file", Vm(_Test, BackupVm, [.. file, ("mode", "Replace"), ("confirmName", "autre-vm")]));
        var asked = await TextAsync(mcp, "restore_backup_file", Vm(_Production, BackupVm, file));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("restore_backup_file", Vm(_Test, BackupVm, file));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(Text(done), Does.Not.StartWith("Rien n'est fait").And.Not.Contain("Droit manquant"), "datacenter de test : le service est appelé");
            Assert.That(unconfirmed.IsError, Is.True, "« à la place » sans le nom de la VM recopié : refusé avant tout appel");
            Assert.That(Text(unconfirmed), Does.Contain("confirmName"));
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: TokenArmingRules.FileRestore, VmIds: "101" }, Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP restore_backup_file"), Is.True);
        });
    }

    [Test]
    public async Task GuestBackupVolumesWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        (string, object?) volume = ("volId", "nfs-backup:backup/vzdump-qemu-101-2026_01_01-00_00_00.vma.zst");

        var done = await mcp.CallToolAsync("update_guest_backup_volumes", Vm(_Test, BackupVm, volume, ("notes", "avant migration")));
        var unconfirmed = await mcp.CallToolAsync("delete_guest_backup_volumes", Vm(_Test, BackupVm, volume, ("confirmName", "autre-vm")));
        var asked = await TextAsync(mcp, "update_guest_backup_volumes", Vm(_Production, BackupVm, volume, ("isProtected", true)));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("delete_guest_backup_volumes", Vm(_Test, BackupVm, volume, ("confirmName", "x")));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(Text(done), Does.Not.StartWith("Rien n'est fait").And.Not.Contain("Droit manquant"), "datacenter de test : le service est appelé");
            Assert.That(unconfirmed.IsError, Is.True);
            Assert.That(Text(unconfirmed), Does.Contain("confirmName"), "nom recopié faux : refusé avant tout appel");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request.Gestures, Is.EqualTo(TokenArmingRules.BackupVolumeEdit));
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP delete_guest_backup_volumes"), Is.True);
        });
    }

    [Test]
    public async Task PbsRestoreWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var pbs = await PbsAsync("PBS restauration MCP", DatacenterProtection.Test);
        Dictionary<string, object?> Restore(DatacenterDto dc, string time) => new()
        {
            ["datacenter"] = dc.Id, ["serverId"] = pbs.Id, ["store"] = PbsStore, ["storage"] = "pbs", ["backupType"] = "vm", ["backupId"] = "100", ["time"] = time,
            ["node"] = "pve1", ["newVmId"] = 9_100, ["name"] = "copie-mcp"
        };

        var done = await mcp.CallToolAsync("restore_pbs_restore", Restore(_Test, "1767225600"));
        var badTime = await mcp.CallToolAsync("restore_pbs_restore", Restore(_Test, "hier"));
        var asked = await TextAsync(mcp, "restore_pbs_restore", Restore(_Production, "1767225600"));
        var request = await PendingAsync(_Production.Id);
        var askedTest = await TextAsync(mcp, "test_pbs_restore", new()
        {
            ["datacenter"] = _Production.Id, ["serverId"] = pbs.Id, ["store"] = PbsStore, ["backupType"] = "vm", ["backupId"] = "100"
        });
        var testRequest = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("restore_backup_restore", new Dictionary<string, object?>
        {
            ["datacenter"] = _Test.Id, ["storage"] = "nfs-backup", ["volId"] = "nfs-backup:backup/vzdump-qemu-100-2026_01_01-00_00_00.vma.zst", ["backupType"] = "vm",
            ["backupId"] = "100", ["node"] = "pve1", ["newVmId"] = 9_101, ["name"] = "copie-nas"
        });

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(Text(done), Does.Not.StartWith("Rien n'est fait").And.Not.Contain("Droit manquant"), "datacenter de test : le service est appelé");
            Assert.That(badTime.IsError, Is.True, "heure illisible : refusée avant l'armement");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: TokenArmingRules.RestoreToNewVm, VmNames: "copie-mcp" }, Is.True, "la VM à créer nommée dans la demande");
            Assert.That(askedTest, Does.StartWith("Rien n'est fait"));
            Assert.That(testRequest is { Gestures: TokenArmingRules.RestoreTest, VmNames: "backups vm/100" }, Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP restore_backup_restore"), Is.True);
        });
    }

    /// <summary>PBS backup of the VM that can be browsed (like page › Backups › Browse the files).</summary>
    private async Task<string> BrowsableVolumeAsync()
    {
        // The two datacenters write on the same PBS: the uuid of the VM, kept in its backup, proves whose it is.
        var node = (await _Client.GetDataAsync<GuestDetailDto>($"/api/datacenters/{_Test.Id}/guests/{BackupVm}")).Summary.Node;
        _Factory.FakePveState.Guest(node, "qemu", BackupVm).Config["smbios1"] = "uuid=0f7c2f5e-1111-4a4a-8b8b-000000000101";
        var backups = (await _Client.GetFromJsonAsync<ApiResponse<GuestBackupsDto>>($"/api/datacenters/{_Test.Id}/guests/{BackupVm}/backups", ApiFactory.Json))!.Data!;
        return backups.Backups.First(BackupFileRules.IsBrowsable).VolId;
    }
}
