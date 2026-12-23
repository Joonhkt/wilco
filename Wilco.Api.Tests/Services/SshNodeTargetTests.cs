using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Connecteur.Ssh;

namespace Wilco.Api.Tests.Services;

/// <summary>What the SSH connector receives of a node command: the connection only, never the key (read from the vault) nor the input in a
/// log.</summary>
public sealed class SshNodeTargetTests
{
    [Test]
    public void Ssh_WhenATargetIsProjected_ShouldKeepTheConnectionOnly()
    {
        var target = new NodeShellTarget(new DatacenterRecord { Id = "dc", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" }, AppUser.System, "pve1", "10.0.0.1", "SHA256:abc",
            Input: "mot de passe");

        var ssh = target.Ssh;

        Assert.That(ssh, Is.EqualTo(new SshNodeTarget("10.0.0.1", "SHA256:abc", "mot de passe")));
    }

    [Test]
    public void ToString_WhenTheTargetHasAnInput_ShouldHideIt()
    {
        var text = new SshNodeTarget("10.0.0.1", null, "mot de passe").ToString();

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Not.Contain("mot de passe"));
            Assert.That(text, Does.Contain("10.0.0.1"));
        });
    }
}
