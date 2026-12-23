using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class DockerSshReasonTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SshReason_WhenTheKeyIsRefused_ShouldSayWhereToPutIt", SshReason_WhenTheKeyIsRefused_ShouldSayWhereToPutIt),
            ("SshReason_WhenAnotherError_ShouldKeepIt", SshReason_WhenAnotherError_ShouldKeepIt));

        void SshReason_WhenTheKeyIsRefused_ShouldSayWhereToPutIt() =>
            Assert.That(DockerRules.SshReason("Permission denied (publickey).", "wilco"),
                Is.EqualTo("clé refusée : à poser dans ~/.ssh/authorized_keys du compte wilco (droits 600, dossier .ssh en 700)"));

        void SshReason_WhenAnotherError_ShouldKeepIt() =>
            Assert.That(DockerRules.SshReason("Connection timed out", "wilco"), Is.EqualTo("Connection timed out"));
    }
}
