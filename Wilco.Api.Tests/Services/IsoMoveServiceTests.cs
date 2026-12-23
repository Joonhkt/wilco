using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"Move to": a job with one step per ISO, ejection then removal of the original only after the verified copy, refusal before
/// launch.</summary>
[TestFixture]
public sealed class IsoMoveServiceTests
{
    private static readonly AppUser User = new("user:jules", "jules@example.com", ["DevOps"], null, null);
    private static readonly DatacenterRecord Dc = new() { Id = "dc1", Name = "Lyon Prod", ApiUrl = "https://x", TokenId = "t", TokenSecret = "s" };
    private static readonly IsoUseDto Vm = new(101, "test-02");

    private IIsoService _Isos = null!;
    private IGuestOperationsService _Guests = null!;
    private IJobRunner _Jobs = null!;
    private FakeShell _Shell = null!;
    private readonly List<string> _Order = [];
    private IAccessContext _Access = null!;
    private IReadOnlyList<JobStep> _Steps = [];
    private IsoMoveService _Service = null!;
    private readonly HashSet<string> _Ejected = [];
    private string? _LoadedLater;

    private static IsoFileDto Iso(string name, long size, string storage = "local", bool shared = false, string node = "pve1", params IsoUseDto[] used) =>
        new() { Storage = storage, Node = node, Shared = shared, VolId = $"{storage}:iso/{name}", Name = name, Size = size, UsedBy = used };

