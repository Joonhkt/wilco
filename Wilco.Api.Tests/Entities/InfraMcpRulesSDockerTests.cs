using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Sensitive Docker and datacenter actions through MCP: stack or containers named in the arming request (an approval
///     for "stop a b" covers neither "stop a c" nor "kill a b"), preview of a bulk action that changes as soon as a state changes, datacenter
///     edited keeping what is not given and without ever reading the secret back.
/// </summary>
[TestFixture]
public sealed class InfraMcpRulesSDockerTests
{
    [Test]
    public void DockerAndDatacenterRules_WhenNamedPreviewedOrMerged_ShouldNameExactlyAndKeepTheRest()
    {
        DockerContainerDto Container(string name, string state) => new() { Id = name, Name = name, State = state };
        var running = InfraMcpRules.DockerBulkItems([Container("b", "running"), Container("a", "running")], InfraMcpRules.DockerNames(["b", " a", "a", ""]));
        var stopped = InfraMcpRules.DockerBulkItems([Container("b", "exited"), Container("a", "running")], InfraMcpRules.DockerNames(["a", "b"]));
        var preview = InfraMcpRules.DockerBulkPreview(DockerAction.Stop, "101", InfraMcpRules.DockerBulkItems([Container("a", "running")], ["a", "z"]), "abc", false, 10);
        var current = new DatacenterDto
        {
            Id = "dc", Name = "Paris", ApiUrl = "https://pve1:8006", TokenId = "wilco@pve!app", HasTokenSecret = true, Description = "prod", TlsFingerprint = "AA:BB",
            Protection = DatacenterProtection.Production, FallbackUrls = ["https://pve2:8006"], TlsCaCertificate = "PEM"
        };
        var kept = InfraMcpRules.DatacenterUpdate(current, null, null, null, null, "  ", null, null, null);
        var changed = InfraMcpRules.DatacenterUpdate(current, "Lyon", null, null, null, "s3cret", DatacenterProtection.Test, false, "");

        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.DockerArmingName(DockerTargetKind.Stack, " web "), Is.EqualTo("stack web"));
            Assert.That(InfraMcpRules.DockerArmingName(DockerTargetKind.Container, "web"), Is.Not.EqualTo(InfraMcpRules.DockerArmingName(DockerTargetKind.Stack, "web")));
            Assert.That(InfraMcpRules.DockerBulkArmingName(DockerAction.Stop, ["b", "a"]), Is.EqualTo("stop a b"), "triés : même accord dans tout ordre");
            Assert.That(InfraMcpRules.DockerBulkArmingName(DockerAction.Kill, ["a", "b"]), Is.Not.EqualTo("stop a b"), "l'action fait partie du nom");
            Assert.That(running, Is.EqualTo(new[] { "a=running", "b=running" }), "sans blanc ni doublon, triés");
            Assert.That(McpPreviewRules.Id("t", "dc/101", running, "Stop", true), Is.Not.EqualTo(McpPreviewRules.Id("t", "dc/101", stopped, "Stop", true)),
                "un état changé : un autre aperçu");
            Assert.That(preview, Does.Contain("abc").And.Contain("- a : running").And.Contain("- z : inconnu sur l'hôte"));
            Assert.That(kept with { TokenSecret = null }, Is.EqualTo(new DatacenterUpsertRequest
            {
                Name = "Paris", Description = "prod", ApiUrl = "https://pve1:8006", TokenId = "wilco@pve!app", TlsFingerprint = "AA:BB",
                Protection = DatacenterProtection.Production, FallbackUrls = current.FallbackUrls, TlsCaCertificate = "PEM"
            }));
            Assert.That(kept.TokenSecret, Is.Null, "secret omis ou blanc : celui enregistré gardé par le service");
            Assert.That(changed is { Name: "Lyon", TokenSecret: "s3cret", Protection: DatacenterProtection.Test, VerifyTls: false, TlsFingerprint: null }, Is.True);
        });
    }
}
