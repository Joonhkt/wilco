extern alias WilcoWeb;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Tests.Support;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Tests.Integration;

namespace Wilco.Api.Tests.Auth;

[TestFixture]
public sealed class LocalPasswordHasherTests
{
    // Reduced iterations: tests stay fast, the format and the verification are the same.
    private const int FastIterations = 100_000;

    [Test]
    public void Verify_WhenSamePassword_ShouldSucceed()
    {
        var hash = LocalPasswordHasher.Hash("S3cret-pw!", FastIterations);
        Assert.Multiple(() =>
        {
            Assert.That(LocalPasswordHasher.Verify("S3cret-pw!", hash), Is.True);
            Assert.That(LocalPasswordHasher.IsValid(hash), Is.True);
            Assert.That(hash, Does.Not.Contain("$"), "doit tenir tel quel dans un .env docker compose");
        });
    }

    [Test]
    public void Verify_WhenWrongPassword_ShouldFail() =>
        Assert.That(LocalPasswordHasher.Verify("autre", LocalPasswordHasher.Hash("S3cret-pw!", FastIterations)), Is.False);

    [Test]
    public void Hash_WhenCalledTwice_ShouldUseDifferentSalts()
    {
        var first = LocalPasswordHasher.Hash("x", FastIterations);
        var second = LocalPasswordHasher.Hash("x", FastIterations);
        Assert.That(first, Is.Not.EqualTo(second));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("motdepasseenclair")]
    [TestCase("PBKDF2-SHA256:1000:c2FsdHNhbHQ=:aGFzaGhhc2hoYXNoaGFzaA==")]
    [TestCase("PBKDF2-SHA256:600000:pas-du-base64:xx")]
    public void Verify_WhenHashMalformedOrWeak_ShouldFail(string? hash)
    {
        Assert.Multiple(() =>
        {
            Assert.That(LocalPasswordHasher.Verify("motdepasseenclair", hash), Is.False);
            Assert.That(LocalPasswordHasher.IsValid(hash), Is.False);
        });
    }
}