    [SetUp]
    public void SetUp()
    {
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns(Dc);
        inventory.GetGuestsAsync(Dc, Arg.Any<CancellationToken>()).Returns([new GuestSummary { DatacenterId = "dc1", DatacenterName = "Lyon Prod", VmId = 101, Name = "test-02" }]);
        _Isos = Substitute.For<IIsoService>();
        // Library reread at each call: the drive of test-02 follows the ejections made; _LoadedLater = ISO put into a drive after the plan.
        _Ejected.Clear();
        _LoadedLater = null;
        _Isos.GetLibraryAsync("dc1", Arg.Any<CancellationToken>()).Returns(_ => new IsoLibraryDto
        {
            DatacenterId = "dc1",
            Files =
            [
                Iso("big.iso", 5L << 30), Iso("small.iso", 1L << 20, used: _Ejected.Contains("small.iso") ? [] : [Vm]), Iso("taken.iso", 1),
                Iso("taken.iso", 1, "nas-iso", true)
            ],
            Storages = [new("local", "pve1", false, 100L << 30, 1L << 30), new("nas-iso", "pve1", true, 6L << 30, 1L << 30)]
        } is var library && _LoadedLater is { } later
            ? library with { Files = [.. library.Files.Select(f => f.Name == later && f.Storage == "local" ? f with { UsedBy = [new IsoUseDto(102, "web-03")] } : f)] }
            : library);
        _Guests = Substitute.For<IGuestOperationsService>();
        _Jobs = Substitute.For<IJobRunner>();
        _Jobs.StartAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), Arg.Do<IReadOnlyList<JobStep>>(s => _Steps = s),
                Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<OperationCode?>())
            .Returns(new JobDto { Id = "job1", Title = "t", Tool = ToolIds.IsoMove, DatacenterId = "dc1", DatacenterName = "Lyon Prod", RequestedBy = "jules" });
        _Order.Clear();
        _Shell = new FakeShell(_Order);
        _Guests.When(g => g.SetCdromAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<GuestCdromRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>()))
            .Do(c =>
            {
                _Order.Add($"eject {c.ArgAt<int>(1)} {c.ArgAt<GuestCdromRequest>(2).Only}");
                _Ejected.Add(c.ArgAt<GuestCdromRequest>(2).Only!.Split('/')[^1]);
            });
        _Isos.When(i => i.RemoveMovedAsync(Arg.Any<DatacenterRecord>(), Arg.Any<IsoFileDto>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>()))
            .Do(c => _Order.Add($"remove {c.ArgAt<IsoFileDto>(1).VolId} → {c.ArgAt<string>(2)} last={c.ArgAt<bool>(3)}"));
        _Access = Substitute.For<IAccessContext>();
        _Access.Scope(Capabilities.VmConfig).Returns(AccessScope.Everything);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(IsoSettings.MoveMarginPercent).Returns(5);
        settings.GetInteger(IsoSettings.MoveMinutes).Returns(120);
        _Service = new IsoMoveService(inventory, _Isos, _Guests, _Jobs, _Access, _Shell, settings);
    }

    [TearDown]
    public void TearDown() => _Service.Dispose();

    private static IsoMoveRequest Request(bool copy = false, string? confirm = null, params string[] names) => new()
    {
        Items = [.. names.Select(n => new IsoMoveItem($"local:iso/{n}", "pve1"))], TargetStorage = "nas-iso", Copy = copy, Confirm = confirm
    };

    private static async Task RunAsync(JobStep step) => await step.Run!(new JobStepContext("job1", 0, _ => Task.CompletedTask, _ => Task.CompletedTask), CancellationToken.None);

    [Test]
    public async Task MoveAsync_WhenTheCopyIsChecked_ShouldEjectThenRemoveTheOriginal()
    {
        _Shell.Answer = new NodeSshRun(true, null, null, "moved=nas-iso:iso/small.iso sha256=" + new string('a', 64));
        await _Service.MoveAsync("dc1", Request(names: ["small.iso", "taken.iso"]), User, CancellationToken.None);

        Assert.That(_Steps.Select(s => s.Label), Is.EqualTo(new[] { "taken.iso (pve1)", "small.iso (pve1)" }), "une étape par ISO, plus petites d'abord");
        foreach (var step in _Steps)
            await RunAsync(step);
        Assert.That(_Order, Is.EqualTo(new[]
        {
            $"pve1 local:small.iso:nas-iso {AuditActions.IsoMove}", "eject 101 local:iso/small.iso", "remove local:iso/small.iso → nas-iso:iso/small.iso last=True"
        }), "copie vérifiée, puis lecteur vidé, puis original retiré ; le nom pris n'est jamais envoyé");
    }

    [Test]
    public async Task MoveAsync_WhenAVmLoadedTheIsoAfterThePlan_ShouldKeepTheOriginal()
    {
        _Shell.Answer = new NodeSshRun(true, null, null, "moved=nas-iso:iso/small.iso sha256=" + new string('a', 64));
        await _Service.MoveAsync("dc1", Request(names: ["small.iso"]), User, CancellationToken.None);
        // Between the launch and the step (the copies take time), web-03 received small.iso in its drive (test-02 itself is ejected by the plan).
        _LoadedLater = "small.iso";

        ApiException? refused = null;
        try
        {
            await RunAsync(_Steps.Single());
        }
        catch (ApiException ex)
        {
            refused = ex;
        }

        Assert.That(refused?.Message, Does.Contain("web-03"), "l'original reste, la VM qui l'a dans son lecteur est nommée");
        await _Isos.DidNotReceiveWithAnyArgs().RemoveMovedAsync(default!, default!, default!, default, default!, default);
    }

    [Test]
    public async Task MoveAsync_WhenTheCheckFails_ShouldKeepTheOriginalAndTheDrive()
    {
        _Shell.Answer = new NodeSshRun(false, "code 4", "") { Stderr = "sha256 differs: copy removed, original kept" };
        await _Service.MoveAsync("dc1", Request(names: ["small.iso"]), User, CancellationToken.None);

        var failure = await Assert.ThrowsAsync<ApiException>(() => RunAsync(_Steps.Single()));
        Assert.That(failure!.Message, Does.Contain("sha256 differs"));
        await _Guests.DidNotReceiveWithAnyArgs().SetCdromAsync(default!, default, default!, default!, default);
        await _Isos.DidNotReceiveWithAnyArgs().RemoveMovedAsync(default!, default!, default!, default, default!, default);
    }

    [Test]
    public async Task MoveAsync_WhenCopying_ShouldNeitherEjectNorRemove()
    {
        _Shell.Answer = new NodeSshRun(true, null, "");
        await _Service.MoveAsync("dc1", Request(copy: true, names: ["small.iso"]), User, CancellationToken.None);
        await RunAsync(_Steps.Single());

        await _Guests.DidNotReceiveWithAnyArgs().SetCdromAsync(default!, default, default!, default!, default);
        await _Isos.DidNotReceiveWithAnyArgs().RemoveMovedAsync(default!, default!, default!, default, default!, default);
        Assert.That(_Order, Is.EqualTo(new[] { $"pve1 local:small.iso:nas-iso {AuditActions.IsoCopy}" }));
        await _Isos.Received().CopySourceAsync("dc1", "local:iso/small.iso", "nas-iso:iso/small.iso", Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task MoveAsync_WhenRefused_ShouldStartNothing()
    {
        var room = await Assert.ThrowsAsync<ApiException>(() => _Service.MoveAsync("dc1", Request(names: ["big.iso"]), User, CancellationToken.None));
        Assert.That(room!.Message, Does.StartWith(Messages.Iso_Move_NoRoom.Split('{')[0]), "5 Go libres moins 5 % de 6 Go : 5 Go ne tiennent pas");
        var taken = await Assert.ThrowsAsync<ApiException>(() => _Service.MoveAsync("dc1", Request(names: ["taken.iso"]), User, CancellationToken.None));
        Assert.That(taken!.Message, Is.EqualTo(Messages.Iso_Move_Nothing), "nom pris : ignorée, rien d'autre à faire");
        await Assert.ThrowsAsync<ApiException>(() => _Service.MoveAsync("dc1", Request(names: ["small.iso"]) with { TargetStorage = "local", TargetNode = "pve1" },
            User, CancellationToken.None));
        await _Jobs.DidNotReceiveWithAnyArgs().StartAsync(default!, default!, default!, default!, default!, default);
    }

    [Test]
    public async Task MoveAsync_WhenEveryIsoIsChosen_ShouldAskForTheTargetName()
    {
        var all = new IsoMoveRequest
        {
            Items = [new("local:iso/big.iso", "pve1"), new("local:iso/small.iso", "pve1"), new("local:iso/taken.iso", "pve1"), new("nas-iso:iso/taken.iso", "pve1")],
            TargetStorage = "nas-iso", Copy = true
        };
        var refused = await Assert.ThrowsAsync<ApiException>(() => _Service.MoveAsync("dc1", all, User, CancellationToken.None));
        Assert.That(refused!.Message, Does.Contain("nas-iso"));
    }

    [Test]
    public async Task MoveAsync_WhenAMoveRunsOnTheNode_ShouldRefuseASecondOne()
    {
        await _Service.MoveAsync("dc1", Request(copy: true, names: ["small.iso"]), User, CancellationToken.None);
        _Jobs.Get("job1").Returns(new JobDto { Id = "job1", Title = "t", Tool = ToolIds.IsoMove, DatacenterId = "dc1", DatacenterName = "Lyon Prod", RequestedBy = "jules" });

        var busy = await Assert.ThrowsAsync<ApiException>(() => _Service.MoveAsync("dc1", Request(copy: true, names: ["small.iso"]), User, CancellationToken.None));
        Assert.That(busy!.Message, Does.Contain("pve1"));
    }

    [Test]
    public async Task MoveAsync_WhenADriveIsOutOfScope_ShouldRefuse()
    {
        _Access.Scope(Capabilities.VmConfig).Returns(AccessScope.Nothing);
        await Assert.ThrowsAsync<ApiException>(() => _Service.MoveAsync("dc1", Request(names: ["small.iso"]), User, CancellationToken.None));
        await _Jobs.DidNotReceiveWithAnyArgs().StartAsync(default!, default!, default!, default!, default!, default);
    }

    private sealed class FakeShell(List<string> order) : IIsoMoveShell
    {
        public NodeSshRun Answer { get; set; } = new(true, null, "");

        public Task<NodeSshRun> RunAsync(DatacenterRecord datacenter, string node, string argument, string auditDetails, string auditAction, AppUser user,
            Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
        {
            order.Add($"{node} {argument} {auditAction}");
            return Task.FromResult(Answer);
        }
    }
}
