using System.Diagnostics;
using System.Text.RegularExpressions;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     SSH key script: it installs what it needs itself (sysstat for iostat, traceroute, curl, ping),
///     only once per version, logged; a failure is recorded with its reason, read by "disk-io" ("iostat-failed:"). A single list
///     (<see cref="NodeSshRules.Dependencies" />) generates the script and the description.
/// </summary>
[TestFixture]
public sealed class NodeSshDependenciesTests
{
    private static string Functions()
    {
        var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
        var start = script.IndexOf("any_tool() {", StringComparison.Ordinal);
        return script[start..script.IndexOf("\ncase \"$cmd\" in\n", start, StringComparison.Ordinal)];
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Functions_WhenSystemdIsThere_ShouldInstallInADetachedUnitWithoutManDbAndNeverLeaveDpkgHalfConfigured", Functions_WhenSystemdIsThere_ShouldInstallInADetachedUnitWithoutManDbAndNeverLeaveDpkgHalfConfigured),
            ("Check_ShouldInstallDependenciesBeforeAnsweringAndSelfUpdateShouldRearmThem", Check_ShouldInstallDependenciesBeforeAnsweringAndSelfUpdateShouldRearmThem),
            ("Functions_ShouldInstallOnceWithoutRecommendsJournalThemAndNoteTheFailure", Functions_ShouldInstallOnceWithoutRecommendsJournalThemAndNoteTheFailure),
            ("ParseDependencies_ShouldReadWhatWasInstalledWhatIsRunningAndWhyItFailed", ParseDependencies_ShouldReadWhatWasInstalledWhatIsRunningAndWhyItFailed),
            ("Checks_ShouldBeTheDependencyListAndOnlyForThePackagesPlacedWithTheScript", Checks_ShouldBeTheDependencyListAndOnlyForThePackagesPlacedWithTheScript),
            ("Facts_ShouldSayWhetherToolsAreBeingInstalledOrWhyTheyFailed", Facts_ShouldSayWhetherToolsAreBeingInstalledOrWhyTheyFailed),
            ("Parse_WhenIostatFailedToInstall_ShouldGiveItsReasonInsteadOfAMissingTool", Parse_WhenIostatFailedToInstall_ShouldGiveItsReasonInsteadOfAMissingTool),
            ("DiskIo_ShouldSayWhyIostatIsMissingWhenTheInstallationFailed", DiskIo_ShouldSayWhyIostatIsMissingWhenTheInstallationFailed),
            ("ScriptVersion_ShouldBe31AndInstallDependenciesFromThatVersion", ScriptVersion_ShouldBe31AndInstallDependenciesFromThatVersion));

