using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Connectors;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class GatusConfigRulesTests
{
    /// <summary>Gatus returns its key in lowercase: the "Site Web" probe of a client "ACME" is looked up under that key, and case does not make two probes.</summary>
    [Test]
    public void GatusKey_WhenUpperCaseOrPaddedNames_ShouldBeLowerCaseAndTrimmed()
    {
        Assert.Multiple(() =>
        {
            Assert.That(GatusConfigRules.GatusKey("ACME", "Site Web"), Is.EqualTo("acme_site-web"));
            Assert.That(GatusConfigRules.GatusKey(" acme ", " site web "), Is.EqualTo("acme_site-web"));
            Assert.That(GatusConfigRules.KeyTaken([("acme", "site web")], "ACME", "Site Web"), Is.True, "deux sondes qui ne diffèrent que par la casse");
        });
    }

    /// <summary>A recipient "${VAR}" would make Gatus expand a secret from its environment.</summary>
    [Test]
    public void Alerts_WhenTheRecipientIsAVariable_ShouldRefuseAndNeverWriteIt()
    {
        var alerts = new ProbeClientAlerts { ClientCode = "acme", EmailTo = "${SMTP_PASSWORD}@x.example" };

        Assert.Multiple(() =>
        {
            Assert.That(ProbeValidator.Alerts(alerts), Is.Not.Null);
            Assert.That(ProbeValidator.Alerts(alerts with { EmailTo = "ops@acme.example" }), Is.Null);
            Assert.That(GatusConfigRules.Generate([Probe(ProbeType.Http, "https://a", alert: 1)], [alerts]), Does.Not.Contain("SMTP_PASSWORD"));
        });
    }

    private static ProbeDto Probe(ProbeType type, string target, int id = 1, int alert = 0, ProbeOptions? options = null, params string[] conditions) => new()
    {
        Id = id, ClientCode = "acme", Name = "svc" + id, Type = type, Target = target, Conditions = conditions, AlertAfterFailures = alert, Options = options ?? new ProbeOptions()
    };

    private static readonly (ProbeType type, string target, string url, string condition)[] Generate_WhenProbeOfEachType_ShouldWriteItsUrlAndDefaultConditionCases =
    [
        (ProbeType.Http, "https://a.example", "url: \"https://a.example\"", "[STATUS] == 200"),
        (ProbeType.Tcp, "db:5432", "url: \"tcp://db:5432\"", "[CONNECTED] == true"),
        (ProbeType.Udp, "ntp:123", "url: \"udp://ntp:123\"", "[CONNECTED] == true"),
        (ProbeType.Icmp, "10.0.0.1", "url: \"icmp://10.0.0.1\"", "[CONNECTED] == true"),
        (ProbeType.Ssh, "h:22", "url: \"ssh://h:22\"", "[CONNECTED] == true"),
        (ProbeType.StartTls, "mail:587", "url: \"starttls://mail:587\"", "[CONNECTED] == true"),
        (ProbeType.Tls, "h:443", "url: \"tls://h:443\"", "[CONNECTED] == true"),
        (ProbeType.Grpc, "h:50051", "url: \"grpc://h:50051\"", "[CONNECTED] == true"),
        (ProbeType.Grpc, "h:50051", "url: \"grpc://h:50051\"", "[BODY].status == SERVING"),
        (ProbeType.Sctp, "h:38412", "url: \"sctp://h:38412\"", "[CONNECTED] == true"),
        (ProbeType.WebSocket, "h/ws", "url: \"wss://h/ws\"", "[STATUS] == 200"),
        (ProbeType.DomainExpiration, "example.org", "url: \"https://example.org\"", "[DOMAIN_EXPIRATION] > 720h"),
        (ProbeType.CertificateExpiration, "example.org", "url: \"https://example.org\"", "[CERTIFICATE_EXPIRATION] > 240h"),
        (ProbeType.Dns, "1.1.1.1", "url: \"1.1.1.1\"", "[DNS_RCODE] == NOERROR"),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ReadStatuses_WhenTheProbeFails_ShouldGiveSinceWhenAndWhichCondition", ReadStatuses_WhenTheProbeFails_ShouldGiveSinceWhenAndWhichCondition),
            ("Generate_WhenProbeOfEachType_ShouldWriteItsUrlAndDefaultCondition", Generate_WhenProbeOfEachType_ShouldWriteItsUrlAndDefaultCondition),
            ("Probe_WhenAFreeTextHoldsAVariable_ShouldRefuseIt", Probe_WhenAFreeTextHoldsAVariable_ShouldRefuseIt),
            ("Generate_WhenSshOrAlerts_ShouldNeverWriteASecret", Generate_WhenSshOrAlerts_ShouldNeverWriteASecret),
            ("Generate_WhenHttpOptionsAndOwnConditions_ShouldWriteThem", Generate_WhenHttpOptionsAndOwnConditions_ShouldWriteThem),
            ("ReadStatuses_WhenGatusAnswers_ShouldReadLastResult", ReadStatuses_WhenGatusAnswers_ShouldReadLastResult),
            ("SchemeMismatch_WhenTargetCarriesScheme_ShouldCompareWithType", SchemeMismatch_WhenTargetCarriesScheme_ShouldCompareWithType),
            ("Probe_WhenAnOptionHoldsAControlCharacterOrIsTooLong_ShouldRefuseIt", Probe_WhenAnOptionHoldsAControlCharacterOrIsTooLong_ShouldRefuseIt),
            ("Generate_WhenProbePaused_ShouldWriteEnabledFalseAfterItsGroup", Generate_WhenProbePaused_ShouldWriteEnabledFalseAfterItsGroup),
            ("KeyTaken_WhenGatusWouldGiveTheSameKey_ShouldSayTaken", KeyTaken_WhenGatusWouldGiveTheSameKey_ShouldSayTaken),
            ("Probe_WhenDomainExpirationEveryMinute_ShouldBeRefused", Probe_WhenDomainExpirationEveryMinute_ShouldBeRefused),
            ("Generate_WhenGrpcWithTls_ShouldWriteGrpcsAndInsecureClient", Generate_WhenGrpcWithTls_ShouldWriteGrpcsAndInsecureClient),
            ("Generate_WhenExternalProbe_ShouldWriteTokenAsVariable", Generate_WhenExternalProbe_ShouldWriteTokenAsVariable),
            ("Variable_WhenTwoCodesDifferOnlyByDashOrUnderscore_ShouldGiveTwoVariables", Variable_WhenTwoCodesDifferOnlyByDashOrUnderscore_ShouldGiveTwoVariables),
            ("Generate_WhenNoAlertAsked_ShouldWriteNoAlertingSection", Generate_WhenNoAlertAsked_ShouldWriteNoAlertingSection),
            ("Generate_WhenTheFileIsWritten_ShouldNameTheProductAsConfigured", Generate_WhenTheFileIsWritten_ShouldNameTheProductAsConfigured),
            ("Quote_WhenTheValueHoldsControlCharacters_ShouldEscapeThemAll", Quote_WhenTheValueHoldsControlCharacters_ShouldEscapeThemAll),
            ("Generate_WhenGrpcWithoutTls_ShouldNotWriteInsecureClient", Generate_WhenGrpcWithoutTls_ShouldNotWriteInsecureClient),
            ("Probe_WhenSchemeDoesNotMatchType_ShouldBeRefused", Probe_WhenSchemeDoesNotMatchType_ShouldBeRefused),
            ("GatusKey_WhenSpecialCharacters_ShouldReplaceThemLikeGatus", GatusKey_WhenSpecialCharacters_ShouldReplaceThemLikeGatus),
            ("Generate_WhenNoProbe_ShouldWriteEmptyEndpoints", Generate_WhenNoProbe_ShouldWriteEmptyEndpoints),
            ("""ConfigPath_WhenGiven_ShouldAcceptOnlyAbsoluteYaml ("/opt/gatus/config/wilco.yaml", true)""", () => ConfigPath_WhenGiven_ShouldAcceptOnlyAbsoluteYaml("/opt/gatus/config/wilco.yaml", true)),
            ("""ConfigPath_WhenGiven_ShouldAcceptOnlyAbsoluteYaml ("/opt/../etc/wilco.yaml", false)""", () => ConfigPath_WhenGiven_ShouldAcceptOnlyAbsoluteYaml("/opt/../etc/wilco.yaml", false)),
            ("""ConfigPath_WhenGiven_ShouldAcceptOnlyAbsoluteYaml ("relatif/wilco.yaml", false)""", () => ConfigPath_WhenGiven_ShouldAcceptOnlyAbsoluteYaml("relatif/wilco.yaml", false)),
            ("""ConfigPath_WhenGiven_ShouldAcceptOnlyAbsoluteYaml ("/opt/gatus/wilco.txt", false)""", () => ConfigPath_WhenGiven_ShouldAcceptOnlyAbsoluteYaml("/opt/gatus/wilco.txt", false)));

        void ReadStatuses_WhenTheProbeFails_ShouldGiveSinceWhenAndWhichCondition()
        {
            const string body = """
                [{"name":"web","group":"acme","key":"acme_web","results":[
                {"success":true,"timestamp":"2026-10-31T08:00:00Z","duration":1000000},
                {"success":false,"timestamp":"2026-10-31T08:01:00Z","duration":1000000,"conditionResults":[{"condition":"[STATUS] == 200","success":false},{"condition":"[BODY] == ok","success":true}]},
                {"success":false,"timestamp":"2026-10-31T08:02:00Z","duration":2000000,"conditionResults":[{"condition":"[STATUS] == 200","success":false}]}]},
                {"name":"vpn","group":"acme","key":"acme_vpn","results":[{"success":false,"timestamp":"2026-10-31T08:02:00Z","errors":["dial tcp: i/o timeout"]}]},
                {"name":"api","group":"acme","key":"acme_api","results":[{"success":false,"timestamp":"2026-10-31T07:00:00Z"},{"success":true,"timestamp":"2026-10-31T08:00:00Z"}]}]
                """;
            var read = GatusJson.ReadStatuses(body);
            Assert.Multiple(() =>
            {
                Assert.That(read[0].DownSince, Is.EqualTo(DateTimeOffset.Parse("2026-10-31T08:01:00Z", System.Globalization.CultureInfo.InvariantCulture)));
                Assert.That(read[0].FailedCondition, Is.EqualTo("[STATUS] == 200"));
                Assert.That(read[1].FailedCondition, Is.EqualTo("dial tcp: i/o timeout"));
                Assert.That(read[2].DownSince, Is.Null);
                Assert.That(read[2].FailedCondition, Is.Null);
                Assert.That(read[0].DownSinceAtLeast, Is.False, "un succès précède la série : le début est exact");
                Assert.That(read[1].DownSinceAtLeast, Is.True, "aucun succès lu : « depuis au moins »");
            });
        }

        void Generate_WhenProbeOfEachType_ShouldWriteItsUrlAndDefaultCondition()
        {
            var fautes = new List<string>();
            foreach (var (type, target, url, condition) in Generate_WhenProbeOfEachType_ShouldWriteItsUrlAndDefaultConditionCases)
            {
                try { Check(type, target, url, condition); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({type}, {target}, {url}, {condition}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(ProbeType type, string target, string url, string condition)
            {
                var yaml = GatusConfigRules.Generate([Probe(type, target, options: new ProbeOptions { SshUsername = "root" })], []);
                Assert.Multiple(() =>
                {
                    Assert.That(yaml, Does.Contain("group: \"acme\""));
                    Assert.That(yaml, Does.Contain(url));
                    Assert.That(yaml, Does.Contain($"- \"{condition}\""));
                });
            }
        }

        void Probe_WhenAFreeTextHoldsAVariable_ShouldRefuseIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProbeValidator.Probe(Request(name: "x ${WILCO_SSH_3}")), Is.Not.Null);
                Assert.That(ProbeValidator.Probe(Request(target: "https://hote/${WILCO_SSH_3}")), Is.Not.Null);
                Assert.That(ProbeValidator.Probe(Request(conditions: ["[BODY] == ${WILCO_TOKEN_5}"])), Is.Not.Null);
                Assert.That(ProbeValidator.Probe(Request(options: new ProbeOptions { Headers = ["X: ${WILCO_TEAMS_DEFAULT}"] })), Is.Not.Null);
                Assert.That(ProbeValidator.Probe(Request(options: new ProbeOptions { Body = "${WILCO_SSH_3}" })), Is.Not.Null);
                Assert.That(ProbeValidator.Probe(Request(name: "x $WILCO_SSH_3")), Is.Not.Null);
                Assert.That(ProbeValidator.Probe(Request(target: "https://hote/$WILCO_TOKEN_5")), Is.Not.Null);
                Assert.That(ProbeValidator.Probe(Request(options: new ProbeOptions { Body = "a=$1&b=$$" })), Is.Not.Null);
                Assert.That(ProbeValidator.Probe(Request(name: "Prix 5 $ / jour", options: new ProbeOptions { Body = "{\"a\": 1}\n" })), Is.Null);
            });
        }

        void Generate_WhenSshOrAlerts_ShouldNeverWriteASecret()
        {
            var probes = new[] { Probe(ProbeType.Ssh, "h:22", alert: 3, options: new ProbeOptions { SshUsername = "root" }) };
            var alerts = new[] { new ProbeClientAlerts { ClientCode = "acme", Teams = true, EmailTo = "it@acme.example.com", Webhook = true } };
            var yaml = GatusConfigRules.Generate(probes, alerts);
            Assert.Multiple(() =>
            {
                Assert.That(yaml, Does.Contain("password: \"${WILCO_SSH_1}\""));
                Assert.That(yaml, Does.Contain("webhook-url: \"${WILCO_TEAMS_ACME}\""));
                Assert.That(yaml, Does.Contain("url: \"${WILCO_WEBHOOK_ACME}\""));
                Assert.That(yaml, Does.Contain("failure-threshold: 3"));
                Assert.That(yaml, Does.Not.Contain("https://"));
                Assert.That(GatusConfigRules.Variables(probes, alerts), Is.EqualTo(new[] { "WILCO_SSH_1", "WILCO_TEAMS_ACME", "WILCO_TEAMS_DEFAULT", "WILCO_WEBHOOK_ACME" }));
            });
        }

        void Generate_WhenHttpOptionsAndOwnConditions_ShouldWriteThem()
        {
            var options = new ProbeOptions { Method = "post", Body = "{\"a\":1}", Headers = ["X-Test: 1"], Insecure = true };
            var yaml = GatusConfigRules.Generate([Probe(ProbeType.Http, "https://a", options: options, conditions: ["[RESPONSE_TIME] < 500", "[BODY].ok == true"])], []);
            Assert.Multiple(() =>
            {
                Assert.That(yaml, Does.Contain("method: \"POST\""));
                Assert.That(yaml, Does.Contain("body: \"{\\\"a\\\":1}\""));
                Assert.That(yaml, Does.Contain("\"X-Test\": \"1\""));
                Assert.That(yaml, Does.Contain("insecure: true"));
                Assert.That(yaml, Does.Contain("\"[RESPONSE_TIME] < 500\"").And.Contain("\"[BODY].ok == true\""));
                Assert.That(yaml, Does.Not.Contain("[STATUS]"));
            });
        }

        void ReadStatuses_WhenGatusAnswers_ShouldReadLastResult()
        {
            const string body = """[{"name":"web","group":"acme","key":"acme_web","results":[{"success":false,"timestamp":"2026-10-31T08:00:00Z","duration":5000000},{"success":true,"timestamp":"2026-10-31T08:01:00Z","duration":42000000}]}]""";
            var read = GatusJson.ReadStatuses(body);
            Assert.Multiple(() =>
            {
                Assert.That(read, Has.Count.EqualTo(1));
                Assert.That(read[0].Key, Is.EqualTo("acme_web"));
                Assert.That(read[0].Healthy, Is.True);
                Assert.That(read[0].LastDurationMs, Is.EqualTo(42));
                Assert.That(GatusJson.ReadUptime("0.9987"), Is.EqualTo(0.9987));
                Assert.That(GatusJson.ReadUptime("oops"), Is.Null);
            });
        }

        void SchemeMismatch_WhenTargetCarriesScheme_ShouldCompareWithType()
        {
            var fautes = new List<string>();
            foreach (var (type, target, expected) in SchemeMismatch_WhenTargetCarriesScheme_ShouldCompareWithTypeCases)
            {
                try { Check(type, target, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({type}, {target}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(ProbeType type, string target, bool expected)
            {
                Assert.That(ProbeValidator.SchemeMismatch(type, target), Is.EqualTo(expected));
            }
        }

        void Probe_WhenAnOptionHoldsAControlCharacterOrIsTooLong_ShouldRefuseIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProbeValidator.Probe(Request(options: new ProbeOptions { Headers = ["X: a\u0007b"] })), Is.Not.Null);
                Assert.That(ProbeValidator.Probe(Request(options: new ProbeOptions { Method = "GE T" })), Is.Not.Null);
                Assert.That(ProbeValidator.Probe(Request(options: new ProbeOptions { SshUsername = "ro\u0001ot" })), Is.Not.Null);
                Assert.That(ProbeValidator.Probe(Request(options: new ProbeOptions { Body = new string('a', 10001) })), Is.Not.Null);
                Assert.That(ProbeValidator.Probe(Request(options: new ProbeOptions { Method = "POST", Body = "a\tb\r\nc" })), Is.Null);
                Assert.That(ProbeValidator.Alerts(new ProbeClientAlerts { ClientCode = new string('a', 65) }), Is.Not.Null);
                Assert.That(ProbeValidator.Alerts(new ProbeClientAlerts { ClientCode = "ac\nme" }), Is.Not.Null);
            });
        }

        void Generate_WhenProbePaused_ShouldWriteEnabledFalseAfterItsGroup()
        {
            var paused = GatusConfigRules.Generate([Probe(ProbeType.Tcp, "h:22") with { Paused = true }], []);
            var active = GatusConfigRules.Generate([Probe(ProbeType.Tcp, "h:22")], []);
            var external = GatusConfigRules.Generate([Probe(ProbeType.External, "") with { Paused = true }], []);
            Assert.Multiple(() =>
            {
                Assert.That(paused, Does.Contain("    group: \"acme\"\n    enabled: false\n    url:").Or.Contain("enabled: false\n    url:"), "en pause : enabled: false");
                Assert.That(active, Does.Not.Contain("enabled"), "active : rien d'écrit");
                Assert.That(external, Does.Contain("enabled: false\n    token:"), "endpoint externe aussi");
            });
        }

        void KeyTaken_WhenGatusWouldGiveTheSameKey_ShouldSayTaken()
        {
            (string, string)[] others = [("acme", "Site-web"), ("beta-sa", "API")];

            Assert.Multiple(() =>
            {
                Assert.That(GatusConfigRules.KeyTaken(others, "acme", "Site web"), Is.True);
                Assert.That(GatusConfigRules.KeyTaken(others, "acme", "Site-web"), Is.True);
                Assert.That(GatusConfigRules.KeyTaken(others, "beta_sa", "API"), Is.True);
                Assert.That(GatusConfigRules.KeyTaken(others, "acme", "Site mobile"), Is.False);
            });
        }

        void Probe_WhenDomainExpirationEveryMinute_ShouldBeRefused()
        {
            var request = new ProbeRequest { ClientCode = "acme", Name = "dom", Type = ProbeType.DomainExpiration, Target = "example.org", IntervalSeconds = 60 };
            Assert.Multiple(() =>
            {
                Assert.That(ProbeValidator.Probe(request), Is.Not.Null);
                Assert.That(ProbeValidator.Probe(request with { IntervalSeconds = 3600 }), Is.Null);
                Assert.That(ProbeValidator.Probe(request with { Type = ProbeType.Http, Conditions = ["[DOMAIN_EXPIRATION] > 720h"] }), Is.Not.Null);
            });
        }

        void Generate_WhenGrpcWithTls_ShouldWriteGrpcsAndInsecureClient()
        {
            var yaml = GatusConfigRules.Generate([Probe(ProbeType.Grpc, "h:443", options: new ProbeOptions { GrpcTls = true, Insecure = true })], []);
            Assert.Multiple(() =>
            {
                Assert.That(yaml, Does.Contain("url: \"grpcs://h:443\""));
                Assert.That(yaml, Does.Contain("client:\n      insecure: true"));
            });
        }

        void Generate_WhenExternalProbe_ShouldWriteTokenAsVariable()
        {
            var yaml = GatusConfigRules.Generate([Probe(ProbeType.External, "-", id: 7)], []);
            Assert.Multiple(() =>
            {
                Assert.That(yaml, Does.Contain("external-endpoints:"));
                Assert.That(yaml, Does.Contain("token: \"${WILCO_TOKEN_7}\""));
            });
        }

        void Variable_WhenTwoCodesDifferOnlyByDashOrUnderscore_ShouldGiveTwoVariables()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GatusConfigRules.Variable("TEAMS", "acme_sa"), Is.EqualTo("WILCO_TEAMS_ACME_SA"));
                Assert.That(GatusConfigRules.Variable("TEAMS", "acme-sa"), Does.StartWith("WILCO_TEAMS_ACME_SA_").And.Not.EqualTo("WILCO_TEAMS_ACME_SA"));
            });
        }

        void Generate_WhenNoAlertAsked_ShouldWriteNoAlertingSection()
        {
            var yaml = GatusConfigRules.Generate([Probe(ProbeType.Http, "https://a.example")], [new ProbeClientAlerts { ClientCode = "acme", Teams = true }]);
            Assert.That(yaml, Does.Not.Contain("alert"));
        }

        // The file is shown in a client's Probes tab; it carries the configured application name, never "Wilco" hard-coded.
        void Generate_WhenTheFileIsWritten_ShouldNameTheProductAsConfigured()
        {
            Assert.That(GatusConfigRules.Generate([], []), Does.StartWith($"# Généré par {AppIdentity.Name} : "));
        }

        void Quote_WhenTheValueHoldsControlCharacters_ShouldEscapeThemAll()
        {
            Assert.That(GatusConfigRules.Quote("a\tb\u0007c\u2028d\r\ne\"f\\"), Is.EqualTo("\"a\\tb\\x07c\\u2028d\\ne\\\"f\\\\\""));
        }

        void Generate_WhenGrpcWithoutTls_ShouldNotWriteInsecureClient() =>
            Assert.That(GatusConfigRules.Generate([Probe(ProbeType.Grpc, "h:50051", options: new ProbeOptions { Insecure = true })], []), Does.Not.Contain("insecure"));

        void Probe_WhenSchemeDoesNotMatchType_ShouldBeRefused() =>
            Assert.That(ProbeValidator.Probe(new ProbeRequest { ClientCode = "acme", Name = "x", Type = ProbeType.Http, Target = "tcp://h:1" }), Does.StartWith("Le schéma de l'adresse ne correspond pas au type de sonde (ht"));

        void GatusKey_WhenSpecialCharacters_ShouldReplaceThemLikeGatus() =>
            Assert.That(GatusConfigRules.GatusKey("acme sa", "my_site/api"), Is.EqualTo("acme-sa_my-site-api"));

        void Generate_WhenNoProbe_ShouldWriteEmptyEndpoints() =>
            Assert.That(GatusConfigRules.Generate([], []), Does.EndWith("endpoints: []\n"));

        void ConfigPath_WhenGiven_ShouldAcceptOnlyAbsoluteYaml(string path, bool valid) =>
            Assert.That(ProbeValidator.ConfigPath(path) is null, Is.EqualTo(valid));
    }

    private static readonly (ProbeType type, string target, bool expected)[] SchemeMismatch_WhenTargetCarriesScheme_ShouldCompareWithTypeCases =
    [
        (ProbeType.Http, "tcp://h:1", true),
        (ProbeType.Http, "HTTPS://h", false),
        (ProbeType.Tcp, "h:1", false),
        (ProbeType.Tcp, "udp://h:1", true),
        (ProbeType.Sctp, "sctp://h:1", false),
        (ProbeType.Grpc, "grpcs://h:1", false),
        (ProbeType.Grpc, "http://h:1", true),
        (ProbeType.WebSocket, "wss://h/ws", false),
        (ProbeType.Dns, "udp://1.1.1.1", true),
    ];

    private static ProbeRequest Request(string name = "Site", string target = "https://a.example", ProbeOptions? options = null, string[]? conditions = null) => new()
    {
        ClientCode = "acme", Name = name, Type = ProbeType.Http, Target = target, Options = options ?? new ProbeOptions(), Conditions = conditions ?? []
    };
}
