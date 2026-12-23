using Entities.Models;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Security: a new VM that reuses number 108 had the profiles of the old VM 108 checked, and modifying one
///     of these profiles would have pushed its rules to it. A profile set before the creation of the current VM of that number is neither shown
///     nor updated.
/// </summary>
[TestFixture]
public sealed class FirewallProfileReusedNumberTests
{
    private static readonly DateTimeOffset _Born = new(2026, 11, 12, 23, 15, 0, TimeSpan.Zero);
    private static readonly FirewallProfileTarget _Vm = new() { Kind = FirewallTargetKind.Guest, DatacenterId = "labo", VmId = 108 };
    private static readonly AppUser _User = new("u1", "u1@x", [], null, null);

    [Test]
    public async Task ApplicationsAsync_WhenTheProfileWasPosedOnTheOldVmOfTheNumber_ShouldNotTickItAndForgetIt()
    {
        var (service, store, _) = Build(_Born.AddHours(-18));

        var shown = await service.ApplicationsAsync(null, [_Vm.Id], CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(shown, Is.Empty);
            Assert.That(store.Forgotten, Is.EqualTo(new[] { (108, _Born.AddSeconds(-60)) }));
        });
    }

    [Test]
    public async Task ApplicationsAsync_WhenTheProfileWasPosedOnTheCurrentVm_ShouldStayTicked()
    {
        var (service, store, _) = Build(_Born.AddMinutes(10));

        var shown = await service.ApplicationsAsync(null, [_Vm.Id], CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(shown.Select(a => a.ProfileKey), Is.EqualTo(new[] { "application" }));
            Assert.That(store.Forgotten, Is.Empty);
        });
    }

    [Test]
    public async Task UpdateAsync_WhenTheOnlyTargetIsTheOldVmOfAReusedNumber_ShouldPushNothing()
    {
        var (service, store, jobs) = Build(_Born.AddHours(-18));
        var request = new FirewallProfileRequest
            { Name = "Application", Rules = [new FirewallProfileRuleDto { Action = "ACCEPT", Proto = "tcp", Dport = "8443" }] };

        var saved = await service.UpdateAsync("application", request, _User, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(saved.Jobs, Is.Empty, "aucune règle poussée sur la VM neuve");
            Assert.That(saved.RemovedTargets, Is.EqualTo(1));
            Assert.That(jobs.ReceivedCalls(), Is.Empty);
            Assert.That(store.Forgotten, Is.EqualTo(new[] { (108, _Born.AddSeconds(-60)) }));
        });
    }

    private static (FirewallProfileService Service, FakeStore Store, IJobRunner Jobs) Build(DateTimeOffset appliedAt)
    {
        var profile = new FirewallProfileDto { Key = "application", Name = "Application", Version = 1 };
        var application = new FirewallProfileApplicationDto { Target = _Vm, ProfileKey = "application", AppliedVersion = 1, AppliedAt = appliedAt };
        var store = new FakeStore(profile, application);
        var guests = Substitute.For<IGuestOperationsService>();
        guests.GetCreationAsync("labo", 108, Arg.Any<CancellationToken>()).Returns(new GuestCreation(_Born, null));
        var inventory = Substitute.For<IInventoryService>();
        var datacenter = new DatacenterRecord { Id = "labo", Name = "Labo", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };
        inventory.GetDatacenterAsync("labo", Arg.Any<CancellationToken>()).Returns(datacenter);
        inventory.FindGuestAsync("labo", 108, Arg.Any<CancellationToken>()).Returns(new GuestContext(datacenter,
            new GuestSummary { DatacenterId = "labo", DatacenterName = "Labo", VmId = 108, Type = GuestType.Qemu, Name = "n2-infra-vm1", Node = "pve-demo1" }));
        var jobs = Substitute.For<IJobRunner>();
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(InventaireSettings.ReusedNumberMarginSeconds).Returns(60);
        var service = new FirewallProfileService(store, inventory, guests, Substitute.For<IClusterFirewallService>(), jobs, Substitute.For<IAuditService>(), settings);
        return (service, store, jobs);
    }

    /// <summary>A profile set on VM 108; the requested forgets are recorded and remove the application.</summary>
    private sealed class FakeStore(FirewallProfileDto profile, FirewallProfileApplicationDto application) : IFirewallProfileStore
    {
        private readonly List<FirewallProfileApplicationDto> _Applications = [application];

        public List<(int VmId, DateTimeOffset Before)> Forgotten { get; } = [];

        public Task<IReadOnlyList<FirewallProfileDto>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<FirewallProfileDto>>([profile]);

        public Task<FirewallProfileDto?> GetAsync(string key, CancellationToken ct) => Task.FromResult<FirewallProfileDto?>(key == profile.Key ? profile : null);

        public Task<FirewallProfileDto> CreateAsync(FirewallProfileRequest request, string? builtinKey, string by, CancellationToken ct) => throw new NotSupportedException();

        public Task<FirewallProfileDto?> UpdateAsync(string key, FirewallProfileRequest request, string by, CancellationToken ct) =>
            Task.FromResult<FirewallProfileDto?>(profile with { Version = profile.Version + 1 });

        public Task<FirewallProfileDto?> DeleteAsync(string key, AppUser user, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<FirewallProfileDto>> RestoreBuiltinsAsync(string by, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<FirewallProfileApplicationDto>> ApplicationsAsync(string? profileKey, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<FirewallProfileApplicationDto>>([.. _Applications]);

        public Task<IReadOnlyList<FirewallProfileApplicationDto>> ApplicationsOfAsync(IReadOnlyCollection<string> targetIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<FirewallProfileApplicationDto>>([.. _Applications.Where(a => targetIds.Contains(a.Target.Id))]);

        public Task<bool> ForgetAsync(string targetId, string profileKey, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<string>> RemoveTargetAsync(string targetId, CancellationToken ct) => throw new NotSupportedException();

        public Task RecordAsync(FirewallProfileTarget target, string profileKey, int version, IReadOnlyDictionary<string, string> values, string by,
            CancellationToken ct) => throw new NotSupportedException();

        public Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct)
        {
            foreach (var vmId in vmIds)
            {
                Forgotten.Add((vmId, before));
                _Applications.RemoveAll(a => a.Target.DatacenterId == datacenterId && a.Target.VmId == vmId && a.AppliedAt < before);
            }

            return Task.CompletedTask;
        }

        public Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>Application through the API without the shown name of the VM: refused like bulk actions, never a skipped identity check.</summary>
    [Test]
    public async Task ApplyAsync_WhenAGuestTargetHasNoShownName_ShouldRefuseIdentityRequired()
    {
        var (service, _, jobs) = Build(_Born);

        var refused = await Assert.ThrowsAsync<Wilco.Api.Exceptions.ApiException>(async () =>
            await service.ApplyAsync(new FirewallProfileApplyRequest { Targets = [_Vm], Profiles = [new FirewallProfileChoice { Key = "application" }] }, _User,
                CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(refused!.StatusCode, Is.EqualTo(400));
            Assert.That(refused.Message, Does.StartWith("Identité requise"));
            Assert.That(jobs.ReceivedCalls(), Is.Empty, "rien n'est lancé");
        });
    }
}
