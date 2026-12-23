using System.Net.Http.Json;
using System.Reflection;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Backup planner, end to end against the fake Proxmox: estimated duration and runs based on the vzdump tasks,
///     grouped action on backups (checked before any write, audited, refused without arming), color of a datacenter.
/// </summary>
[TestFixture]
[Parallelizable(ParallelScope.All)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Fabrique et client libérés par TearDown, un jeu par test.")]
public sealed class BackupPlannerIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Get_WhenAJobRanTheLastNights_ShouldEstimateItsDurationAndListItsRuns()
    {
        var dc = await SetUpAsync();
        var storage = (await GetAsync<BackupJobsDto>($"/api/datacenters/{dc.Id}/cluster-config/backup-jobs")).Storages[0];
        // Placed outside wilco: a backup created by wilco has no run before its creation.
        _Factory.FakePveState.AddBackupJob("soir-plan", "21:00", storage, "101", "Soir");
        var today = DateTime.Now.Date;
        foreach (var (days, minutes) in new[] { (3, 10), (2, 20), (1, 30) })
        {
            var local = today.AddDays(-days).AddHours(21);
            var start = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).AddSeconds(5);
            _Factory.FakePveState.AddVzdumpTask("pve-node-01", start, TimeSpan.FromMinutes(minutes), "OK",
                "INFO: Starting Backup of VM 101 (qemu)", "INFO: transferred 2.00 GiB in 60 seconds", "INFO: Finished Backup of VM 101");
        }

        var plan = await GetAsync<BackupPlannerDto>("/api/backup-planner?refresh=true");

        var job = plan.Jobs.Single(j => j.Job.Id == "soir-plan");
        var runs = plan.Runs.Where(r => r.JobId == "soir-plan" && !r.Missed).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(plan.Datacenters.Single(d => d.Id == dc.Id).Color, Is.EqualTo(DatacenterColors.Palette[0]));
            Assert.That(BackupPlannerRules.Name(job.Job), Is.EqualTo("soir-plan"), "nom choisi à la création, avant le commentaire");
            Assert.That(job.EstimatedMinutes, Is.EqualTo(25), "le tout premier passage (complet) écarté : (20 + 30) / 2");
            Assert.That(runs, Has.Count.EqualTo(3));
            Assert.That(runs.All(r => r.Ok && r.Bytes == 2L << 30), Is.True, "volume lu dans le journal");
            Assert.That(runs[0].Start, Is.GreaterThan(runs[1].Start), "les plus récents d'abord");
        });
    }

    [Test]
    public async Task ChangeBackupJobs_WhenDisablingThenShifting_ShouldWriteEachJobAndAuditIt()
    {
        var dc = await SetUpAsync();
        var url = $"/api/datacenters/{dc.Id}/cluster-config/backup-jobs";
        var storage = (await GetAsync<BackupJobsDto>(url)).Storages[0];
        foreach (var id in new[] { "plan-a", "plan-b" })
            await SendAsync<BackupJobsDto>(HttpMethod.Post, url, new BackupJobRequest { Id = id, Schedule = "mon..fri 21:00", Storage = storage, Selection = BackupSelection.All });

        var disabled = await SendAsync<BackupJobsDto>(HttpMethod.Post, $"{url}/changes",
            new BackupJobsChangeRequest { Change = BackupJobsChange.Disable, JobIds = ["plan-a", "plan-b"] });
        var shifted = await SendAsync<BackupJobsDto>(HttpMethod.Post, $"{url}/changes",
            new BackupJobsChangeRequest { Change = BackupJobsChange.Schedule, JobIds = ["plan-a"], Value = "mon..fri 22:15" });
        var refused = await _Client.PostAsJsonAsync($"{url}/changes",
            new BackupJobsChangeRequest { Change = BackupJobsChange.Storage, JobIds = ["plan-a", "plan-b"], Value = "inconnu" }, ApiFactory.Json);
        var unknown = await _Client.PostAsJsonAsync($"{url}/changes",
            new BackupJobsChangeRequest { Change = BackupJobsChange.Enable, JobIds = ["plan-a", "absent"] }, ApiFactory.Json);
        var after = await GetAsync<BackupJobsDto>(url);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.BackupJob}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(disabled.Jobs.Where(j => j.Id.StartsWith("plan-", StringComparison.Ordinal)).All(j => !j.Enabled), Is.True);
            Assert.That(shifted.Jobs.Single(j => j.Id == "plan-a").Schedule, Is.EqualTo("mon..fri 22:15"));
            Assert.That((int)refused.StatusCode, Is.EqualTo(400), "stockage inconnu");
            Assert.That((int)unknown.StatusCode, Is.EqualTo(404), "une sauvegarde absente");
            Assert.That(after.Jobs.Where(j => j.Id.StartsWith("plan-", StringComparison.Ordinal)).Select(j => (j.Enabled, j.Storage)),
                Is.All.EqualTo((false, storage)), "rien d'écrit après un refus");
            Assert.That(audit.Items.Count(e => e.Success), Is.EqualTo(5), "deux créations, deux désactivations, un décalage");
        });
    }

    [Test]
    public async Task ChangeBackupJobs_WhenProductionNotArmed_ShouldBeRefused()
    {
        var dc = await SetUpAsync(DatacenterProtection.Production);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/cluster-config/backup-jobs/changes",
            new BackupJobsChangeRequest { Change = BackupJobsChange.Disable, JobIds = ["backup-nightly"] }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<BackupJobsDto>>(ApiFactory.Json);

        Assert.That(body?.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), body?.Error?.Message);
    }

    [Test]
    public async Task SetColor_WhenFromThePalette_ShouldBeKeptAndShownInThePlanner()
    {
        var dc = await SetUpAsync();

        var set = await SendAsync<DatacenterDto>(HttpMethod.Put, $"/api/datacenters/{dc.Id}/color", new DatacenterColorRequest { Color = "#ec4899" });
        var refused = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/color", new DatacenterColorRequest { Color = "#123456" }, ApiFactory.Json);
        var read = await GetAsync<DatacenterDto>($"/api/datacenters/{dc.Id}");
        var plan = await GetAsync<BackupPlannerDto>("/api/backup-planner");

        Assert.Multiple(() =>
        {
            Assert.That(set.Color, Is.EqualTo("#EC4899"));
            Assert.That((int)refused.StatusCode, Is.EqualTo(400));
            Assert.That(read.Color, Is.EqualTo("#EC4899"));
            Assert.That(plan.Datacenters.Single(d => d.Id == dc.Id).Color, Is.EqualTo("#EC4899"));
        });
    }

    [Test]
    public async Task SendDue_WhenARunFinishedTwoHoursAgo_ShouldMailItOnceAndShowItsGuests()
    {
        var dc = await SetUpAsync();
        var storage = (await GetAsync<BackupJobsDto>($"/api/datacenters/{dc.Id}/cluster-config/backup-jobs")).Storages[0];
        var planned = DateTimeOffset.Now.AddHours(-2);
        var schedule = planned.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        _Factory.FakePveState.AddBackupJob("mail-plan", schedule, storage, "101,102", "Midi");
        var at = new DateTimeOffset(planned.Year, planned.Month, planned.Day, planned.Hour, planned.Minute, 0, planned.Offset);
        _Factory.FakePveState.AddVzdumpTask("pve-node-01", at.AddSeconds(5), TimeSpan.FromMinutes(10), "WARNINGS: 1",
            "INFO: Starting Backup of VM 101 (qemu)", "INFO: Finished Backup of VM 101 (00:04:00)",
            "INFO: Starting Backup of VM 102 (qemu)", "WARN: agent invité absent", "INFO: Finished Backup of VM 102 (00:05:00)");
        var mailer = ActivatorUtilities.CreateInstance<BackupMailService>(_Factory.Services);

        await mailer.SendDueAsync(CancellationToken.None);
        await mailer.SendDueAsync(CancellationToken.None);
        var run = await GetAsync<BackupRunReportDto>($"/api/backup-planner/run?dc={dc.Id}&job=mail-plan&at={at.ToUnixTimeSeconds()}");

        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var handled = await db.BackupMails.Where(m => m.JobId == "mail-plan").ToListAsync();
        var mails = await db.Notifications.Where(n => n.Subject.StartsWith("mail-plan")).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(handled, Has.Count.EqualTo(1), "un passage traité une seule fois");
            Assert.That(mails, Has.Count.EqualTo(1));
            Assert.That(mails[0].Subject, Does.Contain("1 réussie, 1 avertissement"));
            Assert.That(run.JobName, Is.EqualTo("mail-plan"), "nom choisi à la création, avant le commentaire");
            Assert.That(run.Guests.Select(g => (g.VmId, g.State)), Is.EqualTo(new[] { (102, BackupGuestState.Warning), (101, BackupGuestState.Ok) }));
        });
    }

    [Test]
    public async Task Get_WhenTheNodesOfADatacenterAreUnreadable_ShouldShowThatDatacenterInErrorInsteadOfFailingTheWholePlanner()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        var broken = _Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IInventoryService>(sp =>
            {
                var proxy = DispatchProxy.Create<IInventoryService, NodesFailProxy>();
                ((NodesFailProxy)(object)proxy).Inner = ActivatorUtilities.CreateInstance<InventoryService>(sp);
                return proxy;
            })));
        _Client = broken.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var plan = await GetAsync<BackupPlannerDto>("/api/backup-planner?refresh=true");

        Assert.Multiple(() =>
        {
            Assert.That(plan.Datacenters.Single(d => d.Id == dc.Id).Error, Is.Not.Null.And.Not.Empty, "le datacenter dit pourquoi");
            Assert.That(plan.Jobs.Where(j => j.DatacenterId == dc.Id), Is.Empty);
        });
    }

    /// <summary>Real inventory, except the node read (cluster/resources) which fails like a one-off incident.</summary>
    public class NodesFailProxy : DispatchProxy
    {
        public IInventoryService Inner { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IInventoryService.GetNodesAsync))
                throw ApiException.Validation("cluster/resources illisible");
            try
            {
                return targetMethod.Invoke(Inner, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                throw ex.InnerException;
            }
        }
    }

    private async Task<DatacenterDto> SetUpAsync(DatacenterProtection protection = DatacenterProtection.Test)
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        await ApiFactory.AllowSlowMachineAsync(_Client);
        return await ApiFactory.CreateDatacenterAsync(_Client, protection);
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? payload)
    {
        using var message = new HttpRequestMessage(method, url) { Content = payload is null ? null : JsonContent.Create(payload, options: ApiFactory.Json) };
        var response = await _Client.SendAsync(message);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }
}
