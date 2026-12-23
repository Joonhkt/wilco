using Entities.Models;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Writing a site on a proxy: Traefik refuses the router → the previous state comes back; HAProxy is only reloaded after a
///     successful "haproxy -c", and a refused reload puts the old file back. Only wilco's files are written.
/// </summary>
[TestFixture]
public sealed class ReverseProxyWriterTests
{
    private const string Directory = "/etc/traefik/dynamic";
    private const string Config = "/etc/haproxy/haproxy.cfg";

    /// <summary>Fake proxy: each command is recorded; a verb can be refused.</summary>
    private sealed class FakeShell(params ReverseProxyVerb[] refused) : IReverseProxyShell
    {
        /// <summary>Exit code of the HAProxy root script (<c>put</c>): 0, 5 (haproxy -c), 6 (reload refused, old one put back), 7.</summary>
        public int HaproxyExit { get; init; }

        public List<ReverseProxyCommand> Commands { get; } = [];

        /// <summary>SSH cut from the N-th command on (1 = the first).</summary>
        public int? CutFrom { get; init; }

        public Task<(int Exit, string Output, string HostKey)> ReadFileAsync(ReverseProxyShellTarget target, string path, TimeSpan timeout, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<int>> OpenPortsAsync(string host, IReadOnlyList<int> ports, TimeSpan timeout, CancellationToken ct) => throw new NotSupportedException();

        public Task<ReverseProxyRun> RunAsync(ReverseProxyShellTarget target, ReverseProxyCommand command, TimeSpan timeout, CancellationToken ct)
        {
            // Like SSH: a command launched after the cancellation (page closed, request cut) is not sent.
            ct.ThrowIfCancellationRequested();
            Commands.Add(command);
            if (Commands.Count >= CutFrom)
                throw new Wilco.Connecteur.Ssh.NodeShellUnreachableException("Connection reset");
            if (System.Text.RegularExpressions.Regex.IsMatch(command.Text, " put [0-9a-f]{64} [0-9]+$"))
                return Task.FromResult(new ReverseProxyRun(HaproxyExit, "", HaproxyExit == 0 ? "" : "[ALERT] refused", "SHA256:k"));
            return Task.FromResult(refused.Contains(command.Verb) ? new ReverseProxyRun(1, "", "[ALERT] refused", "SHA256:k") : new ReverseProxyRun(0, "", "", "SHA256:k"));
        }
    }

    private static ReverseProxyWriter Writer(FakeShell shell) =>
        new(shell, new ReverseProxyShellTarget("Traefik", "10.0.0.1", 22, "wilco-rp", "key", null), TimeSpan.FromSeconds(5), "0123456789ab");