        void Functions_WhenSystemdIsThere_ShouldInstallInADetachedUnitWithoutManDbAndNeverLeaveDpkgHalfConfigured()
        {
            var text = Functions();
            var install = text[text.IndexOf("deps_install() {", StringComparison.Ordinal)..];
            install = install[..install.IndexOf("deps_run() {", StringComparison.Ordinal)];

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(34));
                Assert.That(text, Does.Contain("systemd-run --unit=\"$deps_unit\" --collect").And.Contain("deps_unit=wilco-deps.service"), "unité détachée");
                Assert.That(text, Does.Not.Contain("--wait"), "la main est rendue tout de suite");
                Assert.That(text, Does.Contain("echo \"deps=started$missing\"").And.Contain("echo \"deps=running$missing\""), "lancée, ou déjà en cours");
                Assert.That(text, Does.Contain("--property=RuntimeMaxSec=390"), "durée bornée par l'unité");
                Assert.That(text, Does.Contain("--setenv=WILCO_MAINT_DEPS_UNIT=1").And.Contain("[ -z \"${WILCO_MAINT_DEPS_UNIT:-}\" ] || return 1"), "dans l'unité : installée sur place");
                Assert.That(text, Does.Contain("[ ! -d /run/systemd/system ]"), "sans systemd : comme avant");
                Assert.That(text, Does.Contain("mandb_flag=/var/lib/man-db/auto-update").And.Contain("mv -f \"$mandb_flag\" \"$mandb_flag.wilco\""), "index des manuels suspendu");
                Assert.That(install, Does.Contain("trap 'mandb_back' EXIT").And.Contain("trap 'mandb_back; exit 143' TERM"), "remis quoi qu'il arrive");
                Assert.That(install, Does.Contain("timeout --kill-after=10 240 apt-get"), "délai de l'étape, groupe tué");
                Assert.That(install, Does.Contain("timeout --kill-after=5 30 dpkg --configure -a"), "aucun paquet à moitié configuré");
                Assert.That(install.IndexOf("dpkg --configure -a", StringComparison.Ordinal), Is.LessThan(install.LastIndexOf("mandb_back", StringComparison.Ordinal)));
                var run = text[text.IndexOf("deps_run() {", StringComparison.Ordinal)..];
                Assert.That(run.IndexOf("if deps_detach; then return 0; fi", StringComparison.Ordinal), Is.LessThan(run.LastIndexOf(": > \"$conf/deps-$version\"", StringComparison.Ordinal)),
                    "le repère n'est posé qu'à la fin de l'installation");
            });
        }

        void Check_ShouldInstallDependenciesBeforeAnsweringAndSelfUpdateShouldRearmThem()
        {
            var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
            var check = script[script.IndexOf("check) no_arg", StringComparison.Ordinal)..];
            check = check[..check.IndexOf(";;", StringComparison.Ordinal)];
            var update = script[script.IndexOf("self-update) no_arg", StringComparison.Ordinal)..];
            update = update[..update.IndexOf(";;", StringComparison.Ordinal)];

            Assert.Multiple(() =>
            {
                Assert.That(check, Does.Contain("deps_run || true"), "un échec d'installation n'arrête pas « check »");
                Assert.That(check, Does.Contain("[ -z \"${WILCO_MAINT_DEPS:-}${WILCO_MAINT_DEPS_UNIT:-}\" ] || deps_run"),
                    "un « check » reçu par la clé (ni armé ni audité) n'installe rien");
                Assert.That(update, Does.Contain("WILCO_MAINT_DEPS=1 SSH_ORIGINAL_COMMAND=check"), "« self-update » (armé) installe");
                Assert.That(check.IndexOf("deps_run", StringComparison.Ordinal), Is.LessThan(check.IndexOf("echo \"wilco-maint $version $node\"", StringComparison.Ordinal)));
                Assert.That(update, Does.Contain("rm -f \"$conf\"/deps-[0-9]*"), "mettre le script à jour efface le repère : nouvel essai");
                Assert.That(update.IndexOf("rm -f \"$conf\"/deps-", StringComparison.Ordinal), Is.LessThan(update.IndexOf("SSH_ORIGINAL_COMMAND=check", StringComparison.Ordinal)));
                Assert.That(NodeSshRules.InstallCommand("ecdsa-sha2-nistp256 AAAAAA wilco-maintenance"), Does.Contain("WILCO_MAINT_DEPS=1 SSH_ORIGINAL_COMMAND=check"), "la pose se termine par « check » : les paquets suivent");
            });
        }

        void Functions_ShouldInstallOnceWithoutRecommendsJournalThemAndNoteTheFailure()
        {
            var text = Functions();

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain("install -y -q --no-install-recommends $missing"), "apt-get install -y --no-install-recommends");
                Assert.That(text, Does.Contain("apt-get -o DPkg::Lock::Timeout=30 install"), "verrou apt attendu, pas de blocage");
                Assert.That(text, Does.Contain("[ ! -e \"$conf/deps-$version\" ] || return 0"), "une seule fois par version : le repère coupe court");
                Assert.That(text, Does.Contain("[ -z \"${WILCO_MAINT_NO_DEPS:-}\" ] || return 0"), "les tests qui jouent le script n'installent rien sur la machine de développement");
                Assert.That(text, Does.Contain(": > \"$conf/deps-$version\""), "repère posé, réussite ou échec : pas de nouvel essai à chaque appel");
                Assert.That(text, Does.Contain("deps.log").And.Contain("logger -t wilco-maint"), "journalisé : fichier et syslog");
                Assert.That(text, Does.Contain("> \"$conf/deps-failed\"").And.Contain("echo \"deps-failed="), "la raison de l'échec est gardée et dite");
                Assert.That(text, Does.Contain("grep '^E:'"), "la raison est la dernière ligne « E: » d'apt");
                Assert.That(text.AsSpan().IndexOfAnyExceptInRange((char)0, (char)127), Is.EqualTo(-1), "ASCII pur, commentaires compris");
                Assert.That(text, Does.Not.Contain("@DEP"), "gabarits remplacés");
                Assert.That(text, Does.Not.Contain("apt-get update -q\n").And.Not.Contain("full-upgrade"), "jamais de mise à jour des paquets du nœud");
            });
        }

        void ParseDependencies_ShouldReadWhatWasInstalledWhatIsRunningAndWhyItFailed()
        {
            const string? none = null;
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ParseDependencies("deps=installed sysstat traceroute\nwilco-maint 31 pve1\n"), Is.EqualTo(("sysstat traceroute", none, none)));
                Assert.That(NodeSshRules.ParseDependencies("deps-failed=sysstat: E: Unable to locate package sysstat\r\nwilco-maint 31 pve1"),
                    Is.EqualTo((none, none, "sysstat: E: Unable to locate package sysstat")));
                Assert.That(NodeSshRules.ParseDependencies("deps=started sysstat\nwilco-maint 34 pve1\n"), Is.EqualTo((none, "sysstat", none)), "lancée en arrière-plan");
                Assert.That(NodeSshRules.ParseDependencies("deps=running sysstat traceroute\r\n"), Is.EqualTo((none, "sysstat traceroute", none)), "déjà en cours");
                Assert.That(NodeSshRules.ParseDependencies("version=34\ndeps=running\n"), Is.EqualTo((none, "", none)), "« facts » : en cours, sans la liste");
                Assert.That(NodeSshRules.ParseDependencies("deps=runningx\ndeps=startedsysstat"), Is.EqualTo((none, none, none)));
                Assert.That(NodeSshRules.ParseDependencies("wilco-maint 31 pve1"), Is.EqualTo((none, none, none)));
                Assert.That(NodeSshRules.ParseDependencies(null), Is.EqualTo((none, none, none)));
                Assert.That(NodeSshRules.ParseDependencies("deps-failed=\n"), Is.EqualTo((none, none, none)));
            });
        }

        void Checks_ShouldBeTheDependencyListAndOnlyForThePackagesPlacedWithTheScript()
        {
            var text = Functions();
            var withScript = NodeSshRules.Dependencies.Where(d => d.Install == NodeSshInstall.WithScript).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain("any_tool iostat || missing=\"$missing sysstat\""), "sysstat apporte iostat");
                Assert.That(text, Does.Contain("any_tool traceroute mtr tracepath || missing=\"$missing traceroute\""), "un seul des trois suffit");
                Assert.That(text, Does.Contain("any_tool curl wget || missing=\"$missing curl\""));
                Assert.That(text, Does.Contain("any_tool ping || missing=\"$missing iputils-ping\""));
                Assert.That(withScript.Select(d => d.Package), Is.EqualTo(new[] { "sysstat", "traceroute", "curl", "iputils-ping" }));
                Assert.That(text, Does.Not.Contain("any_tool iperf3").And.Not.Contain("prometheus-node-exporter"), "iperf3 et l'exporteur sont posés par leur commande, à la demande");
                Assert.That(NodeSshRules.Dependencies.SelectMany(d => d.UsedBy), Does.Contain(NodeSshCommand.DiskIo), "sysstat sert à disk-io");
                Assert.That(Regex.Matches(text, "(?m)^  any_tool (?<tools>.*) \\|\\| missing=\"\\$missing (?<package>.*)\"$").Select(m => m.Groups["package"].Value),
                    Is.EqualTo(withScript.Select(d => d.Package)), "la liste montrée par wilco est celle du script");
            });
        }

        void Facts_ShouldSayWhetherToolsAreBeingInstalledOrWhyTheyFailed()
        {
            var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
            var facts = script[script.IndexOf("facts) no_arg", StringComparison.Ordinal)..];
            facts = facts[..facts.IndexOf(";;", StringComparison.Ordinal)];
            var state = Functions()[Functions().IndexOf("deps_state() {", StringComparison.Ordinal)..];
            state = state[..state.IndexOf("mandb_back()", StringComparison.Ordinal)];

            Assert.Multiple(() =>
            {
                Assert.That(facts, Does.Contain("deps_state"));
                Assert.That(state, Does.Contain("systemctl is-active --quiet \"$deps_unit\"; then echo \"deps=running\""));
                Assert.That(state, Does.Contain("echo \"deps-failed=$(head -n 1 \"$conf/deps-failed\""));
            });
        }

        void Parse_WhenIostatFailedToInstall_ShouldGiveItsReasonInsteadOfAMissingTool()
        {
            var reading = StorageIoParser.Parse("iostat-absent\niostat-failed: sysstat: E: Unable to locate package sysstat\nzpool-absent\n");
            var plain = StorageIoParser.Parse("iostat-absent\nzpool-absent\n");
            var ok = StorageIoParser.Parse("iostat-failed: ignored when iostat answered\n");

            Assert.Multiple(() =>
            {
                Assert.That(reading.IostatMissing, Is.True);
                Assert.That(reading.IostatError, Is.EqualTo("sysstat: E: Unable to locate package sysstat"));
                Assert.That(plain.IostatMissing && plain.IostatError is null, Is.True, "script d'avant : absent, sans raison");
                Assert.That(ok.IostatError, Is.Null, "la raison ne compte que si iostat manque");
            });
        }

        void DiskIo_ShouldSayWhyIostatIsMissingWhenTheInstallationFailed()
        {
            var script = NodeSshRules.NodeScript();
            var text = script[script.IndexOf("disk-io)", StringComparison.Ordinal)..];
            text = text[..text.IndexOf("*) echo \"commande refus", StringComparison.Ordinal)];

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain("echo \"iostat-absent\""));
                Assert.That(text, Does.Contain("[ -s \"$conf/deps-failed\" ]").And.Contain("iostat-failed: "));
                Assert.That(text, Does.Not.Contain("apt-get"), "disk-io reste en lecture seule");
            });
        }

        void ScriptVersion_ShouldBe31AndInstallDependenciesFromThatVersion()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(NodeSshRules.DependenciesSince));
                Assert.That(NodeSshRules.DependenciesSince, Is.EqualTo(31));
            });
        }
    }

    [Test]
    public void Script_ShouldPassTheShellSyntaxCheck()
    {
        if (!File.Exists("/bin/sh"))
            Assert.Ignore("pas de /bin/sh");
        var info = new ProcessStartInfo("/bin/sh", ["-n", "-s"]) { RedirectStandardInput = true, RedirectStandardError = true, UseShellExecute = false };
        using var process = Process.Start(info)!;
        process.StandardInput.Write(NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal));
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();

        Assert.That(process.ExitCode, Is.Zero, error);
    }
}
