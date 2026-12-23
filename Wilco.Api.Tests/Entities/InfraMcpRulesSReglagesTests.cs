using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Settings and integrations through MCP: settings one line each, filtered and cut at the limit; settings of an
///     integration merged over the saved ones (omitted = kept, secret included); never the confirmation code of an import.
/// </summary>
[TestFixture]
public sealed class InfraMcpRulesSReglagesTests
{
    private static SettingDto Setting(string key, string group) =>
        new() { Key = key, Group = group, Label = "Libellé " + key, Description = "Longue description", Default = "5", Value = "7" };

    [Test]
    public void SettingsText_WhenEmptyFilteredOrOverTheLimit_ShouldSayNoneKeepTheGroupOrCutAtTheLimit()
    {
        SettingDto[] all = [Setting("a.un", "Santé"), Setting("a.deux", "Santé"), Setting("b.un", "Notifications")];

        Scenarios.Run(
            ("vide", () => Assert.That(InfraMcpRules.SettingsText([], null, 10), Is.EqualTo(global::Entities.Resources.Messages.Mcp_List_Empty))),
            ("groupe", () => Assert.That(InfraMcpRules.SettingsText(all, "notif", 10), Does.Contain("b.un").And.Not.Contain("a.un"))),
            ("sans description", () => Assert.That(InfraMcpRules.SettingsText(all, null, 10), Does.Contain("a.deux").And.Contain("7").And.Not.Contain("Longue description"))),
            ("limite", () => Assert.That(InfraMcpRules.SettingsText(all, null, 1).Split('\n'), Has.Length.EqualTo(2), "une ligne, puis « et 2 de plus »")));
    }

    [Test]
    public void IntegrationRequest_WhenValuesAreOmittedOrGiven_ShouldKeepTheSavedOnesAndRefuseUnknownOptions()
    {
        var saved = new IntegrationDto
        {
            Type = IntegrationType.Smtp, Enabled = true, Url = "smtp.example.com", Port = 587, Username = "it", HasSecret = true,
            Options = new IntegrationOptions { FromAddress = "it@example.com", Security = SmtpSecurity.StartTls }
        };

        Scenarios.Run(
            ("omis gardés", () =>
            {
                var request = InfraMcpRules.IntegrationRequest(saved, null, null, null, null, null, false, null).Request!;
                Assert.That(request is { Enabled: true, Url: "smtp.example.com", Port: 587, Username: "it", Secret: null, ClearSecret: false }, Is.True, "secret omis : celui enregistré");
                Assert.That(request.Options.FromAddress, Is.EqualTo("it@example.com"));
            }),
            ("donnés", () =>
            {
                var request = InfraMcpRules.IntegrationRequest(saved, false, null, 465, null, "neuf", true, """{"FromName":"IT","security":"Ssl"}""").Request!;
                Assert.That(request is { Enabled: false, Port: 465, Secret: "neuf", ClearSecret: false }, Is.True, "un secret donné n'est pas retiré");
                Assert.That(request.Options is { FromName: "IT", FromAddress: "it@example.com", Security: SmtpSecurity.Ssl }, Is.True);
            }),
            ("retiré", () => Assert.That(InfraMcpRules.IntegrationRequest(saved, null, null, null, null, null, true, null).Request!.ClearSecret, Is.True)),
            ("option inconnue", () => Assert.That(InfraMcpRules.IntegrationRequest(saved, null, null, null, null, null, false, """{"nope":1}""").Error, Does.Contain("nope"))),
            ("illisible", () => Assert.That(InfraMcpRules.IntegrationRequest(saved, null, null, null, null, null, false, "[1]").Request, Is.Null)),
            ("code d'import tu", () => Assert.That(InfraMcpRules.TransferText(new ConfigurationImportReportDto { AppVersion = "1.3.0", ConfirmationCode = "CODE-42" }, 10),
                Does.Contain("1.3.0").And.Not.Contain("CODE-42"))));
    }
}
