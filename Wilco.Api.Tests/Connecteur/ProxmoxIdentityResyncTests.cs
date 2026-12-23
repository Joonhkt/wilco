using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;
using Wilco.Api.Tests.Support;
using Entities.Models;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Identite;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>Resync of Proxmox identities at sign-in: a pass only if the last one is older than the configured delay.</summary>
[TestFixture]
public sealed class ProxmoxIdentityResyncTests
{
    private IDatacenterRepository _Datacenters = null!;
    private ISettingsService _Settings = null!;
    private MovableTime _Time = null!;
    private ProxmoxIdentityService _Service = null!;

    [TearDown]
    public void TearDown() => _Service.Dispose();

    [SetUp]
    public void SetUp()
    {
        _Datacenters = Substitute.For<IDatacenterRepository>();
        _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<DatacenterRecord>>([]));
        _Settings = Substitute.For<ISettingsService>();
        _Settings.GetInteger(ZoneSettings.IdentitySignInMinutes).Returns(5);
        _Time = new MovableTime(new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero));
        // No provisioned datacenter: a pass reads neither Graph nor the database, it only notes its time.
        _Service = new ProxmoxIdentityService(Substitute.For<IDbContextFactory<WilcoDbContext>>(), null!, null!, _Datacenters,
            null!, Substitute.For<ICoffreSecrets>(), Substitute.For<IAuditService>(), _Settings, _Time,
            NullLoggerFactory.Instance);
    }

    private int Passes => _Datacenters.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IDatacenterRepository.GetAllAsync));

    private async Task WaitForPassesAsync(int expected)
    {
        for (var i = 0; i < 100 && Passes < expected; i++)
            await Task.Delay(20);
        await Task.Delay(100); // let an extra pass show itself
    }

    [Test]
    public async Task TriggerIfStale_WhenNoPassYet_ShouldStartOne()
    {
        _Service.TriggerIfStale("jules@example.net");

        await WaitForPassesAsync(1);
        Assert.That(Passes, Is.EqualTo(1));
    }

    [Test]
    public async Task TriggerIfStale_WhenLastPassIsRecent_ShouldNotStartAnother()
    {
        _Service.Trigger("jules@example.net");
        await WaitForPassesAsync(1);
        _Time.Advance(TimeSpan.FromMinutes(4));

        _Service.TriggerIfStale("marie@example.net");

        await WaitForPassesAsync(2);
        Assert.That(Passes, Is.EqualTo(1));
    }

    [Test]
    public async Task TriggerIfStale_WhenLastPassIsOlderThanTheDelay_ShouldStartOne()
    {
        _Service.Trigger("jules@example.net");
        await WaitForPassesAsync(1);
        _Time.Advance(TimeSpan.FromMinutes(6));

        _Service.TriggerIfStale("marie@example.net");

        await WaitForPassesAsync(2);
        Assert.That(Passes, Is.EqualTo(2));
    }

    // A pass that fails (reading Graph or the database) counts as a try: no new pass at each sign-in.
    [Test]
    public async Task Pass_WhenGraphFails_ShouldNotRerunAtEveryLogin()
    {
        var coffre = Substitute.For<ICoffreSecrets>();
        coffre.Lire(Arg.Any<CleSecret>()).Returns("provision");
        _Datacenters.GetAllAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<DatacenterRecord>>([TestData.Datacenter("dc1", DatacenterProtection.Production)]));
        // Factory without a database: reading people fails, like Graph being down.
        using var service = new ProxmoxIdentityService(Substitute.For<IDbContextFactory<WilcoDbContext>>(), null!, null!, _Datacenters,
            null!, coffre, Substitute.For<IAuditService>(), _Settings, _Time, NullLoggerFactory.Instance);
        service.Trigger("jules@example.net");
        await WaitForPassesAsync(1);
        _Time.Advance(TimeSpan.FromMinutes(1));

        service.TriggerIfStale("marie@example.net");

        await WaitForPassesAsync(2);
        Assert.Multiple(() =>
        {
            Assert.That(Passes, Is.EqualTo(1));
            Assert.That(service.LastPass, Is.Null);
        });
    }

    // Reading the block starts no pass; "Retry" is audited and only runs on the datacenter of the page.
    [Test]
    public async Task RunAsync_WhenBlockReadOrRunRequested_ShouldPassOnlyOnThatDatacenterAndAudit()
    {
        var coffre = Substitute.For<ICoffreSecrets>();
        coffre.Lire(Arg.Any<CleSecret>()).Returns("provision");
        var dc1 = TestData.Datacenter("dc1", DatacenterProtection.Production);
        var dc2 = TestData.Datacenter("dc2", DatacenterProtection.Production);
        _Datacenters.GetAsync("dc1", Arg.Any<CancellationToken>()).Returns(dc1);
        var audit = Substitute.For<IAuditService>();
        using var service = new ProxmoxIdentityService(Substitute.For<IDbContextFactory<WilcoDbContext>>(), null!, null!, _Datacenters,
            new LocalOnly(), coffre, audit, _Settings, _Time, NullLoggerFactory.Instance);
        var user = new AppUser("jules", "jules@example.net", [], null, null);

        await service.GetAsync("dc1", user, CancellationToken.None);
        await WaitForPassesAsync(1);
        var afterRead = Passes;
        await service.RunAsync("dc1", user, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(afterRead, Is.Zero);
            Assert.That(ProxmoxIdentityService.PassDatacenters([dc1, dc2], "dc1").Select(d => d.Id), Is.EqualTo(new[] { "dc1" }));
            Assert.That(ProxmoxIdentityService.PassDatacenters([dc1, dc2], null).Select(d => d.Id), Is.EqualTo(new[] { "dc1", "dc2" }));
            Assert.That(audit.ReceivedCalls().Count(c => c.GetArguments().Contains(AuditActions.ProxmoxIdentityRun)), Is.EqualTo(1));
        });
    }

    /// <summary>Last successful pass on dc1 (identities active): Paul was read there; then a pass just done (delay not elapsed).</summary>
    private async Task RecentPassKnowingPaulAsync()
    {
        _Service.Remember("dc1", true, new ProvisioningReport(0, 0, 0, 0, 0, 0, [], true, []), null,
            new Dictionary<string, ProxmoxWishBuilder.PersonInfo> { ["oid-paul"] = new("paul@example.net", "all", "oid-paul") });
        _Service.Trigger("jules@example.net");
        await WaitForPassesAsync(1);
        _Time.Advance(TimeSpan.FromMinutes(1));
    }

    // A person signed in to wilco but not yet in Proxmox does not wait for the delay: their account is created at their sign-in.
    [Test]
    public async Task TriggerIfStale_WhenANewPersonSignsInRightAfterAPass_ShouldStartOneAnyway()
    {
        await RecentPassKnowingPaulAsync();

        _Service.TriggerIfStale("marie@example.net", "oid-marie");

        await WaitForPassesAsync(2);
        Assert.That(Passes, Is.EqualTo(2));
    }

    [Test]
    public async Task TriggerIfStale_WhenAKnownPersonSignsInRightAfterAPass_ShouldWaitForTheDelay()
    {
        await RecentPassKnowingPaulAsync();

        _Service.TriggerIfStale("paul@example.net", "oid-paul");

        await WaitForPassesAsync(2);
        Assert.That(Passes, Is.EqualTo(1));
    }

    // The same new person (Graph down, pass failed) does not restart a pass at each sign-in.
    [Test]
    public async Task TriggerIfStale_WhenTheSameNewPersonSignsInTwiceWithinTheDelay_ShouldForceOnlyOnePass()
    {
        await RecentPassKnowingPaulAsync();

        _Service.TriggerIfStale("marie@example.net", "oid-marie");
        await WaitForPassesAsync(2);
        _Time.Advance(TimeSpan.FromMinutes(1));
        _Service.TriggerIfStale("marie@example.net", "oid-marie");

        await WaitForPassesAsync(3);
        Assert.That(Passes, Is.EqualTo(2));
    }

    [Test]
    public async Task TriggerIfStale_WhenNoDatacenterHasIdentities_ShouldNotForceAPass()
    {
        _Service.Trigger("jules@example.net");
        await WaitForPassesAsync(1);
        _Time.Advance(TimeSpan.FromMinutes(1));

        _Service.TriggerIfStale("marie@example.net", "oid-marie");

        await WaitForPassesAsync(2);
        Assert.That(Passes, Is.EqualTo(1));
    }

    // Write refused for lack of an account (right just granted): one pass, once per delay for the person; never for the system.
    [Test]
    public async Task TriggerForMissing_WhenAWriteIsRefused_ShouldStartOnePassPerPersonAndDelay()
    {
        await RecentPassKnowingPaulAsync();

        _Service.TriggerForMissing("paul@example.net", "oid-paul");
        await WaitForPassesAsync(2);
        _Service.TriggerForMissing("paul@example.net", "oid-paul");
        _Service.TriggerForMissing("system", "system");
        await WaitForPassesAsync(3);
        var afterRepeat = Passes;
        _Time.Advance(TimeSpan.FromMinutes(6));
        _Service.TriggerForMissing("paul@example.net", "oid-paul");
        await WaitForPassesAsync(afterRepeat + 1);

        Assert.Multiple(() =>
        {
            Assert.That(afterRepeat, Is.EqualTo(2));
            Assert.That(Passes, Is.EqualTo(3));
        });
    }

    /// <summary>Datacenters served by the stack's connector; no pass succeeds (no database): only the request counts here.</summary>
    private sealed class LocalOnly : IProvisioningAccessFactory
    {
        public IProxmoxAccess OpenProvisioning(DatacenterRecord datacenter, string tokenSecret, TimeSpan timeout) => throw new InvalidOperationException();

        public bool IsRemote(DatacenterRecord datacenter) => false;

        public Task<BilanProvisionnement> ProvisionRemoteAsync(DatacenterRecord datacenter, IReadOnlyList<ProxmoxIdentityWish> wishes, int rotationDays,
            CancellationToken ct, string? mode = null) => throw new InvalidOperationException();
    }

    private sealed class MovableTime(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _Now = now;
        public override DateTimeOffset GetUtcNow() => _Now;
        public void Advance(TimeSpan span) => _Now += span;
    }
}
