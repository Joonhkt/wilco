using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class InfrastructureRulesTests
{
    private const string Primary = "https://pve-paris-01.example.com:8006";
    private const string Second = "https://pve-paris-02.example.com:8006";
    private const string Third = "https://pve-paris-03.example.com:8006";

    private static DatacenterDto Endpoint(EndpointKind kind = EndpointKind.Pve, params string[] fallbacks) => new()
    {
        Id = "dc1", Name = "Paris DC1", ApiUrl = Primary, TokenId = "wilco@pve!wilco", Kind = kind, FallbackUrls = fallbacks
    };

    private static InfraStatusDto Status(InfraState state = InfraState.Up, params EntryPingDto[] entries) => new()
    {
        Id = "dc1", Name = "Paris DC1", State = state, LatencyMs = 18, Version = "8.4.1", NodesOnline = 3, NodesTotal = 3, ActiveUrl = Primary,
        Entries = entries
    };

    private static EntryPingDto Ping(string url, bool active = false, string? error = null, long? latency = 20) =>
        new() { Url = url, Active = active, Error = error, LatencyMs = error is null ? latency : null };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Summary_WhenAFallbackServes_ShouldCountTheAnsweringUrlsAndNameTheOneInService", Summary_WhenAFallbackServes_ShouldCountTheAnsweringUrlsAndNameTheOneInService),
            ("Entries_WhenNotCheckedYet_ShouldUseWhatTheApiRequestsSaw", Entries_WhenNotCheckedYet_ShouldUseWhatTheApiRequestsSaw),
            ("Entries_WhenPrimaryDownAndFallbackServes_ShouldMarkTheFallbackServingAndTheLinkOrange", Entries_WhenPrimaryDownAndFallbackServes_ShouldMarkTheFallbackServingAndTheLinkOrange),
            ("Summary_WhenUnreachable_ShouldSayItWithTheWorstIssue", Summary_WhenUnreachable_ShouldSayItWithTheWorstIssue),
            ("Summary_WhenClusterAnswers_ShouldGiveNodesVersionAndPing", Summary_WhenClusterAnswers_ShouldGiveNodesVersionAndPing),
            ("Entries_WhenSingleUrlChecked_ShouldTakeTheStateAndPingOfTheInfrastructure", Entries_WhenSingleUrlChecked_ShouldTakeTheStateAndPingOfTheInfrastructure),
            ("Link_WhenNothingKnownOrEverythingDown_ShouldBeGreyOrRed", Link_WhenNothingKnownOrEverythingDown_ShouldBeGreyOrRed),
            ("KeepWordsTogether_WhenHyphenJoinsTwoWords_ShouldMakeItNonBreaking", KeepWordsTogether_WhenHyphenJoinsTwoWords_ShouldMakeItNonBreaking),
            ("CompactHost_WhenDnsNameOrAddress_ShouldKeepTheFirstLabelOrTheWholeAddress", CompactHost_WhenDnsNameOrAddress_ShouldKeepTheFirstLabelOrTheWholeAddress),
            ("Tls_WhenCaAndFingerprintAndVerification_ShouldPreferTheCaThenTheFingerprint", Tls_WhenCaAndFingerprintAndVerification_ShouldPreferTheCaThenTheFingerprint),
            ("Summary_WhenPbs_ShouldCountVisibleDatastores", Summary_WhenPbs_ShouldCountVisibleDatastores),
            ("TlsLabelAndIcon_ShouldDifferForEveryPolicy", TlsLabelAndIcon_ShouldDifferForEveryPolicy),
            ("TokenName_WhenTokenIdHasAUserPart_ShouldKeepWhatFollowsTheBang", TokenName_WhenTokenIdHasAUserPart_ShouldKeepWhatFollowsTheBang),
            ("Summary_WhenNotChecked_ShouldSayUnchecked", Summary_WhenNotChecked_ShouldSayUnchecked));

        void Summary_WhenAFallbackServes_ShouldCountTheAnsweringUrlsAndNameTheOneInService()
        {
            var status = Status(InfraState.Degraded, Ping(Primary, error: "refusée"), Ping(Second, active: true, latency: 41), Ping(Third)) with
            {
                ActiveUrl = Second, LatencyMs = 41,
                Issues = [new ConnectivityIssueDto { Kind = ConnectivityIssueKind.Fallback, Severity = InfraState.Degraded, Text = "URL de secours" }]
            };

            var summary = InfrastructureRules.Summary(Endpoint(EndpointKind.Pve, Second, Third), status);

            Assert.Multiple(() =>
            {
                Assert.That(summary.State, Is.EqualTo(InfraState.Degraded));
                Assert.That(summary.Headline, Is.EqualTo(EndpointHeadline.Entries));
                Assert.That((summary.Count, summary.Total), Is.EqualTo((2, 3)));
                Assert.That(summary.Via?.Url, Is.EqualTo(Second));
                Assert.That(summary.LatencyMs, Is.EqualTo(41));
                Assert.That(summary.Issue, Is.EqualTo("URL de secours"));
            });
        }

        void Entries_WhenNotCheckedYet_ShouldUseWhatTheApiRequestsSaw()
        {
            var endpoint = Endpoint(EndpointKind.Pve, Second) with
            {
                EntryPoints =
                [
                    new EntryPointStatusDto { Url = Primary, DownSince = DateTimeOffset.UnixEpoch, LastError = "délai dépassé" },
                    new EntryPointStatusDto { Url = Second, Active = true, LastSuccess = DateTimeOffset.UnixEpoch }
                ]
            };

            var entries = InfrastructureRules.Entries(endpoint, null);

            Assert.Multiple(() =>
            {
                Assert.That(entries.Select(e => e.State), Is.EqualTo(new[] { EntryState.Down, EntryState.Up }));
                Assert.That(entries[1].Serving, Is.True);
                Assert.That(InfrastructureRules.Link(entries), Is.EqualTo(AccessLink.Fallback));
            });
        }

        void Entries_WhenPrimaryDownAndFallbackServes_ShouldMarkTheFallbackServingAndTheLinkOrange()
        {
            var status = Status(InfraState.Degraded, Ping(Primary, error: "connexion refusée"), Ping(Second, active: true, latency: 41), Ping(Third, latency: 44))
                with { ActiveUrl = Second };

            var entries = InfrastructureRules.Entries(Endpoint(EndpointKind.Pve, Second, Third), status);

            Assert.Multiple(() =>
            {
                Assert.That(entries.Select(e => e.State), Is.EqualTo(new[] { EntryState.Down, EntryState.Up, EntryState.Up }));
                Assert.That(entries.Select(e => e.Serving), Is.EqualTo(new[] { false, true, false }));
                Assert.That(entries[0].Error, Is.EqualTo("connexion refusée"));
                Assert.That(entries[1].LatencyMs, Is.EqualTo(41));
                Assert.That(InfrastructureRules.Link(entries), Is.EqualTo(AccessLink.Fallback));
            });
        }

        void Summary_WhenUnreachable_ShouldSayItWithTheWorstIssue()
        {
            var status = Status(InfraState.Down) with
            {
                Issues = [new ConnectivityIssueDto { Kind = ConnectivityIssueKind.TokenRefused, Severity = InfraState.Down, Text = "jeton refusé" }]
            };

            var summary = InfrastructureRules.Summary(Endpoint(), status);

            Assert.Multiple(() =>
            {
                Assert.That(summary.State, Is.EqualTo(InfraState.Down));
                Assert.That(summary.Headline, Is.EqualTo(EndpointHeadline.Unreachable));
                Assert.That(summary.Issue, Is.EqualTo("jeton refusé"));
            });
        }

        void Summary_WhenClusterAnswers_ShouldGiveNodesVersionAndPing()
        {
            var summary = InfrastructureRules.Summary(Endpoint(), Status() with { NodesOnline = 2 });

            Assert.Multiple(() =>
            {
                Assert.That(summary.State, Is.EqualTo(InfraState.Up));
                Assert.That(summary.Headline, Is.EqualTo(EndpointHeadline.Nodes));
                Assert.That((summary.Count, summary.Total), Is.EqualTo((2, 3)));
                Assert.That(summary.Version, Is.EqualTo("8.4.1"));
                Assert.That(summary.LatencyMs, Is.EqualTo(18));
                Assert.That(summary.Issue, Is.Null);
            });
        }

        void Entries_WhenSingleUrlChecked_ShouldTakeTheStateAndPingOfTheInfrastructure()
        {
            var entries = InfrastructureRules.Entries(Endpoint(), Status());

            Assert.That(entries, Has.Count.EqualTo(1));
            Assert.Multiple(() =>
            {
                Assert.That(entries[0].State, Is.EqualTo(EntryState.Up));
                Assert.That(entries[0].Serving, Is.True);
                Assert.That(entries[0].LatencyMs, Is.EqualTo(18));
                Assert.That(InfrastructureRules.Link(entries), Is.EqualTo(AccessLink.Primary));
            });
        }

        void Link_WhenNothingKnownOrEverythingDown_ShouldBeGreyOrRed()
        {
            var unknown = InfrastructureRules.Entries(Endpoint(EndpointKind.Pve, Second), null);
            var down = InfrastructureRules.Entries(Endpoint(EndpointKind.Pve, Second),
                Status(InfraState.Down, Ping(Primary, error: "refusée"), Ping(Second, error: "refusée")));

            Assert.Multiple(() =>
            {
                Assert.That(InfrastructureRules.Link(unknown), Is.EqualTo(AccessLink.Unknown));
                Assert.That(unknown.Any(e => e.Serving), Is.False);
                Assert.That(InfrastructureRules.Link(down), Is.EqualTo(AccessLink.Down));
            });
        }

        void KeepWordsTogether_WhenHyphenJoinsTwoWords_ShouldMakeItNonBreaking()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InfrastructureRules.KeepWordsTogether("Cluster pve-demo1..3"), Is.EqualTo("Cluster pve\u2011demo1..3"));
                Assert.That(InfrastructureRules.KeepWordsTogether("Labo - test"), Is.EqualTo("Labo - test"));
            });
        }

        void CompactHost_WhenDnsNameOrAddress_ShouldKeepTheFirstLabelOrTheWholeAddress()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InfrastructureRules.CompactHost(Primary), Is.EqualTo("pve-paris-01:8006"));
                Assert.That(InfrastructureRules.CompactHost("https://172.21.3.2:8007"), Is.EqualTo("172.21.3.2:8007"));
                Assert.That(InfrastructureRules.CompactHost("https://pbs.example.local"), Is.EqualTo("pbs"));
                Assert.That(InfrastructureRules.HostPort(Primary), Is.EqualTo("pve-paris-01.example.com:8006"));
                Assert.That(InfrastructureRules.ShortHost("pas une url"), Is.EqualTo("pas une url"));
            });
        }

        void Tls_WhenCaAndFingerprintAndVerification_ShouldPreferTheCaThenTheFingerprint()
        {
            var endpoint = Endpoint();

            Assert.Multiple(() =>
            {
                Assert.That(InfrastructureRules.Tls(endpoint with { TlsCaCertificate = "pem", TlsFingerprint = "AA" }), Is.EqualTo(TlsPolicy.CaPinned));
                Assert.That(InfrastructureRules.Tls(endpoint with { TlsFingerprint = "AA" }), Is.EqualTo(TlsPolicy.FingerprintPinned));
                Assert.That(InfrastructureRules.Tls(endpoint with { VerifyTls = true }), Is.EqualTo(TlsPolicy.SystemVerified));
                Assert.That(InfrastructureRules.Tls(endpoint with { VerifyTls = false }), Is.EqualTo(TlsPolicy.Unverified));
            });
        }

        void Summary_WhenPbs_ShouldCountVisibleDatastores()
        {
            var pbs = InfrastructureRules.Summary(Endpoint(EndpointKind.Pbs), Status() with { NodesTotal = 0, DatastoreCount = 2 });
            var unreadable = InfrastructureRules.Summary(Endpoint(EndpointKind.Pbs), Status() with { NodesTotal = 0 });

            Assert.Multiple(() =>
            {
                Assert.That(pbs.Headline, Is.EqualTo(EndpointHeadline.Datastores));
                Assert.That(pbs.Count, Is.EqualTo(2));
                Assert.That(unreadable.Headline, Is.EqualTo(EndpointHeadline.Reachable));
            });
        }

        void TlsLabelAndIcon_ShouldDifferForEveryPolicy()
        {
            var policies = Enum.GetValues<TlsPolicy>();

            Assert.Multiple(() =>
            {
                Assert.That(policies.Select(InfrastructureRules.TlsLabel).Distinct().Count(), Is.EqualTo(policies.Length));
                Assert.That(policies.Select(InfrastructureRules.TlsIcon).Distinct().Count(), Is.EqualTo(policies.Length));
                Assert.That(InfrastructureRules.TlsLabel(TlsPolicy.CaPinned), Is.EqualTo("CA épinglée"));
            });
        }

        void TokenName_WhenTokenIdHasAUserPart_ShouldKeepWhatFollowsTheBang()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InfrastructureRules.TokenName("manager@pve!jeton-dc2"), Is.EqualTo("jeton-dc2"));
                Assert.That(InfrastructureRules.TokenName("sans-utilisateur"), Is.EqualTo("sans-utilisateur"));
                Assert.That(InfrastructureRules.TokenName("manager@pve!"), Is.EqualTo("manager@pve!"));
            });
        }

        void Summary_WhenNotChecked_ShouldSayUnchecked()
        {
            var summary = InfrastructureRules.Summary(Endpoint(), null);

            Assert.Multiple(() =>
            {
                Assert.That(summary.State, Is.EqualTo(InfraState.Unknown));
                Assert.That(summary.Headline, Is.EqualTo(EndpointHeadline.Unchecked));
            });
        }
    }
}
