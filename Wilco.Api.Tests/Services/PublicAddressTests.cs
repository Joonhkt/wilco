using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Connectors;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;
using Wilco.Api.Services.PublicAddress;

namespace Wilco.Api.Tests.Services;

/// <summary>Application address (Settings › Security): validation, setting before PUBLIC_URL, arming, audit, alerts.</summary>
[TestFixture]
public sealed class PublicAddressTests
{
    [Test]
    public async Task AllRules()
    {
        Scenarios.Run(
            ("Error_WhenAddressIsNotAnHttpsRoot_ShouldRefuse", Error_WhenAddressIsNotAnHttpsRoot_ShouldRefuse),
            ("Effective_WhenSettingIsFilled_ShouldWinOverEnvironment", Effective_WhenSettingIsFilled_ShouldWinOverEnvironment),
            ("Reader_WhenSettingIsEmpty_ShouldFallBackOnPublicUrl", Reader_WhenSettingIsEmpty_ShouldFallBackOnPublicUrl),
            ("Alerts_WhenAddressIsMissing_ShouldCarryTheButtonThatOpensTheWindow", Alerts_WhenAddressIsMissing_ShouldCarryTheButtonThatOpensTheWindow));
        await GenericSettings_WhenKeyIsTheAddress_ShouldRefuse();
        await Controller_WhenNotArmed_ShouldRefuseAndAuditTheRefusal();
        await Service_WhenHostChanges_ShouldAuditWithTheReturnAddressesToUpdate();
        Probe_WhenNonceIsUnknownOrMalformed_ShouldSayNo();
        await Probe_WhenCertificateIsNotSystemTrusted_ShouldAcceptOnlyWilcosOwn();

        void Error_WhenAddressIsNotAnHttpsRoot_ShouldRefuse() => Assert.Multiple(() =>
        {
            foreach (var bad in new[] { "wilco.example.com", "http://wilco.example.com", "https://wilco.example.com/app", "https://wilco.example.com/?a=1",
                         "https://wilco.example.com/#x", "https://user:pw@wilco.example.com", "ftp://wilco.example.com", new string('a', 201) })
                Assert.That(PublicAddressRules.Error(bad), Does.StartWith("Adresse de l'application : "), bad);
            Assert.That(PublicAddressRules.Error("wilco.example.com"), Does.Contain("une adresse complète"), "sans https://");
            Assert.That(PublicAddressRules.Error("http://wilco.example.com"), Does.Contain("https seulement"), "http refusé hors local");
            Assert.That(PublicAddressRules.Error("https://wilco.example.com/app"), Does.Contain("sans chemin ni paramètre"), "pas de chemin");
            foreach (var good in new[] { "", "  ", "https://wilco.example.com", "https://wilco.example.com/", "https://198.51.100.2:8443", "http://localhost:8080" })
                Assert.That(PublicAddressRules.Error(good), Is.Null, good);
            Assert.That(PublicAddressRules.Normalize("https://Wilco.Example.com:8443/"), Is.EqualTo("https://wilco.example.com:8443"));
            Assert.That(SettingRules.Validate(SecuritySettings.PublicAddress, "http://wilco.example.com"), Is.Not.Null, "la même règle côté Paramètres");
        });

        void Effective_WhenSettingIsFilled_ShouldWinOverEnvironment() => Assert.Multiple(() =>
        {
            Assert.That(PublicAddressRules.Effective("https://a.example", "https://b.example"), Is.EqualTo(("https://a.example", PublicAddressSource.Setting)));
            Assert.That(PublicAddressRules.Effective("", " https://b.example "), Is.EqualTo(("https://b.example", PublicAddressSource.Environment)));
            Assert.That(PublicAddressRules.Effective("http://refusee.example", "https://b.example").Source, Is.EqualTo(PublicAddressSource.Environment), "réglage refusé : repli");
            Assert.That(PublicAddressRules.Effective(null, null), Is.EqualTo(((string?)null, PublicAddressSource.None)));
        });

        void Reader_WhenSettingIsEmpty_ShouldFallBackOnPublicUrl()
        {
            var settings = Substitute.For<ISettingsService>();
            settings.GetText(SecuritySettings.PublicAddress).Returns("", "https://reglee.example/");
            var reader = new PublicAddressReader(settings, Options.Create(new NotificationOptions { PublicUrl = "https://env.example" }));

            Assert.Multiple(() =>
            {
                Assert.That(reader.Url, Is.EqualTo("https://env.example"));
                Assert.That(reader.Url, Is.EqualTo("https://reglee.example"), "réglé : il l'emporte aussitôt");
                Assert.That(reader.EnvironmentUrl, Is.EqualTo("https://env.example"));
            });
        }

        async Task GenericSettings_WhenKeyIsTheAddress_ShouldRefuse()
        {
            var settings = Substitute.For<ISettingsService>();
            var controller = new SettingsController(settings, Substitute.For<ICurrentUserAccessor>(), Substitute.For<IPasskeyService>());

            await Assert.ThrowsAsync<ApiException>(() => controller.SetAsync(SecuritySettings.PublicAddress.Key, new SettingUpdateRequest { Value = "https://x.example" }, CancellationToken.None));
            await Assert.ThrowsAsync<ApiException>(() => controller.ResetAsync(SecuritySettings.PublicAddress.Key, CancellationToken.None));
            Assert.That(settings.ReceivedCalls(), Is.Empty, "ni armement ni audit contournés par la ligne générique");
        }

        void Alerts_WhenAddressIsMissing_ShouldCarryTheButtonThatOpensTheWindow()
        {
            var web = Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages");
            Assert.Multiple(() =>
            {
                Assert.That(HealthSolutionRules.For(HealthSolutionRules.PublicUrlMissing)?.Kind, Is.EqualTo(HealthSolutionKind.Go), "Santé : un bouton");
                Assert.That(HealthSolutionRules.GoTarget(HealthSolutionRules.PublicUrlMissing, PublicAddressRules.SettingsLink, null, [])?.Url, Is.EqualTo(PublicAddressRules.SettingsLink));
                foreach (var file in new[] { "Integrations/IntegrationForm.razor", "Settings/EntraAppDialog.razor", "EtatWilco/EtatWilcoPage.razor" })
                    Assert.That(ReadSource(Path.Combine(web, file)), Does.Contain("href=\"@PublicAddressRules.SettingsLink\""), file);
                Assert.That(ReadSource(Path.Combine(web, "Settings", "PublicAddressCard.razor")), Does.Contain("PublicAddressRules.OpenAction"), "le lien ouvre la fenêtre");
            });
        }

        async Task Controller_WhenNotArmed_ShouldRefuseAndAuditTheRefusal()
        {
            var service = Substitute.For<IPublicAddressService>();
            var datacenters = Substitute.For<IDatacenterRepository>();
            datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([new DatacenterRecord { Id = "dc1", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" }]);
            var users = Substitute.For<ICurrentUserAccessor>();
            users.Current.Returns(AppUser.System);
            var audit = Substitute.For<IAuditService>();
            var arming = Substitute.For<IArmingService>();
            var controller = new PublicAddressController(service, datacenters, arming, audit, users);
            var request = new PublicAddressRequest { Url = "https://wilco.example.com" };

            await Assert.ThrowsAsync<ApiException>(() => controller.SetAsync(request, CancellationToken.None));
            await audit.Received(1).LogAsync(AppUser.System, AuditActions.PublicAddressChange, AuditEntityTypes.Setting, SecuritySettings.PublicAddress.Key,
                Arg.Is<AuditContext>(c => !c.Success));
            await service.DidNotReceive().SetAsync(Arg.Any<string?>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>());

            arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(true);
            await controller.SetAsync(request, CancellationToken.None);
            await service.Received(1).SetAsync("https://wilco.example.com", AppUser.System, Arg.Any<CancellationToken>());
        }

        async Task Service_WhenHostChanges_ShouldAuditWithTheReturnAddressesToUpdate()
        {
            var address = Substitute.For<IPublicAddress>();
            address.Url.Returns("https://ancienne.example", "https://nouvelle.example");
            var settings = Substitute.For<ISettingsService>();
            settings.List().Returns([]);
            var signIns = new Connexions([new OidcProvider("p1", SignInProviderKind.Entra, "Microsoft", "t", "https://login", "c", "s", "openid", null, false)]);
            var audit = Substitute.For<IAuditService>();
            var service = new PublicAddressService(address, settings, signIns, Connectors(settings), Substitute.For<IWebCertificateStore>(), audit, TimeProvider.System, NullLogger<PublicAddressService>.Instance, new EndpointUrlRules(true));

            await service.SetAsync("https://Nouvelle.example/", AppUser.System, CancellationToken.None);

            await settings.Received(1).SetAsync(SecuritySettings.PublicAddress.Key, "https://nouvelle.example", AppUser.System, Arg.Any<CancellationToken>());
            await audit.Received(1).LogAsync(AppUser.System, AuditActions.PublicAddressChange, AuditEntityTypes.Setting, SecuritySettings.PublicAddress.Key,
                Arg.Is<AuditContext>(c => c.Success && c.Detail!.Parts[0].Key == nameof(global::Entities.Resources.Messages.AuditText_PublicAddressChangeReturns)
                    && c.Detail.Parts[0].Args!.Any(a => a.ToString().Contains("https://ancienne.example/signin/callback", StringComparison.Ordinal))));
            await Assert.ThrowsAsync<ApiException>(() => service.SetAsync("http://pas-https.example", AppUser.System, CancellationToken.None));
        }

        void Probe_WhenNonceIsUnknownOrMalformed_ShouldSayNo()
        {
            var service = new PublicAddressService(Substitute.For<IPublicAddress>(), Substitute.For<ISettingsService>(), new Connexions([]),
                Connectors(Substitute.For<ISettingsService>()), Substitute.For<IWebCertificateStore>(), Substitute.For<IAuditService>(), TimeProvider.System, NullLogger<PublicAddressService>.Instance, new EndpointUrlRules(true));
            Assert.Multiple(() =>
            {
                Assert.That(service.Answer(new string('a', 32)), Is.False, "défi jamais émis");
                Assert.That(service.Answer("../../etc"), Is.False);
                Assert.That(PublicAddressRules.IsNonce(Convert.ToHexString(new byte[16])), Is.True);
            });
        }

        // The interface's self-signed certificate always made "Test" fail, with advice pointing to a checkbox that does not exist.
        async Task Probe_WhenCertificateIsNotSystemTrusted_ShouldAcceptOnlyWilcosOwn()
        {
            using var own = SelfSigned("wilco.labo");
            using var other = SelfSigned("ailleurs.labo");
            var ownPrint = TlsPlan.FormatFingerprint(own.GetCertHash(System.Security.Cryptography.HashAlgorithmName.SHA256));
            var callback = ((HttpClientHandler)ConnectorHttp.CreatePinnedHandler()).ServerCertificateCustomValidationCallback!;
            bool Validate(System.Security.Cryptography.X509Certificates.X509Certificate2 cert, System.Net.Security.SslPolicyErrors errors, string? pinned)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "https://198.51.100.2:8082/");
                request.Options.Set(ConnectorHttp.OwnFingerprint, pinned);
                return callback(request, cert, null, errors);
            }

            const System.Net.Security.SslPolicyErrors chainAndName = System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors
                | System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch;
            Assert.Multiple(() =>
            {
                Assert.That(Validate(own, chainAndName, ownPrint), Is.True, "certificat servi par ce Wilco (même empreinte)");
                Assert.That(Validate(other, chainAndName, ownPrint), Is.False, "autre auto-signé refusé");
                Assert.That(Validate(own, chainAndName, null), Is.False, "empreinte inconnue : rien d'accepté");
                Assert.That(Validate(other, System.Net.Security.SslPolicyErrors.None, null), Is.True, "reconnu par le système");
                Assert.That(PublicAddressRules.Certificate(System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors,
                    System.Security.Cryptography.X509Certificates.X509ChainStatusFlags.NotTimeValid, "AA", "BB"), Is.EqualTo(ProbeCertificate.Expired));
            });

            // Name missing from the certificate: the message says what to do (reverse proxy, PUBLIC_URL), without a "Do not verify" checkbox.
            var factory = Substitute.For<IHttpClientFactory>();
            factory.CreateClient(PublicAddressService.HttpClientName).Returns(_ => new HttpClient(new TlsRefusal(System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch)));
            var settings = Substitute.For<ISettingsService>();
            settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(5);
            var service = new PublicAddressService(Substitute.For<IPublicAddress>(), settings, new Connexions([]), new ConnectorHttp(factory, settings, TimeProvider.System),
                Substitute.For<IWebCertificateStore>(), Substitute.For<IAuditService>(), TimeProvider.System, NullLogger<PublicAddressService>.Instance, new EndpointUrlRules(true));
            var result = await service.TestAsync("https://198.51.100.2:8082", CancellationToken.None);
            Assert.That(result.Message, Does.Contain("198.51.100.2:8082").And.Contain("PUBLIC_URL").And.Not.Contain("Ne pas vérifier"));
        }
    }

    [Test]
    public async Task TestAsync_WhenNoAddressIsTyped_ShouldJudgeTheSavedOneToo()
    {
        var saved = Substitute.For<IPublicAddress>();
        saved.Url.Returns("https://127.0.0.1:8082");
        var factory = Substitute.For<IHttpClientFactory>();
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(5);
        var service = new PublicAddressService(saved, settings, new Connexions([]), new ConnectorHttp(factory, settings, TimeProvider.System),
            Substitute.For<IWebCertificateStore>(), Substitute.For<IAuditService>(), TimeProvider.System, NullLogger<PublicAddressService>.Instance, new EndpointUrlRules(false));

        var refused = await Assert.ThrowsAsync<ApiException>(() => service.TestAsync(null, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(refused!.Message, Is.EqualTo(Messages.Validation_Webhook_Forbidden));
            factory.DidNotReceiveWithAnyArgs().CreateClient(default!);
        });
    }

    private static System.Security.Cryptography.X509Certificates.X509Certificate2 SelfSigned(string name)
    {
        using var key = System.Security.Cryptography.ECDsa.Create();
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=" + name, key, System.Security.Cryptography.HashAlgorithmName.SHA256);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    /// <summary>Fake transport: the (simulated) validation refuses the certificate, like HttpClientHandler at handshake.</summary>
    private sealed class TlsRefusal(System.Net.Security.SslPolicyErrors errors) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var cert = SelfSigned("autre.labo");
            var callback = ((HttpClientHandler)ConnectorHttp.CreatePinnedHandler()).ServerCertificateCustomValidationCallback!;
            if (!callback(request, cert, null, errors))
                throw new HttpRequestException(HttpRequestError.SecureConnectionError, "The SSL connection could not be established");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }

    private static ConnectorHttp Connectors(ISettingsService settings) => new(Substitute.For<IHttpClientFactory>(), settings, TimeProvider.System);

    /// <summary>Active connections (OpenID, Entra ID) given in advance.</summary>
    private sealed class Connexions(IReadOnlyList<OidcProvider> providers) : ISignInSecrets
    {
        public Task<IReadOnlyList<OidcProvider>> ProvidersAsync(CancellationToken ct) => Task.FromResult(providers);

        public Task<OidcProvider?> ProviderAsync(string id, CancellationToken ct) => Task.FromResult(providers.FirstOrDefault(p => p.Id == id));

        public Task<bool> SourceActiveAsync(string principalId, CancellationToken ct) => Task.FromResult(true);

        public Task<OidcProvider> DraftAsync(string? id, SignInProviderRequest request, CancellationToken ct) => throw new NotSupportedException();

        public Task<DirectoryConfig?> DirectoryAsync(CancellationToken ct) => Task.FromResult<DirectoryConfig?>(null);

        public Task<DirectoryConfig> DirectoryDraftAsync(DirectorySettingsRequest request, CancellationToken ct) => throw new NotSupportedException();

        public Task RecordProviderTestAsync(OidcProvider tested, string? id, bool ok, bool graphGranted, CancellationToken ct) => Task.CompletedTask;

        public Task RecordProviderSignInAsync(string id, CancellationToken ct) => Task.CompletedTask;

        public Task RecordDirectoryTestAsync(bool ok, int? people, int? groups, CancellationToken ct) => Task.CompletedTask;
    }
}
