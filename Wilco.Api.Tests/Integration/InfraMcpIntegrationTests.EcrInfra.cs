using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     MCP tools "Writes: infrastructure" against the fake Proxmox: each family acts on the test datacenter (audit of the
///     action), asks for the arming link in production (action and object named, nothing is done), is refused without the right (refusal
///     audited); a deletion without the retyped name is refused before any call (neither arming request nor audit of the action).
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    private const string Node1 = "pve-node-01";

    [Test]
    public async Task CertificatesWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var (pem, key) = SelfSigned();
        Dictionary<string, object?> Import(DatacenterDto dc) => On(dc, ("node", Node1), ("certificates", pem), ("key", key));

        var done = await TextAsync(mcp, "import_certificate_node", Import(_Test));
        var asked = await TextAsync(mcp, "import_certificate_node", Import(_Production));
        var request = await PendingAsync(_Production.Id);
        var fingerprint = await mcp.CallToolAsync("accept_certificate_fingerprint", On(_Test, ("oldFingerprint", "AA:BB"), ("newFingerprint", "CC:DD")));
        var audited = await TextAsync(mcp, "audit_certificate_wilco", new Dictionary<string, object?>
        {
            ["subject"] = "CN=mcp.example", ["fingerprint"] = "AB:CD", ["notAfter"] = "2027-01-31"
        });
        var refused = await reader.CallToolAsync("import_certificate_node", Import(_Test));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(done, Does.Contain(Node1).And.Not.StartWith("Rien n'est fait"));
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.NodeCertificate), Is.True, "import audité");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "node-certificate", VmNames: Node1 }, Is.True, "le geste et le nœud nommés dans la demande");
            Assert.That(asked + done, Does.Not.Contain("PRIVATE KEY"), "la clé n'est jamais rendue");
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.DatacenterFingerprintAccept && !a.Success), Is.True,
                "empreinte : le service est atteint (refus audité de l'empreinte changée)");
            Assert.That(fingerprint.IsError, Is.True);
            Assert.That(audited, Does.Contain("fait"));
            Assert.That(audit.Any(a => a.Action == AuditActions.WilcoCertificateImport), Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP import_certificate_node"), Is.True, "refus audité");
        });
    }

    [Test]
    public async Task CloudModelsWrites_WhenAllowedOrNot_ShouldActOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var done = await mcp.CallToolAsync("start_cloud_model", On(_Test, ("image", "alma-9")));
        var asked = await TextAsync(mcp, "start_cloud_model", On(_Production, ("image", "alma-9")));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("start_cloud_model", On(_Test, ("image", "alma-9")));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(Text(done), Does.Not.StartWith("Rien n'est fait").And.Not.Contain("Droit manquant"), "datacenter de test : le service est appelé");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "cloud-model", VmNames: "alma-9" }, Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP start_cloud_model"), Is.True);
        });
    }

    [Test]
    public async Task CloudTemplatesWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var asked = await TextAsync(mcp, "fix_cloud_template", Vm(_Production, 9011));
        var request = await PendingAsync(_Production.Id);
        var done = await TextAsync(mcp, "fix_cloud_template", Vm(_Test, 9011));
        var refused = await reader.CallToolAsync("fix_cloud_template", Vm(_Test, 9011));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(done, Does.Contain("lancé").Or.Contain("fait"));
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.CloudInit && a.EntityId == "9011"), Is.True);
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "cloud-template-fix", VmIds: "9011" }, Is.True);
            Assert.That(refused.IsError, Is.True);
        });
    }

    [Test]
    public async Task ClusterConfigWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var storage = (await _Client.GetFromJsonAsync<ApiResponse<BackupJobsDto>>($"/api/datacenters/{_Test.Id}/cluster-config/backup-jobs", ApiFactory.Json))!
            .Data!.Storages[0];

        var created = await TextAsync(mcp, "create_cluster_ha", On(_Test, ("name", "mcp-infra"), ("nodes", new[] { Node1 + ":2" })));
        var updated = await TextAsync(mcp, "update_cluster_ha", On(_Test, ("name", "mcp-infra"), ("nodes", new[] { Node1 + ":5" }), ("comment", "mcp")));
        var badNode = await mcp.CallToolAsync("create_cluster_ha", On(_Test, ("name", "mcp-bad"), ("nodes", new[] { "pve:x" })));
        var job = await TextAsync(mcp, "create_cluster_backup_job", On(_Test, ("id", "mcp-infra"), ("schedule", "sun 01:00"), ("storage", storage),
            ("selection", "vmIds"), ("vmIds", new[] { 101 })));
        var changed = await TextAsync(mcp, "change_cluster_backup_jobs", On(_Test, ("change", "disable"), ("jobIds", new[] { "mcp-infra" })));
        var options = await TextAsync(mcp, "save_cluster_options", On(_Test, ("group", "Migration"), ("values", "{\"migrationType\":\"insecure\"}")));
        var unknown = await mcp.CallToolAsync("save_cluster_options", On(_Test, ("group", "Migration"), ("values", "{\"nope\":1}")));
        var asked = await TextAsync(mcp, "create_cluster_ha", On(_Production, ("name", "mcp-prod"), ("nodes", new[] { Node1 })));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("save_cluster_options", On(_Test, ("group", "Migration"), ("values", "{\"migrationType\":\"secure\"}")));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(created, Does.Contain("mcp-infra").And.Contain("fait"));
            Assert.That(updated, Does.Contain("fait"));
            Assert.That(badNode.IsError, Is.True);
            Assert.That(Text(badNode), Does.Contain("pve:x"));
            Assert.That(audit.Count(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.HaRule), Is.GreaterThanOrEqualTo(2), "créée puis modifiée");
            Assert.That(job, Does.Contain("mcp-infra"));
            Assert.That(changed, Does.Contain("fait"));
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.BackupJob), Is.True);
            Assert.That(options, Does.Contain("migration.type : insecure").IgnoreCase.Or.Contain("insecure"));
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.ClusterOptions), Is.True);
            Assert.That(unknown.IsError, Is.True);
            Assert.That(Text(unknown), Does.Contain("nope"));
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "ha-rule", VmNames: "mcp-prod" }, Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP save_cluster_options"), Is.True);
        });
    }

    [Test]
    public async Task ClusterConfigDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await using var mcp = await ConnectAsync(_Token);
        await TextAsync(mcp, "create_cluster_ha", On(_Test, ("name", "mcp-del"), ("nodes", new[] { Node1 })));
        var before = await RequestCountAsync();
        var auditBefore = (await AuditAsync()).Count(a => a.Action == AuditActions.HaRule);

        var wrong = await mcp.CallToolAsync("delete_cluster_ha", On(_Production, ("name", "mcp-del"), ("confirmName", "autre")));
        var missing = await mcp.CallToolAsync("delete_cluster_backup_job", On(_Production, ("id", "mcp-del")));
        var wrongJob = await mcp.CallToolAsync("delete_cluster_backup_job", On(_Test, ("id", "mcp-del"), ("confirmName", "x")));
        var after = await RequestCountAsync();
        var auditAfter = (await AuditAsync()).Count(a => a.Action == AuditActions.HaRule);
        var deleted = await TextAsync(mcp, "delete_cluster_ha", On(_Test, ("name", "mcp-del"), ("confirmName", "MCP-DEL")));

        Assert.Multiple(() =>
        {
            Assert.That(wrong.IsError, Is.True);
            Assert.That(Text(wrong), Does.Contain("Non confirmé"));
            Assert.That(missing.IsError, Is.True, "confirmName exigé");
            Assert.That(wrongJob.IsError, Is.True);
            Assert.That(after, Is.EqualTo(before), "aucune demande d'armement pour un geste non confirmé");
            Assert.That(auditAfter, Is.EqualTo(auditBefore), "aucun appel au service");
            Assert.That(deleted, Does.Contain("fait"), "nom recopié (casse libre) : supprimée");
        });
    }

    [Test]
    public async Task IsosWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        Dictionary<string, object?> Download(DatacenterDto dc, string file) =>
            On(dc, ("url", "https://cdimage.example.org/" + file), ("fileName", file), ("node", Node1));

        var done = await mcp.CallToolAsync("download_iso", Download(_Test, "mcp-infra.iso"));
        var asked = await TextAsync(mcp, "download_iso", Download(_Production, "mcp-prod.iso"));
        var request = await PendingAsync(_Production.Id);
        var eject = await TextAsync(mcp, "eject_iso", On(_Production));
        var ejectRequest = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("download_iso", Download(_Test, "lecteur.iso"));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(Text(done), Does.Not.StartWith("Rien n'est fait").And.Not.Contain("Droit manquant"), "datacenter de test : le service est appelé");
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action is AuditActions.IsoUpload or AuditActions.CloudImageDownload), Is.True,
                "téléchargement audité");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "iso-download", VmNames: "mcp-prod.iso" }, Is.True);
            Assert.That(eject, Does.StartWith("Rien n'est fait"));
            Assert.That(ejectRequest is { Gestures: "iso-eject", VmNames: "*" }, Is.True, "toutes les ISO : « * »");
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP download_iso"), Is.True);
        });
    }

    [Test]
    public async Task IsosDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await using var mcp = await ConnectAsync(_Token);
        var before = await RequestCountAsync();

        var wrong = await mcp.CallToolAsync("delete_iso", On(_Production, ("volId", "local:iso/mcp.iso"), ("confirmName", "autre.iso")));
        var missing = await mcp.CallToolAsync("delete_iso", On(_Production, ("volId", "local:iso/mcp.iso")));
        var asked = await TextAsync(mcp, "delete_iso", On(_Production, ("volId", "local:iso/mcp.iso"), ("confirmName", "mcp.iso")));

        Assert.Multiple(async () =>
        {
            Assert.That(wrong.IsError, Is.True);
            Assert.That(Text(wrong), Does.Contain("Non confirmé"));
            Assert.That(missing.IsError, Is.True);
            Assert.That(asked, Does.StartWith("Rien n'est fait"), "nom du fichier recopié : la demande d'armement");
            Assert.That(await RequestCountAsync(), Is.EqualTo(before + 1), "une seule demande, celle du geste confirmé");
        });
    }

    [Test]
    public async Task PoolsWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var created = await TextAsync(mcp, "create_pool", On(_Test, ("id", "mcp-infra"), ("comment", "pool MCP")));
        var updated = await TextAsync(mcp, "update_pool", On(_Test, ("id", "mcp-infra"), ("comment", "pool MCP bis")));
        var asked = await TextAsync(mcp, "create_pool", On(_Production, ("id", "mcp-prod")));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("create_pool", On(_Test, ("id", "lecteur")));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(created, Does.Contain("mcp-infra").And.Contain("fait"));
            Assert.That(updated, Does.Contain("pool MCP bis"));
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.PoolCreate), Is.True);
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.PoolUpdate), Is.True);
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "pool", VmNames: "mcp-prod" }, Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP create_pool"), Is.True);
        });
    }

    [Test]
    public async Task PoolsDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await using var mcp = await ConnectAsync(_Token);
        await TextAsync(mcp, "create_pool", On(_Test, ("id", "mcp-vide")));
        var before = await RequestCountAsync();

        var wrong = await mcp.CallToolAsync("delete_pool", On(_Test, ("id", "mcp-vide"), ("confirmName", "autre")));
        var missing = await mcp.CallToolAsync("delete_pool", On(_Test, ("id", "mcp-vide")));
        var stillThere = await TextAsync(mcp, "list_pools", On(_Test));
        var deleted = await TextAsync(mcp, "delete_pool", On(_Test, ("id", "mcp-vide"), ("confirmName", "mcp-vide")));

        var audit = await AuditAsync();
        Assert.Multiple(async () =>
        {
            Assert.That(wrong.IsError, Is.True);
            Assert.That(Text(wrong), Does.Contain("Non confirmé"));
            Assert.That(missing.IsError, Is.True);
            Assert.That(stillThere, Does.Contain("mcp-vide"), "rien n'est supprimé sans le nom recopié");
            Assert.That(await RequestCountAsync(), Is.EqualTo(before));
            Assert.That(deleted, Does.Contain("fait"));
            Assert.That(audit.Count(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.PoolDelete), Is.EqualTo(1));
        });
    }

    private static Dictionary<string, object?> On(DatacenterDto datacenter, params (string Key, object? Value)[] more)
    {
        var arguments = new Dictionary<string, object?> { ["datacenter"] = datacenter.Id };
        foreach (var (key, value) in more)
            arguments[key] = value;
        return arguments;
    }

    private async Task<int> RequestCountAsync()
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        return await db.TokenArmingRequests.CountAsync();
    }

    /// <summary>Self-signed certificate valid for 90 days and its key, in PEM, like a certificate imported on screen.</summary>
    private static (string Pem, string Key) SelfSigned()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest($"CN={Node1}.example", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(90));
        return (certificate.ExportCertificatePem(), rsa.ExportPkcs8PrivateKeyPem());
    }
}
