using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class SeverityToneTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""WordAndBootstrap_WhenClientCheck_ShouldKeepThePageClasses (null, "unknown", "muted")""", () => WordAndBootstrap_WhenClientCheck_ShouldKeepThePageClasses(null, "unknown", "muted")),
            ("""WordAndBootstrap_WhenClientCheck_ShouldKeepThePageClasses (ClientCheckLevel.Unknown, "unknown", "muted")""", () => WordAndBootstrap_WhenClientCheck_ShouldKeepThePageClasses(ClientCheckLevel.Unknown, "unknown", "muted")),
            ("""WordAndBootstrap_WhenClientCheck_ShouldKeepThePageClasses (ClientCheckLevel.Ok, "ok", "success")""", () => WordAndBootstrap_WhenClientCheck_ShouldKeepThePageClasses(ClientCheckLevel.Ok, "ok", "success")),
            ("""WordAndBootstrap_WhenClientCheck_ShouldKeepThePageClasses (ClientCheckLevel.Warning, "warning", "warning")""", () => WordAndBootstrap_WhenClientCheck_ShouldKeepThePageClasses(ClientCheckLevel.Warning, "warning", "warning")),
            ("""WordAndBootstrap_WhenClientCheck_ShouldKeepThePageClasses (ClientCheckLevel.Critical, "critical", "danger")""", () => WordAndBootstrap_WhenClientCheck_ShouldKeepThePageClasses(ClientCheckLevel.Critical, "critical", "danger")),
            ("Of_WhenHealthSeverity_ShouldBeOkUnlessWarningOrCritical (null, SeverityKind.Ok)", () => Of_WhenHealthSeverity_ShouldBeOkUnlessWarningOrCritical(null, SeverityKind.Ok)),
            ("Of_WhenHealthSeverity_ShouldBeOkUnlessWarningOrCritical (HealthSeverity.Info, SeverityKind.Ok)", () => Of_WhenHealthSeverity_ShouldBeOkUnlessWarningOrCritical(HealthSeverity.Info, SeverityKind.Ok)),
            ("Of_WhenHealthSeverity_ShouldBeOkUnlessWarningOrCritical (HealthSeverity.Warning, SeverityKind.Warning)", () => Of_WhenHealthSeverity_ShouldBeOkUnlessWarningOrCritical(HealthSeverity.Warning, SeverityKind.Warning)),
            ("Of_WhenHealthSeverity_ShouldBeOkUnlessWarningOrCritical (HealthSeverity.Critical, SeverityKind.Critical)", () => Of_WhenHealthSeverity_ShouldBeOkUnlessWarningOrCritical(HealthSeverity.Critical, SeverityKind.Critical)),
            ("Of_WhenCephLevel_ShouldMakeDegradedCritical (CephLevel.Unknown, SeverityKind.Unknown)", () => Of_WhenCephLevel_ShouldMakeDegradedCritical(CephLevel.Unknown, SeverityKind.Unknown)),
            ("Of_WhenCephLevel_ShouldMakeDegradedCritical (CephLevel.Ok, SeverityKind.Ok)", () => Of_WhenCephLevel_ShouldMakeDegradedCritical(CephLevel.Ok, SeverityKind.Ok)),
            ("Of_WhenCephLevel_ShouldMakeDegradedCritical (CephLevel.Watch, SeverityKind.Warning)", () => Of_WhenCephLevel_ShouldMakeDegradedCritical(CephLevel.Watch, SeverityKind.Warning)),
            ("Of_WhenCephLevel_ShouldMakeDegradedCritical (CephLevel.Degraded, SeverityKind.Critical)", () => Of_WhenCephLevel_ShouldMakeDegradedCritical(CephLevel.Degraded, SeverityKind.Critical)),
            ("Of_WhenCephLevel_ShouldMakeDegradedCritical (CephLevel.Error, SeverityKind.Critical)", () => Of_WhenCephLevel_ShouldMakeDegradedCritical(CephLevel.Error, SeverityKind.Critical)));

        void WordAndBootstrap_WhenClientCheck_ShouldKeepThePageClasses(ClientCheckLevel? level, string word, string bootstrap) =>
            Assert.Multiple(() =>
            {
                Assert.That(SeverityTone.Word(SeverityTone.Of(level)), Is.EqualTo(word));
                Assert.That(SeverityTone.Bootstrap(SeverityTone.Of(level)), Is.EqualTo(bootstrap));
            });

        void Of_WhenHealthSeverity_ShouldBeOkUnlessWarningOrCritical(HealthSeverity? severity, SeverityKind expected) =>
            Assert.That(SeverityTone.Of(severity), Is.EqualTo(expected));

        void Of_WhenCephLevel_ShouldMakeDegradedCritical(CephLevel level, SeverityKind expected) =>
            Assert.That(SeverityTone.Of(level), Is.EqualTo(expected));
    }
}
