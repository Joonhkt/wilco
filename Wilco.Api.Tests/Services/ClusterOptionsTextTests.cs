extern alias WilcoWeb;
using ClusterOptionsText = WilcoWeb::Wilco.Pages.Datacenters.ClusterOptionsText;

namespace Wilco.Api.Tests.Services;

/// <summary>Texts of a datacenter's Options tab.</summary>
[TestFixture]
public sealed class ClusterOptionsTextTests
{
    // A single-node datacenter (isolated node) read "valid for the 1 node" with a plural in French.
    [Test]
    public void Scope_WhenTheDatacenterHasOneNode_ShouldSayThisNodeNeverThe1()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClusterOptionsText.Scope(1), Does.EndWith("ce nœud").And.Not.Contain("1"));
            Assert.That(ClusterOptionsText.Scope(3), Does.EndWith("les 3 nœuds"));
        });
    }

    // The text said "1 group out of 7 different from the default", with a plural "different".
    [Test]
    public void Differing_WhenOneGroupDiffers_ShouldAgreeInTheSingular()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClusterOptionsText.Differing(1), Is.EqualTo("1 groupe sur 7 différent du défaut"));
            Assert.That(ClusterOptionsText.Differing(3), Is.EqualTo("3 groupes sur 7 différents du défaut"));
        });
    }
}
