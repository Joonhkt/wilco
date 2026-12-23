using System.Globalization;
using System.Security.Claims;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Auth;

/// <summary>
///     Export / Import is open to the "Settings" right of an API token. An import writes accounts, their
///     passwords and their roles (all closed to tokens): it requires a person's session; checking a file and reading the summary stay open.
/// </summary>
[TestFixture]
public sealed class ConfigurationNotByTokenTests
{
    [Test]
    public void Import_WhenCalledByAnApiToken_ShouldBeRefusedWithItsMessage()
    {
        var refusal = AccountsNotByTokenTests.Run(Action(nameof(ConfigurationTransferController.ImportAsync)), PersonalTokenAuthenticationHandler.SchemeName);

        Assert.Multiple(() =>
        {
            Assert.That(refusal?.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
            Assert.That(refusal?.Message, Is.EqualTo(Messages.Error_ApiToken_NoImport));
        });
    }

    [Test]
    public void Import_WhenCalledFromAPersonSession_ShouldPass() =>
        Assert.That(AccountsNotByTokenTests.Run(Action(nameof(ConfigurationTransferController.ImportAsync)), "Cookies"), Is.Null);

    [TestCase(nameof(ConfigurationTransferController.GetAsync))]
    [TestCase(nameof(ConfigurationTransferController.VerifyAsync))]
    public void Read_WhenCalledByAnApiToken_ShouldStayOpen(string action) =>
        Assert.That(AccountsNotByTokenTests.Run(Action(action), PersonalTokenAuthenticationHandler.SchemeName), Is.Null);

    /// <summary>Secrets (encrypted with a password chosen by the caller) or full database: all secrets would leave in a single call.</summary>
    [TestCase(ConfigurationSecrets.Encrypted, false)]
    [TestCase(ConfigurationSecrets.Encrypted, true)]
    [TestCase(ConfigurationSecrets.Excluded, true)]
    public async Task Export_WhenATokenAsksForSecretsOrTheDatabase_ShouldBeRefusedBeforeTheService(ConfigurationSecrets secrets, bool database)
    {
        var transfer = Substitute.For<IConfigurationTransferService>();
        var controller = Controller(transfer, PersonalTokenAuthenticationHandler.SchemeName);

        var refusal = await Assert.ThrowsAsync<ApiException>(() =>
            controller.ExportAsync(new ConfigurationExportRequest { Parts = ["users"], Secrets = secrets, Database = database, Password = "un-mot-de-passe-long" }, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(refusal?.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
            Assert.That(refusal?.Message, Is.EqualTo(Messages.Error_ApiToken_NoSecretExport));
            Assert.That(transfer.ReceivedCalls(), Is.Empty);
        });
    }

    [TestCase(PersonalTokenAuthenticationHandler.SchemeName, ConfigurationSecrets.Excluded)]
    [TestCase("Cookies", ConfigurationSecrets.Encrypted)]
    public async Task Export_WhenWithoutSecretsOrFromAPersonSession_ShouldReachTheService(string scheme, ConfigurationSecrets secrets)
    {
        var transfer = Substitute.For<IConfigurationTransferService>();
        var request = new ConfigurationExportRequest { Parts = ["users"], Secrets = secrets, Password = "un-mot-de-passe-long" };

        await Controller(transfer, scheme).ExportAsync(request, CancellationToken.None);

        await transfer.Received(1).ExportAsync(request, Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public void SecretExportMessage_ShouldExistInFrenchAndEnglish() =>
        Assert.Multiple(() =>
        {
            Assert.That(Messages.ResourceManager.GetString(nameof(Messages.Error_ApiToken_NoSecretExport), CultureInfo.GetCultureInfo("fr")),
                Is.EqualTo("Une clé n'exporte ni les secrets ni la base : passez par l'interface, ou exportez sans les secrets."));
            Assert.That(Messages.ResourceManager.GetString(nameof(Messages.Error_ApiToken_NoSecretExport), CultureInfo.GetCultureInfo("en")),
                Is.EqualTo("A key exports neither secrets nor the database: use the interface, or export without secrets."));
        });

    private static ConfigurationTransferController Controller(IConfigurationTransferService transfer, string scheme) =>
        new(transfer, Substitute.For<ICurrentUserAccessor>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "alice")], scheme)) }
            }
        };

    private static System.Reflection.MethodInfo Action(string name) => typeof(ConfigurationTransferController).GetMethod(name)!;
}
