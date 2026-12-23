using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Configuration drift: variables of a client's Semaphore environment compared with the template.</summary>
[TestFixture]
public sealed class ConfigDriftTests
{
    private const string Model = """{"app_version":"1.3.0","backup_retention":14,"smtp_relay":"relay.metz.example.local","vpn_peer":"x","timezone":"Europe/Paris"}""";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Compare_ShouldReportDifferentMissingAndExtraVariablesButNotIgnoredOnes", Compare_ShouldReportDifferentMissingAndExtraVariablesButNotIgnoredOnes),
            ("Compare_WhenOnlyExtraVariables_ShouldBeOk", Compare_WhenOnlyExtraVariables_ShouldBeOk),
            ("Compare_ShouldCompareJsonValuesNotTheirText", Compare_ShouldCompareJsonValuesNotTheirText),
            ("Compare_WhenAVariableLooksLikeASecret_ShouldCompareItWithoutShowingIt", Compare_WhenAVariableLooksLikeASecret_ShouldCompareItWithoutShowingIt),
            ("""IsIgnored_ShouldMatchCommaSeparatedWildcardPatterns ("vpn_peers", "vpn_*", true)""", () => IsIgnored_ShouldMatchCommaSeparatedWildcardPatterns("vpn_peers", "vpn_*", true)),
            ("""IsIgnored_ShouldMatchCommaSeparatedWildcardPatterns ("VPN_PEERS", "vpn_*", true)""", () => IsIgnored_ShouldMatchCommaSeparatedWildcardPatterns("VPN_PEERS", "vpn_*", true)),
            ("""IsIgnored_ShouldMatchCommaSeparatedWildcardPatterns ("public_ips", "client_*, public_ips", true)""", () => IsIgnored_ShouldMatchCommaSeparatedWildcardPatterns("public_ips", "client_*, public_ips", true)),
            ("""IsIgnored_ShouldMatchCommaSeparatedWildcardPatterns ("smtp_relay", "client_*", false)""", () => IsIgnored_ShouldMatchCommaSeparatedWildcardPatterns("smtp_relay", "client_*", false)),
            ("Compare_WhenJsonIsNotAnObject_ShouldThrow", Compare_WhenJsonIsNotAnObject_ShouldThrow));

        void Compare_ShouldReportDifferentMissingAndExtraVariablesButNotIgnoredOnes()
        {
            const string client = """{"client_code":"eole","app_version":"4.4.7","backup_retention":7,"timezone":"Europe/Paris","sql_edition":"standard","vpn_peer":"y"}""";

            var (lines, compared) = ConfigDrift.Compare(Model, client, "client_*, app_version, vpn_*");

            Assert.Multiple(() =>
            {
                Assert.That(lines.Select(l => (l.Name, l.Status)), Is.EqualTo(new[]
                {
                    ("backup_retention", ConfigDriftStatus.Different), ("smtp_relay", ConfigDriftStatus.Missing), ("sql_edition", ConfigDriftStatus.Extra)
                }));
                Assert.That(lines[0] is { Model: "14", Client: "7" }, Is.True, "valeurs affichées en texte");
                Assert.That(compared, Is.EqualTo(4), "backup_retention, smtp_relay, sql_edition, timezone");
                Assert.That(ConfigDrift.Level(lines), Is.EqualTo(ClientCheckLevel.Warning));
            });
        }

        void Compare_WhenOnlyExtraVariables_ShouldBeOk()
        {
            var (lines, _) = ConfigDrift.Compare("""{"a":1}""", """{"a":1,"b":true}""", null);

            Assert.That(ConfigDrift.Level(lines), Is.EqualTo(ClientCheckLevel.Ok));
        }

        void Compare_ShouldCompareJsonValuesNotTheirText()
        {
            var (lines, _) = ConfigDrift.Compare("""{"n":14,"list":[1,2]}""", """{"n":"14","list":[1, 2]}""", null);

            Assert.That(lines.Select(l => l.Name), Is.EqualTo(new[] { "n" }), "un nombre et sa chaîne diffèrent, une liste identique ne diffère pas");
        }

        void Compare_WhenAVariableLooksLikeASecret_ShouldCompareItWithoutShowingIt()
        {
            var (lines, _) = ConfigDrift.Compare("""{"smtp_password":"a","api_token":"t"}""", """{"smtp_password":"b","api_token":"t"}""", null);

            Assert.That(lines.Single() is { Name: "smtp_password", Model: ConfigDrift.Masked, Client: ConfigDrift.Masked, Status: ConfigDriftStatus.Different }, Is.True);
        }

        void IsIgnored_ShouldMatchCommaSeparatedWildcardPatterns(string name, string patterns, bool expected) =>
            Assert.That(ConfigDrift.IsIgnored(name, patterns), Is.EqualTo(expected));

        void Compare_WhenJsonIsNotAnObject_ShouldThrow() =>
            Assert.Throws<JsonException>(() => ConfigDrift.Compare("[1]", "{}", null));
    }

    [TestCase("mdp_admin")]
    [TestCase("motdepasse_db")]
    [TestCase("mot_de_passe")]
    [TestCase("MDP")]
    public void IsSensitive_WhenNameIsFrenchPasswordAbbreviation_ShouldBeTrue(string name) =>
        Assert.That(ConfigDrift.IsSensitive(name), Is.True);

    [Test]
    public void IsSensitive_WhenNameIsMdpAdmin_ShouldBeTrue()
    {
        var (lines, _) = ConfigDrift.Compare("""{"mdp_admin":"a"}""", """{"mdp_admin":"b"}""", null);

        Assert.That(lines.Single() is { Model: ConfigDrift.Masked, Client: ConfigDrift.Masked }, Is.True);
    }
}
