using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Cause of an unreachable PBS (Health): DNS, port, fingerprint, timeout, token.</summary>
[TestFixture]
public sealed class PbsReachRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Classify_WhenErrorIsKnown_ShouldNameTheCause", Classify_WhenErrorIsKnown_ShouldNameTheCause));

        void Classify_WhenErrorIsKnown_ShouldNameTheCause()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsReachRules.Classify(ApiErrorCodes.ProxmoxUnreachable, "x", "Name or service not known"), Is.EqualTo(PbsReachCause.Dns));
                Assert.That(PbsReachRules.Classify(ApiErrorCodes.ProxmoxUnreachable, "x", "Connection refused"), Is.EqualTo(PbsReachCause.Port));
                Assert.That(PbsReachRules.Classify(ApiErrorCodes.ProxmoxUnreachable, "certificat TLS refusé", null), Is.EqualTo(PbsReachCause.Fingerprint));
                Assert.That(PbsReachRules.Classify(ApiErrorCodes.ProxmoxUnreachable, "délai dépassé", null), Is.EqualTo(PbsReachCause.Timeout));
                Assert.That(PbsReachRules.Classify(ApiErrorCodes.ProxmoxAuthFailed, "401", null), Is.EqualTo(PbsReachCause.Token));
                Assert.That(PbsReachRules.Classify(ApiErrorCodes.ProxmoxError, "autre", null), Is.EqualTo(PbsReachCause.Unknown));
            });
        }
    }
}
