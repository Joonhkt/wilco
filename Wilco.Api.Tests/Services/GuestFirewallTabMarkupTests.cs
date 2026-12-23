namespace Wilco.Api.Tests.Services;

/// <summary>Firewall tab of a VM: what is checked in the page sources.</summary>
[TestFixture]
public sealed class GuestFirewallTabMarkupTests
{
    [Test]
    public void GuestFirewallTab_WhenTheDatacenterFirewallIsOff_ShouldSayTheRulesHaveNoEffect() =>
        Assert.That(Read("Wilco.Web", "Pages", "Vms", "GuestFirewallTab.razor"),
            Does.Contain("fw.Enabled && fw.DatacenterEnabled == false").And.Contain("Sans effet : pare-feu du datacenter désactivé"));

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