    [Test]
    public async Task TraefikAsync_WhenTheRouterIsInError_ShouldRemoveTheNewFileAndSayRolledBack()
    {
        var shell = new FakeShell();
        var plan = new ReverseProxyWritePlan(ReverseProxyKind.Traefik, "s", $"{Directory}/wilco-site-s.yml", null, "content", Directory);

        var outcome = await Writer(shell).TraefikAsync(plan, _ => Task.FromResult(new ReverseProxyRouterState(true, "field not found")), TimeSpan.FromSeconds(5),
            TimeProvider.System, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome is { Applied: false, RolledBack: true, Reason: "field not found" }, Is.True, outcome.ToString());
            Assert.That(shell.Commands.Select(c => c.Verb), Is.EqualTo(new[] { ReverseProxyVerb.Write, ReverseProxyVerb.Remove }));
            Assert.That(shell.Commands.Select(c => c.Text[c.Text.IndexOf("sudo -n ", StringComparison.Ordinal)..]),
                Is.EqualTo(new[] { "sudo -n /usr/local/lib/wilco/proxy-0123456789ab put s", "sudo -n /usr/local/lib/wilco/proxy-0123456789ab rm s" }),
                "seul le site, par le script root de l'instance");
        });
    }

    [Test]
    public async Task TraefikAsync_WhenTheRequestIsCancelledWhileWaiting_ShouldStillPutTheOldFileBack()
    {
        var shell = new FakeShell();
        using var closed = new CancellationTokenSource();
        var plan = new ReverseProxyWritePlan(ReverseProxyKind.Traefik, "s", $"{Directory}/wilco-site-s.yml", "old", "new", Directory);

        var outcome = await Writer(shell).TraefikAsync(plan, async _ =>
        {
            await closed.CancelAsync();
            return new ReverseProxyRouterState(true, "middleware does not exist");
        }, TimeSpan.FromSeconds(5), TimeProvider.System, closed.Token);

        Assert.Multiple(() =>
        {
            Assert.That(outcome is { Applied: false, RolledBack: true }, Is.True, outcome.ToString());
            Assert.That(shell.Commands.Select(c => c.Verb), Is.EqualTo(new[] { ReverseProxyVerb.Write, ReverseProxyVerb.Write }));
        });
    }

    /// <summary>
    ///     HAProxy: a single command, the instance's root script (haproxy -c, side copy, putting in place, reload and rollback
    ///     are done there by root); its exit code states the outcome: 5 and 6, nothing changed in the end; 7, proxy to be checked; 10, file
    ///     changed since the read (fingerprint checked again under the lock), nothing written.
    /// </summary>
    [TestCase(0, true, false, false)]
    [TestCase(ReverseProxyEditRules.CheckExit, false, true, false)]
    [TestCase(ReverseProxyEditRules.RestoredExit, false, true, false)]
    [TestCase(ReverseProxyEditRules.RestoreFailedExit, false, false, true)]
    [TestCase(ReverseProxyEditRules.ChangedExit, false, true, false)]
    public async Task HaproxyAsync_WhenTheHelperExits_ShouldSendOnePutAndReadItsOutcome(int exit, bool applied, bool rolledBack, bool rollbackFailed)
    {
        var shell = new FakeShell { HaproxyExit = exit };

        var outcome = await Writer(shell).HaproxyAsync(new ReverseProxyWritePlan(ReverseProxyKind.HaProxy, "s", Config, "old", "old\nbackend wilco_site_s\n", null), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That((outcome.Applied, outcome.RolledBack, outcome.RollbackFailed), Is.EqualTo((applied, rolledBack, rollbackFailed)));
            Assert.That(shell.Commands.Select(c => c.Text), Is.EqualTo(new[] { $"printf '%s' 'b2xkCmJhY2tlbmQgd2lsY29fc2l0ZV9zCg==' | base64 -d | sudo -n /usr/local/lib/wilco/proxy-0123456789ab put {TextRules.Sha256Hex("old")} 2" }),
                "empreinte du fichier lu, attente du verrou : la moitié du délai de 5 s");
            if (exit != 0)
                Assert.That(outcome.Reason, Does.Contain("refused"));
        });
    }

    [Test]
    public async Task HaproxyAsync_WhenTheHelperRefusesTheFileOrFolder_ShouldThrowBeforeAnyChange()
    {
        var shell = new FakeShell { HaproxyExit = ReverseProxyAgentRules.DirectoryExit };

        await Assert.ThrowsAsync<ReverseProxyCommandException>(() =>
            Writer(shell).HaproxyAsync(new ReverseProxyWritePlan(ReverseProxyKind.HaProxy, "s", Config, "old", "old\nbackend wilco_site_s\n", null), CancellationToken.None));
    }

    [Test]
    public async Task ReadAsync_OnHaproxy_ShouldReadThroughTheHelperOnly()
    {
        var shell = new FakeShell();

        await new ReverseProxyWriter(shell, new ReverseProxyShellTarget("H", "10.0.0.2", 22, "wilco", "key", null), TimeSpan.FromSeconds(5), "0123456789ab", true)
            .ReadAsync(Config, CancellationToken.None);

        Assert.That(shell.Commands.Single().Text, Is.EqualTo("sudo -n /usr/local/lib/wilco/proxy-0123456789ab read"));
    }

    [Test]
    public async Task WriteAsync_WhenSshDropsOnceTheNewFileIsInPlace_ShouldSayRollbackFailedSoTheFileIsChecked()
    {
        // Traefik: router in error, rollback (2nd command) cut; HAProxy: SSH cut during the root script (unknown outcome).
        var traefik = new ReverseProxyWritePlan(ReverseProxyKind.Traefik, "s", $"{Directory}/wilco-site-s.yml", "old", "new", Directory);
        var cutTraefik = await Writer(new FakeShell { CutFrom = 2 }).TraefikAsync(traefik, _ => Task.FromResult(new ReverseProxyRouterState(true, "bad rule")),
            TimeSpan.FromSeconds(5), TimeProvider.System, CancellationToken.None);
        var cutHaproxy = await Writer(new FakeShell { CutFrom = 1 })
            .HaproxyAsync(new ReverseProxyWritePlan(ReverseProxyKind.HaProxy, "s", Config, "old", "old\nbackend wilco_site_s\n", null), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(cutTraefik is { Applied: false, RolledBack: false, RollbackFailed: true, Reason: "bad rule" }, Is.True, cutTraefik.ToString());
            Assert.That(cutHaproxy is { Applied: false, RolledBack: false, RollbackFailed: true }, Is.True, cutHaproxy.ToString());
        });
    }
}