[TestFixture]
public sealed class LoginThrottleTests
{
    [Test]
    public void LockedUntil_WhenTooManyFailures_ShouldLockAccountThenExpire()
    {
        var time = new ManualTimeProvider(DateTimeOffset.Parse("2026-09-30T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var throttle = new LoginThrottle(time);

        for (var i = 0; i < throttle.MaxFailures - 1; i++)
            throttle.RegisterFailure("admin", "10.0.0.1");
        Assert.That(throttle.LockedUntil("admin", "10.0.0.1"), Is.Null);

        throttle.RegisterFailure("admin", "10.0.0.1");
        Assert.Multiple(() =>
        {
            Assert.That(throttle.LockedUntil("admin", "10.0.0.9"), Is.Not.Null, "le compte est bloque, quelle que soit l'adresse");
            Assert.That(throttle.LockedUntil("autre", "10.0.0.1"), Is.Null, "l'adresse a son propre seuil, plus haut");
            Assert.That(throttle.LockedUntil("autre", "10.0.0.9"), Is.Null);
        });

        time.Advance(throttle.LockDuration + TimeSpan.FromSeconds(1));
        Assert.That(throttle.LockedUntil("admin", "10.0.0.1"), Is.Null);
    }

    [TestCase(null)]
    [TestCase("")]
    public void LockedUntil_WhenIpIsUnknown_ShouldOnlyCountTheAccount(string? unknown)
    {
        var throttle = new LoginThrottle(new ManualTimeProvider(DateTimeOffset.UnixEpoch));
        for (var i = 0; i < throttle.MaxFailures; i++)
            throttle.RegisterFailure("admin", unknown);

        Assert.Multiple(() =>
        {
            Assert.That(throttle.LockedUntil("admin", unknown), Is.Not.Null, "le compte reste protégé");
            Assert.That(throttle.LockedUntil("autre", null), Is.Null, "pas de compteur commun aux adresses inconnues");
            Assert.That(throttle.LockedUntil("autre", ""), Is.Null);
            Assert.That(throttle.LockedUntil("autre", "10.0.0.1"), Is.Null);
        });
    }

    [Test]
    public void Configure_WhenTheSettingsChange_ShouldLockAfterTheirFailuresForTheirDuration()
    {
        // "Failures before lockout" and "Lockout duration" settings (Settings › Security) instead of constants.
        var time = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var throttle = new LoginThrottle(time);
        throttle.Configure(new Dictionary<string, string>
        {
            [SecuritySettings.LoginMaxFailures.Key] = "2", [SecuritySettings.LoginLockMinutes.Key] = "30"
        });

        throttle.RegisterFailure("admin", "10.0.0.1");
        var afterOne = throttle.LockedUntil("admin", "10.0.0.1");
        throttle.RegisterFailure("admin", "10.0.0.1");
        var afterTwo = throttle.LockedUntil("admin", "10.0.0.1");
        time.Advance(TimeSpan.FromMinutes(29));
        var stillLocked = throttle.LockedUntil("admin", "10.0.0.1");
        throttle.Configure(null);

        Assert.Multiple(() =>
        {
            Assert.That(afterOne, Is.Null);
            Assert.That(afterTwo, Is.EqualTo(DateTimeOffset.UnixEpoch.AddMinutes(30)));
            Assert.That(stillLocked, Is.Not.Null);
            Assert.That((throttle.MaxFailures, throttle.LockDuration), Is.EqualTo((5, TimeSpan.FromMinutes(5))), "valeurs absentes : les défauts");
        });
    }

    [Test]
    public void Lock_WhenAnAddressIsShared_ShouldBlockItOnlyAtItsOwnHigherThreshold()
    {
        // Behind a NAT, a shared address has its own threshold, never below an account's, and the refusal states the cause.
        var time = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        LoginThrottle Throttle(int account, int address)
        {
            var t = new LoginThrottle(time);
            t.Configure(account, TimeSpan.FromMinutes(5), address);
            return t;
        }

        Scenarios.Run(
            ("Un compte bloqué ne bloque pas les autres comptes de la même adresse", () =>
            {
                var t = Throttle(5, 20);
                for (var i = 0; i < 5; i++)
                    t.RegisterFailure("testeur", "10.0.0.1");
                Assert.That(t.Lock("testeur", "10.0.0.1"), Is.EqualTo(new LoginLock(DateTimeOffset.UnixEpoch.AddMinutes(5), false)));
                Assert.That(t.Lock("collegue", "10.0.0.1"), Is.Null);
            }),
            ("L'adresse se bloque à son seuil, tous comptes confondus", () =>
            {
                var t = Throttle(5, 20);
                for (var i = 0; i < 19; i++)
                    t.RegisterFailure($"nom{i}", "10.0.0.1");
                Assert.That(t.Lock("autre", "10.0.0.1"), Is.Null);
                t.RegisterFailure("nom19", "10.0.0.1");
                Assert.That(t.Lock("autre", "10.0.0.1")?.ByAddress, Is.True, "La cause est l'adresse");
                Assert.That(t.Lock("autre", "10.0.0.9"), Is.Null, "une autre adresse n'est pas touchée");
            }),
            ("Seuil d'une adresse jamais sous celui d'un compte", () =>
            {
                var t = Throttle(5, 2);
                Assert.That(t.IpMaxFailures, Is.EqualTo(5));
                for (var i = 0; i < 4; i++)
                    t.RegisterFailure($"nom{i}", "10.0.0.1");
                Assert.That(t.Lock("autre", "10.0.0.1"), Is.Null);
            }),
            ("Un nom inconnu se bloque comme un vrai compte", () =>
            {
                var t = Throttle(5, 20);
                for (var i = 0; i < 5; i++)
                    t.RegisterFailure("personne-inconnue", "10.0.0.1");
                Assert.That(t.Lock("personne-inconnue", "10.0.0.2")?.ByAddress, Is.False);
            }),
            ("Défauts : 20 par adresse si le réglage manque", () =>
            {
                var t = new LoginThrottle(time);
                t.Configure(new Dictionary<string, string>());
                Assert.That((t.MaxFailures, t.IpMaxFailures), Is.EqualTo((5, 20)));
            }));
    }

    [Test]
    public void Lock_WhenCountingPerAccount_ShouldKeepTheAccountProtectedAndTheLockBounded()
    {
        // Lockout per account; address threshold at 0 for testers behind the same proxy; locking an account remotely stays bounded.
        var time = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        LoginThrottle Fresh()
        {
            var t = new LoginThrottle(time);
            t.Configure(5, TimeSpan.FromMinutes(5), 0);
            return t;
        }

        // RunEach replays the setup only between two scenarios: the first one starts from this one.
        var throttle = Fresh();
        Scenarios.RunEach(() => throttle = Fresh(), null,
            ("Adresse à 0, aucun blocage d'adresse", () =>
            {
                for (var i = 0; i < 200; i++)
                    throttle.RegisterFailure($"nom{i}", "10.0.0.1");
                Assert.That(throttle.Lock("collegue", "10.0.0.1"), Is.Null);
            }),
            ("Adresse à 0, le compte reste bloqué à son seuil, quelle que soit l'adresse", () =>
            {
                for (var i = 0; i < 5; i++)
                    throttle.RegisterFailure("admin", $"10.0.0.{i}");
                Assert.That(throttle.Lock("admin", "10.9.9.9")?.ByAddress, Is.False);
                Assert.That(throttle.Lock("admin", null), Is.Not.Null);
            }),
            ("Les essais pendant le blocage ne le prolongent pas", () =>
            {
                var start = time.GetUtcNow();
                for (var i = 0; i < 5; i++)
                    throttle.RegisterFailure("victime", "172.26.6.6");
                time.Advance(TimeSpan.FromMinutes(4));
                for (var i = 0; i < 50; i++)
                    throttle.RegisterFailure("victime", "172.26.6.6");
                Assert.That(throttle.Lock("victime", "10.0.0.1")?.Until, Is.EqualTo(start.AddMinutes(5)));
                time.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));
                Assert.That(throttle.Lock("victime", "10.0.0.1"), Is.Null, "blocage fini à l'heure dite");
                throttle.RegisterFailure("victime", "172.26.6.6");
                Assert.That(throttle.Lock("victime", "10.0.0.1"), Is.Null, "le compteur repart de zéro après le blocage");
            }),
            ("Seuil d'adresse réglé, un compte bloqué ne bloque ni l'adresse ni un autre compte", () =>
            {
                throttle.Configure(5, TimeSpan.FromMinutes(5), 20);
                for (var i = 0; i < 5; i++)
                    throttle.RegisterFailure("testeur", "10.0.0.1");
                Assert.That(throttle.Lock("collegue", "10.0.0.1"), Is.Null);
                Assert.That(throttle.Lock("testeur", "10.0.0.1")?.ByAddress, Is.False);
            }));
    }

