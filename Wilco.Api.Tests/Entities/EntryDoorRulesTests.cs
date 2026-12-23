using Wilco.Connecteur.Proxmox;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class EntryDoorRulesTests
{
    private static readonly string[] Urls = ["https://10.0.0.1:8006", "https://10.0.0.2:8006", "https://pve3.lab.local:8006"];

    [Test]
    public void IsMemberDoor_WhenUrlIsPrimaryOrEnteredFallback_ShouldBeFalse() =>
        Assert.Multiple(() =>
        {
            Assert.That(EntryDoorRules.IsMemberDoor("https://PVE1.lab:8006/", "https://pve1.lab:8006", []), Is.False);
            Assert.That(EntryDoorRules.IsMemberDoor("https://10.0.0.2:8006", "https://pve1.lab:8006", ["https://10.0.0.2:8006/"]), Is.False);
        });

    [Test]
    public void IsMemberDoor_WhenUrlWasAddedFromClusterMembers_ShouldBeTrue() =>
        Assert.That(EntryDoorRules.IsMemberDoor("https://172.29.253.9:8006", "https://pve1.lab:8006", ["https://10.0.0.2:8006"]), Is.True);

    [Test]
    public void CountsForStatus_WhenMemberDoorSilent_ShouldBeFalse() =>
        Assert.That(EntryDoorRules.CountsForStatus("https://172.29.253.9:8006", false, "https://pve1.lab:8006", []), Is.False);

    [Test]
    public void CountsForStatus_WhenMemberDoorAnswers_ShouldBeTrue() =>
        Assert.That(EntryDoorRules.CountsForStatus("https://172.29.253.9:8006", true, "https://pve1.lab:8006", []), Is.True);

    [Test]
    public void CountsForStatus_WhenEnteredFallbackSilent_ShouldBeTrue() =>
        Assert.That(EntryDoorRules.CountsForStatus("https://10.0.0.2:8006", false, "https://pve1.lab:8006", ["https://10.0.0.2:8006"]), Is.True);

    [Test]
    public void Order_WhenNoNodeInMaintenance_ShouldKeepEnteredOrder() =>
        Assert.That(EntryDoorRules.Order(Urls, []), Is.EqualTo(new[] { 0, 1, 2 }));

    [Test]
    public void Order_WhenPrimaryNodeInMaintenance_ShouldPutItLast() =>
        Assert.That(EntryDoorRules.Order(Urls, ["pve1", "10.0.0.1"]), Is.EqualTo(new[] { 1, 2, 0 }));

    [Test]
    public void Order_WhenNodeKnownByShortName_ShouldMatchItsFullName() =>
        Assert.That(EntryDoorRules.Order(["https://pve3.lab.local:8006", "https://10.0.0.2:8006"], ["PVE3"]), Is.EqualTo(new[] { 1, 0 }));

    [Test]
    public void Order_WhenAddressIsPrefixOfAnother_ShouldNotConfuseThem() =>
        Assert.That(EntryDoorRules.Order(["https://10.0.0.11:8006", "https://10.0.0.1:8006"], ["10.0.0.1"]), Is.EqualTo(new[] { 0, 1 }));

    [Test]
    public void Order_WhenSingleUrl_ShouldKeepIt() =>
        Assert.That(EntryDoorRules.Order(["https://10.0.0.1:8006"], ["10.0.0.1"]), Is.EqualTo(new[] { 0 }));

    [Test]
    public void IsOnlyDoor_WhenEveryUrlTargetsTheNode_ShouldBeTrue() =>
        Assert.That(EntryDoorRules.IsOnlyDoor(["https://10.0.0.1:8006", "https://pve1.lab:8006"], ["pve1", "10.0.0.1"]), Is.True);

    [Test]
    public void IsOnlyDoor_WhenAFallbackIsOnAnotherNode_ShouldBeFalse() =>
        Assert.That(EntryDoorRules.IsOnlyDoor(Urls[..2], ["pve1", "10.0.0.1"]), Is.False);

    [Test]
    public void SuggestFallback_WhenOtherNodeKnown_ShouldKeepSchemeAndPortOfPrimary() =>
        Assert.That(EntryDoorRules.SuggestFallback("https://10.0.0.1:8007", [null, "10.0.0.2"]), Is.EqualTo("https://10.0.0.2:8007"));

    [Test]
    public void SuggestFallback_WhenNoOtherAddress_ShouldBeNull() =>
        Assert.That(EntryDoorRules.SuggestFallback("https://10.0.0.1:8006", [null, ""]), Is.Null);

    [TestCase(true, null, true)]
    [TestCase(false, 595, true)]
    [TestCase(false, 596, true)]
    [TestCase(false, 500, false)]
    [TestCase(false, null, false)]
    public void IsTransient_WhenFailureKind_ShouldSayIfWorthRetrying(bool unreachable, int? status, bool expected) =>
        Assert.That(EntryDoorRules.IsTransient(unreachable, status), Is.EqualTo(expected));

    [Test]
    public void Plan_WhenActiveNodeInMaintenance_ShouldTryAnotherNodeFirst()
    {
        var avoided = new List<string>();
        var failover = new EntryFailover(Urls, TimeProvider.System, avoided: () => avoided);
        Assert.That(failover.Plan()[0], Is.EqualTo(0));
        avoided.Add("10.0.0.1");
        Assert.That(failover.Plan(), Is.EqualTo(new[] { 1, 2, 0 }));
    }

    [Test]
    public void IsTransient_WhenProxmoxAnswers595_ShouldBeRetried() =>
        Assert.That(Wilco.Api.Services.JobWaiter.IsTransient(new ProxmoxApiException("PROXMOX_ERROR", "Proxmox « dc » a répondu : Connection refused", 502, 595, null, "dc")), Is.True);

    [Test]
    public void IsTransient_WhenProxmoxAnswers500_ShouldNotBeRetriedAsSilence() =>
        Assert.That(Wilco.Api.Services.JobWaiter.IsTransient(new ProxmoxApiException("PROXMOX_ERROR", "boom", 502, 500, null, "dc")), Is.False);

    [Test]
    public void WaitingText_WhenNodeKnown_ShouldTellRestartAndDelayWithoutTechnicalError()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Wilco.Api.Services.JobWaiter.WaitingText("pve2", 10), Does.Contain("redémarrage de pve2").And.Contain("nouvel essai dans 10 s").And.Not.Contain("refused"));
            Assert.That(Wilco.Api.Services.JobWaiter.WaitingText(null, 10), Does.StartWith("Proxmox injoignable pour l'instant :"));
        });
    }

    [Test]
    public void Current_WhenMaintenanceFinished_ShouldForgetTheNode()
    {
        var active = true;
        var avoidance = new EntryAvoidance();
        avoidance.Set("dc", "pve1", ["pve1", "10.0.0.1"], () => active);
        Assert.That(avoidance.Current("dc"), Is.EquivalentTo(new[] { "pve1", "10.0.0.1" }));
        active = false;
        Assert.That(avoidance.Current("dc"), Is.Empty);
    }

    [Test]
    public void MemberUrls_WhenClusterMembersLearned_ShouldAddVerifiableMembersOnly()
    {
        (string, string)[] members = [("pve1", "10.0.0.1"), ("pve2", "10.0.0.2"), ("pve3", "10.0.0.3")];
        var none = new Dictionary<string, string>();
        var learned = new Dictionary<string, string> { ["10.0.0.3"] = "AA:BB" };
        using var certs = System.Text.Json.JsonDocument.Parse("""
            {"data":[{"filename":"pve-root-ca.pem","fingerprint":"CA"},{"filename":"pve-ssl.pem","fingerprint":"11:22"},
                     {"filename":"pveproxy-ssl.pem","fingerprint":"33:44"}]}
            """);

        Assert.Multiple(() =>
        {
            Assert.That(EntryDoorRules.MemberUrls("https://10.0.0.1:8006", ["https://10.0.0.1:8006", "https://pve2:8006"], members, true, false, true, none),
                Is.EqualTo(new[] { "https://10.0.0.3:8006" }), "CA épinglée : les membres pas déjà saisis");
            Assert.That(EntryDoorRules.MemberUrls("https://10.0.0.1:8006", ["https://10.0.0.1:8006"], members, false, true, true, learned),
                Is.EqualTo(new[] { "https://10.0.0.3:8006" }), "empreinte épinglée : seul le membre à l'empreinte apprise");
            Assert.That(EntryDoorRules.MemberUrls("https://10.0.0.1:8006", ["https://10.0.0.1:8006"], members, false, false, true, learned),
                Is.Empty, "autorités du système : l'adresse IP n'est pas dans le certificat");
            Assert.That(EntryDoorRules.ExpectedFingerprint("10.0.0.3", "PIN", learned), Is.EqualTo("AA:BB"), "membre : sa propre empreinte");
            Assert.That(EntryDoorRules.ExpectedFingerprint("10.0.0.1", "PIN", learned), Is.EqualTo("PIN"), "entrée : l'empreinte épinglée");
            Assert.That(EntryDoorRules.ExpectedFingerprint(null, "PIN", learned), Is.EqualTo("PIN"), "hôte inconnu : l'empreinte épinglée");
            Assert.That(EntryDoorRules.ServedFingerprint(certs.RootElement), Is.EqualTo("33:44"), "pveproxy-ssl.pem d'abord");
            Assert.That(EntryDoorRules.RerouteDoor("https://10.0.0.1:8006", [], ["pve1", "10.0.0.1"], ["10.0.0.2"], true, false, true),
                Is.EqualTo("https://10.0.0.2:8006"), "nœud d'entrée redémarré : un autre membre");
            Assert.That(EntryDoorRules.RerouteDoor("https://10.0.0.1:8006", [], ["pve2", "10.0.0.2"], ["10.0.0.1"], true, false, true),
                Is.Null, "pas le nœud d'entrée : rien à dire");
            Assert.That(EntryDoorRules.RerouteDoor("https://10.0.0.1:8006", [], ["pve1", "10.0.0.1"], ["10.0.0.2"], false, false, true),
                Is.Null, "autorités du système sans URL de secours : seule porte");
        });
    }
}
