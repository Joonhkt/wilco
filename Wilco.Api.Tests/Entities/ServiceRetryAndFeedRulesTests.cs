using System.Net;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Integrations;

namespace Wilco.Api.Tests.Entities;

/// <summary>PO decisions on the services reread: pure rules (report mail, trash, vulnerabilities, wall links).</summary>
[TestFixture]
public sealed class ServiceRetryAndFeedRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 16, 8, 0, 0, TimeSpan.Zero);

    private static bool Failed(string outcome) => outcome.StartsWith("failed", StringComparison.Ordinal);

    [Test]
    public void CapacityPreviewable_WhenOneDatacenterWasUnreadable_ShouldServeTheIncompleteRead()
    {
        var read = new ReportDataDto { Capacity = [new ReportCapacityData("dc", [])] };

        Assert.Multiple(() =>
        {
            Assert.That(ReportMailRender.CapacityPreviewable(true, read with { CapacityIncomplete = true }), Is.True, "le bloc dit « incomplet »");
            Assert.That(ReportMailRender.CapacityPreviewable(true, read), Is.True);
            Assert.That(ReportMailRender.CapacityPreviewable(true, new ReportDataDto()), Is.False, "rien lu : relu");
            Assert.That(ReportMailRender.CapacityPreviewable(false, read), Is.False, "pas demandée");
        });
    }

    [Test]
    public void NextAttempt_WhenTheSendFailed_ShouldRetryAfterThePauseUpToTheLimit()
    {
        const string Slot = "2026-11-16T08";
        var pause = TimeSpan.FromMinutes(15);

        Assert.Multiple(() =>
        {
            Assert.That(ReportMailRules.NextAttempt(Slot, [], Failed, 3, pause, _Now), Is.EqualTo(Slot), "premier essai : la clé du créneau");
            Assert.That(ReportMailRules.NextAttempt(Slot, [("failed: smtp", _Now.AddMinutes(-16))], Failed, 3, pause, _Now), Is.EqualTo(Slot + "#2"));
            Assert.That(ReportMailRules.NextAttempt(Slot, [("failed: smtp", _Now.AddMinutes(-5))], Failed, 3, pause, _Now), Is.Null, "pause pas finie");
            Assert.That(ReportMailRules.NextAttempt(Slot, [("failed: a", _Now.AddMinutes(-40)), ("failed: b", _Now.AddMinutes(-20))], Failed, 3, pause, _Now),
                Is.EqualTo(Slot + "#3"));
            Assert.That(ReportMailRules.NextAttempt(Slot, [("failed: a", _Now.AddHours(-1)), ("failed: b", _Now.AddMinutes(-40)), ("failed: c", _Now.AddMinutes(-20))],
                Failed, 3, pause, _Now), Is.Null, "3 essais faits");
            Assert.That(ReportMailRules.NextAttempt(Slot, [("failed: a", _Now.AddMinutes(-40)), ("sent", _Now.AddMinutes(-20))], Failed, 3, pause, _Now), Is.Null,
                "envoyé : jamais un deuxième mail");
            Assert.That(ReportMailRules.NextAttempt(Slot, [("running", _Now.AddHours(-1))], Failed, 3, pause, _Now), Is.Null, "en cours");
            Assert.That(ReportMailRules.IsAttemptOf(Slot + "#2", Slot) && ReportMailRules.IsAttemptOf(Slot, Slot) && !ReportMailRules.IsAttemptOf("2026-11-09T08", Slot),
                Is.True);
        });
    }

    [Test]
    public void FunctionOf_WhenTheKindIsAFirewallProfileOrASchedule_ShouldAskTheFunctionOfItsPage()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TrashRules.FunctionOf(TrashKinds.FirewallProfile), Is.EqualTo(((string, bool)?)(Capabilities.NodesMaintenance, true)), "sur tout, comme sa page");
            Assert.That(TrashRules.FunctionOf(TrashKinds.ActionSchedule), Is.EqualTo(((string, bool)?)(Capabilities.NodesMaintenance, false)), "sur son datacenter");
            Assert.That(TrashRules.FunctionOf(TrashKinds.Wall), Is.Null, "le rôle suffit, comme sa page");
        });
    }

    [Test]
    public async Task CreateFeedHandler_WhenAProxyIsConfigured_ShouldUseItAndStillRefuseAPrivateTarget()
    {
        var proxy = new System.Net.WebProxy("http://proxy.example:3128");
        using var handler = WebhookSender.CreateFeedHandler(_ => false, proxy);
        var guard = (DelegatingHandler)handler;
        var inner = (SocketsHttpHandler)guard.InnerHandler!;
        using var client = new HttpClient(handler);

        Assert.That(inner.UseProxy, Is.True, "le proxy système sert de nouveau");
        Assert.That(inner.Proxy, Is.SameAs(proxy));
        Assert.That(async () => await client.GetAsync("http://10.0.0.5/feed"), Throws.TypeOf<HttpRequestException>(), "cible privée refusée avant l'envoi au proxy");
        Assert.That(async () => await client.GetAsync("http://169.254.169.254/latest"), Throws.TypeOf<HttpRequestException>(), "métadonnées");
        await Task.CompletedTask;
    }

    [Test]
    public async Task ResolveFeedAsync_WhenTheHostIsInternal_ShouldOnlyJoinTheAllowedOnes()
    {
        Task<IPAddress[]> Loopback(string host, CancellationToken ct) => Task.FromResult(new[] { IPAddress.Loopback });
        bool Allowed(string host) => OutboundAddressRules.IsAllowedInternal(host, "fake-services, autre");

        var allowed = await WebhookSender.ResolveFeedAsync("fake-services", Loopback, Allowed, CancellationToken.None);

        Assert.That(allowed, Is.EqualTo(new[] { IPAddress.Loopback }));
        Assert.That(async () => await WebhookSender.ResolveFeedAsync("osv.example", Loopback, Allowed, CancellationToken.None), Throws.TypeOf<HttpRequestException>(),
            "un nom hors liste qui pointe sur la boucle");
        Assert.That(async () => await WebhookSender.ResolveFeedAsync("169.254.169.254", Loopback, Allowed, CancellationToken.None), Throws.TypeOf<HttpRequestException>(),
            "métadonnées");
        Assert.That(OutboundAddressRules.IsAllowedInternal("FAKE-SERVICES.", "fake-services") && !OutboundAddressRules.IsAllowedInternal("x", ""), Is.True);
    }

    [Test]
    public void CreatorIdle_WhenATokenBorneCreatorDidNothingForTheDelay_ShouldFlagTheLink()
    {
        var created = _Now.AddDays(-90);

        Assert.Multiple(() =>
        {
            Assert.That(WallLinkRules.CreatorIdle(AccountKind.Entra, _Now.AddDays(-31), created, _Now, 30), Is.True);
            Assert.That(WallLinkRules.CreatorIdle(AccountKind.Configuration, null, created, _Now, 30), Is.True, "aucune activité : la création compte");
            Assert.That(WallLinkRules.CreatorIdle(AccountKind.Entra, _Now.AddDays(-2), created, _Now, 30), Is.False);
            Assert.That(WallLinkRules.CreatorIdle(AccountKind.Entra, null, _Now.AddDays(-3), _Now, 30), Is.False, "lien récent");
            Assert.That(WallLinkRules.CreatorIdle(AccountKind.Local, _Now.AddDays(-300), created, _Now, 30), Is.False, "compte en base : suivi par ses droits");
        });
    }
}