    [Test]
    public void RegisterSuccess_WhenOwnAccountSucceedsBetweenSprays_ShouldKeepTheAddressCounter()
    {
        // Signing in to your own account does not clear the address's failures on other people's accounts.
        var throttle = new LoginThrottle(new ManualTimeProvider(DateTimeOffset.UnixEpoch));
        for (var i = 0; i < throttle.IpMaxFailures - 1; i++)
            throttle.RegisterFailure($"cible{i}", "10.0.0.9");
        throttle.RegisterSuccess("moi", "10.0.0.9");
        throttle.RegisterFailure("autre", "10.0.0.9");

        Assert.That(throttle.Lock("autre", "10.0.0.9"), Is.EqualTo(new LoginLock(DateTimeOffset.UnixEpoch + throttle.LockDuration, true)));
    }

    [Test]
    public void RegisterFailure_WhenLastFailureIsOlderThanTheLockDuration_ShouldStartAgainFromOne()
    {
        // An address's failures (which success no longer clears) are forgotten after one "Lockout duration" without a failure.
        var time = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var throttle = new LoginThrottle(time);
        for (var i = 0; i < throttle.IpMaxFailures - 1; i++)
            throttle.RegisterFailure($"cible{i}", "10.0.0.9");
        time.Advance(throttle.LockDuration + TimeSpan.FromSeconds(1));
        throttle.RegisterFailure("autre", "10.0.0.9");

        Assert.That(throttle.Lock("autre", "10.0.0.9"), Is.Null);
    }

