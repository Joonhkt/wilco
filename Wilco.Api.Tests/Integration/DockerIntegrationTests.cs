using Entities.Settings;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using Wilco.Api.Tests.Auth;
using Wilco.Demo;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Docker end to end on the played hosts (Wilco:SimulatedDocker): VMs proposed from the services read, connection and
///     fingerprint, reading, actions as jobs (arming, audit of success and failure), validated files, logs and terminal, rights.
/// </summary>
[TestFixture]
public sealed class DockerIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    /// <summary>Address whose played host carries the web and tools stacks (and a never started stack, a container outside a stack).</summary>
    private const string WebHost = "172.21.9.221";

    private static readonly Dictionary<string, string> _Simulated = new() { ["Wilco:SimulatedNodeShell"] = "true", ["Wilco:SimulatedDocker"] = "true" };

    private ApiFactory _Factory = null!;
    private ApiFactory? _Own;
    private HttpClient _Client = null!;

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        if (_Own is not null)
            await _Own.DisposeAsync();
        _Own = null;
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    private async Task StartAsync(string roles = "DevOps", IReadOnlyDictionary<string, string>? settings = null, IComposeNetwork? composeNetwork = null,
        Func<IDockerShell, IDockerShell>? dockerShell = null, string? ownContainer = null)
    {
        var all = settings is null ? _Simulated : new Dictionary<string, string>(_Simulated.Concat(settings));
        // Played network or Docker shell specific to the test: separate factory (initialization properties); otherwise the class's shared host.
        _Own = composeNetwork is null && dockerShell is null
            ? null
            : new ApiFactory(roles, all) { ComposeNetwork = composeNetwork, DockerShell = dockerShell, OwnContainer = ownContainer };
        _Factory = _Own ?? await _Hosts.GetAsync(roles, all);
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    /// <summary>Datacenter whose VMs were read (node SSH key, services): Docker is seen in some of them.</summary>
    private async Task<DatacenterDto> ReadDatacenterAsync(DatacenterProtection protection = DatacenterProtection.Test)
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, protection);
        await _Client.PostAsync("/api/node-ssh/key", null);
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/{node}", null);
        await _Factory.Services.GetRequiredService<INetworkService>().RefreshAllAsync(CancellationToken.None);
        await _Factory.Services.GetRequiredService<IGuestServicesService>().RefreshAllAsync(onlyNew: false, CancellationToken.None);
        return dc;
    }

    /// <summary>Proposed VM whose played host carries the web and tools stacks (its IP decides).</summary>
    private async Task<DockerCandidateDto> WebVmAsync() =>
        (await GetAsync<DockerOverviewDto>("/api/docker")).Candidates.First(c => SimulatedDockerShell.SeedsWebStacks(c.Address));

    /// <summary>Another proposed VM (its played host carries other stacks).</summary>
    private async Task<DockerCandidateDto> OtherVmAsync(DockerCandidateDto vm) =>
        (await GetAsync<DockerOverviewDto>("/api/docker")).Candidates.First(c => c.VmId != vm.VmId && c.Address.Length > 0);

    /// <summary>Connection of a VM by its IP (only an IP of the VM is accepted).</summary>
    private async Task<DockerHostDto> ConnectAsync(string dcId, DockerCandidateDto vm, string user = "wilco")
    {
        var response = await _Client.PutAsJsonAsync(Host(dcId, vm.VmId), new DockerHostRequest { Address = vm.Address, User = user, StacksDir = "/opt/stacks" });
        return await DataAsync<DockerHostDto>(response);
    }

    private static string Host(string dcId, int vmId) => $"/api/datacenters/{dcId}/guests/{vmId}/docker";

    [Test]
    public async Task Overview_WhenServicesSawDocker_ShouldOfferTheVmsAndCreateTheKeyOnlyOnConnection()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();

        var read = await GetAsync<DockerOverviewDto>("/api/docker");
        var first = await DataAsync<DockerOverviewDto>(await _Client.PostAsync("/api/docker/key", null));
        var second = await DataAsync<DockerOverviewDto>(await _Client.PostAsync("/api/docker/key", null));
        var after = await GetAsync<DockerOverviewDto>("/api/docker");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.DockerHost}");

        Assert.Multiple(() =>
        {
            Assert.That(read.PublicKey, Is.Empty, "une lecture ne crée pas la clé");
            Assert.That(first.PublicKey, Does.StartWith("ssh-ed25519 ").And.EndWith(" wilco-docker"));
            Assert.That((second.KeyFingerprint, after.KeyFingerprint), Is.EqualTo((first.KeyFingerprint, first.KeyFingerprint)), "une seule clé");
            Assert.That(read.Candidates, Is.Not.Empty);
            Assert.That(read.Candidates.All(c => c.DatacenterId == dc.Id && c.VmId % 5 == 4 && c.Containers == 3 && c.Project == "guacamole"), Is.True);
            Assert.That(read.Candidates[0].Projects, Is.EqualTo(new[] { "guacamole" }));
            Assert.That(read.StacksDir, Is.EqualTo("/opt/stacks"));
            Assert.That(audit.Items.Count(e => e.EntityId == "docker-key"), Is.EqualTo(1), "création de la clé auditée une fois");
        });
    }

    [Test]
    public async Task Try_ShouldGiveVersionStacksAndHostKeyWithoutSaving_ThenSaveShouldPinThatKey()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        var vmId = vm.VmId;
        var request = new DockerHostRequest { Address = vm.Address, User = "wilco", StacksDir = "/opt/stacks" };

        var attempt = await DataAsync<DockerTryDto>(await _Client.PostAsJsonAsync($"{Host(dc.Id, vmId)}/try", request));
        var notSaved = await _Client.GetAsync(Host(dc.Id, vmId));
        var refused = await DataAsync<DockerTryDto>(await _Client.PostAsJsonAsync($"{Host(dc.Id, vmId)}/try", request with { User = "refus" }));
        var saved = await DataAsync<DockerHostDto>(await _Client.PutAsJsonAsync(Host(dc.Id, vmId), request with { HostKey = attempt.HostKey }));
        var forged = await _Client.PutAsJsonAsync(Host(dc.Id, vmId), request with { HostKey = "SHA256:x; reboot" });

        Assert.Multiple(() =>
        {
            Assert.That((attempt.Success, attempt.Version, attempt.Stacks), Is.EqualTo((true, "26.1.5", 2)));
            Assert.That(attempt.HostKey, Does.StartWith("SHA256:"));
            Assert.That(notSaved.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "essayer n'enregistre rien");
            Assert.That(refused.Success, Is.False);
            Assert.That(refused.Error, Does.Contain("clé refusée"));
            Assert.That((saved.State, saved.HostKey), Is.EqualTo((DockerHostState.Connected, attempt.HostKey)), "empreinte vue à l'essai retenue");
            Assert.That(forged.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    /// <summary>
    ///     The address was not tied to the VM (a test VM connected to the IP of a production host bypassed scope
    ///     and arming) and "Try" probed without audit. Only an IP of the VM passes; attempts and refusals are audited.
    /// </summary>
    [Test]
    public async Task Connect_WhenTheAddressIsNotAnIpOfTheVm_ShouldRefuseAndAudit()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        var other = await OtherVmAsync(vm);
        var stolen = new DockerHostRequest { Address = other.Address, User = "wilco", StacksDir = "/opt/stacks" };

        var tryOther = await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/try", stolen);
        var saveOther = await _Client.PutAsJsonAsync(Host(dc.Id, vm.VmId), stolen);
        var byName = await _Client.PutAsJsonAsync(Host(dc.Id, vm.VmId), stolen with { Address = "prod-docker1" });
        var body = await saveOther.Content.ReadFromJsonAsync<ApiResponse<DockerHostDto>>(ApiFactory.Json);
        var tried = await DataAsync<DockerTryDto>(await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/try", stolen with { Address = vm.Address }));
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.DockerHost}");

        Assert.Multiple(() =>
        {
            Assert.That(new[] { tryOther.StatusCode, saveOther.StatusCode, byName.StatusCode }, Has.All.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Error?.Message, Does.Contain(other.Address).And.Contain(vm.Address), "l'IP refusée, et celle à choisir");
            Assert.That(tried.Success, Is.True);
            Assert.That(audit.Items.Count(e => e.EntityId != "docker-key" && !e.Success), Is.EqualTo(3), "refus audités");
            Assert.That(audit.Items.Count(e => e.Success && e.Details!.StartsWith("Essai de wilco@", StringComparison.Ordinal)), Is.EqualTo(1), "essai audité");
        });
    }

    [Test]
    public async Task Hosts_ShouldKeepTheirOwnContainers()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var web = await WebVmAsync();
        var other = await OtherVmAsync(web);
        await ConnectAsync(dc.Id, web);
        await ConnectAsync(dc.Id, other);
        var before = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, other.VmId)}/read");

        var stop = await PostJobAsync(dc.Id, web.VmId, "power", DockerTargetKind.Container, "web-nginx-1", DockerAction.Stop);
        await WaitJobAsync(stop.Id);
        var first = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, web.VmId)}/read");
        var second = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, other.VmId)}/read");

        Assert.Multiple(() =>
        {
            Assert.That(first.Containers.Single(c => c.Name == "web-nginx-1").State, Is.EqualTo("exited"));
            Assert.That(second.Containers.Select(c => (c.Name, c.State)), Is.EqualTo(before.Containers.Select(c => (c.Name, c.State))), "l'autre VM n'est pas touchée");
        });
    }

    // Command longer than its maximum duration: the timeout in the container stops it (code 124) and its output comes back, the API does not cut first.
    [Test]
    public async Task ExecAsync_WhenTheCommandRunsPastItsMaximum_ShouldReturnCode124AndItsOutput()
    {
        await StartAsync(settings: new Dictionary<string, string> { [GuestCommandSettings.MaxSeconds.Key] = "1" }, dockerShell: inner => new TimedOutExec(inner));
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);

        var result = await _Factory.Services.GetRequiredService<IDockerService>().ExecAsync(dc.Id, vm.VmId, "web-nginx-1", "sleep 30", AppUser.System,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.ExitCode, Is.EqualTo(GuestCommandRules.TimeoutExitCode));
            Assert.That(result.TimedOut, Is.True);
            Assert.That(result.Output, Does.Contain("sortie partielle"));
        });
    }

    [Test]
    public async Task Test_WhenTheHostAnswersAVeryLongError_ShouldKeepItsBeginning()
    {
        await StartAsync(dockerShell: inner => new TalkativeFailure(inner));
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        TalkativeFailure.On = true;
        try
        {
            var host = await _Factory.Services.GetRequiredService<IDockerService>().TestHostAsync(dc.Id, vm.VmId, AppUser.System, CancellationToken.None);

            Assert.That(host.Error, Has.Length.InRange(500, 1000));
        }
        finally
        {
            TalkativeFailure.On = false;
        }
    }

    /// <summary>Whoever sees the job does not necessarily read the .env: Compose quotes its lines when it refuses it.</summary>
    [Test]
    public async Task CreateStack_WhenComposeQuotesTheEnvFile_ShouldKeepItsValuesOutOfTheJob()
    {
        await StartAsync(dockerShell: inner => new QuotingCompose(inner));
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);

        var job = await DataAsync<JobDto>(await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/stacks",
            new NewStackRequest { Name = "secrete", Compose = "services: {}\n", Env = "TAG=1\nDB_PASSWORD=\"CANARI-42\n-----BEGIN KEY-----\n" }, ApiFactory.Json));
        var done = await WaitJobAsync(job.Id);
        var output = await (await _Client.GetAsync($"/api/jobs/{job.Id}/steps/0/output")).Content.ReadAsStringAsync();
        var detail = await (await _Client.GetAsync($"/api/jobs/{job.Id}")).Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Error));
            Assert.That(output, Does.Contain("unterminated quoted value"), "la raison reste lisible");
            Assert.That(output + detail, Does.Not.Contain("CANARI").And.Not.Contain("BEGIN KEY"));
        });
    }

    /// <summary>Same for a stack already on the host, whose .env is not read for an action.</summary>
    [Test]
    public async Task Action_WhenComposeQuotesTheEnvFile_ShouldKeepItsValuesOutOfTheJob()
    {
        await StartAsync(dockerShell: inner => new QuotingCompose(inner, DockerVerb.Action));
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);

        var job = await PostJobAsync(dc.Id, vm.VmId, "power", DockerTargetKind.Stack, "web", DockerAction.Restart);
        await WaitJobAsync(job.Id);
        var output = await (await _Client.GetAsync($"/api/jobs/{job.Id}/steps/0/output")).Content.ReadAsStringAsync();

        Assert.That(output, Does.Contain("unterminated quoted value").And.Not.Contain("CANARI"));
    }

    /// <summary>Compose that refuses the .env of a stack (new by default) by quoting it.</summary>
    private sealed class QuotingCompose(IDockerShell inner, DockerVerb verb = DockerVerb.CreateStack) : IDockerShell
    {
        public async Task<DockerShellResult> ExecuteAsync(DockerShellTarget target, DockerCommand command, string? input,
            Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
        {
            if (command.Verb != verb)
                return await inner.ExecuteAsync(target, command, input, onLines, ct);
            await onLines(["failed to read /opt/stacks/secrete/.env: line 2: unterminated quoted value \"CANARI-42", "-----BEGIN KEY-----"]);
            return new DockerShellResult(4, target.ExpectedHostKey ?? "");
        }

        public Task<IDockerTerminal> OpenTerminalAsync(DockerShellTarget target, DockerCommand command, int columns, int rows, CancellationToken ct) =>
            inner.OpenTerminalAsync(target, command, columns, rows, ct);
    }

    /// <summary>Host whose commands fail with thousands of characters.</summary>
    private sealed class TalkativeFailure(IDockerShell inner) : IDockerShell
    {
        public static bool On { get; set; }

        public async Task<DockerShellResult> ExecuteAsync(DockerShellTarget target, DockerCommand command, string? input,
            Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
        {
            if (!On)
                return await inner.ExecuteAsync(target, command, input, onLines, ct);
            var real = await inner.ExecuteAsync(target, command, input, _ => Task.CompletedTask, ct);
            await onLines([new string('x', 5000)]);
            return real with { ExitCode = 1 };
        }

        public Task<IDockerTerminal> OpenTerminalAsync(DockerShellTarget target, DockerCommand command, int columns, int rows, CancellationToken ct) =>
            inner.OpenTerminalAsync(target, command, columns, rows, ct);
    }

    /// <summary>Exec in a container whose remote timeout stops the command a little after its maximum duration: code 124 and the output produced.</summary>
    private sealed class TimedOutExec(IDockerShell inner) : IDockerShell
    {
        public async Task<DockerShellResult> ExecuteAsync(DockerShellTarget target, DockerCommand command, string? input,
            Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
        {
            if (command.Verb != DockerVerb.Terminal || !command.Script.Contains("timeout -k 5", StringComparison.Ordinal))
                return await inner.ExecuteAsync(target, command, input, onLines, ct);
            var real = await inner.ExecuteAsync(target, command, input, _ => Task.CompletedTask, ct);
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
            await onLines(["sortie partielle"]);
            return real with { ExitCode = GuestCommandRules.TimeoutExitCode };
        }

        public Task<IDockerTerminal> OpenTerminalAsync(DockerShellTarget target, DockerCommand command, int columns, int rows, CancellationToken ct) =>
            inner.OpenTerminalAsync(target, command, columns, rows, ct);
    }

    /// <summary>
    ///     Real Docker: "compose stop" returns while "docker ps" still shows the containers running for 1 to
    ///     2 s. Here the <paramref name="late" /> reads that follow an action return the output of the last read before it.
    /// </summary>
    private sealed class LateDockerPs(IDockerShell inner, int late) : IDockerShell
    {
        private readonly Lock _Gate = new();
        private IReadOnlyList<string> _Before = [];
        private int _Late;

        public async Task<DockerShellResult> ExecuteAsync(DockerShellTarget target, DockerCommand command, string? input,
            Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
        {
            if (command.Verb != DockerVerb.Read)
            {
                var done = await inner.ExecuteAsync(target, command, input, onLines, ct);
                if (command.Verb == DockerVerb.Action)
                    lock (_Gate)
                        _Late = late;
                return done;
            }

            var lines = new List<string>();
            var result = await inner.ExecuteAsync(target, command, input, l =>
            {
                lines.AddRange(l);
                return Task.CompletedTask;
            }, ct);
            lock (_Gate)
            {
                if (_Late > 0)
                    (_Late, lines) = (_Late - 1, [.. _Before]);
                else
                    _Before = lines;
            }

            await onLines(lines);
            return result;
        }

        public Task<IDockerTerminal> OpenTerminalAsync(DockerShellTarget target, DockerCommand command, int columns, int rows, CancellationToken ct) =>
            inner.OpenTerminalAsync(target, command, columns, rows, ct);

    }

    [Test]
    public async Task Stop_WhenDockerPsStillShowsTheContainersRunning_ShouldWaitBeforeTheJobEnds()
    {
        // The stack page kept "2 / 2 running" after "Stop" (end-of-job read taken too early, then kept).
        await StartAsync(dockerShell: inner => new LateDockerPs(inner, 2));
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vm.VmId)}/read");

        var stop = await WaitJobAsync((await PostJobAsync(dc.Id, vm.VmId, "power", DockerTargetKind.Stack, "web", DockerAction.Stop)).Id);
        var read = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vm.VmId)}/read");
        var kept = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vm.VmId)}/read?refresh=false");

        Assert.Multiple(() =>
        {
            Assert.That(stop.State, Is.EqualTo(JobState.Ok));
            Assert.That(read.Stacks.Single(s => s.Name == "web").Running, Is.Zero, "lecture de fin de job : la pile est arrêtée");
            Assert.That(kept.Stacks.Single(s => s.Name == "web").Running, Is.Zero, "et c'est elle qui est gardée");
        });
    }

    [Test]
    public async Task Read_WhenNotRefreshed_ShouldServeTheLastReadWithoutSsh()
    {
        // User feedback: 10 s before the Docker page appeared; like the inventory, it serves the last reading.
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        var vmId = vm.VmId;
        await ConnectAsync(dc.Id, vm);
        var first = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vmId)}/read");
        var name = first.Containers.First(c => c.State == "running").Name;
        var cached = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vmId)}/read?refresh=false");
        var beforeAction = DateTimeOffset.UtcNow;
        await WaitJobAsync((await DataAsync<JobDto>(await _Client.PostAsJsonAsync($"{Host(dc.Id, vmId)}/power",
            new DockerActionRequest { Kind = DockerTargetKind.Container, Name = name, Action = DockerAction.Kill }))).Id);

        // An action forgets the kept reading; the next one, even without "refresh", is reread after the action.
        var afterAction = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vmId)}/read?refresh=false");

        Assert.Multiple(() =>
        {
            // The background read at startup may have reread the host just after the first one: the served one dates from before the action in any case.
            Assert.That(cached.ReadAt, Is.LessThan(beforeAction), "dernière lecture servie telle quelle, sans SSH");
            Assert.That(cached.Containers.Single(c => c.Name == name).State, Is.EqualTo("running"));
            Assert.That(afterAction.ReadAt, Is.GreaterThanOrEqualTo(beforeAction), "lecture d'avant l'action jamais resservie");
            Assert.That(afterAction.Containers.Single(c => c.Name == name).State, Is.EqualTo("exited"), "relue après l'action");
        });
    }

    /// <summary>Changing the connection kept the containers read on the old machine (page, search); only "Forget" emptied them.</summary>
    [Test]
    public async Task TestAndLogs_ShouldBeAudited()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        var name = (await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vm.VmId)}/read")).Containers[0].Name;

        var test = await _Client.PostAsync($"{Host(dc.Id, vm.VmId)}/test", null);
        var logs = await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/logs", new DockerSessionRequest { Kind = DockerTargetKind.Container, Name = name });
        var hosts = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.DockerHost}");
        var sessions = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.DockerTerminal}");

        Assert.Multiple(() =>
        {
            Assert.That(test.IsSuccessStatusCode, Is.True);
            Assert.That(logs.IsSuccessStatusCode, Is.True);
            Assert.That(hosts.Items.Any(i => i.Details?.StartsWith("Connexion testée", StringComparison.Ordinal) == true), Is.True, "« Tester » tracé");
            Assert.That(sessions.Items.Any(i => i.Details?.Contains("Journaux en direct de " + name, StringComparison.Ordinal) == true), Is.True,
                "journaux en direct tracés");
        });
    }

    [Test]
    public async Task Save_WhenTheConnectionChanges_ShouldForgetTheLastRead()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vm.VmId)}/read");
        var beforeSave = DateTimeOffset.UtcNow;

        await DataAsync<DockerHostDto>(await _Client.PutAsJsonAsync(Host(dc.Id, vm.VmId),
            new DockerHostRequest { Address = vm.Address, User = "wilco", StacksDir = "/srv/stacks" }));
        var served = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vm.VmId)}/read?refresh=false");

        Assert.That(served.ReadAt, Is.GreaterThanOrEqualTo(beforeSave), "relue après le changement, pas l'ancienne lecture");
    }

    /// <summary>A read started before "Forget" then reconnecting rewrote the old reading (old folder, old host).</summary>
    [Test]
    public async Task Read_WhenTheConnectionIsForgottenDuringIt_ShouldNotServeItAfterwards()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        var release = new TaskCompletionSource();
        var reached = _Factory.Services.GetRequiredService<SimulatedDockerShell>().HoldNextRead(vm.Address, release.Task);
        var stale = _Client.GetAsync($"{Host(dc.Id, vm.VmId)}/read");
        await reached.WaitAsync(TimeSpan.FromSeconds(10));

        await _Client.DeleteAsync(Host(dc.Id, vm.VmId));
        await DataAsync<DockerHostDto>(await _Client.PutAsJsonAsync(Host(dc.Id, vm.VmId),
            new DockerHostRequest { Address = vm.Address, User = "wilco", StacksDir = "/srv/stacks" }));
        release.SetResult();
        (await stale).Dispose();
        var served = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vm.VmId)}/read?refresh=false");

        Assert.That(served.Stacks.Select(s => s.Name), Does.Not.Contain("sauvegarde"), "pile de /opt/stacks lue sur l'ancienne connexion");
    }

    [Test]
    public async Task BulkAction_ShouldReadTheHostOnceAndRunOneJobWithAStepPerContainer()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        var vmId = vm.VmId;
        await ConnectAsync(dc.Id, vm);
        var names = new[] { "web-nginx-1", "web-whoami-1", "outils-adminer-1" };

        var single = await _Client.PostAsJsonAsync($"{Host(dc.Id, vmId)}/power",
            new DockerActionRequest { Kind = DockerTargetKind.Container, Name = names[0], Names = names, Action = DockerAction.Kill });
        var job = await DataAsync<JobDto>(await _Client.PostAsJsonAsync($"{Host(dc.Id, vmId)}/bulk-power",
            new DockerActionRequest { Kind = DockerTargetKind.Container, Name = names[0], Names = names, Action = DockerAction.Kill }));
        var done = await WaitJobAsync(job.Id);
        var removeWithoutCount = await _Client.PostAsJsonAsync($"{Host(dc.Id, vmId)}/bulk-change",
            new DockerActionRequest { Kind = DockerTargetKind.Container, Name = names[0], Names = names, Action = DockerAction.Remove, Confirm = names[0] });
        var read = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vmId)}/read");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.DockerAction}");

        Assert.Multiple(() =>
        {
            Assert.That(done.Title, Does.StartWith("Forcer l'arrêt 3 conteneurs · "));
            Assert.That(done.State, Is.EqualTo(JobState.Ok), StepMessages(done));
            Assert.That(read.Containers.Where(c => names.Contains(c.Name)).Select(c => c.State), Has.All.EqualTo("exited"));
            Assert.That(audit.Items.Count(e => e.Success && e.Details!.Contains("docker kill", StringComparison.Ordinal)), Is.EqualTo(3), "une entrée par conteneur");
            Assert.That(removeWithoutCount.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "supprimer plusieurs : leur nombre recopié");
            Assert.That(single.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "plusieurs conteneurs : route des actions groupées (limite bulk)");
        });
    }

    /// <summary>The request that started the job ends while the second step reads who asked: read as a job without a request, the command goes on.</summary>
    [Test]
    public async Task BulkAction_WhenItsRequestEndsDuringAStep_ShouldStopEveryContainer()
    {
        ScriptedShell? shell = null;
        await StartAsync(dockerShell: inner => shell = new ScriptedShell(inner));
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        var names = new[] { "web-nginx-1", "web-whoami-1", "outils-adminer-1" };
        var request = new DefaultHttpContext();
        request.Items[WilcoClaimsTransformation.AccessItem] = new EffectiveAccessDto
        {
            PrincipalId = "alice", Grants = [new AccessGrant(Capabilities.Infrastructure, ScopeType.All, null, null)]
        };
        request.User = new ReadPrincipal(() =>
        {
            // The first container is stopped and read again: the second step begins.
            if (shell!.Verbs.SkipWhile(v => v != DockerVerb.Action).Count() == 2)
                request.Uninitialize();
        });
        _Factory.Services.GetRequiredService<IHttpContextAccessor>().HttpContext = request;

        var job = await _Factory.Services.GetRequiredService<IDockerService>().RunAsync(dc.Id, vm.VmId,
            new DockerActionRequest { Kind = DockerTargetKind.Container, Name = names[0], Names = names, Action = DockerAction.Kill }, true, true,
            new AppUser("alice", "alice@example.com", [UserRoles.DevOps], null, null), CancellationToken.None);
        var done = await WaitJobAsync(job.Id);

        Assert.That(done.State, Is.EqualTo(JobState.Ok), StepMessages(done));
    }

    /// <summary>The host cannot be read again after the command: what is done is done, the action did not fail.</summary>
    [Test]
    public async Task Action_WhenTheReadingAfterItFails_ShouldSucceed()
    {
        ScriptedShell? shell = null;
        await StartAsync(dockerShell: inner => shell = new ScriptedShell(inner));
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        shell!.Answers = verb => verb == DockerVerb.Read && shell.Verbs.Contains(DockerVerb.Action) ? throw new InvalidOperationException("lecture coupée") : null;

        var job = await PostJobAsync(dc.Id, vm.VmId, "power", DockerTargetKind.Container, "web-nginx-1", DockerAction.Kill);
        var done = await WaitJobAsync(job.Id);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.DockerAction}");

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), StepMessages(done));
            Assert.That(audit.Items.Single().Success, Is.True);
        });
    }

    [Test]
    public async Task Action_WhenTheConnectionDrops_ShouldFailCleanlyAndBeAudited()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        var vmId = vm.VmId;
        await ConnectAsync(dc.Id, vm, user: "coupure");

        var job = await PostJobAsync(dc.Id, vmId, "power", DockerTargetKind.Stack, "web", DockerAction.Restart);
        var done = await WaitJobAsync(job.Id);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.DockerAction}");

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Error));
            Assert.That(audit.Items.Single().Success, Is.False, "échec audité");
            Assert.That(audit.Items.Single().Details, Does.Contain("aborted"));
        });
    }

    [Test]
    public async Task Search_ShouldListTheContainersOfConnectedHosts()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        var vmId = vm.VmId;
        await ConnectAsync(dc.Id, vm);

        var found = await GetAsync<List<DockerSearchItemDto>>("/api/docker/containers");

        Assert.That(found.Single(c => c.Name == "outils-adminer-1"),
            Has.Property(nameof(DockerSearchItemDto.Stack)).EqualTo("outils").And.Property(nameof(DockerSearchItemDto.Image)).EqualTo("adminer")
                .And.Property(nameof(DockerSearchItemDto.VmId)).EqualTo(vmId));
    }

    [Test]
    public async Task Connect_ShouldTryPinTheHostKeyAndReadContainersAndStacks()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var candidate = await WebVmAsync();

        var host = await ConnectAsync(dc.Id, candidate);
        var overview = await GetAsync<DockerOverviewDto>("/api/docker");
        var read = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, candidate.VmId)}/read");

        Assert.Multiple(() =>
        {
            Assert.That((host.State, host.Error), Is.EqualTo((DockerHostState.Connected, (string?)null)));
            Assert.That(host.HostKey, Does.StartWith("SHA256:"), "empreinte retenue à la première connexion");
            Assert.That(overview.Hosts.Select(h => h.VmId), Is.EqualTo(new[] { candidate.VmId }));
            Assert.That(overview.Candidates.Select(c => c.VmId), Does.Not.Contain(candidate.VmId), "plus à connecter");
            Assert.That(read.Error, Is.Null);
            Assert.That(read.Stacks.Select(s => (s.Name, s.State)), Is.EqualTo(new[]
            {
                ("outils", DockerStackState.Partial), ("sauvegarde", DockerStackState.Empty), ("web", DockerStackState.Running)
            }));
            Assert.That(read.Containers.Single(c => c.Name == "web-nginx-1").Ports.Select(p => (p.HostPort, p.ContainerPort)), Is.EqualTo(new[] { ((int?)8080, 80) }));
            Assert.That(read.Containers.Single(c => c.Name == "portainer-agent").Stack, Is.Null);
        });
    }

    [Test]
    public async Task RemoveStack_WhenTheConfirmedDeletionNoLongerMatches_ShouldRefuseAndKeepEverything()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        var url = $"{Host(dc.Id, vm.VmId)}/change";
        Task<HttpResponseMessage> RemoveAsync(string stack, bool? withFolder) =>
            _Client.PostAsJsonAsync(url, new { Kind = DockerTargetKind.Stack, Name = stack, Action = DockerAction.Remove, Confirm = stack, WithFolder = withFolder });

        // "sauvegarde" has no container, "web" is running.
        var unsaid = await RemoveAsync("sauvegarde", null);
        var containersOnly = await RemoveAsync("sauvegarde", false);
        var wholeFolder = await RemoveAsync("web", true);
        var read = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vm.VmId)}/read");
        var confirmed = await RemoveAsync("sauvegarde", true);
        var job = await WaitJobAsync((await DataAsync<JobDto>(confirmed)).Id);
        var after = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vm.VmId)}/read");

        Assert.Multiple(() =>
        {
            Assert.That(unsaid.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "sans précision : jamais le dossier");
            Assert.That(containersOnly.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "seuls les conteneurs étaient confirmés");
            Assert.That(wholeFolder.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "la pile a de nouveau des conteneurs");
            Assert.That(read.Stacks.Select(s => s.Name), Is.SupersetOf(new[] { "sauvegarde", "web" }));
            Assert.That(read.Stacks.Single(s => s.Name == "web").State, Is.EqualTo(DockerStackState.Running));
            Assert.That(job.State, Is.EqualTo(JobState.Ok));
            Assert.That(after.Stacks.Select(s => s.Name), Has.No.Member("sauvegarde"));
        });
    }

    [Test]
    public async Task Actions_ShouldRunAsJobsChangeTheHostAndBeAudited()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        var vmId = vm.VmId;
        await ConnectAsync(dc.Id, vm);

        var restart = await PostJobAsync(dc.Id, vmId, "power", DockerTargetKind.Stack, "web", DockerAction.Restart);
        var stop = await PostJobAsync(dc.Id, vmId, "power", DockerTargetKind.Container, "web-nginx-1", DockerAction.Stop);
        var noConfirm = await _Client.PostAsJsonAsync($"{Host(dc.Id, vmId)}/change",
            new DockerActionRequest { Kind = DockerTargetKind.Stack, Name = "outils", Action = DockerAction.Remove });
        var wrongRoute = await _Client.PostAsJsonAsync($"{Host(dc.Id, vmId)}/power",
            new DockerActionRequest { Kind = DockerTargetKind.Stack, Name = "outils", Action = DockerAction.Update });
        var standalone = await _Client.PostAsJsonAsync($"{Host(dc.Id, vmId)}/change",
            new DockerActionRequest { Kind = DockerTargetKind.Container, Name = "portainer-agent", Action = DockerAction.Update });
        var remove = await PostJobAsync(dc.Id, vmId, "change", DockerTargetKind.Stack, "outils", DockerAction.Remove, confirm: "outils");

        var jobs = new[] { await WaitJobAsync(restart.Id), await WaitJobAsync(stop.Id), await WaitJobAsync(remove.Id) };
        var read = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vmId)}/read");
        var output = await GetAsync<JobStepOutputDto>($"/api/jobs/{restart.Id}/steps/0/output");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.DockerAction}");

        Assert.Multiple(() =>
        {
            Assert.That(jobs.Select(j => (j.Tool, j.State)), Has.All.EqualTo((ToolIds.Docker, JobState.Ok)));
            Assert.That(jobs[0].Title, Does.StartWith("Redémarrer la pile web · "));
            Assert.That(output.Lines, Does.Contain(" Container web-nginx-1  Restarting"), "sortie de Compose dans l'étape");
            Assert.That(read.Containers.Single(c => c.Name == "web-nginx-1").State, Is.EqualTo("exited"));
            Assert.That(read.Stacks.Single(s => s.Name == "outils").State, Is.EqualTo(DockerStackState.Empty), "down : conteneurs retirés, dossier gardé");
            Assert.That(noConfirm.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "supprimer : nom à recopier");
            Assert.That(wrongRoute.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "mettre à jour n'est pas du cycle de vie");
            Assert.That(standalone.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "un conteneur hors pile ne se met pas à jour");
            Assert.That(audit.Items.Where(e => e.Success).Select(e => e.EntityId), Is.EquivalentTo(Enumerable.Repeat(vmId.ToString(System.Globalization.CultureInfo.InvariantCulture), 3)));
            Assert.That(audit.Items.Single(e => e.Details!.Contains("down", StringComparison.Ordinal)).Details, Does.Contain("Supprimer outils"));
        });
    }

    /// <summary>
    ///     Installing the key by the agent, default path: common case (production, armed, admin, VM found by its IP, agent that
    ///     answers) → ready; mute agent, container, IP of another VM → the reason; agent read refused to the token → ready anyway.
    /// </summary>
    [Test]
    public async Task ProbeAgent_ShouldBeReadyForAProductionVmWhoseAgentAnswersElseGiveTheReason()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync(DatacenterProtection.Production);
        var vm = await WebVmAsync();
        var guests = (await _Factory.Services.GetRequiredService<IInventoryService>().GetDashboardAsync(dc.Id, false, CancellationToken.None)).Guests;
        var silent = guests.First(g => g is { Type: GuestType.Qemu, IsRunning: true, IsTemplate: false } && g.VmId != vm.VmId);
        var lxc = guests.First(g => g.Type == GuestType.Lxc);
        var other = (await OtherVmAsync(vm)).Address;
        string Route(int vmId, string? address = null) =>
            $"{Host(dc.Id, vmId)}/agent{(address is null ? "" : "?address=" + Uri.EscapeDataString(address))}";

        await _Client.ArmAsync(dc.Id);
        var ready = await GetAsync<DockerAgentProbeDto>(Route(vm.VmId, vm.Address));
        // Agent cut on this VM (configuration): mute for wilco; put back afterwards.
        var fake = _Factory.FakePveState.Guest(silent.Node, "qemu", silent.VmId);
        var agent = fake.Config["agent"];
        fake.Config["agent"] = "0";
        DockerAgentProbeDto mute;
        try
        {
            mute = await GetAsync<DockerAgentProbeDto>(Route(silent.VmId));
        }
        finally
        {
            fake.Config["agent"] = agent;
        }

        var container = await GetAsync<DockerAgentProbeDto>(Route(lxc.VmId));
        var foreign = await GetAsync<DockerAgentProbeDto>(Route(vm.VmId, other));
        // Token without VM.GuestAgent.Audit: separate factory, fake Proxmox refusing the agent read from the start.
        _Own = new ApiFactory("DevOps", _Simulated);
        _Factory = _Own;
        await _Factory.InitializeFakePveAsync(o => o with { DeniedPrivileges = ["VM.GuestAgent.Audit"] });
        _Client = _Factory.CreateClient();
        var deniedDc = await ReadDatacenterAsync(DatacenterProtection.Production);
        var deniedVm = await WebVmAsync();
        var unreadable = await GetAsync<DockerAgentProbeDto>(
            $"{Host(deniedDc.Id, deniedVm.VmId)}/agent?address={Uri.EscapeDataString(deniedVm.Address)}");

        Assert.Multiple(() =>
        {
            Assert.That(ready.Ready, Is.True, ready.Reason);
            Assert.That((mute.Ready, mute.Reason), Is.EqualTo((false, string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.DockerAgent_AgentSilent, silent.Name))));
            Assert.That((container.Ready, container.Reason), Is.EqualTo((false, Messages.DockerAgent_NotVm)), "un conteneur n'a pas d'agent");
            Assert.That((ready.AgentMissing, mute.AgentMissing, container.AgentMissing), Is.EqualTo((false, true, false)), "le conseil d'installer l'agent : agent muet seulement");
            Assert.That(foreign.Ready, Is.False);
            Assert.That(foreign.Reason, Does.Contain(other), "IP d'une autre VM : la raison la cite");
            Assert.That(unreadable.Ready, Is.True, "lecture de l'agent refusée au jeton : la pose passe par le nœud, elle est tentée");
        });
    }

    [Test]
    public async Task InstallKeyByAgent_ShouldRunTheManualCommandArmedAndAudited()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync(DatacenterProtection.Production);
        var vm = await WebVmAsync();
        var guests = (await _Factory.Services.GetRequiredService<IInventoryService>().GetDashboardAsync(dc.Id, false, CancellationToken.None)).Guests;
        var noDocker = guests.First(g => g is { Type: GuestType.Qemu, IsRunning: true, IsTemplate: false } && g.VmId % 5 != 4
                                         && !g.Name.Contains("win", StringComparison.OrdinalIgnoreCase));
        string Route(int vmId) => $"{Host(dc.Id, vmId)}/agent-key";

        var locked = await _Client.PostAsJsonAsync(Route(vm.VmId), new DockerAgentKeyRequest { User = "deploy", Step = DockerAccessStep.ReadWrite });
        var lockedBody = await locked.Content.ReadFromJsonAsync<ApiResponse<DockerTryDto>>(ApiFactory.Json);
        await _Client.ArmAsync(dc.Id);
        var invalid = await _Client.PostAsJsonAsync(Route(vm.VmId), new DockerAgentKeyRequest { User = "deploy; id" });
        var missing = await DataAsync<DockerTryDto>(await _Client.PostAsJsonAsync(Route(noDocker.VmId), new DockerAgentKeyRequest { User = "deploy", Step = DockerAccessStep.ReadWrite }));
        var installed = await DataAsync<DockerTryDto>(await _Client.PostAsJsonAsync(Route(vm.VmId), new DockerAgentKeyRequest { User = "deploy", Step = DockerAccessStep.ReadWrite }));
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.DockerHost}");
        var entries = audit.Items.Where(e => e.Details?.Contains("par l'agent invité", StringComparison.Ordinal) == true).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(lockedBody!.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "commande en root dans la VM : armement");
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "compte invalide : rien n'est lancé");
            Assert.That(missing.Error, Does.Contain("Docker n'est pas installé"), "Docker absent : refus dit, rien n'est écrit");
            Assert.That(installed.Error, Is.Null);
            Assert.That(entries.Select(e => e.Success), Is.EquivalentTo(new[] { false, false, true }), "verrou, Docker absent, clé posée");
        });
    }

    /// <summary>
    ///     Armed action refused at connection (missing account, refused key) on a VM whose agent answers: automatic connection by the agent
    ///     in the same action (audited), then a single new attempt, which succeeds.
    /// </summary>
    [Test]
    public async Task ArmedAction_WhenTheKeyIsRefused_ShouldConnectByTheAgentAndRetryOnce()
    {
        KeyRefusingDockerShell? refusing = null;
        await StartAsync(dockerShell: inner => refusing = new KeyRefusingDockerShell(inner));
        var dc = await ReadDatacenterAsync(DatacenterProtection.Production);
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        await _Client.ArmAsync(dc.Id);
        refusing!.Refusals = 1;

        var job = await PostJobAsync(dc.Id, vm.VmId, "power", DockerTargetKind.Stack, "web", DockerAction.Stop);
        var done = await WaitJobAsync(job.Id);
        var repairs = await AgentRepairsAsync();

        Assert.Multiple(() =>
        {
            Assert.That(refusing.Refused, Is.EqualTo(1), "une seule connexion refusée, puis le nouvel essai passe");
            Assert.That(done.State, Is.EqualTo(JobState.Ok), "le geste aboutit après la connexion automatique");
            Assert.That(repairs.Select(e => e.Success), Is.EqualTo(new[] { true }), "connexion automatique auditée");
        });
    }

    /// <summary>
    ///     Read (host view, without armed action) refused at connection: refusal shown, nothing is repaired. Armed action, agent cut:
    ///     one audited failed attempt, no loop, account refusal and agent reason stated together.
    /// </summary>
    [Test]
    public async Task KeyRefused_WhenOnlyReadingOrTheAgentIsOff_ShouldShowTheRefusalWithoutLooping()
    {
        KeyRefusingDockerShell? refusing = null;
        await StartAsync(dockerShell: inner => refusing = new KeyRefusingDockerShell(inner));
        var dc = await ReadDatacenterAsync(DatacenterProtection.Production);
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        await _Client.ArmAsync(dc.Id);
        var guest = (await _Factory.Services.GetRequiredService<IInventoryService>().GetDashboardAsync(dc.Id, false, CancellationToken.None)).Guests
            .First(g => g.VmId == vm.VmId);
        var keyRefused = string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Docker_KeyRefused, "wilco");
        refusing!.Refusals = int.MaxValue;

        var read = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vm.VmId)}/read");
        var afterRead = (refusing.Refused, (await AgentRepairsAsync()).Count);
        var fake = _Factory.FakePveState.Guest(guest.Node, "qemu", guest.VmId);
        var agent = fake.Config["agent"];
        fake.Config["agent"] = "0";
        HttpResponseMessage refused;
        try
        {
            refused = await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/power",
                new DockerActionRequest { Kind = DockerTargetKind.Stack, Name = "web", Action = DockerAction.Stop });
        }
        finally
        {
            fake.Config["agent"] = agent;
        }

        var body = await refused.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var repairs = await AgentRepairsAsync();

        Assert.Multiple(() =>
        {
            Assert.That(read.Error, Does.Contain(keyRefused), "lecture : le refus est montré");
            Assert.That(afterRead, Is.EqualTo((1, 0)), "lecture : une connexion, aucune réparation (une lecture n'écrit jamais)");
            Assert.That(refused.IsSuccessStatusCode, Is.False);
            Assert.That(body!.Error?.Message, Does.Contain(keyRefused)
                .And.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.DockerAgent_AgentSilent, guest.Name)));
            Assert.That(refusing.Refused, Is.EqualTo(2), "geste : une seule connexion, pas de nouvel essai sans clé posée");
            Assert.That(repairs.Select(e => e.Success), Is.EqualTo(new[] { false }), "tentative auditée en échec");
        });
    }

    /// <summary>
    ///     Read-only host: reads go as requests to the read script (never a shell script), each write action
    ///     is refused by the API before any connection, without automatic installation (nothing switched to write silently); "Remove
    ///     write access" by the agent moves a writing host to "Read" (1657), the read-only installation keeps it (1655).
    /// </summary>
    [Test]
    public async Task ReadOnlyHost_ShouldSendOnlyReadRequestsAndRefuseEveryWriteWithoutUpgrading()
    {
        RecordingDockerShell? recording = null;
        await StartAsync(dockerShell: inner => recording = new RecordingDockerShell(inner));
        var dc = await ReadDatacenterAsync(DatacenterProtection.Production);
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        await _Client.ArmAsync(dc.Id);
        var removed = await DataAsync<DockerTryDto>(await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/agent-key",
            new DockerAgentKeyRequest { User = "wilco", Step = DockerAccessStep.RemoveWrite, StacksDir = "/opt/stacks" }));
        var afterRemove = await GetAsync<DockerHostDto>(Host(dc.Id, vm.VmId));
        var saved = await DataAsync<DockerHostDto>(await _Client.PutAsJsonAsync(Host(dc.Id, vm.VmId),
            new DockerHostRequest { Address = vm.Address, User = "wilco", StacksDir = "/opt/stacks", Access = DockerAccessLevel.Read }));
        recording!.Scripts.Clear();
        var read = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vm.VmId)}/read");
        var reads = recording.Scripts.ToList();
        var readOnly = string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Docker_ReadOnly, afterRemove.VmName);
        HttpResponseMessage[] writes =
        [
            await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/power", new DockerActionRequest { Kind = DockerTargetKind.Stack, Name = "web", Action = DockerAction.Stop }),
            await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/change", new DockerActionRequest { Kind = DockerTargetKind.Stack, Name = "web", Action = DockerAction.Update }),
            await _Client.PutAsJsonAsync($"{Host(dc.Id, vm.VmId)}/stacks/web/files", new DockerStackFilesRequest { Compose = "services: {}\n" }),
            await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/stacks/web/apply", new DockerStackFilesRequest { Compose = "services: {}\n" }),
            await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/stacks", new NewStackRequest { Name = "sondes", Compose = "services: {}\n" }, ApiFactory.Json),
            await _Client.PostAsync($"{Host(dc.Id, vm.VmId)}/stacks/web/revert", null),
            await _Client.PostAsync($"{Host(dc.Id, vm.VmId)}/clean", null)
        ];
        var bodies = new List<string>();
        foreach (var write in writes)
            bodies.Add((await write.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))?.Error?.Message ?? "");
        var kept = await DataAsync<DockerTryDto>(await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/agent-key",
            new DockerAgentKeyRequest { User = "wilco", Step = DockerAccessStep.Read, StacksDir = "/opt/stacks" }));
        var host = await GetAsync<DockerHostDto>(Host(dc.Id, vm.VmId));
        var audit = (await GetAsync<AuditPage>($"/api/audit?action={AuditActions.DockerHost}")).Items;

        Assert.Multiple(() =>
        {
            Assert.That((removed.Error, afterRemove.Access), Is.EqualTo(((string?)null, DockerAccessLevel.Read)), "retrait de l'écriture : l'hôte passe en « Lu »");
            Assert.That(saved.Access, Is.EqualTo(DockerAccessLevel.Read));
            Assert.That(read.Error, Is.Null, "la lecture passe par le script de lecture");
            Assert.That(reads, Is.Not.Empty.And.All.Matches<string>(r => r != null && r.Split(' ')[0] is "check" or "read" or "df" or "rights" or "files" or "updates"),
                "seules des demandes du script de lecture partent");
            Assert.That(writes.Select(w => w.IsSuccessStatusCode), Is.All.False, "chaque geste d'écriture est refusé");
            Assert.That(bodies, Is.All.EqualTo(readOnly), "la raison : hôte en lecture seule");
            Assert.That(recording.Scripts.Skip(reads.Count).Where(r => !r.StartsWith("read ", StringComparison.Ordinal) && !r.StartsWith("check", StringComparison.Ordinal)),
                Is.Empty, "aucun geste d'écriture envoyé");
            Assert.That((kept.Error, host.Access), Is.EqualTo(((string?)null, DockerAccessLevel.Read)), "pose en lecture seule : l'hôte reste « Lu »");
            Assert.That(audit.Count(e => e.Details?.Contains("en lecture seule", StringComparison.Ordinal) == true), Is.EqualTo(1), "pose en lecture seule auditée (1655)");
            Assert.That(audit.Count(e => e.Details?.Contains("Écriture retirée", StringComparison.Ordinal) == true), Is.EqualTo(1), "retrait audité (1657)");
        });
    }

    /// <summary>Keeps each script sent (read-only: the request of the read script).</summary>
    private sealed class RecordingDockerShell(IDockerShell inner) : IDockerShell
    {
        public List<string> Scripts { get; } = [];

        public Task<DockerShellResult> ExecuteAsync(DockerShellTarget target, DockerCommand command, string? input,
            Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
        {
            lock (Scripts)
                Scripts.Add(command.Script);
            return inner.ExecuteAsync(target, command, input, onLines, ct);
        }

        public Task<IDockerTerminal> OpenTerminalAsync(DockerShellTarget target, DockerCommand command, int columns, int rows, CancellationToken ct)
        {
            lock (Scripts)
                Scripts.Add(command.Script);
            return inner.OpenTerminalAsync(target, command, columns, rows, ct);
        }
    }

    /// <summary>Audit entries of the key installation by the guest agent (1654).</summary>
    private async Task<List<AuditEntryDto>> AgentRepairsAsync() =>
        (await GetAsync<AuditPage>($"/api/audit?action={AuditActions.DockerHost}")).Items
        .Where(e => e.Details?.Contains("par l'agent invité", StringComparison.Ordinal) == true).ToList();

    /// <summary>Account missing from the host or key refused: the next <see cref="Refusals" /> connections refuse the key, like sshd.</summary>
    private sealed class KeyRefusingDockerShell(IDockerShell inner) : IDockerShell
    {
        private int _Refused;
        private int _Refusals;

        public int Refusals
        {
            set => Volatile.Write(ref _Refusals, value);
        }

        public int Refused => Volatile.Read(ref _Refused);

        public Task<DockerShellResult> ExecuteAsync(DockerShellTarget target, DockerCommand command, string? input,
            Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
        {
            if (Interlocked.Decrement(ref _Refusals) < 0)
            {
                Interlocked.Increment(ref _Refusals);
                return inner.ExecuteAsync(target, command, input, onLines, ct);
            }

            Interlocked.Increment(ref _Refused);
            throw new Wilco.Connecteur.Ssh.NodeShellUnreachableException("Permission denied (publickey).");
        }

        public Task<IDockerTerminal> OpenTerminalAsync(DockerShellTarget target, DockerCommand command, int columns, int rows, CancellationToken ct) =>
            inner.OpenTerminalAsync(target, command, columns, rows, ct);
    }

    /// <summary>Action of the Docker connection ("VM configuration"), not of the free command: Support refused, and no more installation by password.</summary>
    [Test]
    public async Task InstallKeyByAgent_WhenTheRoleCannotConfigureVms_ShouldBeForbidden()
    {
        await StartAsync(roles: "Support");

        var probe = await _Client.GetAsync("/api/datacenters/dc/guests/104/docker/agent");
        var run = await _Client.PostAsJsonAsync("/api/datacenters/dc/guests/104/docker/agent-key", new DockerAgentKeyRequest { User = "deploy" });

        Assert.Multiple(() =>
        {
            Assert.That(probe.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(run.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task Actions_WhenProductionIsNotArmed_ShouldBeRefusedAndAudited()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync(DatacenterProtection.Production);
        var vm = await WebVmAsync();
        var vmId = vm.VmId;
        var host = await ConnectAsync(dc.Id, vm);

        var refused = await _Client.PostAsJsonAsync($"{Host(dc.Id, vmId)}/power",
            new DockerActionRequest { Kind = DockerTargetKind.Stack, Name = "web", Action = DockerAction.Stop });
        var body = await refused.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var saveRefused = await _Client.PutAsJsonAsync($"{Host(dc.Id, vmId)}/stacks/web/files", new DockerStackFilesRequest { Compose = "services: {}\n" });
        await _Client.ArmAsync(dc.Id);
        var armed = await PostJobAsync(dc.Id, vmId, "power", DockerTargetKind.Stack, "web", DockerAction.Stop);
        var audit = await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(host.State, Is.EqualTo(DockerHostState.Connected), "connecter n'écrit rien sur la VM : pas d'armement");
            Assert.That(body!.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(saveRefused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(audit.Items.Where(e => e.Action is AuditActions.DockerAction or AuditActions.DockerFiles && !e.Success).Select(e => e.Action),
                Is.EquivalentTo(new[] { AuditActions.DockerAction, AuditActions.DockerFiles }), "refus audités");
            Assert.That(armed.State, Is.Not.EqualTo(JobState.Error));
        });
        Assert.That((await WaitJobAsync(armed.Id)).State, Is.EqualTo(JobState.Ok));
    }

    /// <summary>The start of the job was armed, that does not arm its steps: disarmed after the first, the second changes nothing on the host.</summary>
    [Test]
    public async Task Actions_WhenProductionIsDisarmedDuringTheJob_ShouldNotDoTheStepsThatRemain()
    {
        AfterFirstAction? shell = null;
        await StartAsync(dockerShell: inner => shell = new AfterFirstAction(inner));
        var dc = await ReadDatacenterAsync(DatacenterProtection.Production);
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        await _Client.ArmAsync(dc.Id);
        shell!.Then = async () => (await _Client.DeleteAsync(ArmingHttp.DatacenterArming(dc.Id))).EnsureSuccessStatusCode();
        string[] names = ["web-nginx-1", "web-whoami-1"];

        var started = await DataAsync<JobDto>(await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/bulk-power",
            new DockerActionRequest { Kind = DockerTargetKind.Container, Name = names[0], Names = names, Action = DockerAction.Restart }));
        var job = await WaitJobAsync(started.Id);

        Assert.Multiple(() =>
        {
            Assert.That(job.Steps.Select(s => s.State), Is.EqualTo(new[] { JobState.Ok, JobState.Error }), string.Join(" | ", job.Steps.Select(s => s.Message)));
            Assert.That(shell.Actions, Is.EqualTo(1), "nothing sent to the host for the second");
        });
    }

    /// <summary>Counts the actions sent to the host, and does something once the first is over.</summary>
    private sealed class AfterFirstAction(IDockerShell inner) : IDockerShell
    {
        public Func<Task> Then { get; set; } = () => Task.CompletedTask;

        public int Actions { get; private set; }

        public async Task<DockerShellResult> ExecuteAsync(DockerShellTarget target, DockerCommand command, string? input,
            Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
        {
            var result = await inner.ExecuteAsync(target, command, input, onLines, ct);
            if (command.Verb == DockerVerb.Action && ++Actions == 1)
                await Then();
            return result;
        }

        public Task<IDockerTerminal> OpenTerminalAsync(DockerShellTarget target, DockerCommand command, int columns, int rows, CancellationToken ct) =>
            inner.OpenTerminalAsync(target, command, columns, rows, ct);
    }

    /// <summary>Terminal of a container in production: armed like any other write, before the host is even called; the logs stay free.</summary>
    [Test]
    public async Task Terminal_WhenProductionIsNotArmed_ShouldBeRefusedBeforeCallingTheHost()
    {
        ScriptedShell? shell = null;
        await StartAsync(dockerShell: inner => shell = new ScriptedShell(inner));
        var dc = await ReadDatacenterAsync(DatacenterProtection.Production);
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        var request = new DockerSessionRequest { Kind = DockerTargetKind.Container, Name = "web-nginx-1" };
        var calls = shell!.Scripts.Count;

        var refused = await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/terminal", request);
        var command = await Assert.ThrowsAsync<Wilco.Api.Exceptions.ApiException>(() => _Factory.Services.GetRequiredService<IDockerService>()
            .ExecAsync(dc.Id, vm.VmId, "web-nginx-1", "id", AppUser.System, CancellationToken.None));
        var callsAfter = shell.Scripts.Count;
        var logs = await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/logs", request);
        await _Client.ArmAsync(dc.Id);
        var armed = await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/terminal", request);
        var audit = await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(command!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "commande d'un conteneur (MCP)");
            Assert.That(callsAfter, Is.EqualTo(calls), "refusé avant toute connexion au serveur");
            Assert.That(logs.StatusCode, Is.EqualTo(HttpStatusCode.OK), "journaux sans armement");
            Assert.That(armed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(audit.Items.Count(e => e.Action == AuditActions.DockerTerminal && !e.Success), Is.EqualTo(2), "refus audités");
        });
    }

    [Test]
    public async Task CreateStack_ShouldValidateLaunchAndRefuseAnExistingName()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        var url = $"{Host(dc.Id, vm.VmId)}/stacks";
        var template = global::Entities.Services.DockerStackTemplates.Find("uptime-kuma")!;

        var job = await DataAsync<JobDto>(await _Client.PostAsJsonAsync(url, new NewStackRequest { Name = "sondes", Compose = template.Compose }, ApiFactory.Json));
        var done = await WaitJobAsync(job.Id);
        var existing = await _Client.PostAsJsonAsync(url, new NewStackRequest { Name = "outils", Compose = template.Compose }, ApiFactory.Json);
        var badName = await _Client.PostAsJsonAsync(url, new NewStackRequest { Name = "a b", Compose = template.Compose }, ApiFactory.Json);
        var badUrl = await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/compose-url", new ComposeUrlRequest { Url = "ftp://exemple/compose.yaml" }, ApiFactory.Json);
        // wilco read its own services through this window (loopback, link-local).
        var loopback = await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/compose-url", new ComposeUrlRequest { Url = "http://localhost:5433/" }, ApiFactory.Json);
        var metadata = await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/compose-url", new ComposeUrlRequest { Url = "http://169.254.169.254/latest/" }, ApiFactory.Json);
        var read = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vm.VmId)}/read");

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" | ", done.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(done.Tool, Is.EqualTo(ToolIds.NewStack));
            Assert.That(read.Containers.Select(c => c.Name), Does.Contain("sondes-uptime-kuma-1"));
            Assert.That((int)existing.StatusCode, Is.EqualTo(409), "pile existante");
            Assert.That((int)badName.StatusCode, Is.EqualTo(400));
            Assert.That((int)badUrl.StatusCode, Is.EqualTo(400), "adresse http(s) seulement");
            Assert.That((int)loopback.StatusCode, Is.EqualTo(400), "bouclage : un service de wilco");
            Assert.That((int)metadata.StatusCode, Is.EqualTo(400), "lien local : métadonnées d'un cloud");
        });
    }

    /// <summary>
    ///     The "URL" of a new stack only reads the private network if it is listed ("Docker: allowed private addresses"), at each
    ///     connection, redirects included; the Internet stays allowed. Played names (compose network), led to a small local server.
    /// </summary>
    [Test]
    public async Task ComposeUrl_ShouldReadThePrivateNetworkOnlyWhenListed()
    {
        await using var forge = await ComposeForge.StartAsync();
        await StartAsync(composeNetwork: forge.Network);
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        var url = $"{Host(dc.Id, vm.VmId)}/compose-url";
        Task<HttpResponseMessage> FetchAsync(string address) => _Client.PostAsJsonAsync(url, new ComposeUrlRequest { Url = address }, ApiFactory.Json);

        var privateRefused = await FetchAsync("http://forge.interne/compose.yaml");
        var privateBody = await privateRefused.Content.ReadFromJsonAsync<ApiResponse<ComposeUrlDto>>(ApiFactory.Json);
        var publicRead = await DataAsync<ComposeUrlDto>(await FetchAsync("http://public.example/compose.yaml"));
        var publicToPrivate = await FetchAsync("http://public.example/redirect");
        var publicToPrivateBody = await publicToPrivate.Content.ReadFromJsonAsync<ApiResponse<ComposeUrlDto>>(ApiFactory.Json);
        var allowedKey = global::Entities.Settings.DockerSettings.ComposeAllowed.Key;
        (await _Client.PutAsJsonAsync($"/api/settings/{allowedKey}", new SettingUpdateRequest { Value = "forge.interne" })).EnsureSuccessStatusCode();
        var listed = await DataAsync<ComposeUrlDto>(await FetchAsync("http://forge.interne/compose.yaml"));
        var listedToUnlisted = await FetchAsync("http://forge.interne/redirect");
        var listedToUnlistedBody = await listedToUnlisted.Content.ReadFromJsonAsync<ApiResponse<ComposeUrlDto>>(ApiFactory.Json);
        var unlisted = await FetchAsync("http://autre.interne/compose.yaml");

        Assert.Multiple(() =>
        {
            Assert.That((int)privateRefused.StatusCode, Is.EqualTo(400), "réseau privé, liste vide");
            Assert.That(privateBody!.Error?.Message, Does.Contain("forge.interne").And.Contain("Docker : adresses privées permises"), "le refus dit quel réglage ouvrir");
            Assert.That(publicRead.Compose, Is.EqualTo(ComposeForge.Compose), "Internet reste permis");
            Assert.That((int)publicToPrivate.StatusCode, Is.EqualTo(400), "redirection d'Internet vers le réseau privé");
            Assert.That(publicToPrivateBody!.Error?.Message, Does.Contain("autre.interne").And.Contain("Docker : adresses privées permises"));
            Assert.That(listed.Compose, Is.EqualTo(ComposeForge.Compose), "nom listé");
            Assert.That((int)listedToUnlisted.StatusCode, Is.EqualTo(400), "redirection d'un nom listé vers un nom privé qui ne l'est pas");
            Assert.That(listedToUnlistedBody!.Error?.Message, Does.Contain("autre.interne"));
            Assert.That((int)unlisted.StatusCode, Is.EqualTo(400));
            Assert.That(forge.Requests, Is.EqualTo(new[] { "public.example /compose.yaml", "public.example /redirect", "forge.interne /compose.yaml", "forge.interne /redirect" }),
                "jamais une requête vers un nom privé refusé");
        });
    }

    /// <summary>
    ///     Small local HTTP server behind played names: two private names (10.20.30.40 and 10.20.30.41) and
    ///     public.example, on the Internet. /compose.yaml answers a compose, /redirect leads to the second private name.
    /// </summary>
    private sealed class ComposeForge : IAsyncDisposable
    {
        public const string Compose = "services:\n  web:\n    image: nginx:1.27\n";

        private static readonly Dictionary<string, IPAddress> _Names = new(StringComparer.OrdinalIgnoreCase)
        {
            ["forge.interne"] = IPAddress.Parse("10.20.30.40"), ["autre.interne"] = IPAddress.Parse("10.20.30.41"),
            ["public.example"] = IPAddress.Parse("93.184.215.14")
        };

        private readonly Microsoft.AspNetCore.Builder.WebApplication _App;
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _Requests = new();

        private ComposeForge(Microsoft.AspNetCore.Builder.WebApplication app) => _App = app;

        public IComposeNetwork Network { get; private set; } = null!;

        /// <summary>Requests received ("name path"), in order.</summary>
        public IReadOnlyList<string> Requests => [.. _Requests];

        public static async Task<ComposeForge> StartAsync()
        {
            var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            var app = builder.Build();
            var forge = new ComposeForge(app);
            app.Use(async (context, next) =>
            {
                forge._Requests.Enqueue($"{context.Request.Host.Host} {context.Request.Path}");
                await next(context);
            });
            app.MapGet("/compose.yaml", () => Microsoft.AspNetCore.Http.Results.Text(Compose));
            app.MapGet("/redirect", () => Microsoft.AspNetCore.Http.Results.Redirect("http://autre.interne/compose.yaml"));
            await app.StartAsync();
            var port = new Uri(app.Urls.First()).Port;
            forge.Network = new Names(port);
            return forge;
        }

        public async ValueTask DisposeAsync() => await _App.DisposeAsync();

        /// <summary>The played names are resolved here and their connections led to the local server; the address check remains the API's.</summary>
        private sealed class Names(int port) : IComposeNetwork
        {
            public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) =>
                Task.FromResult<IPAddress[]>(_Names.TryGetValue(host, out var ip) ? [ip] : throw new System.Net.Sockets.SocketException(11001));

            public async Task<Stream> ConnectAsync(IPAddress[] addresses, int _, CancellationToken ct)
            {
                var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
                await socket.ConnectAsync(IPAddress.Loopback, port, ct);
                return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
            }
        }
    }

    [Test]
    public async Task Files_ShouldBeValidatedByComposeBeforeSaving()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        var vmId = vm.VmId;
        await ConnectAsync(dc.Id, vm);
        var url = $"{Host(dc.Id, vmId)}/stacks/outils/files";

        var files = await GetAsync<DockerStackFilesDto>(url);
        var bad = await _Client.PutAsJsonAsync(url, new DockerStackFilesRequest { Compose = "servics:\n  x:\n    image: y\n", Env = files.Env });
        var badBody = await bad.Content.ReadFromJsonAsync<ApiResponse<DockerStackFilesDto>>(ApiFactory.Json);
        var unknownKey = await _Client.PutAsJsonAsync(url, new DockerStackFilesRequest { Compose = "services:\n  x:\n    imagee: y\n" });
        var unknownBody = await unknownKey.Content.ReadFromJsonAsync<ApiResponse<DockerStackFilesDto>>(ApiFactory.Json);
        var compose = files.Compose + "  cache:\n    image: memcached:1.6\n    ports:\n      - \"11211:11211\"\n";
        var saved = await DataAsync<DockerStackFilesDto>(await _Client.PutAsJsonAsync(url, new DockerStackFilesRequest { Compose = compose.Replace("\n", "\r\n", StringComparison.Ordinal), Env = "A=1" }));
        var again = await GetAsync<DockerStackFilesDto>(url);
        var update = await PostJobAsync(dc.Id, vmId, "change", DockerTargetKind.Stack, "outils", DockerAction.Update);
        await WaitJobAsync(update.Id);
        var read = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vmId)}/read");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.DockerFiles}");

        Assert.Multiple(() =>
        {
            Assert.That((files.ComposeFile, files.Env), Is.EqualTo(("compose.yaml", "ADMINER_DESIGN=pepa-linha\n")));
            Assert.That(files.Compose, Does.Contain("adminer:"));
            Assert.That(badBody!.Error?.Message, Is.EqualTo(Messages.Docker_ComposeRefused));
            Assert.That(badBody.Error?.TechnicalDetails, Does.Contain("Additional property"), "sortie de docker compose config dans le détail");
            Assert.That(unknownBody!.Error?.TechnicalDetails, Does.Contain("services.x Additional property imagee"), "clé inconnue d'un service refusée");
            Assert.That(saved.Compose, Is.EqualTo(compose), "fins de ligne Unix");
            Assert.That(again.Env, Is.EqualTo("A=1\n"));
            Assert.That(read.Containers.Select(c => c.Name), Does.Contain("outils-cache-1"), "service ajouté créé par la mise à jour");
            Assert.That(audit.Items.Select(e => e.Success), Is.EquivalentTo(new[] { true, false, false }));
        });
    }

    [Test]
    public async Task HostKey_WhenTheVmPresentsAnother_ShouldRefuseUntilTheConnectionIsForgotten()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        var vmId = vm.VmId;
        var first = await ConnectAsync(dc.Id, vm);
        _Factory.Services.GetRequiredService<SimulatedDockerShell>().ChangeHostKey(vm.Address);

        var refused = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vmId)}/read");
        var state = await GetAsync<DockerHostDto>(Host(dc.Id, vmId));
        var forget = await _Client.DeleteAsync(Host(dc.Id, vmId));
        var gone = await _Client.GetAsync(Host(dc.Id, vmId));
        var second = await ConnectAsync(dc.Id, vm);

        Assert.Multiple(() =>
        {
            Assert.That(refused.Error, Does.Contain("changée"));
            Assert.That(state.State, Is.EqualTo(DockerHostState.Failed));
            Assert.That(forget.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(gone.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((second.State, second.HostKey != first.HostKey), Is.EqualTo((DockerHostState.Connected, true)), "nouvelle empreinte retenue");
        });
    }

    /// <summary>Docker per datacenter: one tab per datacenter, 0 included; a host that became unreadable keeps its containers greyed out.</summary>
    [Test]
    public async Task Read_WhenTheHostBecomesUnreadable_ShouldKeepItsLastContainersAndListEveryDatacenter()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        var good = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vm.VmId)}/read");
        _Factory.Services.GetRequiredService<SimulatedDockerShell>().ChangeHostKey(vm.Address);

        var failed = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vm.VmId)}/read");
        var again = await GetAsync<DockerHostReadDto>($"{Host(dc.Id, vm.VmId)}/read");
        var overview = await GetAsync<DockerOverviewDto>("/api/docker");

        Assert.Multiple(() =>
        {
            Assert.That(failed.Error, Does.Contain("changée"));
            Assert.That(failed.Containers, Is.Empty, "la lecture en échec n'a rien lu");
            Assert.That(failed.Last?.Containers.Select(c => c.Name), Is.EquivalentTo(good.Containers.Select(c => c.Name)));
            Assert.That(failed.Last?.ReadAt, Is.GreaterThanOrEqualTo(good.ReadAt));
            Assert.That(again.Last?.ReadAt, Is.EqualTo(failed.Last?.ReadAt), "deux échecs de suite : toujours la dernière lecture réussie");
            Assert.That(overview.Datacenters.Select(d => d.Id), Does.Contain(dc.Id));
        });
    }

    [Test]
    public async Task Connect_WhenTheKeyIsRefused_ShouldKeepTheConnectionWithTheReason()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        var vmId = vm.VmId;

        var host = await ConnectAsync(dc.Id, vm, user: "refus");
        var invalid = await _Client.PutAsJsonAsync(Host(dc.Id, vmId), new DockerHostRequest { Address = "10.0.0.1; reboot", User = "wilco", StacksDir = "/opt/stacks" });

        Assert.Multiple(() =>
        {
            Assert.That(host.State, Is.EqualTo(DockerHostState.Failed));
            Assert.That(host.Error, Does.Contain("clé refusée"));
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    [Test]
    public async Task Sessions_ShouldStreamLogsAndRelayTheTerminalOnce()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        var vmId = vm.VmId;
        await ConnectAsync(dc.Id, vm);

        var logs = await DataAsync<DockerSessionDto>(await _Client.PostAsJsonAsync($"{Host(dc.Id, vmId)}/logs",
            new DockerSessionRequest { Kind = DockerTargetKind.Stack, Name = "web" }));
        string logText;
        using (var socket = await ConnectWebSocketAsync(logs.SessionId))
        {
            logText = await ReceiveAsync(socket, text => text.Contains("web-whoami-1  |", StringComparison.Ordinal));
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }

        var terminal = await DataAsync<DockerSessionDto>(await _Client.PostAsJsonAsync($"{Host(dc.Id, vmId)}/terminal", new DockerSessionRequest { Name = "web-nginx-1" }));
        string terminalText;
        using (var socket = await ConnectWebSocketAsync(terminal.SessionId))
        {
            await ReceiveAsync(socket, text => text.Contains("/ # ", StringComparison.Ordinal));
            await socket.SendAsync(Encoding.UTF8.GetBytes("ipwd\r"), WebSocketMessageType.Text, true, CancellationToken.None);
            terminalText = await ReceiveAsync(socket, text => text.Contains("\r\n/\r\n", StringComparison.Ordinal));
            await socket.SendAsync(Encoding.UTF8.GetBytes("ils -la\r"), WebSocketMessageType.Text, true, CancellationToken.None);
            terminalText += await ReceiveAsync(socket, text => text.Contains("bin", StringComparison.Ordinal));
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }

        // A message never finished or too long ("Docker: input size" setting) closes the session instead of keeping everything.
        var flood = await DataAsync<DockerSessionDto>(await _Client.PostAsJsonAsync($"{Host(dc.Id, vmId)}/terminal", new DockerSessionRequest { Name = "web-nginx-1" }));
        string? floodReason;
        using (var socket = await ConnectWebSocketAsync(flood.SessionId))
        {
            await ReceiveAsync(socket, text => text.Contains("/ # ", StringComparison.Ordinal));
            var chunk = Encoding.UTF8.GetBytes("i" + new string('x', 16 * 1024));
            try
            {
                for (var i = 0; i < 6 && socket.State == WebSocketState.Open; i++)
                    await socket.SendAsync(chunk, WebSocketMessageType.Text, false, CancellationToken.None);
            }
            catch (WebSocketException)
            {
                // Closed by the API during the send.
            }

            await ReceiveAsync(socket, _ => false);
            floodReason = socket.CloseStatusDescription;
        }

        var stopped = await _Client.PostAsJsonAsync($"{Host(dc.Id, vmId)}/terminal", new DockerSessionRequest { Name = "outils-redis-1" });
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.DockerTerminal}");

        Assert.Multiple(() =>
        {
            Assert.That(logText, Does.Contain("web-nginx-1  |"));
            Assert.That(terminal.Interactive, Is.True);
            Assert.That(terminalText, Does.Contain("pwd"), "écho des frappes");
            Assert.That(terminalText, Does.Contain("bin    dev"), "ls avec options");
            Assert.That(floodReason, Is.EqualTo(Messages.Docker_MessageTooLong));
            Assert.That(stopped.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "pas de terminal dans un conteneur arrêté");
            Assert.That(audit.Items.Select(e => e.Details), Is.EqualTo(new[] { "Terminal dans web-nginx-1", "Terminal dans web-nginx-1", "Journaux en direct de web" }),
                "journaux en direct tracés aussi");
        });
        Assert.That(async () => await ConnectWebSocketAsync(terminal.SessionId), Throws.InstanceOf<InvalidOperationException>(), "usage unique");
    }

    /// <summary>
    ///     End of a session: normal close, or the reason of the failure. Under Kestrel, the WebSocket read cancelled before the
    ///     close cut it off (reason lost); the TestServer WebSocket does not reproduce it, this test keeps the rest of the path.
    /// </summary>
    [Test]
    public async Task Sessions_WhenTheyEnd_ShouldCloseTheWebSocketWithTheirReason()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        var vmId = vm.VmId;
        await ConnectAsync(dc.Id, vm);

        var terminal = await DataAsync<DockerSessionDto>(await _Client.PostAsJsonAsync($"{Host(dc.Id, vmId)}/terminal", new DockerSessionRequest { Name = "web-nginx-1" }));
        WebSocketCloseStatus? exited;
        using (var socket = await ConnectWebSocketAsync(terminal.SessionId))
        {
            await ReceiveAsync(socket, text => text.Contains("/ # ", StringComparison.Ordinal));
            await socket.SendAsync(Encoding.UTF8.GetBytes("iexit\r"), WebSocketMessageType.Text, true, CancellationToken.None);
            await ReceiveAsync(socket, _ => false);
            exited = socket.CloseStatus;
        }

        // Logs of a container deleted between the session opening and the connection: docker logs fails, the reason is given.
        var logs = await DataAsync<DockerSessionDto>(await _Client.PostAsJsonAsync($"{Host(dc.Id, vmId)}/logs",
            new DockerSessionRequest { Kind = DockerTargetKind.Container, Name = "portainer-agent" }));
        await WaitJobAsync((await PostJobAsync(dc.Id, vmId, "change", DockerTargetKind.Container, "portainer-agent", DockerAction.Remove, "portainer-agent")).Id);
        string? failed;
        using (var socket = await ConnectWebSocketAsync(logs.SessionId))
        {
            await ReceiveAsync(socket, _ => false);
            failed = socket.CloseStatusDescription;
        }

        Assert.Multiple(() =>
        {
            Assert.That(exited, Is.EqualTo(WebSocketCloseStatus.NormalClosure), "exit : fermeture normale");
            Assert.That(failed, Does.Contain("code 1"), "raison de l'échec des journaux");
        });
    }

    /// <summary>
    ///     The Docker terminal (docker exec, a shell in the container) stayed open until the maximum duration (8 h) after
    ///     the removal of the rights or of the datacenter; it is rechecked like the console (setting "securite.console.reverification").
    /// </summary>
    [Test]
    public async Task Terminal_WhenTheDatacenterIsRemoved_ShouldCloseAtTheNextCheckWithAMessage()
    {
        await StartAsync(settings: new Dictionary<string, string> { [SecuritySettings.ConsoleRightsCheckSeconds.Key] = "1" });
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);

        var terminal = await DataAsync<DockerSessionDto>(await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/terminal", new DockerSessionRequest { Name = "web-nginx-1" }));
        using var socket = await ConnectWebSocketAsync(terminal.SessionId);
        await ReceiveAsync(socket, text => text.Contains("/ # ", StringComparison.Ordinal));

        var deleted = await _Client.DeleteAsync($"/api/datacenters/{dc.Id}");
        Assert.That(deleted.IsSuccessStatusCode, Is.True);
        await ReceiveAsync(socket, _ => false);

        Assert.Multiple(() =>
        {
            Assert.That(socket.CloseStatus, Is.EqualTo(WebSocketCloseStatus.PolicyViolation));
            Assert.That(socket.CloseStatusDescription, Is.EqualTo(Messages.N3_Console_DatacenterRemoved));
        });
    }

    [Test]
    public async Task Rights_ReadOnlyRole_ShouldReadButNeitherConnectNorAct()
    {
        await StartAsync(roles: "Support");

        var overview = await _Client.GetAsync("/api/docker");
        var connect = await _Client.PutAsJsonAsync(Host("dc", 104), new DockerHostRequest { Address = WebHost, User = "wilco", StacksDir = "/opt/stacks" });
        var power = await _Client.PostAsJsonAsync($"{Host("dc", 104)}/power", new DockerActionRequest { Name = "web" });
        var files = await _Client.GetAsync($"{Host("dc", 104)}/stacks/web/files");
        var terminal = await _Client.PostAsJsonAsync($"{Host("dc", 104)}/terminal", new DockerSessionRequest { Name = "web-nginx-1" });

        Assert.Multiple(() =>
        {
            Assert.That(overview.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(new[] { connect.StatusCode, power.StatusCode, files.StatusCode, terminal.StatusCode }, Has.All.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    /// <summary>Containers of wilco: told by the title of their image, and the stack of the core with it (its database has no title).</summary>
    [Test]
    public async Task TerminalAndCommand_WhenTheContainerIsOneOfWilco_ShouldBeRefused()
    {
        ScriptedShell? shell = null;
        await StartAsync(dockerShell: inner => shell = new ScriptedShell(inner)
        {
            Rewrite = line => line.Contains("\"web-nginx-1\"", StringComparison.Ordinal) ? line.Replace("com.docker.compose.oneoff=False", "org.opencontainers.image.title=wilco API", StringComparison.Ordinal)
                : line.Contains("\"portainer-agent\"", StringComparison.Ordinal) ? line.Replace("\"Labels\":\"\"", "\"Labels\":\"org.opencontainers.image.title=wilco connector\"", StringComparison.Ordinal)
                : line.Contains("\"outils-adminer-1\"", StringComparison.Ordinal) ? line.Replace("com.docker.compose.oneoff=False", "org.opencontainers.image.title=wilcox", StringComparison.Ordinal)
                : line
        });
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        async Task<(HttpStatusCode Terminal, string? Command)> TryAsync(string container)
        {
            var terminal = await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/terminal", new DockerSessionRequest { Name = container });
            try
            {
                await _Factory.Services.GetRequiredService<IDockerService>().ExecAsync(dc.Id, vm.VmId, container, "id", AppUser.System, CancellationToken.None);
                return (terminal.StatusCode, null);
            }
            catch (Wilco.Api.Exceptions.ApiException ex)
            {
                return (terminal.StatusCode, ex.Message);
            }
        }

        var (core, database, connector, other) = (await TryAsync("web-nginx-1"), await TryAsync("web-whoami-1"), await TryAsync("portainer-agent"), await TryAsync("outils-adminer-1"));

        Assert.Multiple(() =>
        {
            Assert.That(new[] { core.Terminal, database.Terminal, connector.Terminal }, Is.All.EqualTo(HttpStatusCode.Conflict));
            Assert.That(new[] { core.Command, database.Command, connector.Command }, Is.All.Contains("docker exec"), "refus, avec le chemin sur le serveur");
            Assert.That(other, Is.EqualTo((HttpStatusCode.OK, (string?)null)), "un autre conteneur reste ouvert");
            Assert.That(shell!.Scripts.Where(s => s.StartsWith("docker exec", StringComparison.Ordinal)), Has.One.Contains("outils-adminer-1").And.One.Items);
        });
    }

    /// <summary>Nothing would be left to start wilco again: its container and all its stack are only restarted from here.</summary>
    [Test]
    public async Task RunAsync_WhenTheTargetIsTheStackOfThisWilco_ShouldOnlyRestartIt()
    {
        ScriptedShell? shell = null;
        await StartAsync(ownContainer: new string('a', 64), dockerShell: inner => shell = new ScriptedShell(inner)
        {
            Rewrite = line => line.Contains("\"Names\":\"web-nginx-1\"", StringComparison.Ordinal)
                ? System.Text.RegularExpressions.Regex.Replace(line, "\"ID\":\"[^\"]+\"", $"\"ID\":\"{new string('a', 12)}\"") : line
        });
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        var docker = _Factory.Services.GetRequiredService<IDockerService>();
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<Wilco.Api.Data.WilcoDbContext>>().CreateDbContextAsync())
        {
            db.DockerPreviousImages.Add(new Wilco.Api.Data.DockerPreviousImageRow { DatacenterId = dc.Id, VmId = vm.VmId, Stack = "web", Service = "nginx", ImageId = "sha256:" + new string('b', 64) });
            await db.SaveChangesAsync();
        }

        async Task<string> TryAsync(Func<Task<JobDto>> run)
        {
            try
            {
                return (await WaitJobAsync((await run()).Id)).State.ToString();
            }
            catch (Wilco.Api.Exceptions.ApiException ex)
            {
                return ex.Message;
            }
        }

        Task<string> ActAsync(DockerTargetKind kind, DockerAction action, params string[] names) => TryAsync(() => docker.RunAsync(dc.Id, vm.VmId,
            new DockerActionRequest { Kind = kind, Name = names[0], Names = names, Action = action, Confirm = names[0] }, DockerRules.IsPower(action), names.Length > 1, AppUser.System, CancellationToken.None));

        var refused = new List<string>();
        foreach (var action in new[] { DockerAction.Stop, DockerAction.Kill, DockerAction.Remove, DockerAction.Update })
        {
            refused.Add(await ActAsync(DockerTargetKind.Container, action, "web-nginx-1"));
            refused.Add(await ActAsync(DockerTargetKind.Container, action, "web-whoami-1"));
            refused.Add(await ActAsync(DockerTargetKind.Stack, action, "web"));
        }

        refused.Add(await ActAsync(DockerTargetKind.Stack, DockerAction.Start, "web"));
        refused.Add(await ActAsync(DockerTargetKind.Container, DockerAction.Stop, "outils-adminer-1", "web-nginx-1"));
        refused.Add(await TryAsync(() => docker.ApplyAsync(dc.Id, vm.VmId, "web", new DockerStackFilesRequest { Compose = "services: {}\n" }, AppUser.System, CancellationToken.None)));
        refused.Add(await TryAsync(() => docker.RevertAsync(dc.Id, vm.VmId, "web", AppUser.System, CancellationToken.None)));
        var changed = shell!.Verbs.Any(v => v is DockerVerb.Action or DockerVerb.SaveFiles);
        var restarted = await ActAsync(DockerTargetKind.Stack, DockerAction.Restart, "web");
        var other = await ActAsync(DockerTargetKind.Container, DockerAction.Stop, "outils-adminer-1");

        Assert.Multiple(() =>
        {
            Assert.That(refused, Is.All.EqualTo(Messages.Docker_OwnStack));
            Assert.That(changed, Is.False, "rien n'est lancé, le compose n'est pas enregistré");
            Assert.That((restarted, other), Is.EqualTo((nameof(JobState.Ok), nameof(JobState.Ok))), "redémarrage par Docker, autres conteneurs");
        });
    }

    /// <summary>Docker is outside the Proxmox API: the core asks for the signature of the action itself, and a refusal does not use up another one.</summary>
    [Test]
    public async Task Action_WhenAnotherActionIsSigned_ShouldBeRefusedAndLeaveThatSignature()
    {
        await StartAsync();
        var dc = await ReadDatacenterAsync(DatacenterProtection.Production);
        var elsewhere = await ApiFactory.CreateDatacenterAsync(_Client);
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        await ProductionPasskeyTestSetup.SetForTesterAsync(_Factory.Services);
        try
        {
            async Task<string> ActAsync(string signedOn, PasskeyPlan plan, string acts)
            {
                await _Client.DeleteAsync($"/api/datacenters/{dc.Id}/arming");
                await ProductionPasskeyTestSetup.SignAsync(_Client, signedOn, plan);
                var codes = new List<int>();
                foreach (var act in acts.Split(' '))
                    codes.Add((int)(act switch
                    {
                        "terminal" => await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/terminal", new DockerSessionRequest { Kind = DockerTargetKind.Container, Name = "web-nginx-1" }),
                        "files" => await _Client.PutAsJsonAsync($"{Host(dc.Id, vm.VmId)}/stacks/web/files", new DockerStackFilesRequest { Compose = "services: {}\n" }),
                        "clean" => await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/clean", new { }),
                        "create" => await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/stacks", new NewStackRequest { Name = "sondes", Compose = "services: {}\n" }, ApiFactory.Json),
                        _ => await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/power",
                            new DockerActionRequest { Kind = DockerTargetKind.Container, Name = "web-nginx-1", Action = DockerAction.Restart })
                    }).StatusCode);
                return string.Join(' ', codes);
            }

            var pool = PasskeyPlan.ForAudit(AuditActions.CephPool);
            var terminal = PasskeyPlan.ForAudit(AuditActions.DockerTerminal);
            var seen = new[]
            {
                await ActAsync(dc.Id, pool, "terminal files restart clean create"),
                await ActAsync(dc.Id, terminal, "restart files terminal terminal"),
                await ActAsync(dc.Id, PasskeyPlan.ForTool(ToolIds.Docker), "terminal restart terminal"),
                await ActAsync(dc.Id, terminal with { Targets = [PasskeyPlan.GuestTarget(GuestType.Qemu, vm.VmId + 1)] }, "terminal"),
                await ActAsync(elsewhere.Id, terminal, "terminal"),
                await ActAsync(dc.Id, PasskeyPlan.ForTool(ToolIds.ComposeApply), "files"),
                await ActAsync(dc.Id, PasskeyPlan.ForTool(ToolIds.DockerClean), "clean"),
                await ActAsync(dc.Id, PasskeyPlan.ForTool(ToolIds.NewStack), "create")
            };

            Assert.That(seen, Is.EqualTo(new[] { "403 403 403 403 403", "403 403 200 403", "403 200 403", "403", "403", "200", "200", "200" }));
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, false);
        }
    }

    /// <summary>Played host whose answers a test changes: lines of docker ps, answer of a verb, link cut on a script.</summary>
    private sealed class ScriptedShell(IDockerShell inner) : IDockerShell
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _Scripts = new();

        public IReadOnlyList<string> Scripts => [.. _Scripts];
        public System.Collections.Concurrent.ConcurrentQueue<DockerVerb> Verbs { get; } = new();
        public Func<string, string> Rewrite { get; init; } = line => line;
        public Func<DockerVerb, (int Exit, string Line)?> Answers { get; set; } = _ => null;
        public Func<string, bool> IsCut { get; set; } = _ => false;

        public async Task<DockerShellResult> ExecuteAsync(DockerShellTarget target, DockerCommand command, string? input,
            Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
        {
            _Scripts.Enqueue(command.Script);
            Verbs.Enqueue(command.Verb);
            if (IsCut(command.Script))
                throw new Wilco.Connecteur.Ssh.NodeShellUnreachableException("Connection timed out");
            if (Answers(command.Verb) is not var (exit, line))
                return await inner.ExecuteAsync(target, command, input, lines => onLines([.. lines.Select(Rewrite)]), ct);
            await onLines([line]);
            return new DockerShellResult(exit, target.ExpectedHostKey ?? "");
        }

        public Task<IDockerTerminal> OpenTerminalAsync(DockerShellTarget target, DockerCommand command, int columns, int rows, CancellationToken ct)
        {
            _Scripts.Enqueue(command.Script);
            return inner.OpenTerminalAsync(target, command, columns, rows, ct);
        }
    }

    /// <summary>The end of docker exec does not end its shell: a second command does, and waits for the host when the link is cut.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Terminal_WhenThePageCloses_ShouldEndItsShellInTheContainer(bool isCut)
    {
        ScriptedShell? shell = null;
        await StartAsync(dockerShell: inner => shell = new ScriptedShell(inner));
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        shell!.IsCut = script => isCut && script.Contains("kill -HUP", StringComparison.Ordinal);

        var terminal = await DataAsync<DockerSessionDto>(await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/terminal", new DockerSessionRequest { Name = "web-nginx-1" }));
        using (var socket = await ConnectWebSocketAsync(terminal.SessionId))
        {
            await ReceiveAsync(socket, text => text.Contains("/ # ", StringComparison.Ordinal));
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }

        List<string> Ends() => [.. shell.Scripts.Where(s => s.StartsWith("docker exec 'web-nginx-1'", StringComparison.Ordinal))];
        Assert.That(() => Ends(), Has.Count.EqualTo(1).After(10_000, 50));
        var mark = System.Text.RegularExpressions.Regex.Match(shell.Scripts.First(s => s.StartsWith("exec docker exec -it", StringComparison.Ordinal)), "WILCO_TERMINAL=([0-9a-f]{32}) ").Groups[1].Value;
        Assert.That(Ends()[0], Does.EndWith(" sh " + mark).And.Contain("kill -HUP"));
        if (!isCut)
            return;
        // The next good answer of the host ends it, once.
        await Task.Delay(500);
        shell.IsCut = _ => false;
        for (var i = 0; i < 2; i++)
            await _Factory.Services.GetRequiredService<IDockerService>().ReadAsync(dc.Id, vm.VmId, true, CancellationToken.None);
        Assert.That(() => Ends(), Has.Count.EqualTo(2).After(10_000, 50));
        await Task.Delay(500);
        Assert.That(Ends(), Has.Count.EqualTo(2));
    }

    [Test]
    public async Task CreateStack_WhenTheAccountCannotWriteInTheStacksFolder_ShouldNameTheFolderAndTheAccount()
    {
        ScriptedShell? shell = null;
        await StartAsync(dockerShell: inner => shell = new ScriptedShell(inner));
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        shell!.Answers = verb => verb == DockerVerb.CreateStack ? (69, "") : null;

        var job = await DataAsync<JobDto>(await _Client.PostAsJsonAsync($"{Host(dc.Id, vm.VmId)}/stacks", new NewStackRequest { Name = "neuve", Compose = "services: {}\n" }, ApiFactory.Json));
        var done = await WaitJobAsync(job.Id);

        Assert.That(done.Steps[0].Message, Does.Contain("wilco").And.Contain("/opt/stacks").And.Contain("Connecter"));
    }

    [TestCase("Cannot connect to the Docker daemon at unix:///var/run/docker.sock. Is the docker daemon running?")]
    [TestCase("failed to connect to the docker API at unix:///var/run/docker.sock; check if the path is correct and if the daemon is running")]
    public async Task ReadAndTest_WhenDockerIsStopped_ShouldSayIt(string answer)
    {
        ScriptedShell? shell = null;
        await StartAsync(dockerShell: inner => shell = new ScriptedShell(inner));
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        shell!.Answers = verb => verb is DockerVerb.Read or DockerVerb.Check ? (verb == DockerVerb.Read ? 3 : 1, answer) : null;

        var read = await _Factory.Services.GetRequiredService<IDockerService>().ReadAsync(dc.Id, vm.VmId, true, CancellationToken.None);
        var tested = await _Factory.Services.GetRequiredService<IDockerService>().TestHostAsync(dc.Id, vm.VmId, null, CancellationToken.None);

        Assert.That(new[] { read.Error, tested.Error }, Is.All.StartWith("Docker est arrêté sur "));
    }

    [Test]
    public async Task SaveFiles_WhenTheOwnerOfTheFileCannotBeKept_ShouldSayThatNothingIsWritten()
    {
        ScriptedShell? shell = null;
        await StartAsync(dockerShell: inner => shell = new ScriptedShell(inner));
        var dc = await ReadDatacenterAsync();
        var vm = await WebVmAsync();
        await ConnectAsync(dc.Id, vm);
        shell!.Answers = verb => verb == DockerVerb.SaveFiles ? (64, "") : null;

        var saved = await _Client.PutAsJsonAsync($"{Host(dc.Id, vm.VmId)}/stacks/web/files", new DockerStackFilesRequest { Compose = "services: {}\n" });
        var body = await saved.Content.ReadFromJsonAsync<ApiResponse<DockerStackFilesDto>>(ApiFactory.Json);

        Assert.That(body!.Error?.Message, Does.Contain("rien n'est écrit").And.Contain("wilco"));
    }

    private async Task<JobDto> PostJobAsync(string dcId, int vmId, string route, DockerTargetKind kind, string name, DockerAction action, string? confirm = null) =>
        await DataAsync<JobDto>(await _Client.PostAsJsonAsync($"{Host(dcId, vmId)}/{route}",
            new DockerActionRequest { Kind = kind, Name = name, Action = action, Confirm = confirm }));

    private async Task<WebSocket> ConnectWebSocketAsync(string sessionId) =>
        await _Factory.Server.CreateWebSocketClient().ConnectAsync(new Uri(_Factory.Server.BaseAddress, $"api/docker/ws/{sessionId}"), CancellationToken.None);

    /// <summary>Text received until <paramref name="done" /> is true (10 s at most).</summary>
    private static async Task<string> ReceiveAsync(WebSocket socket, Func<string, bool> done)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var text = new StringBuilder();
        var buffer = new byte[16 * 1024];
        while (!done(text.ToString()))
        {
            var result = await socket.ReceiveAsync(buffer, timeout.Token);
            if (result.MessageType == WebSocketMessageType.Close)
                break;
            text.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
        }

        return text.ToString();
    }

    private Task<JobDto> WaitJobAsync(string id) => _Client.WaitJobAsync(id, 30);

    /// <summary>What each step said, shown when a job does not end as expected.</summary>
    private static string StepMessages(JobDto job) => string.Join(" ; ", job.Steps.Select(s => $"{s.State} {s.Message}"));

    private async Task<T> GetAsync<T>(string url) => await DataAsync<T>(await _Client.GetAsync(url));

    private static async Task<T> DataAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }
}
