using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Network, SDN and firewall: duplicate management address, empty rule, reserved gateway, labels and message of the profiles.</summary>
[TestFixture]
public sealed class NetworkFirewallQualificationTests
{
    private static readonly IReadOnlyList<NodeInterfaceDto> _Network =
    [
        new() { Name = "eno1", Type = "eth" },
        new() { Name = "eno4", Type = "eth" },
        new() { Name = "vmbr0", Type = "bridge", BridgePorts = ["eno1"], Cidr = "10.9.0.11/24", Gateway = "10.9.0.1" }
    ];

    private static IReadOnlyList<string> Refusals(NodeIfaceEditRequest request)
    {
        var management = NodeNetworkEditRules.Management(_Network, new HashSet<string> { "10.9.0.11" });
        return NodeNetworkEditRules.EditRefusals(request, _Network, management, NodeNetworkEditRules.Chain(_Network, management));
    }

    [Test]
    public void EditRefusals_WhenNewBridgeTakesAnAddressAlreadyOnAnotherInterface_ShouldRefuseAndNameIt()
    {
        var taken = new NodeIfaceEditRequest { Create = true, Kind = NodeIfaceKind.Bridge, Name = "vmbr7", Ports = ["eno4"], Cidr = "10.9.0.11/24" };
        var free = taken with { Cidr = "10.9.0.12/24" };

        Assert.Multiple(() =>
        {
            Assert.That(string.Join(" ", Refusals(taken)), Does.Contain("10.9.0.11").And.Contain("vmbr0"));
            Assert.That(Refusals(free), Is.Empty);
        });
    }

    [Test]
    public void Subnet_WhenGatewayIsNetworkOrBroadcast_ShouldSayItIsNotAllowed()
    {
        var network = SdnValidator.Subnet(new SdnSubnetRequest { Cidr = "10.9.0.0/24", Gateway = "10.9.0.0" });
        var broadcast = SdnValidator.Subnet(new SdnSubnetRequest { Cidr = "10.9.0.0/24", Gateway = "10.9.0.255" });

        Assert.Multiple(() =>
        {
            Assert.That(network, Does.Contain("diffusion"));
            Assert.That(broadcast, Is.EqualTo(network));
            Assert.That(SdnValidator.Subnet(new SdnSubnetRequest { Cidr = "10.9.0.0/24", Gateway = "10.9.0.1" }), Is.Null);
        });
    }

    [Test]
    public void Rule_WhenRequestIsEmpty_ShouldRefuseDirectionAndAction()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FirewallValidator.Rule(new FirewallRuleRequest()), Is.EqualTo(Messages.Validation_FirewallType));
            Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in" }), Is.EqualTo(Messages.Validation_FirewallAction));
            Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT" }), Is.Null);
        });
    }

    [Test]
    public void ReserveError_WhenAddressIsTheSubnetGateway_ShouldRefuse()
    {
        var subnet = new SdnSubnetDto { Id = "z-10.20.0.0-24", Vnet = "vnet-lab", Cidr = "10.20.0.0/24", Gateway = "10.20.0.1" };

        Assert.Multiple(() =>
        {
            Assert.That(SdnIpamRules.ReserveError(new SdnIpRequest { Ip = "10.20.0.1" }, [subnet], []), Does.Contain("passerelle"));
            Assert.That(SdnIpamRules.ReserveError(new SdnIpRequest { Ip = "10.20.0.2" }, [subnet], []), Is.Null);
        });
    }

    [Test]
    public void AnswerError_WhenMessageAlreadyNamesTheVariable_ShouldNotRepeatIt()
    {
        var variable = new FirewallProfileVariableDto { Name = "ports", Label = "Ports", Kind = FirewallProfileVariableKinds.Ports };
        var bad = FirewallProfileValidator.Answer(variable, "99999")!;

        Assert.Multiple(() =>
        {
            Assert.That(FirewallProfileRules.AnswerError(variable, bad), Is.EqualTo(bad));
            Assert.That(FirewallProfileRules.AnswerError(variable with { Label = "Ports web" }, "Refusé."), Is.EqualTo("Ports web : Refusé."));
        });
    }

    [Test]
    public void VariableLabel_WhenBuiltinSeededInEnglishAndInterfaceIsFrench_ShouldShowFrench()
    {
        using var _ = new CultureScope(Languages.FrenchCulture);
        var builtin = FirewallProfileRules.Builtins().First(b => b.BuiltinKey == "ssh-seul");
        var seededInEnglish = builtin with { Variables = [builtin.Variables[0] with { Label = "Administration (SSH) from" }] };
        var edited = builtin with { Variables = [builtin.Variables[0] with { Label = "Mon texte" }] };

        Assert.Multiple(() =>
        {
            Assert.That(FirewallProfileRules.VariableLabel(seededInEnglish, seededInEnglish.Variables[0]), Is.EqualTo(Messages.FwProfile_Var_Admin));
            Assert.That(FirewallProfileRules.VariableLabel(edited, edited.Variables[0]), Is.EqualTo("Mon texte"));
        });
    }
}
