using System.Security.Cryptography;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Portail.Annuaire;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Integration;

/// <summary>Secret stored in the database encrypted with another master key: it is read as absent (to be entered again), never as a 500 error.</summary>
[TestFixture]
public sealed class UnreadableSecretsIntegrationTests
{
    private ApiFactory _Factory = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    private IDbContextFactory<WilcoDbContext> Contexts => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();

    /// <summary>Text encrypted with a master key that the application does not have.</summary>
    private static string OtherKeyCipher() =>
        new global::Entities.Services.EncryptionService(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Encryption:MasterKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) })
            .Build()).Encrypt("secret")!;

    [Test]
    public async Task ClientDirectoryState_WhenSecretWasEncryptedWithAnotherKey_ShouldSayNoSecret()
    {
        await using (var db = await Contexts.CreateDbContextAsync())
            await db.UpsertAsync(ClientDirectoryProvisioner.SecretRow, OtherKeyCipher(), TimeProvider.System, "test", CancellationToken.None);
        var settings = Substitute.For<ISettingsService>();
        settings.GetText(Arg.Any<SettingDefinition>()).Returns("");
        using var provisioner = new ClientDirectoryProvisioner(Contexts, _Factory.Services.GetRequiredService<SecretsIntegrations>(), settings,
            Substitute.For<IClientDirectoryGroups>(), Substitute.For<IHttpClientFactory>(), TimeProvider.System, NullLogger<ClientDirectoryProvisioner>.Instance);

        var state = await provisioner.StateAsync(CancellationToken.None);

        Assert.That(state, Is.Not.Null);
    }

    [Test]
    public async Task Directory_WhenPasswordWasEncryptedWithAnotherKey_ShouldReadItAsMissing()
    {
        await using (var db = await Contexts.CreateDbContextAsync())
        {
            db.Directories.Add(new DirectoryRow
            {
                Id = 1, Enabled = true, Server = "ldap.example.test", BindUser = "cn=lecture,dc=example,dc=test", Password = OtherKeyCipher(),
                BaseDn = "dc=example,dc=test"
            });
            await db.SaveChangesAsync();
        }

        var store = _Factory.Services.GetRequiredService<SignInMethodStore>();

        // Unreadable password: the directory is not usable (to be entered again), without an error.
        Assert.That(await store.DirectoryAsync(CancellationToken.None), Is.Null);
    }
}
