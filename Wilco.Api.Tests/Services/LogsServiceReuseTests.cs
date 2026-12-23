using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Logs: a filter (level, search, bar) reuses the recent read of the VMs without running a command again; "Refresh" (Fresh) and
///     an elapsed delay reread; a VM without an agent is not run again while the read is reusable.
/// </summary>
[TestFixture]
public sealed class LogsServiceReuseTests
{
    private readonly MutableTime _Time = new();
    private readonly AppUser _User = new("u1", "a@b.c", [], null, "request-1");
    private IGuestCommandService _Commands = null!;
    private ILogsService _Service = null!;
    private LoadReportProgressStore _Progress = null!;

    // Speed: a node reuses its read for the same filters; a "now" that moves forward changes nothing, a chosen end does.
    [Test]
    public void NodeKey_WhenOnlyNowMoves_ShouldStayTheSameButChangeWithTheFilters()
    {
        var now = new DateTimeOffset(2026, 11, 4, 20, 0, 0, TimeSpan.Zero);
        var plain = new LogStoreFilter(["Disk"], [LogLineLevel.Error], [], now);
        Assert.Multiple(() =>
        {
            Assert.That(LogReadCache.NodeKey("node:dc1:pve1", plain with { Until = now.AddSeconds(30) }, now.AddSeconds(40)),
                Is.EqualTo(LogReadCache.NodeKey("node:dc1:pve1", plain with { Terms = ["disk"] }, now)));
            Assert.That(LogReadCache.NodeKey("node:dc1:pve1", plain with { Terms = ["cpu"] }, now), Is.Not.EqualTo(LogReadCache.NodeKey("node:dc1:pve1", plain, now)));
            Assert.That(LogReadCache.NodeKey("node:dc1:pve1", plain with { Until = now.AddHours(-3) }, now), Is.Not.EqualTo(LogReadCache.NodeKey("node:dc1:pve1", plain, now)));
        });
    }

    // A node read at the source returns the same lines for any filter; changing the level does not reread it and "Read at"
    // keeps the time of the reused read. Read from Loki (filtered), another filter rereads it.
    [TestCase(false, 1)]
    [TestCase(true, 2)]
    public async Task ReadAsync_WhenOnlyLevelChangesOnANode_ShouldReuseItsReadUnlessTheStoreFilters(bool storeFilters, int reads)
    {
        var dc = new DatacenterRecord { Id = "dc1", Name = "Labo", ApiUrl = "https://x", TokenId = "t", TokenSecret = "s" };
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetNodesAsync(dc, Arg.Any<CancellationToken>()).Returns([new NodeSummary { DatacenterId = "dc1", DatacenterName = "Labo", Name = "pve1", Status = "online" }]);
        inventory.GetGuestsAsync(dc, Arg.Any<CancellationToken>()).Returns(Array.Empty<GuestSummary>());
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(c => long.Parse(c.Arg<SettingDefinition>().Default, System.Globalization.CultureInfo.InvariantCulture));
        var store = Substitute.For<ILogStore>();
        store.Filters(Arg.Any<LogSourceDto>()).Returns(storeFilters);
        store.ReadAsync(Arg.Any<LogSourceDto>(), Arg.Any<DateTimeOffset>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>(), Arg.Any<LogStoreFilter?>())
            .Returns(new LogStoreRead([new LogEntry(_Time.GetUtcNow().AddMinutes(-1), "pve1", LogLineLevel.Error, "disk failed")], null));
        var service = new LogsService(datacenters, inventory, store, Substitute.For<IDockerService>(), access, Substitute.For<ILogAlertService>(), settings, _Time,
            Substitute.For<IHttpContextAccessor>(), new LogReadCache(), new LoadReportProgressStore(TimeProvider.System),
            new LoadReportEtaStore(Substitute.For<ISettingsService>()), NullLogger<LogsService>.Instance);

        var first = await service.ReadAsync(new LogsQuery { Hours = 24, Levels = [LogLineLevel.Error, LogLineLevel.Warning] }, _User, CancellationToken.None);
        _Time.Advance(TimeSpan.FromSeconds(30));
        var second = await service.ReadAsync(new LogsQuery { Hours = 24, Levels = [LogLineLevel.Info] }, _User, CancellationToken.None);

        await store.Received(reads).ReadAsync(Arg.Any<LogSourceDto>(), Arg.Any<DateTimeOffset>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>(), Arg.Any<LogStoreFilter?>());
        Assert.That(second.ReadAt, Is.EqualTo(reads == 1 ? first.ReadAt : first.ReadAt.AddSeconds(30)));
    }

