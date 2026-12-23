using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Connect automatically (guest agent)": the manual command reused as is, refusals before and after the launch.</summary>
[TestFixture]
public sealed class DockerAgentRulesTests
{
    private const string Key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOv5 wilco-docker";
    private const string Tag = "0123456789ab";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Command_ShouldCheckDockerAccountAndSudoBeforeWriting", Command_ShouldCheckDockerAccountAndSudoBeforeWriting),
            ("Command_WhenTheAccountIsInvalidOrTheKeyMissing_ShouldBeNull", Command_WhenTheAccountIsInvalidOrTheKeyMissing_ShouldBeNull),
            ("Before_WhenNotARunningLinuxVmWithAnAnsweringAgent_ShouldRefuse", Before_WhenNotARunningLinuxVmWithAnAnsweringAgent_ShouldRefuse),
            ("After_ShouldMapTheCheckCodes", After_ShouldMapTheCheckCodes),
            ("Reason_ShouldNameTheVmAndTheAccount", Reason_ShouldNameTheVmAndTheAccount));
    }

    private static void Command_ShouldCheckDockerAccountAndSudoBeforeWriting()
    {
        var command = DockerAgentRules.Command(DockerAccessStep.ReadWrite, " wilco ", Key, Tag)!;
        var write = command.IndexOf("sudo -H", StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(command, Does.StartWith("# 1. ").And.Contain("\ncommand -v docker >/dev/null 2>&1 || exit 41\ncommand -v sudo >/dev/null 2>&1 || exit 43\n"));
            Assert.That(command.IndexOf("id -u wilco >/dev/null 2>&1 || {\n  getent group wilco >/dev/null 2>&1 || groupadd wilco >/dev/null 2>&1\n  useradd -m -g wilco -s /bin/sh -p '*' wilco >/dev/null 2>&1\n} || exit 42", StringComparison.Ordinal),
                Is.InRange(0, write), "compte créé s'il manque, mot de passe « * » (pas « ! » : sshd sans PAM refuse la clé d'un compte verrouillé)");
            Assert.That(command, Does.EndWith("usermod -aG docker wilco"));
        });
    }

    private static void Command_WhenTheAccountIsInvalidOrTheKeyMissing_ShouldBeNull()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DockerAgentRules.Command(DockerAccessStep.ReadWrite, "root; rm -rf /", Key, Tag), Is.Null);
            Assert.That(DockerAgentRules.Command(DockerAccessStep.ReadWrite, "", Key, Tag), Is.Null);
            Assert.That(DockerAgentRules.Command(DockerAccessStep.ReadWrite, "wilco", " ", Tag), Is.Null);
            Assert.That(DockerAgentRules.Command(DockerAccessStep.Read, "wilco", Key, Tag, null), Is.Null, "lecture seule : dossier des piles exigé");
        });
    }

    private static void Before_WhenNotARunningLinuxVmWithAnAnsweringAgent_ShouldRefuse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DockerAgentRules.Before(GuestType.Qemu, false, true, true, false), Is.EqualTo(DockerAgentRefusal.None));
            Assert.That(DockerAgentRules.Before(GuestType.Lxc, false, true, true, false), Is.EqualTo(DockerAgentRefusal.NotVm));
            Assert.That(DockerAgentRules.Before(GuestType.Qemu, true, false, false, false), Is.EqualTo(DockerAgentRefusal.NotVm));
            Assert.That(DockerAgentRules.Before(GuestType.Qemu, false, false, false, false), Is.EqualTo(DockerAgentRefusal.Stopped));
            Assert.That(DockerAgentRules.Before(GuestType.Qemu, false, true, false, false), Is.EqualTo(DockerAgentRefusal.AgentSilent));
            Assert.That(DockerAgentRules.Before(GuestType.Qemu, false, true, true, true), Is.EqualTo(DockerAgentRefusal.Windows));
        });
    }

    private static void After_ShouldMapTheCheckCodes()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DockerAgentRules.After(0), Is.EqualTo(DockerAgentRefusal.None));
            Assert.That(DockerAgentRules.After(41), Is.EqualTo(DockerAgentRefusal.NoDocker));
            Assert.That(DockerAgentRules.After(42), Is.EqualTo(DockerAgentRefusal.NoAccount));
            Assert.That(DockerAgentRules.After(43), Is.EqualTo(DockerAgentRefusal.NoSudo));
            Assert.That(DockerAgentRules.After(1), Is.EqualTo(DockerAgentRefusal.Failed));
            Assert.That(DockerAgentRules.After(null), Is.EqualTo(DockerAgentRefusal.Failed));
        });
    }

    private static void Reason_ShouldNameTheVmAndTheAccount()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DockerAgentRules.Reason(DockerAgentRefusal.None, "dk1", "wilco"), Is.Null);
            Assert.That(DockerAgentRules.Reason(DockerAgentRefusal.NoAccount, "dk1", " wilco "), Does.Contain("dk1").And.Contain("wilco"));
            Assert.That(DockerAgentRules.Reason(DockerAgentRefusal.AgentSilent, "dk1", ""), Does.Contain("dk1"));
            Assert.That(DockerAgentRules.Reason(DockerAgentRefusal.Failed, "dk1", "wilco", 7), Does.Contain("7"));
        });
    }

    /// <summary>Setup without a level (MCP): that of the host, never "Read and written" by default; read on a host that writes = write removed.</summary>
    [Test]
    public void AgentStep_WhenNoLevelIsAsked_ShouldKeepTheHostLevelAndNeverWriteByDefault()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DockerAgentRules.AgentStep(null, DockerAccessLevel.Read), Is.EqualTo(DockerAccessStep.Read));
            Assert.That(DockerAgentRules.AgentStep(null, DockerAccessLevel.ReadWrite), Is.EqualTo(DockerAccessStep.ReadWrite));
            Assert.That(DockerAgentRules.AgentStep(null, null), Is.Null, "nouvel hôte : niveau à choisir");
            Assert.That(DockerAgentRules.AgentStep(DockerAccessStep.ReadWrite, DockerAccessLevel.Read), Is.EqualTo(DockerAccessStep.ReadWrite), "montée demandée");
            Assert.That(DockerAgentRules.AgentStep(DockerAccessStep.Read, DockerAccessLevel.ReadWrite), Is.EqualTo(DockerAccessStep.RemoveWrite));
        });
    }

    /// <summary>"Save" never raises the level without proof; it lowers it or keeps it.</summary>
    [Test]
    public void SavedLevel_WhenWriteIsAskedOnAReadHostOrOmitted_ShouldNeverRaiseWithoutProof()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DockerAgentRules.SavedLevel(DockerAccessLevel.ReadWrite, DockerAccessLevel.Read), Is.EqualTo((DockerAccessLevel.Read, true)));
            Assert.That(DockerAgentRules.SavedLevel(null, DockerAccessLevel.Read), Is.EqualTo((DockerAccessLevel.Read, false)));
            Assert.That(DockerAgentRules.SavedLevel(null, DockerAccessLevel.ReadWrite), Is.EqualTo((DockerAccessLevel.ReadWrite, false)));
            Assert.That(DockerAgentRules.SavedLevel(DockerAccessLevel.Read, DockerAccessLevel.ReadWrite), Is.EqualTo((DockerAccessLevel.Read, false)), "baisse");
            Assert.That(DockerAgentRules.SavedLevel(null, null), Is.EqualTo((DockerAccessLevel.Read, true)), "nouvel hôte sans niveau (MCP) : prouvé");
            Assert.That(DockerAgentRules.SavedLevel(DockerAccessLevel.Read, null), Is.EqualTo((DockerAccessLevel.Read, false)));
        });
    }
}
