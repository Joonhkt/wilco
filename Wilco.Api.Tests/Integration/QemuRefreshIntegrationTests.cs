using System.Globalization;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>"Restart through live migration" against the fake cluster: 3 VMs on the old QEMU (FAKEPVE_QEMU_OLD).</summary>
[TestFixture]
public sealed class QemuRefreshIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(o => o with { OutdatedQemuGuests = 3 });
        _Client = _Factory.CreateClient();
        await ApiFactory.AllowSlowMachineAsync(_Client);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Apply_WhenAVmRunsAnOldQemu_ShouldMigrateItToANodeWithTheNewOneAndDropItFromThePreview()
    {
        var production = await ApiFactory.CreateDatacenterAsync(_Client);
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var preview = await PreviewAsync(dc.Id);
        var chosen = preview.Items.Where(i => i.Applicable).ToList();
        Assert.That(chosen, Is.Not.Empty, string.Join(" ; ", preview.Items.Select(i => $"{i.VmId} {i.Reason}")));

        var unarmed = await _Client.PostAsJsonAsync($"/api/datacenters/{production.Id}/tools/{ToolIds.QemuRefresh}/apply", Request(chosen));
        var unarmedBody = await unarmed.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/tools/{ToolIds.QemuRefresh}/apply", Request(chosen));
        var started = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(started.Success, Is.True, started.Error?.Message);
        var job = await _Client.WaitJobAsync(started.Data!.Id, 60, j => j.IsFinished);
        var after = await PreviewAsync(dc.Id);
        var audit = (await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.Migrate}", ApiFactory.Json))!
            .Data!.Items;

        Assert.Multiple(() =>
        {
            Assert.That(chosen.Select(i => i.Current), Has.All.StartWith("QEMU 9.0.2 sur "));
            Assert.That(chosen.Select(i => i.Proposed), Has.All.Contain("(QEMU 10.0.2-4)"));
            Assert.That(preview.Notes, Has.Some.EqualTo(Messages.Qemu_Note_Stay));
            Assert.That(unarmedBody!.Error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "production sans armement");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", job.Steps.Select(s => s.Message)));
            Assert.That(job.OperationNumber, Does.StartWith("1126"));
            Assert.That(after.Items.Select(i => i.VmId).Intersect(chosen.Select(i => i.VmId)), Is.Empty, "relancées : plus listées");
            foreach (var item in chosen)
            {
                Assert.That(audit.Any(a => a.EntityId == item.VmId.ToString(CultureInfo.InvariantCulture) && a.OperationNumber == job.OperationNumber),
                    Is.True, $"migration de {item.VmId} auditée sous le n° du job");
            }
        });
    }

    [Test]
    public async Task Apply_WhenTheLastCephJobDidNotFinish_ShouldNotRelaunchTheVmsAlreadyDoneSince()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var chosen = (await PreviewAsync(dc.Id, ceph: true)).Items.Where(i => i.Applicable && i.Argument is { } a && !a.Contains(':', StringComparison.Ordinal))
            .Take(2).ToList();
        Assert.That(chosen, Has.Count.EqualTo(2));
        // The 2nd VM takes a PCI device after the preview: its migration fails, the job does not go through to the end.
        var failing = _Factory.FakePveState.Guest(chosen[1].Node, "qemu", chosen[1].VmId);
        failing.Config["hostpci0"] = "0000:01:00.0";
        try
        {
            var started = (await (await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/tools/{ToolIds.QemuRefresh}/apply", Request(chosen, ceph: true)))
                .Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
            Assert.That(started.Success, Is.True, started.Error?.Message);
            var job = await _Client.WaitJobAsync(started.Data!.Id, 60, j => j.IsFinished);
            await RelaunchedLaterAsync(dc.Id, job, chosen[0].VmId, 3);
            var again = await PreviewAsync(dc.Id, ceph: true);

            Assert.Multiple(() =>
            {
                Assert.That(job.Steps.Select(s => s.State), Is.EqualTo(new[] { JobState.Ok, JobState.Error }), string.Join(" ; ", job.Steps.Select(s => s.Message)));
                Assert.That(again.Items.Select(i => i.VmId), Does.Not.Contain(chosen[0].VmId), "relancée par le job : passée");
                Assert.That(again.Items.Select(i => i.VmId), Does.Contain(chosen[1].VmId));
                Assert.That(again.Notes, Has.Some.StartWith("1 VM "));
            });
        }
        finally
        {
            failing.Config.Remove("hostpci0");
        }
    }

    /// <summary>
    ///     The fake cluster finishes a migration in a few tenths of a second: the VM restarted by the job is then so less than a second
    ///     after the job's marker, within the caution margin of <c>DoneSince</c> (uptime and marker read to the second). Its restart is set
    ///     <paramref name="seconds" /> s after the marker, like a real migration, and this instant is awaited.
    /// </summary>
    private async Task RelaunchedLaterAsync(string datacenterId, JobDto job, int vmId, int seconds)
    {
        var since = global::Entities.Services.QemuRefreshRules.CephSince(job.Origin)!.Value;
        var node = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={datacenterId}&refresh=true", ApiFactory.Json))!
            .Data!.Guests.First(g => g.VmId == vmId).Node;
        _Factory.FakePveState.Guest(node, "qemu", vmId).StartedAt = since.AddSeconds(seconds);
        if (since.AddSeconds(seconds + 0.2) - DateTimeOffset.UtcNow is var wait && wait > TimeSpan.Zero)
            await Task.Delay(wait);
    }

    [Test]
    public async Task Preview_WhenTheReadIsSlowAfterAnUnfinishedCephJob_ShouldStillSkipTheVmRelaunchedSince()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var chosen = (await PreviewAsync(dc.Id, ceph: true)).Items.Where(i => i.Applicable && i.Argument is { } a && !a.Contains(':', StringComparison.Ordinal))
            .Take(2).ToList();
        Assert.That(chosen, Has.Count.EqualTo(2));
        var failing = _Factory.FakePveState.Guest(chosen[1].Node, "qemu", chosen[1].VmId);
        failing.Config["hostpci0"] = "0000:01:00.0";
        try
        {
            var started = (await (await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/tools/{ToolIds.QemuRefresh}/apply", Request(chosen, ceph: true)))
                .Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
            Assert.That(started.Success, Is.True, started.Error?.Message);
            var job = await _Client.WaitJobAsync(started.Data!.Id, 60, j => j.IsFinished);
            // 1st VM restarted 7 s after the job's marker, then a cluster where each request takes 2 s: reading the preview (QEMU version
            // of each node, then the uptime of each VM) lasts longer than those 7 s; 4 s margin for a loaded machine (full suite).
            await RelaunchedLaterAsync(dc.Id, job, chosen[0].VmId, 7);
            _Factory.FakePveState.Latency = TimeSpan.FromSeconds(2);
            ToolPreviewDto again;
            try
            {
                again = await PreviewAsync(dc.Id, ceph: true);
            }
            finally
            {
                _Factory.FakePveState.Latency = TimeSpan.Zero;
            }

            Assert.Multiple(() =>
            {
                Assert.That(job.Steps.Select(s => s.State), Is.EqualTo(new[] { JobState.Ok, JobState.Error }), string.Join(" ; ", job.Steps.Select(s => s.Message)));
                Assert.That(again.Items.Select(i => i.VmId), Does.Not.Contain(chosen[0].VmId), "relancée depuis le repère : ne repart pas, même lue lentement");
                Assert.That(again.Items.Select(i => i.VmId), Does.Contain(chosen[1].VmId));
            });
        }
        finally
        {
            failing.Config.Remove("hostpci0");
        }
    }

    [Test]
    public async Task Preview_WhenAVmConfigurationCannotBeRead_ShouldListItAsUnreadableInCephMode()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var vm = (await PreviewAsync(dc.Id, ceph: true)).Items.First(i => i.Applicable);
        _Factory.FakePveState.UnreadableConfigs.Add(vm.VmId);
        try
        {
            var item = (await PreviewAsync(dc.Id, ceph: true)).Items.SingleOrDefault(i => i.VmId == vm.VmId);

            Assert.That(item, Is.Not.Null, "la VM illisible reste listée");
            Assert.Multiple(() =>
            {
                Assert.That(item!.Applicable, Is.False, "jamais migrée sans avoir lu sa configuration");
                Assert.That(item.Reason, Does.StartWith("Configuration illisible"));
            });
        }
        finally
        {
            _Factory.FakePveState.UnreadableConfigs.Remove(vm.VmId);
        }
    }

    [Test]
    public async Task Preview_WhenADiskStayedOnTheTemporaryStorage_ShouldOfferToPutItBack()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var vm = (await PreviewAsync(dc.Id, ceph: true)).Items.First(i => i.Applicable);
        // State left by an API restarted in the middle of a round trip: disk on the temporary storage, noted in the database.
        var fake = _Factory.FakePveState.Guest(vm.Node, "qemu", vm.VmId);
        fake.Config["efidisk0"] = $"nfs-backup:{vm.VmId}/vm-{vm.VmId}-disk-9.raw,efitype=4m,size=1M";
        await _Factory.Services.GetRequiredService<IQemuDiskAwayStore>().SaveAsync(dc.Id, vm.VmId, "efidisk0", "ceph-vm", "nfs-backup", CancellationToken.None);

        var preview = await PreviewAsync(dc.Id);
        var item = preview.Items.Single(i => i.VmId == vm.VmId);
        var started = (await (await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/tools/{ToolIds.QemuRefresh}/apply", Request([item])))
            .Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(started.Success, Is.True, started.Error?.Message);
        var job = await _Client.WaitJobAsync(started.Data!.Id, 60, j => j.IsFinished);

        Assert.Multiple(async () =>
        {
            Assert.That(item.Applicable, Is.True, item.Reason);
            Assert.That(item.Proposed, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Qemu_Item_PutBack, "ceph-vm")));
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", job.Steps.Select(s => s.Message)));
            Assert.That(fake.Config["efidisk0"], Does.StartWith("ceph-vm:"));
            Assert.That(await _Factory.Services.GetRequiredService<IQemuDiskAwayStore>().ListAsync(dc.Id, CancellationToken.None), Is.Empty);
        });
    }

    [Test]
    public async Task Preview_WhenTheNumberOfADiskLeftAwayNowCarriesAnotherVm_ShouldNotOfferToPutItBackAndForgetIt()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var vm = (await _Client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={dc.Id}")).Guests.Last(g => g.Type == GuestType.Qemu && g.IsRunning);
        var fake = _Factory.FakePveState.Guest(vm.Node, "qemu", vm.VmId);
        var (disk, meta) = (fake.Config.GetValueOrDefault("efidisk0"), fake.Config.GetValueOrDefault("meta"));
        var store = _Factory.Services.GetRequiredService<IQemuDiskAwayStore>();
        try
        {
            fake.Config["efidisk0"] = $"nfs-backup:{vm.VmId}/vm-{vm.VmId}-disk-9.raw,efitype=4m,size=1M";
            await store.SaveAsync(dc.Id, vm.VmId, "efidisk0", "ceph-vm", "nfs-backup", CancellationToken.None);
            // Another VM created since under the same number.
            fake.Config["meta"] = $"creation-qemu=9.0.2,ctime={DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()}";

            var preview = await PreviewAsync(dc.Id);
            var left = await store.ListAsync(dc.Id, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(preview.Items.Select(i => i.Proposed), Has.None.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Qemu_Item_PutBack, "ceph-vm")));
                Assert.That(left, Is.Empty);
            });
        }
        finally
        {
            Restore("efidisk0", disk);
            Restore("meta", meta);
        }

        void Restore(string key, string? value)
        {
            if (value is null)
                fake.Config.Remove(key);
            else
                fake.Config[key] = value;
        }
    }

    private static ToolApplyRequest Request(IEnumerable<ToolItemDto> items, bool ceph = false) =>
        new() { Items = [.. items.Select(i => new ToolTarget { VmId = i.VmId, Argument = i.Argument })], Parallelism = 1, Option = ceph };

    private async Task<ToolPreviewDto> PreviewAsync(string dcId, bool ceph = false)
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<ToolPreviewDto>>(
            $"/api/datacenters/{dcId}/tools/{ToolIds.QemuRefresh}/preview?option={(ceph ? "true" : "false")}", ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
