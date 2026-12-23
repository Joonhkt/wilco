using Entities.Models;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ProxmoxValidatorTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("GuestName_WhenValue_ShouldFollowTheDnsNameRule", GuestName_WhenValue_ShouldFollowTheDnsNameRule),
            ("HaTries_WhenOutsideZeroToTen_ShouldRefuse", HaTries_WhenOutsideZeroToTen_ShouldRefuse),
            ("GuestTags_WhenProxmoxRulesBroken_ShouldRefuse", GuestTags_WhenProxmoxRulesBroken_ShouldRefuse),
            ("ConsoleUrl_ShouldAcceptEmptyOrHttp", ConsoleUrl_ShouldAcceptEmptyOrHttp),
            ("ApiUrl_WhenPathSchemeOrCredentials_ShouldReject", ApiUrl_WhenPathSchemeOrCredentials_ShouldReject),
            ("SnapshotName_ShouldFollowProxmoxRules", SnapshotName_ShouldFollowProxmoxRules),
            ("DiskKey_ShouldOnlyAcceptDiskKeys", DiskKey_ShouldOnlyAcceptDiskKeys),
            ("CephPgNum_ShouldBeAPowerOfTwoWithinProxmoxBounds", CephPgNum_ShouldBeAPowerOfTwoWithinProxmoxBounds),
            ("NormalizeFingerprint_WhenHexWithoutColons_ShouldFormatLikeProxmox", NormalizeFingerprint_WhenHexWithoutColons_ShouldFormatLikeProxmox),
            ("GuestNotes_WhenSeveralLinesOrTooLong_ShouldOnlyRefuseTheLength", GuestNotes_WhenSeveralLinesOrTooLong_ShouldOnlyRefuseTheLength),
            ("TokenSecret_WhenEmptyOnUpdate_ShouldAcceptButRequireOnCreate", TokenSecret_WhenEmptyOnUpdate_ShouldAcceptButRequireOnCreate),
            ("GuestName_WhenLongerThan63Characters_ShouldRefuse", GuestName_WhenLongerThan63Characters_ShouldRefuse),
            ("Datacenter_WhenValidCreate_ShouldAccept", Datacenter_WhenValidCreate_ShouldAccept),
            ("""ApiUrl_WhenHostAndPortOnly_ShouldAccept ("https://pve1.example.local:8006")""", () => ApiUrl_WhenHostAndPortOnly_ShouldAccept("https://pve1.example.local:8006")),
            ("""ApiUrl_WhenHostAndPortOnly_ShouldAccept ("https://10.0.0.11:8006/")""", () => ApiUrl_WhenHostAndPortOnly_ShouldAccept("https://10.0.0.11:8006/")),
            ("""ApiUrl_WhenHostAndPortOnly_ShouldAccept ("https://fake-pve:8006")""", () => ApiUrl_WhenHostAndPortOnly_ShouldAccept("https://fake-pve:8006")),
            ("""TokenId_WhenUserRealmToken_ShouldAccept ("wilco@pve!wilco")""", () => TokenId_WhenUserRealmToken_ShouldAccept("wilco@pve!wilco")),
            ("""TokenId_WhenUserRealmToken_ShouldAccept ("root@pam!monitoring")""", () => TokenId_WhenUserRealmToken_ShouldAccept("root@pam!monitoring")),
            ("""TokenId_WhenUserRealmToken_ShouldAccept ("jdoe@ad.example!token_1")""", () => TokenId_WhenUserRealmToken_ShouldAccept("jdoe@ad.example!token_1")),
            ("""TokenId_WhenIncomplete_ShouldReject ("root@pam")""", () => TokenId_WhenIncomplete_ShouldReject("root@pam")),
            ("""TokenId_WhenIncomplete_ShouldReject ("root!token")""", () => TokenId_WhenIncomplete_ShouldReject("root!token")),
            ("""TokenId_WhenIncomplete_ShouldReject ("root@pam!")""", () => TokenId_WhenIncomplete_ShouldReject("root@pam!")),
            ("""TokenId_WhenIncomplete_ShouldReject ("root pam@pve!x")""", () => TokenId_WhenIncomplete_ShouldReject("root pam@pve!x")),
            ("""NodeName_ShouldRejectPathCharacters ("pve-node-01", true)""", () => NodeName_ShouldRejectPathCharacters("pve-node-01", true)),
            ("""NodeName_ShouldRejectPathCharacters ("../etc", false)""", () => NodeName_ShouldRejectPathCharacters("../etc", false)),
            ("""NodeName_ShouldRejectPathCharacters ("node/x", false)""", () => NodeName_ShouldRejectPathCharacters("node/x", false)),
            ("""CephPoolName_ShouldAcceptCephPoolNamesOnly ("ceph-vm", true)""", () => CephPoolName_ShouldAcceptCephPoolNamesOnly("ceph-vm", true)),
            ("""CephPoolName_ShouldAcceptCephPoolNamesOnly (".mgr", true)""", () => CephPoolName_ShouldAcceptCephPoolNamesOnly(".mgr", true)),
            ("""CephPoolName_ShouldAcceptCephPoolNamesOnly ("pool/../x", false)""", () => CephPoolName_ShouldAcceptCephPoolNamesOnly("pool/../x", false)),
            ("""CephPoolName_ShouldAcceptCephPoolNamesOnly ("", false)""", () => CephPoolName_ShouldAcceptCephPoolNamesOnly("", false)));

        void HaTries_WhenOutsideZeroToTen_ShouldRefuse() =>
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.HaTries(null), Is.Null, "inchangé");
                Assert.That(ProxmoxValidator.HaTries(0), Is.Null);
                Assert.That(ProxmoxValidator.HaTries(10), Is.Null);
                Assert.That(ProxmoxValidator.HaTries(-1), Is.Not.Null);
                Assert.That(ProxmoxValidator.HaTries(11), Is.Not.Null, "Proxmox refuse au-delà de 10");
            });

        void GuestName_WhenValue_ShouldFollowTheDnsNameRule()
        {
            (string name, bool valid)[] table =
            [
                ("web-01", true),
                ("srv.client.local", true),
                ("A1", true),
                ("", false),
                ("-web", false),
                ("web-", false),
                ("web_01", false),
                ("web 01", false),
                ("web..01", false),
                ("web/01", false),
            ];
            var fautes = new List<string>();
            foreach (var (name, valid) in table)
                try { GuestName_WhenValue_ShouldFollowTheDnsNameRuleCas(name, valid); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({name}, {valid}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void GuestTags_WhenProxmoxRulesBroken_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.GuestTags(["prod", "client-acme", "v1.2+rc_1"]), Is.Null);
                Assert.That(ProxmoxValidator.GuestTags([]), Is.Null, "vide : aucun tag");
                Assert.That(ProxmoxValidator.GuestTags(["Prod"]), Is.Not.Null, "majuscule");
                Assert.That(ProxmoxValidator.GuestTags(["a b"]), Is.Not.Null, "espace");
                Assert.That(ProxmoxValidator.GuestTags(["a;b"]), Is.Not.Null, "séparateur");
                Assert.That(ProxmoxValidator.GuestTags(["-x"]), Is.Not.Null, "commence par un tiret");
                Assert.That(ProxmoxValidator.GuestTags([""]), Is.Not.Null);
                Assert.That(ProxmoxValidator.GuestTags(["web", "web"]), Is.Not.Null, "doublon");
                Assert.That(ProxmoxValidator.GuestTags(Enumerable.Range(0, 33).Select(i => $"t{i}")), Is.Not.Null, "plus de 32");
                Assert.That(ProxmoxValidator.PoolId(""), Is.Null);
                Assert.That(ProxmoxValidator.PoolId("client-acme"), Is.Null);
                Assert.That(ProxmoxValidator.PoolId("a b;c"), Is.Not.Null);
            });
        }

        void ConsoleUrl_ShouldAcceptEmptyOrHttp()
        {
            (string? url, bool valid)[] table =
            [
                (null, true),
                ("", true),
                ("https://idrac-pve1.lan", true),
                ("http://172.21.3.50", true),
                ("ftp://idrac", false),
                ("idrac-pve1", false),
                ("javascript:alert(1)", false),
            ];
            var fautes = new List<string>();
            foreach (var (url, valid) in table)
                try { ConsoleUrl_ShouldAcceptEmptyOrHttpCas(url, valid); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({url}, {valid}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void ApiUrl_WhenPathSchemeOrCredentials_ShouldReject()
        {
            string[] table =
            [
                "",
                "pve1:8006",
                "ftp://pve1:8006",
                "https://pve1:8006/api2/json",
                "https://user:pass@pve1:8006",
                "https://pve1:8006?x=1",
            ];
            var fautes = new List<string>();
            foreach (var url in table)
                try { ApiUrl_WhenPathSchemeOrCredentials_ShouldRejectCas(url); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"{url} : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void SnapshotName_ShouldFollowProxmoxRules()
        {
            (string name, bool valid)[] table =
            [
                ("avant-maj", true),
                ("Snap_2026", true),
                ("1snap", false),
                ("current", false),
                ("a", false),
                ("avec espace", false),
            ];
            var fautes = new List<string>();
            foreach (var (name, valid) in table)
                try { SnapshotName_ShouldFollowProxmoxRulesCas(name, valid); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({name}, {valid}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void DiskKey_ShouldOnlyAcceptDiskKeys()
        {
            (string key, bool valid)[] table =
            [
                ("scsi0", true),
                ("efidisk0", true),
                ("rootfs", true),
                ("mp1", true),
                ("net0", false),
                ("scsi0; rm -rf", false),
            ];
            var fautes = new List<string>();
            foreach (var (key, valid) in table)
                try { DiskKey_ShouldOnlyAcceptDiskKeysCas(key, valid); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({key}, {valid}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void CephPgNum_ShouldBeAPowerOfTwoWithinProxmoxBounds()
        {
            (int pg, bool valid)[] table =
            [
                (256, true),
                (1, true),
                (32768, true),
                (100, false),
                (0, false),
                (65536, false),
            ];
            var fautes = new List<string>();
            foreach (var (pg, valid) in table)
                try { CephPgNum_ShouldBeAPowerOfTwoWithinProxmoxBoundsCas(pg, valid); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({pg}, {valid}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void NormalizeFingerprint_WhenHexWithoutColons_ShouldFormatLikeProxmox()
        {
            var hex = new string('a', 64);
            var normalized = ProxmoxValidator.NormalizeFingerprint(hex)!;

            Assert.Multiple(() =>
            {
                Assert.That(normalized, Does.StartWith("AA:AA:"));
                Assert.That(normalized.Split(':'), Has.Length.EqualTo(32));
                Assert.That(ProxmoxValidator.TlsFingerprint(normalized), Is.Null);
            });
        }

        void GuestNotes_WhenSeveralLinesOrTooLong_ShouldOnlyRefuseTheLength()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.GuestNotes("Comptabilité.\nContact : Julie Martin."), Is.Null, "plusieurs lignes, Markdown");
                Assert.That(ProxmoxValidator.GuestNotes(""), Is.Null, "vide : la note est retirée");
                Assert.That(ProxmoxValidator.GuestNotes(new string('a', ProxmoxValidator.MaxGuestNotesLength + 1)), Does.StartWith("Note :"));
            });
        }

        void TokenSecret_WhenEmptyOnUpdate_ShouldAcceptButRequireOnCreate()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.TokenSecret("", required: false), Is.Null);
                Assert.That(ProxmoxValidator.TokenSecret("", required: true), Is.Not.Null);
            });
        }

        void GuestName_WhenLongerThan63Characters_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.GuestName(new string('a', 63)), Is.Null);
                Assert.That(ProxmoxValidator.GuestName(new string('a', 64)), Is.Not.Null);
                Assert.That(ProxmoxValidator.GuestName(new string('a', 78)), Is.Not.Null);
                // The text says what is accepted: the dot between two parts.
                Assert.That(ProxmoxValidator.GuestName("a.b"), Is.Null);
                Assert.That(ProxmoxValidator.GuestName("a_b"), Does.Contain("points"));
            });
        }

        void Datacenter_WhenValidCreate_ShouldAccept()
        {
            var request = new DatacenterUpsertRequest
            {
                Name = "Paris DC1", ApiUrl = "https://pve1:8006", TokenId = "manager@pve!pm", TokenSecret = "00000000-0000-0000-0000-000000000000"
            };
            Assert.That(ProxmoxValidator.Datacenter(request, isCreate: true), Is.Null);
        }

        void ApiUrl_WhenHostAndPortOnly_ShouldAccept(string url) => Assert.That(ProxmoxValidator.ApiUrl(url), Is.Null);

        void TokenId_WhenUserRealmToken_ShouldAccept(string tokenId) => Assert.That(ProxmoxValidator.TokenId(tokenId), Is.Null);

        void TokenId_WhenIncomplete_ShouldReject(string tokenId) => Assert.That(ProxmoxValidator.TokenId(tokenId), Does.StartWith("Identifiant du jeton invalide : attendu utilisateur@realm!nom"));

        void NodeName_ShouldRejectPathCharacters(string node, bool valid) => Assert.That(ProxmoxValidator.NodeName(node) is null, Is.EqualTo(valid));

        void CephPoolName_ShouldAcceptCephPoolNamesOnly(string pool, bool valid) => Assert.That(ProxmoxValidator.CephPoolName(pool) is null, Is.EqualTo(valid));
    }

    private static void ApiUrl_WhenPathSchemeOrCredentials_ShouldRejectCas(string url) => Assert.That(ProxmoxValidator.ApiUrl(url), Is.Not.Null);

    private static void SnapshotName_ShouldFollowProxmoxRulesCas(string name, bool valid) =>
        Assert.That(ProxmoxValidator.SnapshotName(name) is null, Is.EqualTo(valid));

    private static void DiskKey_ShouldOnlyAcceptDiskKeysCas(string key, bool valid) => Assert.That(ProxmoxValidator.DiskKey(key) is null, Is.EqualTo(valid));

    private static void GuestName_WhenValue_ShouldFollowTheDnsNameRuleCas(string name, bool valid) =>
        Assert.That(ProxmoxValidator.GuestName(name) is null, Is.EqualTo(valid));

    private static void CephPgNum_ShouldBeAPowerOfTwoWithinProxmoxBoundsCas(int pg, bool valid) => Assert.That(ProxmoxValidator.CephPgNum(pg) is null, Is.EqualTo(valid));

    private static void ConsoleUrl_ShouldAcceptEmptyOrHttpCas(string? url, bool valid) =>
        Assert.That(ProxmoxValidator.ConsoleUrl(url) is null, Is.EqualTo(valid));
}