    // Performance: the datacenters are read together; the list keeps the order of the datacenters, nodes then VMs.
    [Test]
    public async Task SourcesAsync_WhenTheFirstDatacenterIsSlow_ShouldReadTheOthersMeanwhileAndKeepTheOrder()
    {
        var slow = new DatacenterRecord { Id = "dc1", Name = "Lent", ApiUrl = "https://x", TokenId = "t", TokenSecret = "s" };
        var fast = new DatacenterRecord { Id = "dc2", Name = "Vif", ApiUrl = "https://y", TokenId = "t", TokenSecret = "s" };
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([slow, fast]);
        var secondAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetNodesAsync(slow, Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            // Read one after the other, the second would never be requested: the timeout cuts the test.
            await secondAsked.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return (IReadOnlyList<NodeSummary>)[new NodeSummary { DatacenterId = "dc1", DatacenterName = "Lent", Name = "pve1", Status = "online" }];
        });
        inventory.GetNodesAsync(fast, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            secondAsked.TrySetResult();
            return Task.FromResult<IReadOnlyList<NodeSummary>>([new NodeSummary { DatacenterId = "dc2", DatacenterName = "Vif", Name = "pve9", Status = "online" }]);
        });
        inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>())
            .Returns(c => Task.FromResult<IReadOnlyList<GuestSummary>>([new GuestSummary { DatacenterId = c.Arg<DatacenterRecord>().Id, DatacenterName = c.Arg<DatacenterRecord>().Name, VmId = 100, Name = "app-" + c.Arg<DatacenterRecord>().Id, Node = "n", Type = GuestType.Qemu, Status = "running" }]));
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(c => long.Parse(c.Arg<SettingDefinition>().Default, System.Globalization.CultureInfo.InvariantCulture));
        var service = new LogsService(datacenters, inventory, Substitute.For<ILogStore>(), Substitute.For<IDockerService>(), access, Substitute.For<ILogAlertService>(), settings,
            _Time, Substitute.For<IHttpContextAccessor>(), new LogReadCache(), new LoadReportProgressStore(TimeProvider.System),
            new LoadReportEtaStore(Substitute.For<ISettingsService>()), NullLogger<LogsService>.Instance);

        var sources = await service.SourcesAsync(_User, CancellationToken.None);

        Assert.That(sources.Select(s => $"{s.DatacenterId} {s.Kind} {s.Name}"),
            Is.EqualTo(new[] { "dc1 Node pve1", "dc1 Vm app-dc1", "dc2 Node pve9", "dc2 Vm app-dc2" }));
    }

    // Preview of an alert (nodes only): never a search for Docker containers, one command per host run for nothing at each keystroke.
    [Test]
    public async Task PreviewAsync_WhenAnAlertIsSimulated_ShouldReadNodesWithoutSearchingContainers()
    {
        var dc = new DatacenterRecord { Id = "dc1", Name = "Labo", ApiUrl = "https://x", TokenId = "t", TokenSecret = "s" };
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetNodesAsync(dc, Arg.Any<CancellationToken>()).Returns([new NodeSummary { DatacenterId = "dc1", DatacenterName = "Labo", Name = "pve1", Status = "online" }]);
        inventory.GetGuestsAsync(dc, Arg.Any<CancellationToken>()).Returns(Array.Empty<GuestSummary>());
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(c => long.Parse(c.Arg<SettingDefinition>().Default, System.Globalization.CultureInfo.InvariantCulture));
        var store = Substitute.For<ILogStore>();
        store.ReadAsync(Arg.Any<LogSourceDto>(), Arg.Any<DateTimeOffset>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>(), Arg.Any<LogStoreFilter?>())
            .Returns(new LogStoreRead([new LogEntry(_Time.GetUtcNow().AddMinutes(-1), "pve1", LogLineLevel.Error, "disk failed")], null));
        var docker = Substitute.For<IDockerService>();
        var service = new LogsService(datacenters, inventory, store, docker, access, Substitute.For<ILogAlertService>(), settings, _Time,
            Substitute.For<IHttpContextAccessor>(), new LogReadCache(), new LoadReportProgressStore(TimeProvider.System),
            new LoadReportEtaStore(Substitute.For<ISettingsService>()), NullLogger<LogsService>.Instance);

        var preview = await service.PreviewAsync(new LogAlertRequest { Pattern = "disk", Threshold = 1, Minutes = 10 }, _User, CancellationToken.None);

        Assert.That((preview.Problem, preview.Matches), Is.EqualTo(((string?)null, 1)));
        await docker.DidNotReceiveWithAnyArgs().SearchAsync(default!, default, default);
    }

    [SetUp]
    public void SetUp()
    {
        var dc = new DatacenterRecord { Id = "dc1", Name = "Labo", ApiUrl = "https://x", TokenId = "t", TokenSecret = "s" };
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetNodesAsync(dc, Arg.Any<CancellationToken>()).Returns(Array.Empty<NodeSummary>());
        inventory.GetGuestsAsync(dc, Arg.Any<CancellationToken>()).Returns(
            [new GuestSummary { DatacenterId = "dc1", DatacenterName = "Labo", VmId = 100, Type = GuestType.Qemu, Name = "a", Status = "running" }]);
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        var docker = Substitute.For<IDockerService>();
        docker.SearchAsync(Arg.Any<AppUser>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<DockerSearchItemDto>());
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(c => long.Parse(c.Arg<SettingDefinition>().Default, System.Globalization.CultureInfo.InvariantCulture));
        _Commands = Substitute.For<IGuestCommandService>();
        _Commands.ReadErrorsAsync("dc1", 100, Arg.Any<AppUser>(), Arg.Any<CancellationToken>())
            .Returns(new GuestCommandResultDto { Target = "VM 100 a", ExitCode = 0, Output = "" });
        _Service = new LogsService(datacenters, inventory,
            new DirectLogStore(inventory, Substitute.For<IProxmoxClientFactory>(), _Commands, docker, settings, _Time, NullLogger<DirectLogStore>.Instance), docker, access, Substitute.For<ILogAlertService>(),
            settings, _Time, Substitute.For<IHttpContextAccessor>(), new LogReadCache(), _Progress = new LoadReportProgressStore(TimeProvider.System),
            new LoadReportEtaStore(Substitute.For<ISettingsService>()), NullLogger<LogsService>.Instance);
    }

    private Task<LogsReadDto> ReadAsync(LogsQuery query) => _Service.ReadAsync(query, _User, CancellationToken.None);

    private Task<GuestCommandResultDto> Received(int count) => _Commands.Received(count).ReadErrorsAsync("dc1", 100, Arg.Any<AppUser>(), Arg.Any<CancellationToken>());

    [Test]
    public async Task ReadAsync_WhenOnlyLevelChanges_ShouldNotRunGuestCommandAgain()
    {
        await ReadAsync(new LogsQuery { Hours = 24 });
        _Time.Advance(TimeSpan.FromSeconds(30));
        await ReadAsync(new LogsQuery { Hours = 24, Levels = [LogLineLevel.Error], Search = "disk" });

        await Received(1);
    }

    [Test]
    public async Task ReadAsync_WhenFresh_ShouldRunGuestCommandAgain()
    {
        await ReadAsync(new LogsQuery { Hours = 24 });
        await ReadAsync(new LogsQuery { Hours = 24, Fresh = true });

        await Received(2);
    }

    // On opening, the quick read shows the VM read 10 min ago (read time kept), without running a command again.
    [Test]
    public async Task ReadAsync_WhenTheOpeningReadFindsAnOlderVmRead_ShouldShowItWithoutRunningACommand()
    {
        var first = await ReadAsync(new LogsQuery { Hours = 24 });
        _Time.Advance(TimeSpan.FromMinutes(10));
        var opening = await ReadAsync(new LogsQuery { Hours = 24, NodesOnly = true });

        await Received(1);
        Assert.That((opening.ReadSources.Count, opening.ReadAt), Is.EqualTo((1, first.ReadAt)));
    }

    [Test]
    public async Task ReadAsync_WhenReuseExpired_ShouldRunGuestCommandAgain()
    {
        await ReadAsync(new LogsQuery { Hours = 24 });
        _Time.Advance(TimeSpan.FromSeconds(121));
        await ReadAsync(new LogsQuery { Hours = 24 });

        await Received(2);
    }

    [Test]
    public async Task ReadAsync_WhenAgentAbsentRecently_ShouldNotRetryVm()
    {
        _Commands.ReadErrorsAsync("dc1", 100, Arg.Any<AppUser>(), Arg.Any<CancellationToken>())
            .Returns<GuestCommandResultDto>(_ => throw new GuestAgentAbsentException("VM 100 a : agent absent"));

        await ReadAsync(new LogsQuery { Hours = 24 });
        var second = await ReadAsync(new LogsQuery { Hours = 24, Levels = [LogLineLevel.Error] });

        await Received(1);
        Assert.That(second.Errors.Single().Reason, Does.Contain("QEMU"), "la source reste en erreur « agent absent »");
    }

    /// <summary>A VM without an agent reread from the cache: the text comes in the language of the read, and the reused read is not counted as
    /// failed.</summary>
    [Test]
    [SetCulture("en-US")]
    [SetUICulture("en-US")]
    public async Task Read_WhenAgentAbsentCached_ShouldNotFailProgressAndShouldTranslate()
    {
        _Commands.ReadErrorsAsync("dc1", 100, Arg.Any<AppUser>(), Arg.Any<CancellationToken>())
            .Returns<GuestCommandResultDto>(_ => throw new GuestAgentAbsentException("VM 100 a : agent QEMU absent ou arrêté"));

        await ReadAsync(new LogsQuery { Hours = 24 });
        var second = await ReadAsync(new LogsQuery { Hours = 24, Levels = [LogLineLevel.Error], ReadId = "second" });

        await Received(1);
        Assert.Multiple(() =>
        {
            Assert.That(second.Errors.Single().Reason, Does.Contain("guest agent").And.Not.Contain("absent"), "texte dans la langue de la lecture");
            Assert.That(_Progress.Snapshot("second").Failed, Is.False, "une lecture réutilisée n'est pas un échec de lecture");
        });
    }

    [Test]
    public async Task ReadAsync_WhenVmTimedOut_ShouldBeErrorAndNotReused()
    {
        _Commands.ReadErrorsAsync("dc1", 100, Arg.Any<AppUser>(), Arg.Any<CancellationToken>())
            .Returns(new GuestCommandResultDto { Target = "VM 100 a", ExitCode = 124, TimedOut = true, Output = "", Seconds = 30 });

        var first = await ReadAsync(new LogsQuery { Hours = 24 });
        await ReadAsync(new LogsQuery { Hours = 24, Levels = [LogLineLevel.Error] });

        await Received(2);
        Assert.That(first.Errors, Has.Count.EqualTo(1), "VM lente : source en erreur, jamais « 0 ligne »");
    }

    private sealed class MutableTime : TimeProvider
    {
        private DateTimeOffset _Now = new(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _Now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public void Advance(TimeSpan by) => _Now += by;
    }
}
