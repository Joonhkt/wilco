using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "ZFS ARC too large" then "Reduce the ZFS ARC" from Health, on the fake Proxmox (64 GB of RAM, ARC of 30 GB out of 32 allowed, pool of
///     4 TB, root on ZFS): the window offers 6 GB, a maximum out of bounds is refused by the API, the action sets the chosen maximum and the
///     dot goes away. Script too old to read the ARC: no dot.
/// </summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class NodeZfsArcIntegrationTests
{
    private const string Node = "pve-node-02";

    [Test]
    public async Task Reduce_WhenTheArcTakesTooMuchRam_ShouldProposeTheTargetRefuseOutOfBoundsAndLimitIt()
    {
        await using var factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeFakePveAsync(pve: o => o with { ZfsArcNodes = [Node] });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);
        await client.PostAsync("/api/node-ssh/key", null);
        await client.PostAsync($"/api/node-ssh/test/{dc.Id}/{Node}", null);
        var report = (await client.GetFromJsonAsync<ApiResponse<HealthReportDto>>("/api/health?refresh=true", ApiFactory.Json))!.Data!;
        var point = report.Findings.SingleOrDefault(f => f.Check == HealthCheckIds.NodeZfsArc && f.Subject == Node);
        await client.ArmAsync(dc.Id);
        var url = $"/api/health/fix/{HealthCheckIds.NodeZfsArc}/{Node}?target={dc.Id}";

        var shown = (await client.GetFromJsonAsync<ApiResponse<HealthFixDto>>(url, ApiFactory.Json))!.Data!;
        var refused = await client.PostAsJsonAsync(url, new HealthFixRequest { Shown = "3" }, ApiFactory.Json);
        var done = await client.PostAsJsonAsync(url, new HealthFixRequest { Shown = "8" }, ApiFactory.Json);
        var result = (await done.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!.Data;

        List<HealthFindingDto> left = [];
        for (var i = 0; i < 40; i++)
        {
            var plain = (await client.GetFromJsonAsync<ApiResponse<HealthReportDto>>("/api/health", ApiFactory.Json))!.Data!;
            left = [.. plain.Findings.Where(f => f.Check == HealthCheckIds.NodeZfsArc && f.Subject == Node)];
            if (left.Count == 0)
                break;
            await Task.Delay(500);
        }

        Assert.Multiple(() =>
        {
            Assert.That(point?.Title, Does.Contain(Node).And.Contain("30").And.Contain("47 %").And.Contain("32"), "taille, part de la RAM, maximum permis");
            Assert.That(point?.Severity, Is.EqualTo(HealthSeverity.Warning));
            Assert.That(report.Findings.Where(f => f.Check == HealthCheckIds.NodeZfsArc).Select(f => f.Subject), Is.EqualTo(new[] { Node }), "nœuds sans zfs : rien");
            Assert.That(shown.Blocker, Is.Null);
            Assert.That(shown.Shown, Is.EqualTo("6"), "2 Go + 1 Go par To de pool (4 To) ; 10 % de 64 Go = 6");
            Assert.That(shown.ZfsArc, Is.EqualTo(new HealthFixZfsArcDto(Node, 30L << 30, 32L << 30, 64L << 30, 6, 31, 6, true)));
            Assert.That(refused.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK), "sous le plancher : refusé par l'API");
            Assert.That(done.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(result?.Done, Does.Contain(Node).And.Contain("8"), "maximum posé, gardé au redémarrage");
            Assert.That(result?.Output, Does.Contain("# " + Node + " : zfs-arc-max").And.Contain("arc-max=" + (8L << 30)).And.Contain("initramfs=updated"), "console du geste");
            Assert.That(left, Is.Empty, "le point part : le maximum est sous le seuil");
        });
    }

    /// <summary>
    ///     Prod nodes at commissioning (script 0.25.x, which reads the kernels but not the ARC): no "ZFS ARC" dot, but the dot
    ///     "Old SSH key script" names it; with the script updated, the dot arrives on the next Health reading (without waiting
    ///     for the "boot-facts" cache hour), then the action goes through.
    /// </summary>
    [Test]
    public async Task Alert_WhenTheNodeScriptDoesNotReadTheArcYet_ShouldBeNamedByTheOldScriptPointThenComeRightAfterItsUpdate()
    {
        await using var factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeFakePveAsync(pve: o => o with { ZfsArcNodes = [Node], SshScriptVersion = NodeSshRules.ZfsArcSince - 1 });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);
        await client.PostAsync("/api/node-ssh/key", null);
        await client.PostAsync($"/api/node-ssh/test/{dc.Id}/{Node}", null);
        var before = (await client.GetFromJsonAsync<ApiResponse<HealthReportDto>>("/api/health?refresh=true", ApiFactory.Json))!.Data!;
        await client.ArmAsync(dc.Id);

        var update = await client.PostAsync($"/api/node-ssh/script/{dc.Id}/{Node}", null);
        var after = (await client.GetFromJsonAsync<ApiResponse<HealthReportDto>>("/api/health?refresh=true", ApiFactory.Json))!.Data!;
        var url = $"/api/health/fix/{HealthCheckIds.NodeZfsArc}/{Node}?target={dc.Id}";
        var shown = (await client.GetFromJsonAsync<ApiResponse<HealthFixDto>>(url, ApiFactory.Json))!.Data!;
        var done = await client.PostAsJsonAsync(url, new HealthFixRequest { Shown = shown.Shown }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(before.Findings.Where(f => f.Check == HealthCheckIds.NodeZfsArc), Is.Empty, "script plus ancien : l'ARC n'est pas lu");
            Assert.That(before.Findings.SingleOrDefault(f => f.Check == HealthCheckIds.SshScript)?.Title, Does.Contain(Messages.NodeSshScript_Feature_ZfsArc),
                "le point « Script de la clé SSH ancien » dit ce qui manque : l'alerte ARC ZFS");
            Assert.That(update.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.Findings.Where(f => f.Check == HealthCheckIds.NodeZfsArc).Select(f => f.Subject), Is.EqualTo(new[] { Node }),
                "script mis à jour : lecture gardée de l'ancien script relue tout de suite");
            Assert.That(after.Findings.Where(f => f.Check == HealthCheckIds.SshScript), Is.Empty);
            Assert.That(shown.Blocker, Is.Null);
            Assert.That(shown.ZfsArc?.ProposedGib, Is.EqualTo(6));
            Assert.That(done.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }
}
