using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>SSH key script, "disk-io" (live non-Ceph storage).</summary>
[TestFixture]
public sealed class NodeSshStorageIoTests
{
    private static string Case()
    {
        var lines = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return string.Join('\n', lines.SkipWhile(l => !l.TrimStart().StartsWith("disk-io)", StringComparison.Ordinal)).TakeWhile((l, i) => i == 0 || !l.TrimStart().StartsWith("*)", StringComparison.Ordinal))).TrimStart();
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Case_ShouldBeAsciiOnlyBoundTheSecondsAndInstallNothing", Case_ShouldBeAsciiOnlyBoundTheSecondsAndInstallNothing),
            ("Command_ShouldArriveInVersion28AndOnlyRead", Command_ShouldArriveInVersion28AndOnlyRead));

        void Case_ShouldBeAsciiOnlyBoundTheSecondsAndInstallNothing()
        {
            var text = Case();
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.StartWith("disk-io) case \"$arg\" in [1-9]|10) ;; *) refuse ;; esac"), "1 à 10 secondes, sinon refusé");
                Assert.That(text.AsSpan().IndexOfAnyExceptInRange((char)0, (char)127), Is.EqualTo(-1), "ASCII pur, commentaires compris");
                Assert.That(text, Does.Contain("zpool iostat -Hpy -l \"$arg\" 1"));
                Assert.That(text, Does.Contain("iostat -dxyN \"$arg\" 1"));
                Assert.That(text, Does.Contain("command -v zpool").And.Contain("command -v iostat"), "un outil absent est dit, jamais installé");
                Assert.That(text, Does.Contain("iostat-absent").And.Contain("zpool-absent"));
                Assert.That(text, Does.Not.Contain("apt").And.Not.Contain("install"), "rien n'est installé sur l'hôte");
                Assert.That(script, Does.Not.Contain("@IOCOMMANDS@"));
                Assert.That(script.IndexOf("disk-io)", StringComparison.Ordinal), Is.LessThan(script.IndexOf("*) echo \"commande refus", StringComparison.Ordinal)), "avant le refus par défaut");
            });
        }

        void Command_ShouldArriveInVersion28AndOnlyRead()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(28), "commande dans le script");
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.DiskIo), Is.EqualTo(28));
                Assert.That(NodeSshRules.Wire(NodeSshCommand.DiskIo, "2"), Is.EqualTo("disk-io 2"));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.DiskIo), Is.False, "lecture : ni armement ni audit");
            });
        }
    }
}