    [Test]
    public void RegisterSuccess_ShouldResetFailures()
    {
        var throttle = new LoginThrottle(new ManualTimeProvider(DateTimeOffset.UnixEpoch));
        for (var i = 0; i < throttle.MaxFailures - 1; i++)
            throttle.RegisterFailure("admin", "10.0.0.1");
        throttle.RegisterSuccess("admin", "10.0.0.1");
        throttle.RegisterFailure("admin", "10.0.0.1");

        Assert.That(throttle.LockedUntil("admin", "10.0.0.1"), Is.Null);
    }

    [Test]
    public void RegisterFailure_WhenManyUnknownNamesFailOverTime_ShouldForgetStaleCounters()
    {
        // Anonymous sign-in with a different identifier on each try (rotating addresses): memory does not grow without bound.
        var time = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var throttle = new LoginThrottle(time);
        for (var i = 0; i < LoginThrottle.PurgeAbove; i++)
            throttle.RegisterFailure("nom-" + i, null);
        for (var i = 0; i < throttle.MaxFailures; i++)
            throttle.RegisterFailure("admin", null);

        time.Advance(throttle.LockDuration / 2);
        throttle.RegisterFailure("encore", null);
        Assert.That(throttle.LockedUntil("admin", null), Is.Not.Null, "un blocage en cours n'est jamais oublié");

        time.Advance(throttle.LockDuration);
        throttle.RegisterFailure("dernier", null);
        Assert.That(throttle.Count, Is.LessThan(10), "compteurs échus oubliés");
    }

    [Test]
    public void RegisterFailure_WhenTheLoginCarriesAnInvisibleCharacter_ShouldCountOnTheSameAccount()
    {
        var throttle = new LoginThrottle(new ManualTimeProvider(DateTimeOffset.UnixEpoch));
        for (var i = 0; i < throttle.MaxFailures; i++)
            throttle.RegisterFailure("alice", null);

        var locked = throttle.LockedUntil("alice", null);

        Assert.Multiple(() =>
        {
            Assert.That(throttle.LockedUntil("alice\u200B", null), Is.EqualTo(locked), "espace de largeur nulle");
            Assert.That(throttle.LockedUntil("al\u00ADice", null), Is.EqualTo(locked), "trait d'union conditionnel");
            Assert.That(throttle.LockedUntil("\uFEFFAlice", null), Is.EqualTo(locked), "BOM et casse");
            Assert.That(locked, Is.Not.Null);
            Assert.That(throttle.LockedUntil("bob", null), Is.Null, "un autre compte reste libre");
        });
    }

    [Test]
    public void NormalizeUser_WhenTheNameCarriesInvisibleOrDecomposedCharacters_ShouldKeepTheVisibleName()
    {
        Assert.Multiple(() =>
        {
            Assert.That(LoginThrottle.NormalizeUser("ad\u00ADmin\u200B\u200D\u2060"), Is.EqualTo("admin"));
            Assert.That(LoginThrottle.NormalizeUser("Ade\u0301le"), Is.EqualTo("Ad\u00E9le"), "forme NFC");
            Assert.That(LoginThrottle.NormalizeUser("ali\uD800ce"), Is.EqualTo("ali\uD800ce"), "demi-paire gardée, pas d'exception");
            Assert.That(LoginThrottle.NormalizeUser("Alice"), Is.EqualTo("Alice"), "casse gardée (le compteur l'ignore)");
        });
    }

    [Test]
    public void NormalizeUser_WhenTheNameIsHuge_ShouldKeepABoundedName()
    {
        var huge = "  " + new string('a', 1_000_000) + "  ";

        Assert.Multiple(() =>
        {
            Assert.That(LoginThrottle.NormalizeUser(huge), Has.Length.EqualTo(LoginThrottle.MaxUserLength));
            Assert.That(LoginThrottle.NormalizeUser("  admin "), Is.EqualTo("admin"));
            Assert.That(LoginThrottle.NormalizeUser(null), Is.Empty);
        });
    }
}

/// <summary>Only a 401 from the API is a refused password: an unavailable API locks nobody out.</summary>
[TestFixture]
public sealed class LocalLoginRulesTests
{
    [TestCase("::ffff:172.27.0.3", "172.27.0.3")]
    [TestCase("172.27.0.3", "172.27.0.3")]
    public void FromHttpContext_WhenAddressIsIPv4MappedToIPv6_ShouldAuditTheIPv4(string remote, string expected)
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(remote);

