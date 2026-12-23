using Entities.Models;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"SDN changes not applied" item of the Health page (SdnRules.PendingTooLong, HealthService.SdnPendingFinding), rule of
/// docs/sante.md.</summary>
[TestFixture]
public sealed class SdnPendingHealthRulesTests
{
    private static readonly DatacenterRecord _Dc = new() { Id = "dc", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };
    private static readonly DateTimeOffset _Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SdnPendingFinding_WhenChangesWait_ShouldWarnAndLeadToTheSdnTab", SdnPendingFinding_WhenChangesWait_ShouldWarnAndLeadToTheSdnTab),
            ("PendingTooLong_WhenChangesWaitAtLeastTheDelay_ShouldBeTrueOtherwiseFalse", PendingTooLong_WhenChangesWaitAtLeastTheDelay_ShouldBeTrueOtherwiseFalse),
            ("GoTarget_WhenSdnChangesAreFlagged_ShouldOpenTheApplyWindowOfTheSdnTab", GoTarget_WhenSdnChangesAreFlagged_ShouldOpenTheApplyWindowOfTheSdnTab));

        void SdnPendingFinding_WhenChangesWait_ShouldWarnAndLeadToTheSdnTab()
        {
            var finding = HealthService.SdnPendingFinding(_Dc, 3, 30);

            Assert.Multiple(() =>
            {
                Assert.That(finding.Severity, Is.EqualTo(HealthSeverity.Warning));
                Assert.That(finding.Check, Is.EqualTo(HealthCheckIds.SdnPending));
                Assert.That(finding.Title, Does.Contain("3").And.Contain("Paris"));
                Assert.That(finding.Detail, Does.Contain("30 h"));
                Assert.That(finding.Link, Is.EqualTo(AppLinks.Sdn("dc")));
            });
        }

        void PendingTooLong_WhenChangesWaitAtLeastTheDelay_ShouldBeTrueOtherwiseFalse()
        {
            var delay = TimeSpan.FromHours(24);
            Assert.Multiple(() =>
            {
                Assert.That(SdnRules.PendingTooLong(2, _Now.AddHours(-24), _Now, delay), Is.True);
                Assert.That(SdnRules.PendingTooLong(2, _Now.AddHours(-23), _Now, delay), Is.False, "pas encore au délai");
                Assert.That(SdnRules.PendingTooLong(0, _Now.AddDays(-9), _Now, delay), Is.False, "rien en attente");
                Assert.That(SdnRules.PendingTooLong(2, null, _Now, delay), Is.False, "jamais vu en attente");
            });
        }

        void GoTarget_WhenSdnChangesAreFlagged_ShouldOpenTheApplyWindowOfTheSdnTab()
        {
            var target = HealthSolutionRules.GoTarget(HealthCheckIds.SdnPending, AppLinks.Sdn("dc"), null, [], "dc");

            Assert.That(target?.Url, Does.Contain("tab=sdn").And.Contain("action=apply"));
        }
    }
}
