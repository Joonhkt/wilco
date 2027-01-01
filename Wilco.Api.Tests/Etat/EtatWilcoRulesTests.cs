using Entities.Models;
using Entities.Services;
using Wilco.Api.Hubs;
using Wilco.Api.Portail;

namespace Wilco.Api.Tests.Etat;

/// <summary>State page of wilco: levels of the lines, silence of a connector, due dates, alerts, measurements of the portal link and of sessions.</summary>
[TestFixture]
public sealed class EtatWilcoRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _Mute = TimeSpan.FromMinutes(2);

    private static EtatPieceDto Connector(string id, EtatNiveau level, DateTimeOffset? last = null, DateTimeOffset? cert = null, bool local = false) => new()
    {
        Id = "connector:" + id, Kind = EtatPieceKind.Connector, Name = id, Level = level, LastContact = last, CertificateExpires = cert, Local = local
    };

    [TestCase(true, 20L, EtatNiveau.Ok)]
    [TestCase(true, 500L, EtatNiveau.Ok)]
    [TestCase(true, 501L, EtatNiveau.Slow)]
    [TestCase(false, 1L, EtatNiveau.Down)]
    public void LinkLevel_WhenPingAgainstThreshold_ShouldGiveTheLine(bool reachable, long ping, EtatNiveau expected) =>
        Assert.That(EtatWilcoRules.LinkLevel(reachable, ping, 500), Is.EqualTo(expected));

    [Test]
    public void LinkLevel_WhenNoPingMeasured_ShouldStayOk() => Assert.That(EtatWilcoRules.LinkLevel(true, null, 500), Is.EqualTo(EtatNiveau.Ok));

    [Test]
    public void IsSilent_WhenTunnelOpen_ShouldNeverBeSilent() =>
        Assert.That(EtatWilcoRules.IsSilent(true, _Now.AddHours(-5), _Now, _Mute), Is.False);

    [Test]
    public void IsSilent_WhenCutForLessThanTheThreshold_ShouldNotBeSilentYet() =>
        Assert.That(EtatWilcoRules.IsSilent(false, _Now.AddSeconds(-119), _Now, _Mute), Is.False);

    [Test]
    public void IsSilent_WhenCutForTheThresholdOrNeverSeen_ShouldBeSilent() =>
        Assert.Multiple(() =>
        {
            Assert.That(EtatWilcoRules.IsSilent(false, _Now.AddSeconds(-120), _Now, _Mute), Is.True);
            Assert.That(EtatWilcoRules.IsSilent(false, null, _Now, _Mute), Is.True);
        });

    [Test]
    public void DaysLeft_WhenExpiryKnown_ShouldCountWholeDaysAndGoNegativeWhenExpired() =>
        Assert.Multiple(() =>
        {
            Assert.That(EtatWilcoRules.DaysLeft(_Now.AddDays(5).AddHours(3), _Now), Is.EqualTo(5));
            Assert.That(EtatWilcoRules.DaysLeft(_Now.AddHours(-1), _Now), Is.EqualTo(-1));
            Assert.That(EtatWilcoRules.DaysLeft(null, _Now), Is.Null);
        });

    [TestCase("PostgreSQL 17.2 (Debian 17.2-1.pgdg120+1) on x86_64-pc-linux-gnu", "17.2")]
    [TestCase("PostgreSQL 16 on aarch64", "16")]
    [TestCase("autre chose", null)]
    public void PostgresVersion_WhenBanner_ShouldGiveTheNumber(string banner, string? expected) =>
        Assert.That(EtatWilcoRules.PostgresVersion(banner), Is.EqualTo(expected));

    [Test]
    public void Alerts_WhenAnAuditLineWasNotWritten_ShouldSaySinceWhen()
    {
        var alert = EtatWilcoRules.Alerts([], [], new EtatChaine(true, null), _Now, _Mute, 14, auditFailedAt: _Now.AddMinutes(-3)).Single();

        Assert.That((alert.Kind, alert.Severity, alert.At), Is.EqualTo((EtatAlerteKind.AuditNotWritten, HealthSeverity.Critical, (DateTimeOffset?)_Now.AddMinutes(-3))));
    }

    [Test]
    public void Alerts_WhenAllHealthy_ShouldBeEmpty() =>
        Assert.That(EtatWilcoRules.Alerts([Connector("prod-1", EtatNiveau.Ok, _Now, _Now.AddDays(30))], [], new EtatChaine(true, null), _Now, _Mute, 14), Is.Empty);

    [Test]
    public void Alerts_WhenProdServedByTheLocalConnector_ShouldWarnWithTheDatacenterNamesSorted()
    {
        var alerts = EtatWilcoRules.Alerts([Connector("local", EtatNiveau.Ok, local: true)], ["prod-b", "Prod-a"], null, _Now, _Mute, 14);

        Assert.That(alerts, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(alerts[0].Kind, Is.EqualTo(EtatAlerteKind.ProdWithoutIsolation));
            Assert.That(alerts[0].Severity, Is.EqualTo(HealthSeverity.Warning));
            Assert.That(alerts[0].Subject, Is.EqualTo("Prod-a, prod-b"));
        });
    }

    [Test]
    public void Alerts_WhenConnectorCutLongerThanTheThreshold_ShouldGiveMinutesAndLastContact()
    {
        var last = _Now.AddMinutes(-4);
        var alerts = EtatWilcoRules.Alerts([Connector("prod-3", EtatNiveau.Down, last)], [], null, _Now, _Mute, 14);

        Assert.That(alerts, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(alerts[0].Kind, Is.EqualTo(EtatAlerteKind.ConnectorSilent));
            Assert.That(alerts[0].PieceId, Is.EqualTo("connector:prod-3"));
            Assert.That(alerts[0].Value, Is.EqualTo(4));
            Assert.That(alerts[0].At, Is.EqualTo(last));
        });
    }

    [Test]
    public void Alerts_WhenConnectorJustReconnecting_ShouldNotAlertYet() =>
        Assert.That(EtatWilcoRules.Alerts([Connector("prod-3", EtatNiveau.Down, _Now.AddSeconds(-30))], [], null, _Now, _Mute, 14), Is.Empty);

    [Test]
    public void Alerts_WhenLocalConnector_ShouldNeverBeSilent() =>
        Assert.That(EtatWilcoRules.Alerts([Connector("local", EtatNiveau.Down, null, local: true)], [], null, _Now, _Mute, 14), Is.Empty);

    [Test]
    public void Alerts_WhenCertificateNearOrPastExpiry_ShouldWarnThenBecomeCritical()
    {
        var alerts = EtatWilcoRules.Alerts(
            [Connector("a", EtatNiveau.Ok, _Now, _Now.AddDays(5)), Connector("b", EtatNiveau.Ok, _Now, _Now.AddDays(-2)), Connector("c", EtatNiveau.Ok, _Now, _Now.AddDays(15))],
            [], null, _Now, _Mute, 14);

        Assert.That(alerts.Select(a => (a.PieceId, a.Severity, a.Value)), Is.EqualTo(new (string?, HealthSeverity, long?)[]
        {
            ("connector:a", HealthSeverity.Warning, 5), ("connector:b", HealthSeverity.Critical, 0)
        }));
    }

    [Test]
    public void Alerts_WhenChainBroken_ShouldBeCriticalWithTheLine()
    {
        var alerts = EtatWilcoRules.Alerts([], [], new EtatChaine(false, 18_402), _Now, _Mute, 14);

        Assert.That(alerts.Single(), Has.Property(nameof(EtatAlerteDto.Kind)).EqualTo(EtatAlerteKind.AuditChainBroken)
            .And.Property(nameof(EtatAlerteDto.Severity)).EqualTo(HealthSeverity.Critical).And.Property(nameof(EtatAlerteDto.Value)).EqualTo(18_402L));
    }

    [Test]
    public void Alerts_WhenChainUnknown_ShouldNotAlertOnADoubt() =>
        Assert.That(EtatWilcoRules.Alerts([], [], null, _Now, _Mute, 14), Is.Empty);

    [Test]
    public void Alerts_WhenThePortalHasNotExchangedForTheThreshold_ShouldSayItIsSilent()
    {
        var five = TimeSpan.FromMinutes(5);
        var start = _Now.AddHours(-2);

        EtatPieceDto Portal(DateTimeOffset? last) => new() { Id = "portal", Kind = EtatPieceKind.Portal, Name = "portal", LastContact = last };

        var silent = EtatWilcoRules.Alerts([Portal(_Now.AddMinutes(-9))], [], null, _Now, _Mute, 14, null, null, five, start);
        // Link open but no more successful exchange: mute too; a recent exchange, or no threshold set: nothing.
        Assert.Multiple(() =>
        {
            Assert.That(silent.Single(), Has.Property(nameof(EtatAlerteDto.Kind)).EqualTo(EtatAlerteKind.PortalSilent)
                .And.Property(nameof(EtatAlerteDto.Severity)).EqualTo(HealthSeverity.Warning).And.Property(nameof(EtatAlerteDto.Value)).EqualTo(9L)
                .And.Property(nameof(EtatAlerteDto.At)).EqualTo(_Now.AddMinutes(-9)));
            Assert.That(EtatWilcoRules.Alerts([Portal(_Now.AddMinutes(-4))], [], null, _Now, _Mute, 14, null, null, five, start), Is.Empty);
            Assert.That(EtatWilcoRules.Alerts([Portal(_Now.AddMinutes(-90))], [], null, _Now, _Mute, 14), Is.Empty, "pas de seuil : pas d'alerte");
            Assert.That(EtatWilcoRules.Alerts([], [], null, _Now, _Mute, 14, null, null, five, start), Is.Empty, "portail non configuré");
            // Never any exchange: counted from the core's startup (3 min: nothing; 7 min: alert without a last exchange time).
            Assert.That(EtatWilcoRules.Alerts([Portal(null)], [], null, _Now, _Mute, 14, null, null, five, _Now.AddMinutes(-3)), Is.Empty);
            var never = EtatWilcoRules.Alerts([Portal(null)], [], null, _Now, _Mute, 14, null, null, five, _Now.AddMinutes(-7)).Single();
            Assert.That((never.Value, never.At), Is.EqualTo((7L, (DateTimeOffset?)null)));
        });
    }

    [Test]
    public void Alerts_WhenOnlyTheAuditKeyChanged_ShouldRaiseTheDedicatedCriticalAlertAlone()
    {
        var keyOnly = EtatWilcoRules.Alerts([], [], new EtatChaine(false, null, KeyChanged: true, OtherBreaks: false), _Now, _Mute, 14);
        var both = EtatWilcoRules.Alerts([], [], new EtatChaine(false, 989, KeyChanged: true, OtherBreaks: true), _Now, _Mute, 14);

        Assert.Multiple(() =>
        {
            Assert.That(keyOnly.Select(a => (a.Kind, a.Severity)), Is.EqualTo(new[] { (EtatAlerteKind.AuditKeyChanged, HealthSeverity.Critical) }));
            Assert.That(both.Select(a => a.Kind), Is.EqualTo(new[] { EtatAlerteKind.AuditKeyChanged, EtatAlerteKind.AuditChainBroken }));
            Assert.That(both[1].Value, Is.EqualTo(989));
        });
    }

    [Test]
    public void Alerts_WhenSeveral_ShouldKeepTheOrderProdSilentCertificateChain()
    {
        var alerts = EtatWilcoRules.Alerts([Connector("x", EtatNiveau.Down, _Now.AddMinutes(-9), _Now.AddDays(1))], ["p"], new EtatChaine(false, null), _Now, _Mute, 14);

        Assert.That(alerts.Select(a => a.Kind), Is.EqualTo(new[]
        {
            EtatAlerteKind.ProdWithoutIsolation, EtatAlerteKind.ConnectorSilent, EtatAlerteKind.CertificateExpiring, EtatAlerteKind.AuditChainBroken
        }));
    }

    [Test]
    public void EtatLienPortail_WhenOpenedExchangedThenCut_ShouldKeepTheLastMeasures()
    {
        var time = new FakeTime(_Now);
        var state = new EtatLienPortail(time);
        state.Configurer("portail.example.com");
        state.Ouvert(_Now.AddDays(5));
        time.Now = _Now.AddSeconds(2);
        state.Echange(TimeSpan.FromMilliseconds(9));
        var open = state.Lire();
        Assert.That((open.Connecte, open.Ping), Is.EqualTo((true, (TimeSpan?)TimeSpan.FromMilliseconds(9))));

        state.Coupe();
        var cut = state.Lire();

        Assert.Multiple(() =>
        {
            Assert.That(cut.Configure, Is.True);
            Assert.That(cut.Connecte, Is.False);
            Assert.That(cut.DernierEchange, Is.EqualTo(_Now.AddSeconds(2)));
            Assert.That(cut.Echeance, Is.EqualTo(_Now.AddDays(5)));
        });
    }

    [Test]
    public void ConnexionsActives_WhenConnectionsComeAndGo_ShouldCountThem()
    {
        var connections = new ConnexionsActives();
        connections.Ajouter("a");
        connections.Ajouter("b");
        connections.Ajouter("a");
        connections.Retirer("b");
        connections.Retirer("inconnu");

        Assert.That(connections.Nombre, Is.EqualTo(1));
    }

    private sealed class FakeTime(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