        Assert.That(Wilco.Api.Auth.AppUser.FromHttpContext(context).IpAddress, Is.EqualTo(expected));
    }

    [TestCase(200, LocalLoginCheck.Accepted)]
    [TestCase(401, LocalLoginCheck.Refused)]
    [TestCase(429, LocalLoginCheck.Unavailable)]
    [TestCase(500, LocalLoginCheck.Unavailable)]
    [TestCase(503, LocalLoginCheck.Unavailable)]
    [TestCase(null, LocalLoginCheck.Unavailable)]
    public void Check_WhenApiAnswersWithThisStatus_ShouldTellRefusalFromUnavailability(int? status, LocalLoginCheck expected) =>
        Assert.That(LocalLoginRules.Check(status), Is.EqualTo(expected));

    [TestCase("/datacenters/pve1", "/datacenters/pve1")]
    [TestCase("/lab?view=list", "/lab?view=list")]
    [TestCase(null, "/")]
    [TestCase("https://site.example/", "/")]
    [TestCase("//site.example", "/")]
    [TestCase("/\\site.example", "/")]
    [TestCase("/\t/site.example", "/")]
    [TestCase("/\n/site.example", "/")]
    [TestCase("/\r\\site.example", "/")]
    [TestCase("/login?returnUrl=/", "/")]
    [TestCase("/auth/logout", "/")]
    [TestCase("/signin/callback?code=x", "/")]
    [TestCase("/signin/with/p1", "/")]
    [TestCase("/connexion/retour", "/")]
    [TestCase("/no-access?ReturnUrl=%2F", "/")]
    [TestCase("/no-access?ReturnUrl=%2Finventory", "/inventory")]
    [TestCase("/no-access?ReturnUrl=%2Flab%3Fview%3Dlist", "/lab?view=list")]
    [TestCase("/no-access?ReturnUrl=%2F%2Fevil.example", "/")]
    [TestCase("/no-access?ReturnUrl=%2Fno-access%3FReturnUrl%3D%252Finventory", "/")]
    [TestCase("/no-access", "/")]
    public void SafeReturnUrl_WhenTheAddressIsNotPlainlyLocal_ShouldFallBackToHome(string? returnUrl, string expected) =>
        Assert.That(LocalLoginRules.SafeReturnUrl(returnUrl), Is.EqualTo(expected));

    [TestCase("0", 0L, false)]
    [TestCase("1760000000", 1760000000L, false)]
    [TestCase("0", 1760000000L, true)]
    [TestCase("1760000000", 1760000999L, true)]
    [TestCase(null, 1760000000L, false)]
    [TestCase("1760000000", 1760000000123L, false)]
    public void PasswordChangedSince_WhenTheStampDiffers_ShouldCloseTheSession(string? session, long current, bool closed) =>
        Assert.That(LocalLoginRules.PasswordChangedSince(session, current), Is.EqualTo(closed));

    [TestCase("1000", null, false)]
    [TestCase("1000", 2000L, true)]
    [TestCase("1000", 1000L, true)]
    [TestCase("3000", 2000L, false)]
    [TestCase(null, 2000L, true)]
    public void LoggedOutSince_WhenThePersonLoggedOutAfterThisLogin_ShouldCloseTheSession(string? login, long? loggedOut, bool closed) =>
        // A 2nd tab must no longer be able to force a stop after sign-out.
        Assert.That(LocalLoginRules.LoggedOutSince(login, loggedOut), Is.EqualTo(closed));

    [TestCase("0", 6, false)]
    [TestCase("0", 7, true)]
    [TestCase("0", 30, true)]
    [TestCase(null, 0, true)]
    [TestCase("abc", 0, true)]
    public void SessionExpired_WhenTheSessionIsOlderThanTheMaximum_ShouldClose(string? login, int daysLater, bool expired) =>
        // Counted from sign-in: a session used non-stop still expires (security).
        Assert.That(LocalLoginRules.SessionExpired(login, TimeSpan.FromDays(7), DateTimeOffset.UnixEpoch.AddDays(daysLater)), Is.EqualTo(expired));

    // Break-glass session: 1 h by default, never longer than the maximum duration of all sessions.
    [TestCase(true, 60, 7 * 24 * 60, 60)]
    [TestCase(false, 60, 7 * 24 * 60, 7 * 24 * 60)]
    [TestCase(true, 1440, 600, 600)]
    public void SessionMaxAge_WhenTheAccountIsABreakGlassOne_ShouldUseTheShorterLength(bool breakGlass, int breakGlassMinutes, int maxMinutes,
        int expected) =>
        Assert.That(LocalLoginRules.SessionMaxAge(TimeSpan.FromMinutes(maxMinutes), breakGlass, TimeSpan.FromMinutes(breakGlassMinutes)),
            Is.EqualTo(TimeSpan.FromMinutes(expected)));

    [TestCase(true, "100", 100L, false)]
    [TestCase(false, "100", 100L, true)]
    [TestCase(true, "100", 200L, true)]
    [TestCase(true, null, 200L, false)]
    public void OpenSessionRoles_WhenTheAccountIsReread_ShouldFollowItOrCloseThePage(bool active, string? stamp, long current, bool closed)
    {
        var roles = LocalLoginRules.OpenSessionRoles(active, stamp, current, ["Wilco.Operator"]);

        Assert.That(roles is null, Is.EqualTo(closed));
        if (!closed)
            Assert.That(roles, Is.EqualTo(new[] { "Wilco.Operator" }));
    }
}

