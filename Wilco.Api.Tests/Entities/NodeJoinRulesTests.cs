using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Adding a node: script response, "join" argument, checks beforehand.</summary>
[TestFixture]
public sealed class NodeJoinRulesTests
{
    private const string Fingerprint = "EE:77:EC:26:25:63:65:EC:18:3F:EB:F3:E6:CF:10:EA:A6:28:F4:2D:DC:23:82:AA:DB:EA:03:B5:5F:49:1B:B1";

    private static NodeJoinSurvey Survey(Func<NodeJoinSurvey, NodeJoinSurvey>? change = null)
    {
        var survey = new NodeJoinSurvey
        {
            Name = "pve4", Address = "10.0.100.14", Nodes = [("pve1", true), ("pve2", true), ("pve3", true)], Quorate = true, Links = 1,
            ClusterVersion = "9.2.1", HasKey = true, Facts = new NodeJoinFacts("9.2.0", 0, false, true), Member = "pve1"
        };
        return change is null ? survey : change(survey);
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Checks_ShouldBlockOnEachProblem", Checks_ShouldBlockOnEachProblem),
            ("Script_ShouldReadThePasswordOnStandardInputOnly", Script_ShouldReadThePasswordOnStandardInputOnly),
            ("JoinArgument_ShouldAcceptOnlyIpv4AndAProxmoxFingerprint", JoinArgument_ShouldAcceptOnlyIpv4AndAProxmoxFingerprint),
            ("Checks_WhenTheNameOrAddressIsAlreadyAMember_ShouldStopThereWithoutAskingForTheKey", Checks_WhenTheNameOrAddressIsAlreadyAMember_ShouldStopThereWithoutAskingForTheKey),
            ("Checks_WhenTheAddressBelongsToAnotherDatacenterOrAPbs_ShouldRefuseWithoutAskingForTheKey", Checks_WhenTheAddressBelongsToAnotherDatacenterOrAPbs_ShouldRefuseWithoutAskingForTheKey),
            ("Suggest_WhenNamesOrAddressesUnusable_ShouldGiveNothingForThem", Suggest_WhenNamesOrAddressesUnusable_ShouldGiveNothingForThem),
            ("Checks_WhenTheJoinInfoIsUnreadable_ShouldSaySoInsteadOfBlamingTheKey", Checks_WhenTheJoinInfoIsUnreadable_ShouldSaySoInsteadOfBlamingTheKey),
            ("Validate_ShouldRefuseABadNameOrAddress", Validate_ShouldRefuseABadNameOrAddress),
            ("ParseFacts_ShouldReadTheScriptAnswer", ParseFacts_ShouldReadTheScriptAnswer),
            ("Checks_WhenEverythingIsFine_ShouldAllow", Checks_WhenEverythingIsFine_ShouldAllow),
            ("Suggest_WhenClusterNodesNumbered_ShouldProposeTheNextNameAndAddress", Suggest_WhenClusterNodesNumbered_ShouldProposeTheNextNameAndAddress),
            ("Validate_WhenBothLinksHaveTheSameAddress_ShouldRefuse", Validate_WhenBothLinksHaveTheSameAddress_ShouldRefuse),
            ("Request_ShouldNeverShowThePassword", Request_ShouldNeverShowThePassword),
            ("""Major_ShouldReadTheMajorVersion ("9.2.1", 9)""", () => Major_ShouldReadTheMajorVersion("9.2.1", 9)),
            ("""Major_ShouldReadTheMajorVersion ("8", 8)""", () => Major_ShouldReadTheMajorVersion("8", 8)),
            ("""Major_ShouldReadTheMajorVersion ("", null)""", () => Major_ShouldReadTheMajorVersion("", null)),
            ("Major_ShouldReadTheMajorVersion (null, null)", () => Major_ShouldReadTheMajorVersion(null, null)));

        void Checks_ShouldBlockOnEachProblem()
        {
            string? Blocked(Func<NodeJoinSurvey, NodeJoinSurvey> change) => NodeJoinRules.Blocked(NodeJoinRules.Checks(Survey(change)));

            Assert.Multiple(() =>
            {
                Assert.That(Blocked(s => s with { Name = "PVE2" }), Does.Contain("déjà dans le cluster"), "nom pris, casse ignorée");
                Assert.That(Blocked(s => s with { Nodes = [("pve1", true), ("pve2", false)] }), Does.Contain("pve2"), "nœud hors ligne");
                Assert.That(Blocked(s => s with { Quorate = false }), Does.Contain("Quorum"));
                Assert.That(Blocked(s => s with { Links = 2 }), Does.Contain("2e lien"), "second lien demandé");
                Assert.That(Blocked(s => s with { Links = 2, Link1 = "172.27.1.4" }), Is.Null);
                Assert.That(Blocked(s => s with { Links = 3 }), Does.Contain("à la main"));
                Assert.That(Blocked(s => s with { HasKey = false }), Is.Not.Null);
                Assert.That(Blocked(s => s with { SshError = "injoignable", Facts = null }), Does.Contain("commande d'installation"));
                Assert.That(Blocked(s => s with { Facts = new NodeJoinFacts("8.4.1", 0, false, true) }), Does.Contain("version majeure"));
                Assert.That(Blocked(s => s with { Facts = new NodeJoinFacts("9.2.0", 3, false, true) }), Does.Contain("3 VM"));
                Assert.That(Blocked(s => s with { Facts = new NodeJoinFacts("9.2.0", 0, true, true) }), Does.Contain("déjà dans un cluster"));
                Assert.That(Blocked(s => s with { Facts = new NodeJoinFacts("9.2.0", 0, false, false) }), Does.Contain("ne joint pas pve1"));
                Assert.That(Blocked(s => s with { Member = null }), Does.Contain("illisibles"));
            });
        }

