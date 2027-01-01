using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Extensions;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Connexion;

/// <summary>Sign-in: where the secrets go, which signatures count, a return used once, addresses of the directory.</summary>
[TestFixture]
public sealed class SignInDefencesTests
{
    /// <summary>HTTP server on the loopback: "/ancien…" sends elsewhere (307), "/token" answers a refusal, the rest an OpenID document.</summary>
    private sealed class Site : IDisposable
    {
        private readonly TcpListener _Listener = new(IPAddress.Loopback, 0);
        private readonly List<string> _Requests = [];

        public Site()
        {
            _Listener.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    TcpClient client;
                    try
                    {
                        client = await _Listener.AcceptTcpClientAsync();
                    }
                    catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
                    {
                        return;
                    }

                    _ = Task.Run(() => AnswerAsync(client));
                }
            });
        }

        public string Url => $"http://127.0.0.1:{((IPEndPoint)_Listener.LocalEndpoint).Port}";

        public IReadOnlyList<string> Requests
        {
            get
            {
                lock (_Requests)
                    return [.. _Requests];
            }
        }

        private async Task AnswerAsync(TcpClient client)
        {
            using var _ = client;
            var stream = client.GetStream();
            var buffer = new byte[8192];
            var read = await stream.ReadAsync(buffer);
            var line = Encoding.ASCII.GetString(buffer, 0, read).Split("\r\n")[0];
            lock (_Requests)
                _Requests.Add(line);
            var path = line.Split(' ') is { Length: > 1 } parts ? parts[1] : "/";
            var body = path.StartsWith("/token", StringComparison.Ordinal)
                ? """{"error":"invalid_client"}"""
                : $$"""{"issuer":"{{Url}}","token_endpoint":"{{Url}}/token","authorization_endpoint":"{{Url}}/authorize"}""";
            var head = path.StartsWith("/ancien", StringComparison.Ordinal)
                ? $"HTTP/1.1 307 Temporary Redirect\r\nLocation: {Url}{path["/ancien".Length..]}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                : $"HTTP/1.1 {(path.StartsWith("/token", StringComparison.Ordinal) ? "400 Bad Request" : "200 OK")}\r\nContent-Type: application/json\r\n"
                  + $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
        }

        public void Dispose() => _Listener.Dispose();
    }

    private static ISettingsService Settings()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetText(Arg.Any<SettingDefinition>()).Returns(c => c.Arg<SettingDefinition>().Default);
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(5L);
        return settings;
    }

    private static ServiceProvider Services(bool demo)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new EndpointUrlRules(demo));
        services.AddSingleton(Settings());
        services.AddConnexionServices();
        return services.BuildServiceProvider();
    }

    private static OidcProvider Provider(string authority) => new("p1", SignInProviderKind.Other, "SSO", null, authority, "cid", "secret", "openid", null, false);

    [Test]
    public async Task SecretForms_WhenTheProviderRedirects_ShouldNotBeSentElsewhere()
    {
        using var site = new Site();
        await using var services = Services(true);
        var oidc = services.GetRequiredService<OidcClient>();
        var graph = new GraphClient(oidc, services.GetRequiredService<IHttpClientFactory>(), TimeProvider.System);
        var configuration = new OpenIdConnectConfiguration { TokenEndpoint = site.Url + "/ancien/token" };

        await Assert.CatchAsync(() => oidc.ClientTokenAsync(Provider(site.Url), configuration, "openid", CancellationToken.None));
        var form = await graph.PostFormAsync(site.Url + "/ancien/token", [new("client_secret", "secret")], CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(site.Requests, Is.EqualTo(new[] { "POST /ancien/token HTTP/1.1", "POST /ancien/token HTTP/1.1" }));
            Assert.That(form.Statut, Is.EqualTo(HttpStatusCode.TemporaryRedirect));
        });
    }

    [Test]
    public async Task Discovery_WhenTheIssuerRedirects_ShouldStillBeRead()
    {
        using var site = new Site();
        await using var services = Services(true);

        var configuration = await services.GetRequiredService<OidcClient>().DiscoverAsync(site.Url + "/ancien", CancellationToken.None);

        Assert.That(configuration.TokenEndpoint, Is.EqualTo(site.Url + "/token"), "a public document, without any secret");
    }

    [Test]
    public async Task IdToken_WhenSignedWithASharedKey_ShouldBeRefusedEvenIfTheProviderPublishesIt()
    {
        const string authority = "https://sso.example.test";
        var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(48)) { KeyId = "s" };
        using var rsa = RSA.Create(2048);
        var configuration = new OpenIdConnectConfiguration { Issuer = authority };
        configuration.SigningKeys.Add(key);
        configuration.SigningKeys.Add(new RsaSecurityKey(rsa) { KeyId = "r" });

        string Token(SigningCredentials credentials)
        {
            var now = DateTime.UtcNow;
            return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = authority, Audience = "cid", NotBefore = now, IssuedAt = now, Expires = now.AddMinutes(5),
                Claims = new Dictionary<string, object> { ["sub"] = "ana", ["nonce"] = "n1" }, SigningCredentials = credentials
            });
        }

        await Assert.CatchAsync<SecurityTokenException>(() => OidcClient.ValidateIdTokenAsync(Provider(authority), configuration,
            Token(new SigningCredentials(key, SecurityAlgorithms.HmacSha256)), "n1"));
        foreach (var algorithm in new[] { SecurityAlgorithms.RsaSha256, SecurityAlgorithms.RsaSsaPssSha256, SecurityAlgorithms.RsaSha512 })
            Assert.That(await OidcClient.ValidateIdTokenAsync(Provider(authority), configuration,
                Token(new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = "r" }, algorithm)), "n1"), Is.Not.Empty, algorithm);
    }

    /// <summary>A single active sign-in, given in advance.</summary>
    private sealed class OneProvider(OidcProvider provider) : ISignInSecrets
    {
        public Task<IReadOnlyList<OidcProvider>> ProvidersAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<OidcProvider>>([provider]);

        public Task<OidcProvider?> ProviderAsync(string id, CancellationToken ct) => Task.FromResult<OidcProvider?>(provider);

        public Task<bool> SourceActiveAsync(string principalId, CancellationToken ct) => Task.FromResult(true);

        public Task<OidcProvider> DraftAsync(string? id, SignInProviderRequest request, CancellationToken ct) => throw new NotSupportedException();

        public Task<DirectoryConfig?> DirectoryAsync(CancellationToken ct) => Task.FromResult<DirectoryConfig?>(null);

        public Task<DirectoryConfig> DirectoryDraftAsync(DirectorySettingsRequest request, CancellationToken ct) => throw new NotSupportedException();

        public Task RecordProviderTestAsync(OidcProvider tested, string? id, bool ok, bool graphGranted, CancellationToken ct) => Task.CompletedTask;

        public Task RecordProviderSignInAsync(string id, CancellationToken ct) => Task.CompletedTask;

        public Task RecordDirectoryTestAsync(bool ok, int? people, int? groups, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>Memory cache in which two reads of a pending sign-in wait for each other: both see it before either removes it.</summary>
    private sealed class PairedCache : IMemoryCache
    {
        private readonly MemoryCache _Inner = new(new MemoryCacheOptions());
        private readonly Barrier _Both = new(2);

        public ICacheEntry CreateEntry(object key) => _Inner.CreateEntry(key);
        public void Remove(object key) => _Inner.Remove(key);

        public bool TryGetValue(object key, out object? value)
        {
            var found = _Inner.TryGetValue(key, out value);
            _Both.SignalAndWait(TimeSpan.FromSeconds(5));
            return found;
        }

        public void Dispose()
        {
            _Inner.Dispose();
            _Both.Dispose();
        }
    }

    // Same answer for every refusal of a person's own sign-in, whatever the directory says of their account; a fault of the directory stays one.
    [TestCase(49, true)]
    [TestCase(53, true)]
    [TestCase(19, true)]
    [TestCase(50, true)]
    [TestCase(51, false)]
    [TestCase(52, false)]
    [TestCase(80, false)]
    [TestCase(81, false)]
    [TestCase(85, false)]
    [TestCase(91, false)]
    public void RefusesPerson_WhenTheDirectoryAnswersACode_ShouldTellARefusalFromAFault(int code, bool refused) =>
        Assert.That(DirectoryClient.RefusesPerson(code), Is.EqualTo(refused));

    [Test]
    public async Task Return_WhenItArrivesTwiceAtOnce_ShouldExchangeTheCodeOnce()
    {
        using var site = new Site();
        await using var services = Services(true);
        using var cache = new PairedCache();
        var signIn = new SignInService(new OneProvider(Provider(site.Url)), services.GetRequiredService<OidcClient>(), null!, null!, null!, Substitute.For<IAuditService>(), Settings(), cache, null!,
            Options.Create(new AuthenticationModeOptions()), NullLogger<SignInService>.Instance, new EndpointUrlRules(true));
        var started = await signIn.StartAsync(new SsoStartRequest { ProviderId = "p1", RedirectUri = "https://wilco.example.test" + SignInRules.ReturnPath },
            CancellationToken.None);
        var request = new SsoCompleteRequest { State = started.State, Code = "c" };

        async Task<string> CompleteAsync()
        {
            try
            {
                await signIn.CompleteAsync(request, null, CancellationToken.None);
                return "ok";
            }
            catch (ApiException ex)
            {
                return ex.Message;
            }
        }

        var answers = await Task.WhenAll(Task.Run(CompleteAsync), Task.Run(CompleteAsync));

        Assert.Multiple(() =>
        {
            Assert.That(site.Requests.Count(r => r.StartsWith("POST /token", StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(answers, Does.Contain(Messages.Connexion_Error_Expired));
        });
    }

    [Test]
    public async Task Directory_WhenItsServerIsThisMachine_ShouldNotBeReached()
    {
        using var site = new Site();
        await using var services = Services(false);
        var port = new Uri(site.Url).Port;
        var directory = services.GetRequiredService<IDirectoryClient>();

        foreach (var host in new[] { "127.0.0.1", "localhost" })
            await Assert.ThrowsAsync<DirectoryUnavailableException>(() => directory.FindAsync(
                new DirectoryConfig([new DirectoryServer(host, port, false)], "cn=lecture", "secret", "dc=example,dc=test", DirectoryLoginField.Username, null, null), "ana",
                CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20)), host);

        Assert.That(site.Requests, Is.Empty);
    }

    [Test]
    public void ConfirmationMail_WhenTheRequestTakesTheAdminAndGivesIt_ShouldNameBoth()
    {
        AdminRevocationRow Row(AdminGesture gesture, string? losers, string? gainers) => new()
        {
            Id = "r1", Gesture = gesture, PrincipalType = PrincipalType.Group, PrincipalId = "g1", PrincipalName = "Equipe", Profile = "AdminInfra", RequestedById = "u2",
            RequestedByName = "Sam", LoserNames = losers, GainerNames = gainers, ExpiresAt = DateTimeOffset.UnixEpoch
        };
        string Body(AdminRevocationRow row) => RightsService.ConfirmationMail(row,
            new AdminRevocationDto { Gesture = row.Gesture, LoserNames = row.LoserNames ?? "", GainerNames = row.GainerNames ?? "", RoleName = "Admin infra" }, "Sam").Body;

        Assert.Multiple(() =>
        {
            Assert.That(Body(Row(AdminGesture.GroupMembers, "Perdante", "Gagnante")), Does.Contain("Perdante").And.Contain("Gagnante"));
            Assert.That(Body(Row(AdminGesture.RoleRevoke, "Perdante", "Gagnante")), Does.Contain("Gagnante"));
            Assert.That(Body(Row(AdminGesture.GroupMembers, "Perdante", null)), Does.Contain("Perdante"));
        });
    }
}
