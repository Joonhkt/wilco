using global::Entities.Constants;
using global::Entities.Models;
using global::Entities.Services;
using global::Entities.Validation;
using ModelContextProtocol;
using Wilco.Api.Mcp;

namespace Wilco.Api.Tests.Services;

/// <summary>MCP functions: Health, certificates and ACME, monitors, pool and OS filters, Docker containers by image date.</summary>
[TestFixture]
public sealed class McpNewFunctionsTests
{
    private static string[] Roles(params string[] sets) => [.. sets.SelectMany(s => s.Split(',')).Distinct()];

    private static readonly string[] _All = Roles(UserRoles.ReadInventory, UserRoles.MaintainNodes, UserRoles.ManageCertificates, UserRoles.ManageIntegrations);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Create_WhenHealthFixRequest_ShouldNeedTheNamedPointAlone", Create_WhenHealthFixRequest_ShouldNeedTheNamedPointAlone),
            ("HealthFixName_WhenCertificateFingerprintShown_ShouldNameItWholeAndShowItInDiagnose", HealthFixName_WhenCertificateFingerprintShown_ShouldNameItWholeAndShowItInDiagnose),
            ("DockerContainers_WhenSortedByImageDate_ShouldPutTheNewestImageFirst", DockerContainers_WhenSortedByImageDate_ShouldPutTheNewestImageFirst),
            ("FilterGuests_WhenPoolOrOs_ShouldKeepTheMatchingOnes", FilterGuests_WhenPoolOrOs_ShouldKeepTheMatchingOnes),
            ("BuildProbe_WhenUpdatingAProbe_ShouldKeepItsVmLinkHeadersAndAcceptSsh", BuildProbe_WhenUpdatingAProbe_ShouldKeepItsVmLinkHeadersAndAcceptSsh),
            ("HealthFixName_WhenTargetTooLong_ShouldShortenTargetOnlyAndKeepGestureAndFingerprint", HealthFixName_WhenTargetTooLong_ShouldShortenTargetOnlyAndKeepGestureAndFingerprint),
            ("CanFix_WhenBlockedExistingOrWithoutGesture_ShouldRefuse", CanFix_WhenBlockedExistingOrWithoutGesture_ShouldRefuse),
            ("BuildProbe_WhenVariableOrUnknownType_ShouldRefuseBeforeTheService", BuildProbe_WhenVariableOrUnknownType_ShouldRefuseBeforeTheService),
            ("Health_WhenPointHasACheck_ShouldGiveItsReferenceAndSayIfAGestureExists", Health_WhenPointHasACheck_ShouldGiveItsReferenceAndSayIfAGestureExists),
            ("Gestures_WhenHealthFixOrAcme_ShouldBeMcpOnlyOnDatacenterWithTheirRight", Gestures_WhenHealthFixOrAcme_ShouldBeMcpOnlyOnDatacenterWithTheirRight),
            ("""Visible_WhenWriteToolAndReadOnlyToken_ShouldHideIt ("fix_health_point")""", () => Visible_WhenWriteToolAndReadOnlyToken_ShouldHideIt("fix_health_point")),
            ("""Visible_WhenWriteToolAndReadOnlyToken_ShouldHideIt ("enable_acme")""", () => Visible_WhenWriteToolAndReadOnlyToken_ShouldHideIt("enable_acme")),
            ("""Visible_WhenWriteToolAndReadOnlyToken_ShouldHideIt ("add_guest_network")""", () => Visible_WhenWriteToolAndReadOnlyToken_ShouldHideIt("add_guest_network")),
            ("""Visible_WhenWriteToolAndReadOnlyToken_ShouldHideIt ("create_probe")""", () => Visible_WhenWriteToolAndReadOnlyToken_ShouldHideIt("create_probe")),
            ("""Visible_WhenWriteToolAndReadOnlyToken_ShouldHideIt ("update_probe")""", () => Visible_WhenWriteToolAndReadOnlyToken_ShouldHideIt("update_probe")),
            ("""Visible_WhenWriteToolAndReadOnlyToken_ShouldHideIt ("delete_probe")""", () => Visible_WhenWriteToolAndReadOnlyToken_ShouldHideIt("delete_probe")),
            ("""Visible_WhenRoleOfThePageMissing_ShouldHideItAndNameTheRole ("fix_health_point")""", () => Visible_WhenRoleOfThePageMissing_ShouldHideItAndNameTheRole("fix_health_point")),
            ("""Visible_WhenRoleOfThePageMissing_ShouldHideItAndNameTheRole ("list_certificates")""", () => Visible_WhenRoleOfThePageMissing_ShouldHideItAndNameTheRole("list_certificates")),
            ("""Visible_WhenRoleOfThePageMissing_ShouldHideItAndNameTheRole ("enable_acme")""", () => Visible_WhenRoleOfThePageMissing_ShouldHideItAndNameTheRole("enable_acme")),
            ("""Visible_WhenRoleOfThePageMissing_ShouldHideItAndNameTheRole ("list_probes")""", () => Visible_WhenRoleOfThePageMissing_ShouldHideItAndNameTheRole("list_probes")),
            ("""Visible_WhenRoleOfThePageMissing_ShouldHideItAndNameTheRole ("create_probe")""", () => Visible_WhenRoleOfThePageMissing_ShouldHideItAndNameTheRole("create_probe")),
            ("""Visible_WhenReadToolAndReadToken_ShouldShowIt ("diagnose_health_point")""", () => Visible_WhenReadToolAndReadToken_ShouldShowIt("diagnose_health_point")),
            ("""Visible_WhenReadToolAndReadToken_ShouldShowIt ("list_certificates")""", () => Visible_WhenReadToolAndReadToken_ShouldShowIt("list_certificates")),
            ("""Visible_WhenReadToolAndReadToken_ShouldShowIt ("list_probes")""", () => Visible_WhenReadToolAndReadToken_ShouldShowIt("list_probes")),
            ("""Visible_WhenReadToolAndReadToken_ShouldShowIt ("list_docker_containers")""", () => Visible_WhenReadToolAndReadToken_ShouldShowIt("list_docker_containers")));

        void Create_WhenHealthFixRequest_ShouldNeedTheNamedPointAlone()
        {
            var name = TokenArmingRules.HealthFixName("Paris", "pve1", "Libérer le disque système");
            TokenArmingRequestCreate Request(string n, params string[] gestures) => new() { Gestures = gestures, Names = [n] };
            Assert.Multiple(() =>
            {
                Assert.That(name, Is.EqualTo("Paris : pve1 → Libérer le disque système"));
                Assert.That(TokenArmingValidator.Create(Request(name, TokenArmingRules.HealthFix), 60, true), Is.Null);
                Assert.That(TokenArmingValidator.Create(Request(name, TokenArmingRules.HealthFix), 60), Is.Not.Null, "outil MCP seulement");
                Assert.That(TokenArmingValidator.Create(Request(name, TokenArmingRules.HealthFix, TokenArmingRules.Create), 60, true), Is.Not.Null, "seul");
                Assert.That(TokenArmingValidator.Create(Request("pve1", TokenArmingRules.HealthFix), 60, true), Is.Not.Null, "le geste nommé");
                Assert.That(TokenArmingValidator.Create(Request("pve1", TokenArmingRules.Acme), 60, true), Is.Null, "ACME : le nœud nommé");
                Assert.That(TokenArmingRules.HealthFixName("Paris, Lyon", "a,b", "x"), Does.Not.Contain(","), "virgule : séparateur des noms");
                Assert.That(TokenArmingRules.HealthFixName("P", new string('x', 400), "g"), Has.Length.LessThanOrEqualTo(256));
                Assert.That(TokenArmingRules.CoversTool([TokenArmingRules.HealthFix], [], [name], null, TokenArmingRules.HealthFix, null, name, null), Is.True);
                Assert.That(TokenArmingRules.CoversTool([TokenArmingRules.HealthFix], [], [name], null, TokenArmingRules.HealthFix, null, name + " x", null), Is.False,
                    "un autre geste n'est pas couvert");
            });
        }

        void HealthFixName_WhenCertificateFingerprintShown_ShouldNameItWholeAndShowItInDiagnose()
        {
            const string seen = "AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89";
            var fix = new HealthFixDto
            {
                Check = "ipmi-cert", Cause = "x", Gesture = "Accepter", Shown = seen,
                Comparisons = [new HealthFixComparisonDto("Retenue", "00:11", seen, null, false), new HealthFixComparisonDto("Présentée", seen, "00:11", null, true)]
            };
            var name = TokenArmingRules.HealthFixName("Paris", new string('x', 100), new string('g', 100), InfraMcpRules.HealthFixSeen(fix));
            Assert.Multiple(() =>
            {
                Assert.That(name, Does.EndWith($" [{seen}]").And.Length.LessThanOrEqualTo(256), "empreinte entière dans la demande accordée");
                Assert.That(TokenArmingRules.IsHealthFixName(name), Is.True);
                Assert.That(TokenArmingRules.HealthFixName("Paris", "pve1", "Accepter", seen), Is.Not.EqualTo(TokenArmingRules.HealthFixName("Paris", "pve1", "Accepter", "AB:CD")),
                    "une autre empreinte n'est pas couverte");
                Assert.That(InfraMcpRules.HealthFixSeen(fix with { Comparisons = [], Shown = null }), Is.Null, "sans empreinte ni liste : nom inchangé");
                Assert.That(InfraMcpRules.HealthFix(fix), Does.Contain(seen).And.Contain("00:11"), "diagnose montre les empreintes");
            });
        }

        void DockerContainers_WhenSortedByImageDate_ShouldPutTheNewestImageFirst()
        {
            var read = new DockerHostReadDto
            {
                DatacenterId = "dc1", VmId = 101,
                Containers =
                [
                    new DockerContainerDto { Id = "1", Name = "a", ImageCreatedAt = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero) },
                    new DockerContainerDto { Id = "2", Name = "b" },
                    new DockerContainerDto { Id = "3", Name = "c", ImageCreatedAt = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero) }
                ]
            };
            static string[] Names(string text) => [.. text.Split(Environment.NewLine).Select(l => l.Split(' ')[0])];
            Assert.Multiple(() =>
            {
                Assert.That(Names(InfraMcpRules.DockerContainers(read, InfraMcpRules.SortImageDate, 10)), Is.EqualTo(new[] { "c", "a", "b" }));
                Assert.That(Names(InfraMcpRules.DockerContainers(read, null, 10)), Is.EqualTo(new[] { "a", "b", "c" }));
            });
        }

        void FilterGuests_WhenPoolOrOs_ShouldKeepTheMatchingOnes()
        {
            GuestSummary G(int id, string? pool, string? os, OsSupportState? state) => new()
            {
                DatacenterId = "dc1", DatacenterName = "Paris", VmId = id, Name = $"vm{id}", Status = "running", Node = "pve1", Pool = pool, OsLabel = os,
                OsSupport = state is { } s ? new OsSupportDto(s, null, null) : null
            };
            GuestSummary[] all = [G(101, "client-a", "Debian 12", OsSupportState.Supported), G(102, null, "Debian 10", OsSupportState.Ended), G(103, "client-a", "Windows Server 2025", null)];
            Assert.Multiple(() =>
            {
                Assert.That(InfraMcpRules.FilterGuests(all, null, null, null, null, null, "CLIENT-A").Select(g => g.VmId), Is.EqualTo(new[] { 101, 103 }));
                Assert.That(InfraMcpRules.FilterGuests(all, null, null, null, null, null, null, "debian").Select(g => g.VmId), Is.EqualTo(new[] { 101, 102 }));
                Assert.That(InfraMcpRules.FilterGuests(all, null, null, null, null, null, null, "out-of-support").Select(g => g.VmId), Is.EqualTo(new[] { 102 }));
                Assert.That(InfraMcpRules.FilterGuests(all, null, null, null, null, null, null, "hors-support").Select(g => g.VmId), Is.EqualTo(new[] { 102 }));
                Assert.That(InfraMcpRules.Guest(all[1]), Does.Contain("Debian 10 ("), "OS et fin de support sur la ligne");
            });
        }

        void BuildProbe_WhenUpdatingAProbe_ShouldKeepItsVmLinkHeadersAndAcceptSsh()
        {
            var existing = new ProbeDto
            {
                Id = 7, ClientCode = "C1", Name = "web", Target = "https://x", DatacenterId = "dc1", VmId = 101,
                Options = new ProbeOptions { Headers = ["X-A: b"], Body = "{}", DnsQueryName = "x.example" }
            };
            var kept = InfraMcpGestures.BuildProbe("C1", "web", "http", "https://x", null, 60, 0, null, false, false, null, existing);
            var ssh = InfraMcpGestures.BuildProbe("C1", "bastion", "ssh", "10.0.0.1:22", null, 60, 0, null, false, false, "ops");
            Assert.Multiple(() =>
            {
                Assert.That((kept.DatacenterId, kept.VmId), Is.EqualTo(("dc1", (int?)101)));
                Assert.That(kept.Options.Headers, Is.EqualTo(existing.Options.Headers));
                Assert.That((kept.Options.Body, kept.Options.DnsQueryName), Is.EqualTo(("{}", "x.example")));
                Assert.That(ssh.Options.SshUsername, Is.EqualTo("ops"));
            });
        }

        void HealthFixName_WhenTargetTooLong_ShouldShortenTargetOnlyAndKeepGestureAndFingerprint()
        {
            const string seen = "AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89";
            var target = string.Join(' ', Enumerable.Range(1, 12).Select(i => $"lien corosync pve{i}"));
            var names = Enumerable.Range(1, 3).Select(pad => TokenArmingRules.HealthFixName("Paris", new string('x', pad) + " " + target, "Libérer le disque système", seen)).ToList();
            Assert.Multiple(() =>
            {
                foreach (var name in names)
                {
                    Assert.That(name, Has.Length.LessThanOrEqualTo(256).And.StartWith("Paris : x"), name);
                    Assert.That(name, Does.EndWith($"… → Libérer le disque système [{seen}]"), "flèche, geste et empreinte entiers");
                    Assert.That(name, Does.Not.Contain(" … →"), "jamais d'espace avant la marque");
                    Assert.That(TokenArmingRules.IsHealthFixName(name), Is.True);
                }
            });
        }

        void CanFix_WhenBlockedExistingOrWithoutGesture_ShouldRefuse()
        {
            var ready = new HealthFixDto { Check = "c", Cause = "x", Gesture = "Libérer" };
            Assert.Multiple(() =>
            {
                Assert.That(InfraMcpRules.CanFix(ready), Is.True);
                Assert.That(InfraMcpRules.CanFix(ready with { Blocker = "VM en marche" }), Is.False);
                Assert.That(InfraMcpRules.CanFix(ready with { Existing = true }), Is.False);
                Assert.That(InfraMcpRules.CanFix(ready with { Gesture = null }), Is.False);
                Assert.That(InfraMcpRules.CanFix(null), Is.False);
                Assert.That(InfraMcpRules.HealthFix(ready with { Blocker = "VM en marche" }), Does.Contain("VM en marche"));
            });
        }

        void BuildProbe_WhenVariableOrUnknownType_ShouldRefuseBeforeTheService() =>
            Assert.Multiple(() =>
            {
                Assert.That(() => InfraMcpGestures.BuildProbe("C1", "web", "http", "https://x/${WILCO_SECRET}", ["[STATUS] == 200"], 60, 0, null, false, false),
                    Throws.TypeOf<McpException>());
                Assert.That(() => InfraMcpGestures.BuildProbe("C1", "web", "smtp", "x", null, 60, 0, null, false, false), Throws.TypeOf<McpException>());
                Assert.That(() => InfraMcpGestures.BuildProbe("C1", "web", "3", "x", null, 60, 0, null, false, false), Throws.TypeOf<McpException>(), "n° d'enum refusé");
                Assert.That(InfraMcpGestures.BuildProbe("C1", "rpc", "grpc", "grpc.example.com:443", ["[CONNECTED] == true"], 60, 0, null, false, true).Type,
                    Is.EqualTo(ProbeType.Grpc));
                Assert.That(InfraMcpGestures.BuildProbe("C1", "sig", "SCTP", "10.0.0.1:3868", ["[CONNECTED] == true"], 60, 0, null, false, false).Type,
                    Is.EqualTo(ProbeType.Sctp));
            });

        void Health_WhenPointHasACheck_ShouldGiveItsReferenceAndSayIfAGestureExists()
        {
            var point = new HealthFindingDto { Category = "Nœud", Title = "Disque plein", DatacenterName = "Paris", Check = "node-root-full", Subject = "pve1" };
            var report = new HealthReportDto { Sections = [new HealthSectionDto { Id = "dc1", Name = "Paris", Findings = [point] }], Findings = [point] };
            Assert.Multiple(() =>
            {
                Assert.That(InfraMcpRules.Health(report, null, 10, c => c == "node-root-full"), Does.Contain("target=dc1 check=node-root-full subject=pve1").And.Contain("diagnose_health_point"));
                Assert.That(InfraMcpRules.Health(report, null, 10), Does.Contain("target=dc1").And.Not.Contain("diagnose_health_point"));
            });
        }

        void Gestures_WhenHealthFixOrAcme_ShouldBeMcpOnlyOnDatacenterWithTheirRight() =>
            Assert.Multiple(() =>
            {
                Assert.That(TokenArmingRules.FindGesture(TokenArmingRules.HealthFix), Is.Not.Null.And.Property("McpOnly").True.And.Property("OnDatacenter").True);
                Assert.That(TokenArmingRules.FindGesture(TokenArmingRules.Acme), Is.Not.Null.And.Property("McpOnly").True.And.Property("OnDatacenter").True);
                Assert.That(TokenArmingRules.Capability(TokenArmingRules.HealthFix), Is.EqualTo(Capabilities.NodesMaintenance));
                Assert.That(TokenArmingRules.Capability(TokenArmingRules.Acme), Is.EqualTo(Capabilities.Certificates));
            });

        void Visible_WhenWriteToolAndReadOnlyToken_ShouldHideIt(string tool) =>
            Assert.Multiple(() =>
            {
                Assert.That(McpToolVisibility.Visible(tool, _All, [ApiTokenScopes.ReadAll]), Is.False, "jeton en lecture");
                Assert.That(McpToolVisibility.Visible(tool, _All, [ApiTokenScopes.WriteAll]), Is.True, "jeton en écriture");
                Assert.That(McpToolVisibility.Why(tool, _All, [ApiTokenScopes.ReadAll]), Does.Contain(tool).And.Contain("écriture"), "why_hidden le connaît");
            });

        void Visible_WhenRoleOfThePageMissing_ShouldHideItAndNameTheRole(string tool) =>
            Assert.Multiple(() =>
            {
                Assert.That(McpToolVisibility.Visible(tool, [UserRoles.Support], [ApiTokenScopes.WriteAll]), Is.False);
                Assert.That(McpToolVisibility.Why(tool, [UserRoles.Support], [ApiTokenScopes.WriteAll]), Does.Contain("la fonction «").And.Not.Contain("Wilco."));
            });

        void Visible_WhenReadToolAndReadToken_ShouldShowIt(string tool) =>
            Assert.That(McpToolVisibility.Visible(tool, _All, [ApiTokenScopes.ReadAll]), Is.True);
    }
}