        void Script_ShouldReadThePasswordOnStandardInputOnly()
        {
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(12), "ajout d'un nœud");
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.Join), Is.EqualTo(12));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.Join), Is.True, "armement et audit");
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.JoinFacts), Is.False, "lecture");
                Assert.That(script, Does.Contain("join) join_arg"));
                Assert.That(script, Does.Contain("IFS= read -r password"), "mot de passe sur l'entrée standard");
                Assert.That(script, Does.Contain("printf '%s\\n' \"$password\" | pvecm add \"$member\" --fingerprint \"$fp\" --link0 \"$link0\""),
                    "jamais en argument (visible dans ps)");
                Assert.That(script, Does.Contain("join-facts) ipv4 \"$arg\" || refuse"));
            });
        }

        void JoinArgument_ShouldAcceptOnlyIpv4AndAProxmoxFingerprint()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeJoinRules.JoinArgument("10.0.100.11", Fingerprint.ToLowerInvariant(), "10.0.100.14", null), Is.EqualTo($"10.0.100.11,{Fingerprint},10.0.100.14"),
                    "empreinte en majuscules, comme le script l'attend");
                Assert.That(NodeJoinRules.JoinArgument("10.0.100.11", Fingerprint, "10.0.100.14", "172.27.1.4"), Is.EqualTo($"10.0.100.11,{Fingerprint},10.0.100.14,172.27.1.4"));
                Assert.That(NodeJoinRules.JoinArgument("pve1", Fingerprint, "10.0.100.14", null), Is.Null, "un nom n'est pas une adresse");
                Assert.That(NodeJoinRules.JoinArgument("10.0.100.11", "AB:CD", "10.0.100.14", null), Is.Null);
                Assert.That(NodeJoinRules.JoinArgument("10.0.100.11", Fingerprint, "10.0.100.14;reboot", null), Is.Null);
            });
        }

        void Checks_WhenTheNameOrAddressIsAlreadyAMember_ShouldStopThereWithoutAskingForTheKey()
        {
            var byName = NodeJoinRules.Checks(Survey(s => s with { Name = "pve2", HasKey = false }));
            var byAddress = NodeJoinRules.Checks(Survey(s => s with { Address = "10.0.100.12", Addresses = [("pve2", "10.0.100.12")], HasKey = false }));

            Assert.Multiple(() =>
            {
                Assert.That(byName.Select(c => c.Code), Is.EqualTo(new[] { "name" }), "ni clé SSH ni script demandés");
                Assert.That(NodeJoinRules.Blocked(byName), Does.Contain("déjà dans le cluster"));
                Assert.That(byAddress.Select(c => c.Code), Is.EqualTo(new[] { "name", "address" }), "refus sous « Adresse »");
                Assert.That(NodeJoinRules.Blocked(byAddress), Does.Contain("10.0.100.12").And.Contain("pve2").And.Contain("déjà dans le cluster"));
            });
        }

        void Checks_WhenTheAddressBelongsToAnotherDatacenterOrAPbs_ShouldRefuseWithoutAskingForTheKey()
        {
            var otherNode = NodeJoinRules.Checks(Survey(s => s with { Address = "172.22.0.11", Elsewhere = [("pve-b1 (datacenter B)", "172.22.0.11")] }));
            var pbsLink = NodeJoinRules.Checks(Survey(s => s with { Link1 = "172.23.0.5", Elsewhere = [("PBS sauvegardes", "172.23.0.5")] }));

            Assert.Multiple(() =>
            {
                Assert.That(otherNode.Select(c => c.Code), Is.EqualTo(new[] { "name", "address" }), "refus sous « Adresse »");
                Assert.That(NodeJoinRules.Blocked(otherNode), Does.Contain("172.22.0.11").And.Contain("refusé").And.Not.Contain("pve-b1"), "propriétaire jamais nommé");
                Assert.That(NodeJoinRules.Blocked(pbsLink), Does.Contain("172.23.0.5").And.Not.Contain("PBS sauvegardes"));
                Assert.That(NodeJoinRules.HostOf("https://172.22.0.10:8006"), Is.EqualTo("172.22.0.10"));
            });
        }

        void Suggest_WhenNamesOrAddressesUnusable_ShouldGiveNothingForThem()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeJoinRules.Suggest([]), Is.EqualTo(((string?)null, (string?)null)));
                Assert.That(NodeJoinRules.Suggest([("alpha", null), ("beta", "pas-une-ip")]), Is.EqualTo(((string?)null, (string?)null)));
                Assert.That(NodeJoinRules.Suggest([("pve9", "10.0.0.254")]), Is.EqualTo(("pve10", (string?)null)), "plus d'adresse après .254");
                Assert.That(NodeJoinRules.Suggest([("pve1", "10.0.0.11"), ("pve2", "10.0.0.12"), ("ceph1", "10.9.0.5")]).Address, Is.EqualTo("10.0.0.13"),
                    "le réseau le plus courant");
            });
        }

        void Checks_WhenTheJoinInfoIsUnreadable_ShouldSaySoInsteadOfBlamingTheKey()
        {
            // Without an entry member, the node is not read through the key: no answer, but the key has nothing to do with it.
            var checks = NodeJoinRules.Checks(Survey(s => s with { Member = null, Facts = null }));

            Assert.Multiple(() =>
            {
                Assert.That(NodeJoinRules.Blocked(checks), Does.Contain("illisibles"));
                Assert.That(checks.Where(c => c.Status == MaintenanceCheckStatus.Blocking).Select(c => c.Code), Is.EqualTo(new[] { "network" }),
                    "pas de « clé SSH absente » ni de commande d'installation");
            });
        }

        void Validate_ShouldRefuseABadNameOrAddress()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeJoinRules.Validate(new NodeJoinRequest { Name = "pve4", Address = "10.0.100.14" }), Is.Null);
                Assert.That(NodeJoinRules.Validate(new NodeJoinRequest { Name = "pve 4", Address = "10.0.100.14" }), Does.Contain("Nom"));
                Assert.That(NodeJoinRules.Validate(new NodeJoinRequest { Name = "pve4", Address = "10.0.100.300" }), Does.Contain("Adresse"));
                Assert.That(NodeJoinRules.Validate(new NodeJoinRequest { Name = "pve4", Address = "10.0.100.14", Link1 = "x" }), Does.Contain("Adresse"));
            });
        }

        void ParseFacts_ShouldReadTheScriptAnswer()
        {
            var facts = NodeJoinRules.ParseFacts("pve=9.2.1\nguests=2\ncluster=1\nreach=0\n");

            Assert.Multiple(() =>
            {
                Assert.That(facts, Is.EqualTo(new NodeJoinFacts("9.2.1", 2, true, false)));
                Assert.That(NodeJoinRules.ParseFacts("pve=\nguests=0\ncluster=0\nreach=1"), Is.EqualTo(new NodeJoinFacts(null, 0, false, true)));
                Assert.That(NodeJoinRules.ParseFacts("commande refusée : join-facts"), Is.Null);
            });
        }

        void Checks_WhenEverythingIsFine_ShouldAllow()
        {
            var checks = NodeJoinRules.Checks(Survey());

            Assert.Multiple(() =>
            {
                Assert.That(checks.Select(c => c.Code), Is.EqualTo(new[] { "name", "quorum", "links", "ssh", "version", "empty", "network" }));
                Assert.That(checks.Select(c => c.Status), Is.All.EqualTo(MaintenanceCheckStatus.Ok));
                Assert.That(NodeJoinRules.Blocked(checks), Is.Null);
            });
        }

        void Suggest_WhenClusterNodesNumbered_ShouldProposeTheNextNameAndAddress()
        {
            var suggestion = NodeJoinRules.Suggest([("lyon-pve-01", "172.22.0.11"), ("lyon-pve-03", "172.22.0.13"), ("lyon-pve-02", "172.22.0.12")]);

            Assert.That(suggestion, Is.EqualTo(("lyon-pve-04", "172.22.0.14")));
        }

        void Validate_WhenBothLinksHaveTheSameAddress_ShouldRefuse() =>
            Assert.That(NodeJoinRules.Validate(new NodeJoinRequest { Name = "pve4", Address = "10.0.100.14", Link1 = "10.0.100.14" }), Does.Contain("Second lien"));

        void Request_ShouldNeverShowThePassword() =>
            Assert.That(new NodeJoinRequest { Name = "pve4", Address = "10.0.100.14", Password = "s3cret!" }.ToString(), Does.Not.Contain("s3cret"));

        void Major_ShouldReadTheMajorVersion(string? version, int? expected) =>
            Assert.That(NodeJoinRules.Major(version), Is.EqualTo(expected));
    }
}
