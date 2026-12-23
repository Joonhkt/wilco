using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     MCP writes of the lab, settings and shared parts: settings, quotas, notification rule merged with the
///     current values (an omitted value is kept), rows written as text read as the screen understands them.
/// </summary>
[TestFixture]
[SetCulture("fr-FR")]
[SetUICulture("fr-FR")]
public sealed class InfraMcpRulesEcrLaboTests
{
    [Test]
    public void Merge_WhenValuesAreOmittedOrEmptied_ShouldKeepOrClearThem()
    {
        var settings = new LaboSettingsDto { DatacenterId = "dc", Pool = "labo", Storage = "ceph", VlanTag = 30, ShutdownHour = 20 };
        var quotas = new List<LaboQuotaDto> { new() { Profile = "a", MaxDays = 30, IsDefault = true }, new() { Profile = "b", MaxDays = 10 } };
        var rule = new NotificationRuleDto { EventId = "e", Health = true, Systems = [IntegrationType.Smtp], Threshold = 5 };

        var kept = InfraMcpRules.MergeLaboSettings(settings, new InfraMcpRules.LaboSettingsChanges { ShutdownHour = 22 });
        var cleared = InfraMcpRules.MergeLaboSettings(settings, new InfraMcpRules.LaboSettingsChanges { Storage = " ", VlanTag = 0 });
        var quota = InfraMcpRules.MergeLaboQuota(quotas, "a", null, null, 12);
        var tuned = InfraMcpRules.MergeNotificationRule(rule, null, true, null, null, ["w1"], null, false);
        var reset = InfraMcpRules.MergeNotificationRule(rule, null, null, null, [], null, 9, true);

        Assert.Multiple(() =>
        {
            Assert.That((kept.ShutdownHour, kept.Storage, kept.VlanTag, kept.Pool), Is.EqualTo((22, "ceph", 30, "labo")));
            Assert.That((cleared.Storage, cleared.VlanTag, cleared.ShutdownHour), Is.EqualTo(((string?)null, (int?)null, 20)));
            Assert.That(quota.Single(q => q.Profile == "a"), Has.Property(nameof(LaboQuotaDto.MaxDays)).EqualTo(12).And.Property(nameof(LaboQuotaDto.IsDefault)).False);
            Assert.That(quota.Single(q => q.Profile == "b").MaxDays, Is.EqualTo(10), "les autres rôles ne bougent pas");
            Assert.That((tuned.Health, tuned.Report, tuned.Systems, tuned.Webhooks, tuned.Threshold), Is.EqualTo((true, true, rule.Systems, new[] { "w1" }, (int?)5)));
            Assert.That((reset.Systems, reset.Threshold), Is.EqualTo((Array.Empty<IntegrationType>(), (int?)null)), "seuil par défaut demandé");
        });
    }

    [Test]
    public void Lines_WhenWrittenAsText_ShouldBeReadOrRefusedWithTheBadLine()
    {
        var vms = InfraMcpRules.LaboModelVms(["9000:serveur", " 9001 : poste client ", ""]);
        var noRole = InfraMcpRules.LaboModelVms(["9000"]);
        var emptyRole = InfraMcpRules.LaboModelVms(["9000: "]);
        var badVm = InfraMcpRules.LaboModelVms(["neuf mille"]);
        var probes = InfraMcpRules.ProbeMigrationItems(["12:acme"]);
        var badProbe = InfraMcpRules.ProbeMigrationItems(["12"]);
        var systems = InfraMcpRules.NotificationSystems(["teams", "Smtp", "TEAMS"]);
        var badSystem = InfraMcpRules.NotificationSystems(["Sms"]);

        Assert.Multiple(() =>
        {
            Assert.That(vms.Vms!.Select(v => (v.TemplateVmId, v.Role)), Is.EqualTo(new[] { (9000, "serveur"), (9001, "poste client") }));
            Assert.That(noRole.Error, Does.Contain("9000").And.Contain("9000:"), "le rôle est obligatoire, comme à l'écran");
            Assert.That(emptyRole.Error, Does.Contain("9000"));
            Assert.That(badVm.Error, Does.Contain("neuf mille"));
            Assert.That(probes.Items!.Single(), Is.EqualTo(new ProbeMigrationChoice(12, "acme")));
            Assert.That(badProbe.Error, Does.Contain("12"));
            Assert.That(systems.Systems, Is.EqualTo(new[] { IntegrationType.Teams, IntegrationType.Smtp }), "doublons retirés, casse libre");
            Assert.That(badSystem.Error, Does.Contain("Sms").And.Contain("Odoo"));
        });
    }
}
