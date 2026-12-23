using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

public sealed class WebCertificateRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    private static WebCertificateStateDto State(bool selfSigned, int daysLeft) => new()
    {
        SelfSigned = selfSigned, Subject = "CN=wilco", Issuer = selfSigned ? "CN=wilco" : "CN=CA", NotAfter = _Now.AddDays(daysLeft), Fingerprint = "AA"
    };

    [TestCase("CN=wilco", "CN=wilco", true)]
    [TestCase("CN=wilco", " cn=WILCO ", true)]
    [TestCase("CN=wilco", "CN=Autorité", false)]
    public void IsSelfSigned_WhenIssuerIsComparedToSubject_ShouldMatchOnlyTheSame(string subject, string issuer, bool expected) =>
        Assert.That(WebCertificateRules.IsSelfSigned(subject, issuer), Is.EqualTo(expected));

    [Test]
    public void Evaluate_WhenNothingWasReported_ShouldRaiseNothing() => Assert.That(WebCertificateRules.Evaluate(null, _Now, 30), Is.Empty);

    [Test]
    public void Evaluate_WhenSelfSignedAndFarFromExpiry_ShouldRaiseOnlySelfSigned() =>
        Assert.That(WebCertificateRules.Evaluate(State(true, 300), _Now, 30), Is.EqualTo(new[] { WebCertificateFinding.SelfSigned }));

    [Test]
    public void Evaluate_WhenSignedByAnAuthorityAndFarFromExpiry_ShouldRaiseNothing() =>
        Assert.That(WebCertificateRules.Evaluate(State(false, 300), _Now, 30), Is.Empty);

    [TestCase(29, true)]
    [TestCase(30, false)]
    public void Evaluate_WhenNearTheWarningThreshold_ShouldRaiseExpiresSoonBelowIt(int daysLeft, bool raised) =>
        Assert.That(WebCertificateRules.Evaluate(State(false, daysLeft), _Now, 30).Contains(WebCertificateFinding.ExpiresSoon), Is.EqualTo(raised));

    [Test]
    public void Evaluate_WhenExpiredAndSelfSigned_ShouldRaiseBoth() =>
        Assert.That(WebCertificateRules.Evaluate(State(true, -1), _Now, 30), Is.EqualTo(new[] { WebCertificateFinding.SelfSigned, WebCertificateFinding.Expired }));

    [TestCase(true, true, "AA", false, WebCertificateReport.Wait)]
    [TestCase(true, true, null, false, WebCertificateReport.Send)]
    [TestCase(true, true, "BB", false, WebCertificateReport.Send)]
    [TestCase(true, false, null, false, WebCertificateReport.Wait)]
    [TestCase(false, false, "AA", false, WebCertificateReport.Clear)]
    [TestCase(false, false, null, false, WebCertificateReport.Clear)]
    [TestCase(false, false, null, true, WebCertificateReport.Wait)]
    public void Report_WhenNoHttps_ShouldClearState(bool servesHttps, bool hasState, string? sent, bool cleared, WebCertificateReport expected) =>
        Assert.That(WebCertificateRules.NextReport(servesHttps, hasState ? State(true, 300) : null, sent, cleared), Is.EqualTo(expected));
}
