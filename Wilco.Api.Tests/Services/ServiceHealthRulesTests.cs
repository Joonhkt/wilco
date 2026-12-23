using Entities.Models;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"Failed service" item of the Health page (pure core HealthService.ServiceFinding), rule of docs/sante.md.</summary>
[TestFixture]
public sealed class ServiceHealthRulesTests
{
    private static readonly DatacenterRecord _Dc = new() { Id = "dc", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""ServiceFinding_WhenAServiceFails_ShouldBeCriticalOnlyForAProxmoxService ("pveproxy", HealthSeverity.Critical)""", () => ServiceFinding_WhenAServiceFails_ShouldBeCriticalOnlyForAProxmoxService("pveproxy", HealthSeverity.Critical)),
            ("""ServiceFinding_WhenAServiceFails_ShouldBeCriticalOnlyForAProxmoxService ("corosync", HealthSeverity.Critical)""", () => ServiceFinding_WhenAServiceFails_ShouldBeCriticalOnlyForAProxmoxService("corosync", HealthSeverity.Critical)),
            ("""ServiceFinding_WhenAServiceFails_ShouldBeCriticalOnlyForAProxmoxService ("chrony", HealthSeverity.Warning)""", () => ServiceFinding_WhenAServiceFails_ShouldBeCriticalOnlyForAProxmoxService("chrony", HealthSeverity.Warning)),
            ("""ServiceFinding_WhenDetailIsShown_ShouldTranslateTheSystemdStateInsteadOfTheRawEnglishWord ("failed", " en échec")""", () => ServiceFinding_WhenDetailIsShown_ShouldTranslateTheSystemdStateInsteadOfTheRawEnglishWord("failed", " en échec")),
            ("""ServiceFinding_WhenDetailIsShown_ShouldTranslateTheSystemdStateInsteadOfTheRawEnglishWord ("inactive", " arrêté")""", () => ServiceFinding_WhenDetailIsShown_ShouldTranslateTheSystemdStateInsteadOfTheRawEnglishWord("inactive", " arrêté")),
            ("""LogAlertTitle_WhenCountIsOneOrMore_ShouldAgreeTheWordLine (1, "(1 ligne)")""", () => LogAlertTitle_WhenCountIsOneOrMore_ShouldAgreeTheWordLine(1, "(1 ligne)")),
            ("""LogAlertTitle_WhenCountIsOneOrMore_ShouldAgreeTheWordLine (3, "(3 lignes)")""", () => LogAlertTitle_WhenCountIsOneOrMore_ShouldAgreeTheWordLine(3, "(3 lignes)")));

        void ServiceFinding_WhenAServiceFails_ShouldBeCriticalOnlyForAProxmoxService(string service, HealthSeverity expected)
        {
            var finding = HealthService.ServiceFinding(_Dc, "pve1", new NodeServiceDto { Name = service, State = "stopped", ActiveState = "failed" });

            Assert.Multiple(() =>
            {
                Assert.That(finding.Severity, Is.EqualTo(expected));
                Assert.That(finding.Check, Is.EqualTo(HealthCheckIds.ServiceFailed));
                Assert.That(finding.Subject, Is.EqualTo($"pve1/{service}"));
                Assert.That(finding.Title, Does.Contain(service).And.Contain("pve1"));
                Assert.That(finding.Items.Single().Label, Is.EqualTo("pve1"), "le nœud en pastille");
                Assert.That(finding.Link, Does.Contain("tab=services"));
            });
        }

        void ServiceFinding_WhenDetailIsShown_ShouldTranslateTheSystemdStateInsteadOfTheRawEnglishWord(string active, string expected)
        {
            var finding = HealthService.ServiceFinding(_Dc, "pve1", new NodeServiceDto { Name = "pveproxy", State = "stopped", ActiveState = active });

            Assert.That(finding.Detail, Does.Contain(expected).And.Not.Contain(active == "failed" ? "failed" : "inactive"));
        }

        // <summary>A pattern alert triggered by a single line reads "1 line", not "1 lines".</summary>
        void LogAlertTitle_WhenCountIsOneOrMore_ShouldAgreeTheWordLine(int count, string expected) =>
            Assert.That(Wilco.Api.Modules.Journaux.LogAlertHealthContribution.Title(3, "OOM", count), Does.EndWith(expected));
    }
}
