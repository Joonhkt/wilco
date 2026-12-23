using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Defects from the profiles round (pass 2, continued): stored texts rendered in the language of whoever reads them.</summary>
[TestFixture]
public sealed class QualificationPf2bTests
{
    private static string?[] InEnglish(Func<string?[]> read) => LanguageScope.Render(Languages.English, read);

    [Test]
    public void HealthFix_WhenTheDiagnosisWasCachedInFrench_ShouldShowTheGestureAndCauseInEnglish()
    {
        var stored = LanguageScope.Render(Languages.French, () => new HealthFixDto
        {
            Check = "backups-late", Cause = Messages.Sante_Fix_Backup_Nothing, Gesture = Messages.Sante_Fix_Backup_Gesture, Blocker = Messages.Sante_Fix_Backup_Nothing
        });
        var expected = LanguageScope.Render(Languages.English, () => new[] { Messages.Sante_Fix_Backup_Nothing, Messages.Sante_Fix_Backup_Gesture, Messages.Sante_Fix_Backup_Nothing });

        var shown = InEnglish(() => [stored.Cause, stored.Gesture, stored.Blocker]);

        Assert.That(shown, Is.EqualTo(expected));
    }

    [Test]
    public void ClientHistory_WhenTheEntryWasWrittenInFrench_ShouldShowItInEnglish()
    {
        static string Denied() => string.Format(CultureInfo.CurrentCulture, Messages.ClientDeploy_Error_Denied, "lab");
        var stored = LanguageScope.Render(Languages.French, () => new ClientHistoryEntryDto { Title = Messages.Sante_Fix_Backup_Gesture, Detail = Denied(), Status = Denied() });
        var expected = LanguageScope.Render(Languages.English, () => new[] { Messages.Sante_Fix_Backup_Gesture, Denied(), Denied() });

        var shown = InEnglish(() => [stored.Title, stored.Detail, stored.Status]);

        Assert.That(shown, Is.EqualTo(expected));
    }

    [Test]
    public void ReverseProxyReading_WhenTheReasonWasStoredInFrench_ShouldShowItInEnglish()
    {
        static string Refused() => string.Format(CultureInfo.CurrentCulture, Messages.Proxy_AccessDenied.Replace("{app}", "wilco", StringComparison.Ordinal), "HAProxy test", "wilco-ro");
        var proxy = new ReverseProxyDto { Id = "p", Name = "HAProxy test", Address = "10.0.0.1" };
        var stored = LanguageScope.Render(Languages.French, () => new ReverseProxyReadingDto { Proxy = proxy, Error = Refused() });

        var shown = InEnglish(() => [stored.Error]);

        Assert.That(shown, Is.EqualTo(LanguageScope.Render(Languages.English, () => new[] { Refused() })));
    }

    [Test]
    public void IntegrationLastTest_WhenTheMessageWasStoredInFrench_ShouldShowItInEnglish()
    {
        static string Timeout() => string.Format(CultureInfo.CurrentCulture, Messages.Error_Connector_Timeout, "Guacamole", 10);
        var stored = LanguageScope.Render(Languages.French, () => new IntegrationDto { LastTestMessage = Timeout() });

        var shown = InEnglish(() => [stored.LastTestMessage]);

        Assert.That(shown, Is.EqualTo(LanguageScope.Render(Languages.English, () => new[] { Timeout() })));
    }

    [Test]
    public void DockerJobTitle_WhenStoredInFrench_ShouldRenderTheEnglishStackTemplate()
    {
        static string Title() => DockerRules.JobTitle(DockerTargetKind.Stack, "tools", DockerAction.Restart, "docker-1");
        var stored = LanguageScope.Render(Languages.French, Title);
        var english = LanguageScope.Render(Languages.English, Title);

        var shown = LanguageScope.Render(Languages.English, () => ResourceTexts.InViewerLanguage(stored));

        Assert.That(shown, Is.EqualTo(english));
    }

    [Test]
    public void MailTitle_WhenTheProtectionCountsFewerVmsThanProxmoxLists_ShouldUseTheProtectionCount()
    {
        var view = new ReportView
        {
            Now = DateTimeOffset.UnixEpoch.AddDays(30),
            Data = new ReportDataDto
            {
                Datacenters = [new ReportPlaceDto("dc1", "Paris", false)],
                GuestCounts = new Dictionary<string, int> { ["dc1"] = 26 },
                Protection = new BackupProtection(16, 10, 1, 48)
            }
        };

        var text = ReportMailRender.Render(view, ReportMailRender.DefaultLayout, false, null, null).Text;

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("16 VM"));
            Assert.That(text, Does.Not.Contain("26 VM"));
        });
    }
}
