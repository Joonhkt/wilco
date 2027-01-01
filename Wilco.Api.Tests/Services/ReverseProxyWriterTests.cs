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

        public List<TimeSpan> Timeouts { get; } = [];

        /// <summary>SSH cut on the N-th command only; the root script has done its work, only the answer is lost.</summary>
        public int? CutOnly { get; init; }

        /// <summary>What a read of the site's file answers (null: the file does not exist).</summary>
        public string? Content { get; init; }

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
            Timeouts.Add(timeout);
            if (Commands.Count >= CutFrom || Commands.Count == CutOnly)
                throw new Wilco.Connecteur.Ssh.NodeShellUnreachableException("Connection reset");
            if (command.Verb == ReverseProxyVerb.Read)
                return Task.FromResult(new ReverseProxyRun(Content is null ? ReverseProxyEditRules.MissingExit : 0, Content ?? "", "", "SHA256:k"));
            if (System.Text.RegularExpressions.Regex.IsMatch(command.Text, " put [0-9a-f]{64} [0-9]+$"))
                return Task.FromResult(new ReverseProxyRun(HaproxyExit, "Configuration file is valid\n", HaproxyExit == 0 ? "" : "[ALERT] refused", "SHA256:k"));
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

    private static ReverseProxyWritePlan HaproxyPlan => new(ReverseProxyKind.HaProxy, "s", Config, "old", "old\nbackend wilco_site_s\n", null);

    /// <summary>"haproxy -c" accepted the file, HAProxy did not load it: its alert is the reason, not the "valid" of the check.</summary>
    [TestCase(ReverseProxyEditRules.RestoredExit)]
    [TestCase(ReverseProxyEditRules.RestoreFailedExit)]
    public async Task HaproxyAsync_WhenTheNewFileIsNotLoaded_ShouldSaySoWithItsAlertOnly(int exit)
    {
        var outcome = await Writer(new FakeShell { HaproxyExit = exit }).HaproxyAsync(HaproxyPlan, CancellationToken.None);

        Assert.That(outcome.Reason, Is.EqualTo("HAProxy n'a pas chargé le nouveau fichier : [ALERT] refused"));
    }

    /// <summary>Lock held by another write (11): nothing is changed; script killed midway (no code, or a signal): the file has to be checked.</summary>
    [TestCase(11, true, "une autre écriture est en cours sur le proxy")]
    [TestCase(-1, false, "refused")]
    [TestCase(137, false, "refused")]
    public async Task HaproxyAsync_WhenTheScriptIsLockedOutOrKilled_ShouldSayWhetherToCheckTheFile(int exit, bool rolledBack, string reason)
    {
        var outcome = await Writer(new FakeShell { HaproxyExit = exit }).HaproxyAsync(HaproxyPlan, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That((outcome.Applied, outcome.RolledBack, outcome.RollbackFailed), Is.EqualTo((false, rolledBack, !rolledBack)));
            Assert.That(outcome.Reason, Does.Contain(reason));
        });
    }

    /// <summary>Lock, check, reload and rollback, each waiting for its proof: a write lasts longer than a read, and must not be cut midway.</summary>
    [Test]
    public async Task HaproxyAsync_ShouldLeaveTheScriptTheTimeToProveItsReloads()
    {
        var shell = new FakeShell();
        await Writer(shell).HaproxyAsync(HaproxyPlan, CancellationToken.None);

        Assert.That(shell.Timeouts.Single(), Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(80)));
    }

    [Test]
    public async Task HaproxyAsync_WhenTheHelperRefusesTheFileOrFolder_ShouldThrowBeforeAnyChange()
    {
        var shell = new FakeShell { HaproxyExit = ReverseProxyAgentRules.DirectoryExit };

        await Assert.ThrowsAsync<ReverseProxyCommandException>(() =>
            Writer(shell).HaproxyAsync(new ReverseProxyWritePlan(ReverseProxyKind.HaProxy, "s", Config, "old", "old\nbackend wilco_site_s\n", null), CancellationToken.None));
    }

    /// <summary>Answer of the first write lost: the file is read again. In place: put back; not written: "write impossible"; unreadable: to check.</summary>
    [TestCase("new", null, true)]
    [TestCase("old", null, false)]
    [TestCase("new", 1, false)]
    public async Task TraefikAsync_WhenTheAnswerOfTheFirstWriteIsLost_ShouldReadTheFileAgain(string content, int? cutFrom, bool rolledBack)
    {
        var shell = new FakeShell { CutOnly = 1, CutFrom = cutFrom, Content = content };
        var plan = new ReverseProxyWritePlan(ReverseProxyKind.Traefik, "s", $"{Directory}/wilco-site-s.yml", "old", "new", Directory);

        Task<ReverseProxyWriteOutcome> Write() => Writer(shell).TraefikAsync(plan, _ => throw new InvalidOperationException("jamais interrogé"), TimeSpan.FromSeconds(5),
            TimeProvider.System, CancellationToken.None);

        if (content == "old")
        {
            await Assert.ThrowsAsync<Wilco.Connecteur.Ssh.NodeShellUnreachableException>(Write);
            Assert.That(shell.Commands.Select(c => c.Verb), Is.EqualTo(new[] { ReverseProxyVerb.Write, ReverseProxyVerb.Read }), "rien n'a changé : rien à remettre");
            return;
        }

        var outcome = await Write();
        Assert.Multiple(() =>
        {
            Assert.That((outcome.Applied, outcome.RolledBack, outcome.RollbackFailed), Is.EqualTo((false, rolledBack, !rolledBack)), outcome.ToString());
            Assert.That(outcome.Reason, Does.Contain("Connection reset"));
            if (rolledBack)
                Assert.That(shell.Commands.Select(c => c.Verb), Is.EqualTo(new[] { ReverseProxyVerb.Write, ReverseProxyVerb.Read, ReverseProxyVerb.Write }));
        });
    }

    /// <summary>
    ///     Site removed: done once Traefik no longer serves its router (answer of the removal lost or not); still served after the wait: the file
    ///     is put back, so that the page and the proxy say the same thing.
    /// </summary>
    [TestCase(2, false, true)]
    [TestCase(2, true, true)]
    [TestCase(int.MaxValue, false, false)]
    public async Task TraefikAsync_WhenASiteIsRemoved_ShouldWaitForItsRouterToGo(int looks, bool cut, bool applied)
    {
        var shell = new FakeShell { CutOnly = cut ? 1 : null };
        var plan = new ReverseProxyWritePlan(ReverseProxyKind.Traefik, "s", $"{Directory}/wilco-site-s.yml", "old", null, Directory);
        var seen = 0;

        var outcome = await Writer(shell).TraefikAsync(plan, _ => Task.FromResult(new ReverseProxyRouterState(++seen < looks, null)), TimeSpan.FromSeconds(1.5),
            TimeProvider.System, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That((outcome.Applied, outcome.RolledBack), Is.EqualTo((applied, !applied)), outcome.ToString());
            Assert.That(seen, Is.GreaterThanOrEqualTo(2), "routeur attendu");
            Assert.That(shell.Commands[^1].Verb, Is.EqualTo(applied ? cut ? ReverseProxyVerb.Read : ReverseProxyVerb.Remove : ReverseProxyVerb.Write), "ancien fichier remis");
        });
    }

    /// <summary>Only a list of routers without the site proves its removal; no answer, a page or a cut list does not.</summary>
    [TestCase("[]", true)]
    [TestCase("[{\"name\":\"other@file\",\"status\":\"enabled\"}]", true)]
    [TestCase("[{\"name\":\"wilco-site-s@file\",\"status\":\"disabled\"}]", false)]
    [TestCase("[{\"name\":\"oth", false)]
    [TestCase("<html></html>", false)]
    [TestCase("{\"message\":\"unauthorized\"}", false)]
    [TestCase(null, false)]
    public void TraefikGone_ShouldNeedAReadableListWithoutTheSite(string? routers, bool gone) =>
        Assert.That(ReverseProxyEditRules.TraefikGone(routers, "s"), Is.EqualTo(gone));

    [Test]
    public async Task TraefikAsync_WhenTheRouterCannotBeJudged_ShouldPutTheOldFileBack()
    {
        var shell = new FakeShell();
        var plan = new ReverseProxyWritePlan(ReverseProxyKind.Traefik, "s", $"{Directory}/wilco-site-s.yml", "old", "new", Directory);

        var outcome = await Writer(shell).TraefikAsync(plan, _ => throw new System.Text.Json.JsonException("'<' is an invalid start of a value"), TimeSpan.FromSeconds(5),
            TimeProvider.System, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome is { Applied: false, RolledBack: true }, Is.True, outcome.ToString());
            Assert.That(shell.Commands.Select(c => c.Verb), Is.EqualTo(new[] { ReverseProxyVerb.Write, ReverseProxyVerb.Write }));
        });
    }

    [Test]
    public async Task HaproxyAsync_WhenALineIsNotWilcos_ShouldRefuseItWithoutShowingItsPassword()
    {
        var shell = new FakeShell();

        var outcome = await Writer(shell).HaproxyAsync(new ReverseProxyWritePlan(ReverseProxyKind.HaProxy, "s", Config, "old", "old\n    stats auth admin:motdepasse\n", null),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outcome is { Applied: false, RolledBack: true }, Is.True, outcome.ToString());
            Assert.That(outcome.Reason, Does.Contain("stats auth").And.Not.Contain("motdepasse"));
            Assert.That(shell.Commands, Is.Empty);
        });
    }

    /// <summary>Script of an earlier version (2: order unknown to it) or that refuses the order (13): the message says what to do, not "exit code 2".</summary>
    [TestCase(2)]
    [TestCase(13)]
    public async Task HaproxyAsync_WhenTheScriptDoesNotKnowTheOrder_ShouldSayToConnectAgain(int exit)
    {
        var error = await Assert.ThrowsAsync<ReverseProxyCommandException>(() => Writer(new FakeShell { HaproxyExit = exit }).HaproxyAsync(HaproxyPlan, CancellationToken.None));

        Assert.That(error?.Message, Is.EqualTo("le script de wilco sur le proxy n'est pas à jour : refaites « Connecter », « Lecture et écriture »"));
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
