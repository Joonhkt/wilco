using Entities.Localization;
using Wilco.Api.Auth;
using Wilco.Api.Modules.Grafana;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>The audit details of the Loki and Grafana secrets are neutral: read in the person's language, never raw French in
/// English.</summary>
[TestFixture]
public sealed class ObservabiliteAuditDetailTests
{
    private static async Task<AuditContext> CapturedAsync(Func<IAuditService, Task> act)
    {
        AuditContext? captured = null;
        var audit = Substitute.For<IAuditService>();
        audit.LogAsync(Arg.Any<AppUser>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Do<AuditContext?>(c => captured = c)).Returns((string?)null);
        await act(audit);
        return captured!;
    }

    [Test]
    public async Task SetSecret_ShouldAuditNeutralDetail()
    {
        var context = await CapturedAsync(audit => Wilco.Api.Controllers.LokiController.SetSecretCoreAsync(Substitute.For<ILokiCredentialStore>(), audit, AppUser.System, "secret-value", CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(context.Detail, Is.Not.Null, "détail neutre, pas un texte brut");
            Assert.That(context.Detail!.Render(Languages.English), Does.Not.Contain("saisi"));
            Assert.That(context.Detail.Render(Languages.French), Does.Contain("saisi"));
        });
    }

    [Test]
    public async Task SetToken_ShouldAuditNeutralDetail()
    {
        var context = await CapturedAsync(audit => Wilco.Api.Controllers.GrafanaController.SetTokenCoreAsync(Substitute.For<IGrafanaTokenStore>(), audit, AppUser.System, "token-value-123", CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(context.Detail, Is.Not.Null);
            Assert.That(context.Detail!.Render(Languages.English), Does.Not.Contain("saisi"));
        });
    }
}
