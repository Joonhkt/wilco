using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Sensitive actions on a storage through MCP against the fake Proxmox: each action acts on the test datacenter (audit),
///     asks for the arming link in production (storage named, nothing is done), is refused without the right (refusal traced); a password
///     is never returned or noted in the audit; removing or purging without the retyped name is refused before any call; the purge goes through
///     its preview.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    private const string StorageSecret = "Mcp-secret-9f2";

    [Test]
    public async Task StorageAddWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        Dictionary<string, object?> Smb(DatacenterDto dc, string id) =>
            On(dc, ("type", "cifs"), ("id", id), ("server", "nas.lan"), ("share", "isos"), ("username", "svc"), ("password", StorageSecret), ("content", new[] { "iso" }));

        var done = await TextAsync(mcp, "add_storage", Smb(_Test, "mcp-smb"));
        var asked = await TextAsync(mcp, "add_storage", Smb(_Production, "mcp-smb-p"));
        var request = await PendingAsync(_Production.Id);
        var key = await mcp.CallToolAsync("add_storage_with_key", On(_Test));
        var refused = await reader.CallToolAsync("add_storage", Smb(_Test, "mcp-smb-r"));

        var added = await UntilAsync(async () => (await AuditAsync()).Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.StorageAdd));
        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(done, Does.Contain("mcp-smb").And.Not.StartWith("Rien n'est fait"));
            Assert.That(added, Is.True, "ajout audité");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "storage-add", VmNames: "mcp-smb-p" }, Is.True, "le geste et le stockage nommés dans la demande");
            Assert.That(key.IsError, Is.True, "la clé générée ne passe jamais par un agent");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP add_storage_with_key"), Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP add_storage"), Is.True, "refus tracé");
            Assert.That(done + asked, Does.Not.Contain(StorageSecret), "mot de passe jamais rendu");
        });
        Assert.That(audit.Where(a => (a.Details + a.EntityName + a.DetailParts).Contains(StorageSecret, StringComparison.Ordinal)), Is.Empty,
            "mot de passe jamais noté à l'audit");
    }

    [Test]
    public async Task StorageEditWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var shares = await TextAsync(mcp, "cifs_storage_shares", On(_Test, ("server", "nas.lan"), ("username", "svc"), ("password", StorageSecret)));
        // Nothing omitted is changed: the current configuration is written back as is.
        var edited = await TextAsync(mcp, "edit_storage", On(_Test, ("storage", "local")));
        var asked = await TextAsync(mcp, "edit_storage", On(_Production, ("storage", "local")));
        var request = await PendingAsync(_Production.Id);
        var requests = await RequestCountAsync();
        var wrongName = await mcp.CallToolAsync("remove_storage", On(_Production, ("storage", "local"), ("confirmName", "locale")));
        var refused = await reader.CallToolAsync("edit_storage", On(_Test, ("storage", "local")));
        var requestsAfter = await RequestCountAsync();

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(shares, Does.Not.Contain(StorageSecret));
            Assert.That(edited, Does.Contain("local").And.Not.StartWith("Rien n'est fait"));
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.StorageEdit && a.Success), Is.True, "modification auditée");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "storage-edit", VmNames: "local" }, Is.True);
            Assert.That(wrongName.IsError, Is.True, "nom recopié faux : refusé");
            Assert.That(requestsAfter, Is.EqualTo(requests), "avant toute demande d'armement");
            Assert.That(audit.Any(a => a.Action == AuditActions.StorageRemove), Is.False, "ni appel au service");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP remove_storage"), Is.True, "refus tracé");
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP edit_storage"), Is.True);
        });
    }

    [Test]
    public async Task StoragePurgeWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        // Both datacenters of the class are the same fake Proxmox: a storage on the node's own disk, the only kind that stays theirs alone.
        // "keep-last=3"; 5 backups of a separate VM, 2 to remove.
        _Factory.FakePveState.AddStorage(new Dictionary<string, string>
        {
            ["storage"] = "purge-local", ["type"] = "dir", ["path"] = "/var/lib/vz", ["content"] = "backup", ["nodes"] = "pve-node-01", ["prune-backups"] = "keep-last=3"
        });
        _Factory.FakePveState.SeedBackupsForPurge("purge-local", 9191, 5);
        Dictionary<string, object?> Purge(DatacenterDto dc, string confirm, string? previewId = null) => previewId is null
            ? On(dc, ("storage", "purge-local"), ("confirmName", confirm))
            : On(dc, ("storage", "purge-local"), ("confirmName", confirm), ("previewId", previewId));

        var wrong = await mcp.CallToolAsync("purge_storage", Purge(_Test, "purge"));
        // The list of storages is kept for a moment: until it shows the new one.
        var preview = "";
        await UntilAsync(async () => (preview = Text(await mcp.CallToolAsync("purge_storage", Purge(_Test, "purge-local")))).StartsWith("Rien n'est purgé", StringComparison.Ordinal));
        var stale = await TextAsync(mcp, "purge_storage", Purge(_Test, "purge-local", "000000000000"));
        var kept = _Factory.FakePveState.BackupCountForPurge("purge-local", 9191);
        var done = await TextAsync(mcp, "purge_storage", Purge(_Test, "purge-local", PreviewId(preview)));
        var purged = await UntilAsync(() => Task.FromResult(_Factory.FakePveState.BackupCountForPurge("purge-local", 9191) == 3));
        // 5 backups again: with nothing to purge, the preview no longer offers a previewId.
        _Factory.FakePveState.SeedBackupsForPurge("purge-local", 9191, 5);
        // Each datacenter keeps its own list of storages: same wait.
        var offered = "";
        await UntilAsync(async () => (offered = Text(await mcp.CallToolAsync("purge_storage", Purge(_Production, "purge-local")))).StartsWith("Rien n'est purgé", StringComparison.Ordinal));
        var production = PreviewId(offered);
        var asked = await TextAsync(mcp, "purge_storage", Purge(_Production, "purge-local", production));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("purge_storage", Purge(_Test, "purge-local"));

        _Factory.FakePveState.DeleteStorage("purge-local");
        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(wrong.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP purge_storage"), Is.True, "nom faux : refus tracé");
            Assert.That(preview, Does.StartWith("Rien n'est purgé").And.Contain("9191"), "l'aperçu d'abord, avec ses VM");
            Assert.That(stale, Does.StartWith("Rien n'est purgé").And.Contain(PreviewId(preview)), "aperçu périmé : le nouvel aperçu");
            Assert.That(kept, Is.EqualTo(5), "rien n'est purgé avant l'accord");
            Assert.That(done, Does.Contain("Job :"));
            Assert.That(purged, Is.True, "les 2 sauvegardes retirées par la règle");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "storage-purge", VmNames: "purge-local" }, Is.True);
            Assert.That(refused.IsError, Is.True);
        });
    }
}
