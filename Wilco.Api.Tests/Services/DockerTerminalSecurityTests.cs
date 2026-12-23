using System.Text;
using Wilco.Api.Hubs;
using Wilco.Connecteur.Ssh;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Security of the Docker terminal: it goes through an SSH channel in command mode with a pseudo-terminal (SshPtyExec), never through an
///     interactive shell of the host (ShellStream) where a Ctrl+C left control of the host (docker group ≈ root) without arming.
/// </summary>
[TestFixture]
public sealed class DockerTerminalSecurityTests
{
    [Test]
    public void SshPtyExec_ShouldFindTheSshNetMembersItDrives() =>
        Assert.That(SshPtyExec.BindingError, Is.Null, "une mise à jour de SSH.NET a changé le canal de session : revoir SshPtyExec");

    [Test]
    public void Fit_WhenTheReasonIsLongOrHasMultiByteCharacters_ShouldKeepAllThatFitsIn123Bytes()
    {
        var ascii = new string('a', 100);
        var wide = string.Concat(Enumerable.Repeat("\u202f…", 30));

        Assert.Multiple(() =>
        {
            Assert.That(DockerRelay.Fit(ascii), Is.EqualTo(ascii), "100 octets : gardé entier");
            Assert.That(Encoding.UTF8.GetByteCount(DockerRelay.Fit(wide)!), Is.LessThanOrEqualTo(123), "caractères de 3 octets");
            Assert.That(DockerRelay.Fit(null), Is.Null);
        });
    }

    [Test]
    public void DockerShell_ShouldNeverOpenAnInteractiveShellOnTheHost()
    {
        var source = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Api", "Services", "DockerShell.cs"));

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Not.Contain("CreateShellStream").And.Not.Contain("CreateShell("), "pas de shell interactif de l'hôte");
            Assert.That(source, Does.Contain("SshPtyExec.StartAsync"), "terminal lancé en mode commande");
        });
    }
}