/// <summary>Local mode: last read of the account kept in memory, which closes open sessions without waiting for the cookie to be read again.</summary>
[TestFixture]
public sealed class LocalSessionsTests
{
    [TestCase(101L, true)]
    [TestCase(100L, false)]
    public void IsClosed_WhenThePasswordChangedAfterTheSessionOpened_ShouldCloseIt(long currentStamp, bool closed)
    {
        var sessions = new WilcoWeb::Wilco.Services.Auth.LocalSessions();
        sessions.Record("local:alice", new EffectiveAccessDto { PrincipalId = "local:alice", PasswordStamp = currentStamp });

        Assert.That(sessions.IsClosed(Session("local:alice", "100")), Is.EqualTo(closed));
    }

    [Test]
    public void IsClosed_WhenTheAccountWasNeverReread_ShouldKeepTheSession() =>
        Assert.That(new WilcoWeb::Wilco.Services.Auth.LocalSessions().IsClosed(Session("local:alice", "100")), Is.False);

    private static System.Security.Claims.ClaimsPrincipal Session(string subject, string stamp) =>
        new(new System.Security.Claims.ClaimsIdentity(
            [
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, subject),
                new System.Security.Claims.Claim(WilcoWeb::Wilco.Services.Auth.LocalAuthentication.PasswordStampClaim, stamp)
            ], "test"));
}

