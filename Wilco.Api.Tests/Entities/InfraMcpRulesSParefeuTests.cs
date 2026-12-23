using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Sensitive firewall actions through MCP: scope and intended rule named in the arming request, omitted
///     values kept (options, access of a firewall or of UniFi), profile read as JSON, "done" answer with the operation number.
/// </summary>
[TestFixture]
[SetCulture("fr-FR")]
[SetUICulture("fr-FR")]
public sealed class InfraMcpRulesSParefeuTests
{
    [Test]
    public void FirewallEdits_WhenValuesAreOmitted_ShouldKeepTheCurrentOnesAndNameScopeAndRule()
    {
        var current = new ClusterFirewallDto
        {
            Datacenter = new DatacenterRef("dc", "DC", DatacenterProtection.Test), Access = new FirewallAccessDto(), Enabled = true, PolicyIn = "DROP", PolicyOut = "ACCEPT",
            Nftables = true, LogLevelIn = "info", PolicyForward = "DROP", OperationNumber = "51-42-0007"
        };
        var rule = new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Proto = "tcp", Dport = "443", Source = "10.0.0.0/8", MoveTo = 2 };
        var unifi = new NetworkUnifiControllerDto { Id = "u", Name = "UniFi", Url = "https://u.example", Site = "default", HasApiKey = true, SkipTlsVerification = true };
        var access = new NetworkFirewallDto { Id = "f", Name = "pf", GatewayIp = "10.0.0.1", Address = "https://pf.example", Username = "ro", Kind = FirewallKind.PfSense };

        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.ClusterFirewallOptionsEdit(current, null, "REJECT", null), Is.EqualTo(new FirewallOptionsRequest { Enabled = true, PolicyIn = "REJECT", PolicyOut = "ACCEPT" }));
            Assert.That(InfraMcpRules.NodeFirewallOptionsEdit(current, false, null, null, "warning"),
                Is.EqualTo(new NodeFirewallOptionsRequest { Enabled = false, Nftables = true, LogLevelIn = "info", LogLevelOut = "warning" }));
            Assert.That(InfraMcpRules.VnetFirewallOptionsEdit(current, null, null, null).PolicyForward, Is.EqualTo("DROP"));
            Assert.That(InfraMcpRules.FirewallScope(), Is.EqualTo("cluster"));
            Assert.That(InfraMcpRules.FirewallScope(group: "web"), Is.EqualTo("groups/web"));
            Assert.That(InfraMcpRules.FirewallObject(InfraMcpRules.FirewallScope("pve1"), "#3", InfraMcpRules.FirewallRuleText(rule, 3)),
                Is.EqualTo("nodes/pve1 #3 IN ACCEPT 10.0.0.0/8 → tcp/443 → #2"), "portée, position, règle voulue et déplacement nommés");
            Assert.That(InfraMcpRules.FirewallObject("cluster", "alias", "a,b"), Does.Not.Contain(","), "nom valable pour la demande");
            Assert.That(InfraMcpRules.FirewallSaved("Pare-feu cluster", current), Is.EqualTo("Pare-feu cluster : fait. N° 51-42-0007."));
            Assert.That(InfraMcpRules.NetworkUnifiEdit(unifi, null, null, "bureau", null, null),
                Is.EqualTo(new NetworkUnifiRequest { Name = "UniFi", Url = "https://u.example", Site = "bureau", ApiKey = null, SkipTlsVerification = true }), "clé omise : gardée par le service");
            Assert.That(InfraMcpRules.NetworkFirewallEdit(access, null, null, null, "Ssh", null, null, "", null, null) is { Mode: FirewallAccessMode.Ssh, Username: null, Name: "pf" },
                Is.True, "texte vide : compte retiré, le reste gardé");
            Assert.That(InfraMcpRules.ProfileItems<FirewallProfileRuleDto>("""[{"type":"out","dport":"53"}]""")!.Single(), Is.EqualTo(new FirewallProfileRuleDto { Type = "out", Dport = "53" }));
            Assert.That(InfraMcpRules.ProfileItems<FirewallProfileRuleDto>("{faux"), Is.Null, "JSON illisible");
        });
    }
}
