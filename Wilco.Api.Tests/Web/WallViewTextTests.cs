using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>Walls: what does not fit in a block agrees with the number ("+ 1 autre", never "+ 1 autres"), written only once.</summary>
[TestFixture]
public sealed class WallViewTextTests
{
    [Test]
    public void More_WhenOneItemIsHidden_ShouldAgreeWithTheNumber()
    {
        var source = File.ReadAllText(Path.Combine(DemoCompose.Root, "Wilco.Web", "Shared", "Components", "Walls", "WallView.razor"));

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Not.Contain("\"+ {0} autres\""), "pluriel en dur");
            Assert.That(source, Does.Contain("Words.N(hidden, T(\"autre\"), T(\"autres\"))"));
            Assert.That(global::Entities.Services.Words.N(1, "autre", "autres"), Is.EqualTo("1 autre"));
        });
    }
}