/// <summary>API in Local mode: only a token signed by the shared key, valid and not expired, is accepted; roles apply.</summary>
[TestFixture]
[Category("Integration")] // Test API on PostgreSQL: outside the fast suite, which runs without a database
public sealed class LocalAuthApiTests
{
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [SetUp]
    public async Task SetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        });
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Request_WhenNoToken_ShouldBeUnauthorized() =>
        Assert.That((await _Client.GetAsync("/api/datacenters")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

    [Test]
    public async Task Request_WhenSignedByWebWithSharedKey_ShouldActAsThatUser()
    {
        Authorize(Token(_Key, "admin", ["DevOps"]));

        var response = await _Client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter("Local DC", DatacenterProtection.Test));
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(body!.Success, Is.True, body.Error?.Message);
            Assert.That(body.Data!.CreatedBy, Is.EqualTo("admin"));
        });
    }

    [Test]
    public async Task Request_WhenSignedWithAnotherKey_ShouldBeUnauthorized()
    {
        Authorize(Token(RandomNumberGenerator.GetBytes(48), "admin", ["DevOps"]));
        Assert.That((await _Client.GetAsync("/api/datacenters")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Request_WhenTokenExpired_ShouldBeUnauthorized()
    {
        Authorize(Token(_Key, "admin", ["DevOps"], DateTime.UtcNow.AddHours(-2)));
        Assert.That((await _Client.GetAsync("/api/datacenters")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Request_WhenRoleInsufficient_ShouldBeForbidden()
    {
        Authorize(Token(_Key, "support", ["Support"]));

        Assert.Multiple(async () =>
        {
            Assert.That((await _Client.GetAsync("/api/datacenters")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await _Client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter())).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task Request_WhenTokenHasTheIssuerAndAudienceFromBeforeWilco_ShouldBeUnauthorized()
    {
        // A token that does not carry "wilco-web" / "wilco-api" is not accepted.
        Authorize(Token(_Key, "admin", ["DevOps"], issuer: "autre-web", audience: "autre-api"));

        Assert.That((await _Client.GetAsync("/api/datacenters")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Request_WhenTokenHasAnUnknownIssuer_ShouldBeUnauthorized()
    {
        Authorize(Token(_Key, "admin", ["DevOps"], issuer: "autre-emetteur"));

        Assert.That((await _Client.GetAsync("/api/datacenters")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task VerifyLocalLogin_WhenTokenHasNoWebRole_ShouldBeForbidden()
    {
        Authorize(Token(_Key, "admin", ["DevOps"]));

        var response = await _Client.PostAsJsonAsync("/api/auth/local/verify", new LocalLoginRequest { Login = "inconnu", Password = "faux" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task RecordLocalLogin_WhenWebSendsABlockedAttempt_ShouldBeInTheJournalWithTheIp()
    {
        Authorize(Token(_Key, "web", [UserRoles.WilcoWeb]));
        var sent = await _Client.PostAsJsonAsync("/api/auth/local/events",
            new LocalLoginEvent { Login = "marie", Ip = "::ffff:10.0.0.5", Outcome = LocalLoginOutcome.Blocked });
        Authorize(Token(_Key, "admin", ["DevOps"]));

        var page = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.LocalLogin}");

        Assert.Multiple(() =>
        {
            Assert.That(sent.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var entry = page!.Data!.Items.Single();
            Assert.That((entry.EntityName, entry.Success), Is.EqualTo(("marie", false)));
            Assert.That(entry.Details, Is.EqualTo("bloquée (trop d'essais) depuis 10.0.0.5"));
        });
    }

    [Test]
    public async Task PublicSettings_WhenReadByTheInterfaceItself_ShouldGiveTheSessionAndSignInLimits()
    {
        // The interface reads them with nobody signed in (technical token): maximum session duration (7 days), anti-brute-force (5, 5 min).
        Authorize(Token(_Key, "web", [UserRoles.WilcoWeb]));

        var body = await _Client.GetFromJsonAsync<ApiResponse<Dictionary<string, string>>>("/api/settings/public", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(body!.Data![SecuritySettings.SessionMaxDays.Key], Is.EqualTo("7"));
            Assert.That(body.Data[SecuritySettings.LoginMaxFailures.Key], Is.EqualTo("5"));
            Assert.That(body.Data[SecuritySettings.LoginLockMinutes.Key], Is.EqualTo("5"));
        });
    }

    [Test]
    public async Task RecordLocalLogin_WhenTokenHasNoWebRole_ShouldBeForbidden()
    {
        Authorize(Token(_Key, "admin", ["DevOps"]));

        var response = await _Client.PostAsJsonAsync("/api/auth/local/events", new LocalLoginEvent { Login = "marie", Outcome = LocalLoginOutcome.Succeeded });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "personne d'autre que l'interface n'écrit une connexion");
    }

    private void Authorize(string token) => _Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    /// <summary>Same token as LocalApiTokenProvider on the interface side.</summary>
    private static string Token(byte[] key, string user, string[] roles, DateTime? issuedAt = null, string issuer = LocalAuth.Issuer,
        string audience = LocalAuth.Audience)
    {
        var now = issuedAt ?? DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Claims = new Dictionary<string, object> { ["sub"] = roles.Contains(UserRoles.WilcoWeb) ? LocalAuth.WebSubject : "local:" + user, ["preferred_username"] = user, ["roles"] = roles },
            NotBefore = now,
            IssuedAt = now,
            Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256)
        });
    }
}

/// <summary>Interface headers: never framed by another site, page addresses never sent to another site.</summary>
[TestFixture]
public sealed class UiSecurityHeadersTests
{
    [TestCase("X-Frame-Options", "DENY")]
    [TestCase("Content-Security-Policy", UiSecurityHeaders.ContentPolicy)]
    [TestCase("X-Content-Type-Options", "nosniff")]
    [TestCase("Referrer-Policy", "same-origin")]
    public void All_WhenTheInterfaceAnswers_ShouldCarryThisHeader(string name, string value) =>
        Assert.That(UiSecurityHeaders.All, Does.Contain(new KeyValuePair<string, string>(name, value)));

    [Test]
    public void All_ShouldCloseTheBrowserSensors() =>
        Assert.That(UiSecurityHeaders.All.Single(h => h.Key == "Permissions-Policy").Value, Does.Contain("camera=()").And.Contain("microphone=()"));
}

[TestFixture]
public sealed class LocalLoginBlockedNoticesTests
{
    [Test]
    public void ShouldRecord_WhenTheSameLockIsHammered_ShouldRecordOnlyOnce()
    {
        var time = new ManualTimeProvider(DateTimeOffset.Parse("2026-10-29T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var notices = new BlockedLoginNotices(time);
        var until = time.GetUtcNow().AddMinutes(5);

        Assert.Multiple(() =>
        {
            Assert.That(notices.ShouldRecord("admin", "10.0.0.1", until), Is.True);
            Assert.That(notices.ShouldRecord("admin", "10.0.0.1", until), Is.False);
            // Same address, another account tried: the address lockout is already logged.
            Assert.That(notices.ShouldRecord("root", "10.0.0.1", until), Is.False);
            // Next lockout: logged again.
            Assert.That(notices.ShouldRecord("admin", "10.0.0.1", until.AddMinutes(10)), Is.True);
        });
    }
}

[TestFixture]
public sealed class RateLimitRulesTests
{
    [TestCase("user-oid", "10.0.0.1", "user-oid")]
    [TestCase("service:web", "203.0.113.7", "service:web@203.0.113.7")]
    [TestCase("service:web", null, "service:web@?")]
    [TestCase(null, "10.0.0.1", "10.0.0.1")]
    [TestCase(null, null, "anonymous")]
    public void Partition_WhenTheCallerIsAPersonOrTheInterface_ShouldSplitTheInterfaceByIp(string? user, string? ip, string expected) =>
        Assert.That(RateLimitRules.Partition(user, ip), Is.EqualTo(expected));

    [TestCase(3000, 3000, 50, 1.0)]
    [TestCase(300, 300, 5, 1.0)]
    [TestCase(5, 5, 1, 12.0)]
    [TestCase(0, 1, 1, 60.0)]
    public void Bucket_WhenALimitPerMinuteIsSet_ShouldRefillEverySecondWithinTheSameBudget(long perMinute, int limit, int perPeriod, double seconds) =>
        Assert.That(RateLimitRules.Bucket(perMinute), Is.EqualTo((limit, perPeriod, TimeSpan.FromSeconds(seconds))));
}

/// <summary>"Local sign-in refused": the notification carries the time of the refusal, in the server's local time zone.</summary>
[TestFixture]
public sealed class LocalLoginNotifierTests
{
    [Test]
    public async Task RecordAsync_WhenThresholdReached_ShouldPutTheLocalTimeInTheTitle()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("t", TimeSpan.FromHours(1), "t", "t");
        var time = Substitute.For<TimeProvider>();
        time.GetUtcNow().Returns(new DateTimeOffset(2026, 11, 8, 13, 5, 0, TimeSpan.Zero));
        time.LocalTimeZone.Returns(zone);
        var events = Substitute.For<Wilco.Api.Services.INotificationEvents>();
        events.SendsAsync(Arg.Any<NotificationOccurrence>(), Arg.Any<CancellationToken>()).Returns(true);
        NotificationOccurrence? raised = null;
        events.Post(Arg.Do<NotificationOccurrence>(o => raised = o));
        var notifier = new Wilco.Api.Services.LocalLoginNotifier(events, time, Substitute.For<Microsoft.Extensions.Logging.ILogger<Wilco.Api.Services.LocalLoginNotifier>>());

        await notifier.RecordAsync("jules", "10.0.0.1", LocalLoginOutcome.Failed);

        Assert.That(raised, Is.Not.Null);
        Assert.That(raised!.Title.ToString(), Does.Contain("08/11/2026 14:05"));
        Assert.That(raised.Link, Is.EqualTo("/audit"));
    }
}
