using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Suggestions: removal of a firewall profile, pasted private key, displayed %.</summary>
[TestFixture]
public sealed class FirewallProfileKeyAndPercentTests
{
    [Test]
    public void RemovalPlan_WhenTwoProfilesAndHandWrittenRulesArePosed_ShouldDeleteOnlyTheRulesMarkedByTheProfile()
    {
        FirewallRuleDto Rule(int pos, string? comment) => new() { Pos = pos, Action = "ACCEPT", Proto = "tcp", Dport = "80", Comment = comment };
        var current = new[]
        {
            Rule(0, FirewallProfileRules.MarkedComment("web", "http")), Rule(1, "à la main"), Rule(2, FirewallProfileRules.MarkedComment("ssh", "ssh")), Rule(3, FirewallProfileRules.MarkedComment("web", "https"))
        };

        var plan = FirewallProfileRules.RemovalPlan(current, "web");

        Assert.Multiple(() =>
        {
            Assert.That(plan.Deletes, Is.EqualTo(new[] { 3, 0 }), "de la plus haute à la plus basse");
            Assert.That(plan.Adds, Is.Empty);
            Assert.That(plan.Result.Select(r => r.Comment), Is.EqualTo(new[] { "à la main", FirewallProfileRules.MarkedComment("ssh", "ssh") }), "les autres gardent leur ordre");
            Assert.That(FirewallProfileRules.RemovalPlan(current, "absent").RulesUnchanged, Is.True, "rien à retirer : rien d'écrit");
        });
    }

    [Test]
    public void SshPublicKey_WhenAPrivateKeyIsPasted_ShouldSaySoPrecisely()
    {
        const string privateKey = "-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1rZXktdjEAAAAA\n-----END OPENSSH PRIVATE KEY-----";

        Assert.Multiple(() =>
        {
            Assert.That(CloudInitRules.IsPrivateKey(privateKey), Is.True);
            Assert.That(CloudInitRules.PersonalKeyRefusal(privateKey), Is.EqualTo(Messages.SshKey_PrivateKeyPasted));
            Assert.That(ProxmoxValidator.SshPublicKey(privateKey), Is.EqualTo(Messages.SshKey_PrivateKeyPasted));
            Assert.That(CloudInitRules.IsPrivateKey("ssh-ed25519 AAAAC3Nza moi@poste"), Is.False);
            Assert.That(ProxmoxValidator.SshPublicKey("n'importe quoi"), Is.EqualTo(Messages.Validation_SshKey), "le message générique reste pour le reste");
        });
    }

    [Test]
    public void WholePercentOf100_WhenAValueIsAlreadyInPercent_ShouldFormatItLikeEveryOtherPercent()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DisplayFormat.WholePercentOf100(28), Is.EqualTo(DisplayFormat.WholePercent(0.28)));
            Assert.That(DisplayFormat.WholePercentOf100(120), Is.EqualTo(DisplayFormat.WholePercent(1.2, clamp: false)), "au-delà de 100 % : pas borné");
        });
    }
}
