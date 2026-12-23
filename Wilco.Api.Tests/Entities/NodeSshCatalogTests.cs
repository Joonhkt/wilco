using System.Globalization;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"What the script does" (Administration › Integrations › SSH key): generated from the script's command list, in French and English.</summary>
[TestFixture]
public sealed class NodeSshCatalogTests
{
    private static readonly CultureInfo _Fr = CultureInfo.GetCultureInfo("fr-FR");
    private static readonly CultureInfo _En = CultureInfo.GetCultureInfo("en");

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_ShouldDescribeEveryCommandOfTheScriptInFrenchAndEnglish", Build_ShouldDescribeEveryCommandOfTheScriptInFrenchAndEnglish),
            ("Build_ShouldListThePackagesTheScriptInstallsFromTheDependencyList", Build_ShouldListThePackagesTheScriptInstallsFromTheDependencyList));

        void Build_ShouldDescribeEveryCommandOfTheScriptInFrenchAndEnglish()
        {
            var all = Enum.GetValues<NodeSshCommand>();
            var fr = NodeSshCatalog.Build(_Fr);
            var en = NodeSshCatalog.Build(_En);

            Assert.Multiple(() =>
            {
                Assert.That(fr.Commands.Select(c => c.Word), Is.EqualTo(all.Select(NodeSshRules.Wire)), "une ligne par commande du script, dans l'ordre de la liste");
                Assert.That(fr.Commands.Select(c => c.Word).Distinct().Count(), Is.EqualTo(all.Length));
                foreach (var command in all)
                {
                    Assert.That(NodeSshCatalog.Text(command, _Fr), Is.Not.Null.And.Not.Empty, $"{command} : texte français manquant (« {NodeSshCatalog.ResourceKey(command)} »)");
                    Assert.That(NodeSshCatalog.Text(command, _En), Is.Not.Null.And.Not.Empty, $"{command} : texte anglais manquant");
                    Assert.That(NodeSshCatalog.Text(command, _En), Is.Not.EqualTo(NodeSshCatalog.Text(command, _Fr)), $"{command} : l'anglais n'est pas traduit");
                }

                Assert.That(fr.Commands.Select(c => c.ReadOnly), Is.EqualTo(all.Select(c => !NodeSshRules.Modifies(c))), "lecture seule ou change le nœud : une seule source (Modifies)");
                Assert.That(fr.Commands.Single(c => c.Word == "disk-io").ReadOnly, Is.True);
                Assert.That(fr.Commands.Single(c => c.Word == "ceph-crash-archive").ReadOnly, Is.False);
                Assert.That(fr.Version, Is.EqualTo(NodeSshRules.ScriptVersion));
                Assert.That(en.Intro, Is.Not.EqualTo(fr.Intro));
            });
        }

        void Build_ShouldListThePackagesTheScriptInstallsFromTheDependencyList()
        {
            var fr = NodeSshCatalog.Build(_Fr);
            var en = NodeSshCatalog.Build(_En);
            var sysstat = fr.Packages.Single(p => p.Package == "sysstat");

            Assert.Multiple(() =>
            {
                Assert.That(fr.Packages.Select(p => p.Package), Is.EqualTo(NodeSshRules.Dependencies.Select(d => d.Package)));
                Assert.That(sysstat.WithScript, Is.True);
                Assert.That(sysstat.Text, Does.Contain("iostat").And.Contain("disk-io").And.Contain("installé avec le script"));
                Assert.That(fr.Packages.Single(p => p.Package == "traceroute").Text, Does.Contain("traceroute ou mtr ou tracepath"), "un seul des trois suffit");
                Assert.That(fr.Packages.Single(p => p.Package == "iperf3").WithScript, Is.False, "posé à la demande");
                Assert.That(en.Packages.Single(p => p.Package == "sysstat").Text, Does.Contain("installed with the script"));
                Assert.That(fr.PackagesIntro, Does.Contain("--no-install-recommends").And.Contain("une seule fois"));
            });
        }
    }
}
