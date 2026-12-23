using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.Demo;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Save and apply" and "compose changed" end to end on the played hosts: applied compose kept by the API,
///     badge when the host's file changes (by SSH, or saved without applying), Docker refusal without saving anything.
/// </summary>
[TestFixture]
public sealed class DockerComposeIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private static readonly Dictionary<string, string> _Simulated = new() { ["Wilco:SimulatedNodeShell"] = "true", ["Wilco:SimulatedDocker"] = "true" };

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Apply_ShouldKeepTheAppliedComposeAndShowWhenTheHostFileChanges()
    {
        _Factory = await _Hosts.GetAsync("DevOps", _Simulated);
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var (dc, vm) = await ConnectWebHostAsync();
        var host = $"/api/datacenters/{dc}/guests/{vm.VmId}/docker";
        var files = await GetAsync<DockerStackFilesDto>($"{host}/stacks/outils/files");
        var first = Outils(await GetAsync<DockerHostReadDto>($"{host}/read"));

        _Factory.Services.GetRequiredService<SimulatedDockerShell>().EditCompose(dc, vm.VmId, "outils", c => c.Replace("adminer", "adminer:4", StringComparison.Ordinal));
        var bySsh = Outils(await GetAsync<DockerHostReadDto>($"{host}/read"));
        var kept = await GetAsync<DockerAppliedDto>($"{host}/stacks/outils/applied");

        var refused = await _Client.PostAsJsonAsync($"{host}/stacks/outils/apply", new DockerStackFilesRequest { Compose = "servics:\n  x:\n    image: y\n", Env = files.Env });
        var refusedBody = await refused.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var afterRefusal = await GetAsync<DockerAppliedDto>($"{host}/stacks/outils/applied");

        var compose = files.Compose + "  cache:\n    image: memcached:1.6\n";
        var job = await DataAsync<JobDto>(await _Client.PostAsJsonAsync($"{host}/stacks/outils/apply", new DockerStackFilesRequest { Compose = compose, Env = files.Env }));
        var done = await WaitJobAsync(job.Id);
        var applied = await GetAsync<DockerAppliedDto>($"{host}/stacks/outils/applied");
        var afterApply = await GetAsync<DockerHostReadDto>($"{host}/read");

        await DataAsync<DockerStackFilesDto>(await _Client.PutAsJsonAsync($"{host}/stacks/outils/files",
            new DockerStackFilesRequest { Compose = compose + "  other:\n    image: busybox\n", Env = files.Env }));
        var savedOnly = Outils(await GetAsync<DockerHostReadDto>($"{host}/read"));

        Assert.Multiple(() =>
        {
            Assert.That(first.ComposeChanged, Is.False, "première lecture du fichier : il sert de référence");
            Assert.That(bySsh.ComposeChanged, Is.True, "modifié par SSH");
            Assert.That((kept.Compose, kept.AppliedBy), Is.EqualTo((files.Compose, "")), "lu la première fois, pas appliqué par l'API");
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(refusedBody!.Error?.Message, Is.EqualTo(Messages.Docker_ComposeRefused));
            Assert.That(afterRefusal.Compose, Is.EqualTo(files.Compose), "refusé : rien n'est gardé");
            Assert.That((done.State, done.Tool, done.Steps.Count), Is.EqualTo((JobState.Ok, ToolIds.ComposeApply, 2)));
            Assert.That(done.Steps.All(s => s.Label.Contains("outils", StringComparison.Ordinal)), Is.True, "tirer les images, puis relancer les services");
            Assert.That(applied.Compose, Is.EqualTo(compose));
            Assert.That(applied.AppliedBy, Is.Not.Empty);
            Assert.That(Outils(afterApply).ComposeChanged, Is.False, "appliqué : plus de pastille");
            Assert.That(afterApply.Containers.Select(c => c.Name), Does.Contain("outils-cache-1"), "service ajouté lancé");
            Assert.That(savedOnly.ComposeChanged, Is.True, "enregistré sans être appliqué");
        });
    }

    /// <summary>Copy to another host: the stack recreated and started on the destination, port reviewed, the origin intact; taken name and same host refused.</summary>
    [Test]
    public async Task Copy_ShouldRecreateTheStackOnTheDestinationAndLeaveTheSourceUntouched()
    {
        _Factory = await _Hosts.GetAsync("DevOps", _Simulated);
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var (dc, vm) = await ConnectWebHostAsync();
        var other = (await GetAsync<DockerOverviewDto>("/api/docker")).Candidates.First(c => c.VmId != vm.VmId && c.Address.Length > 0);
        await DataAsync<DockerHostDto>(await _Client.PutAsJsonAsync($"/api/datacenters/{dc}/guests/{other.VmId}/docker",
            new DockerHostRequest { Address = other.Address, User = "wilco", StacksDir = "/opt/stacks" }));
        var source = $"/api/datacenters/{dc}/guests/{vm.VmId}/docker";
        var destination = $"/api/datacenters/{dc}/guests/{other.VmId}/docker";
        var files = await GetAsync<DockerStackFilesDto>($"{source}/stacks/outils/files");
        var before = await GetAsync<DockerHostReadDto>($"{source}/read");
        var compose = global::Entities.Services.DockerCopyRules.WithPorts(files.Compose,
            global::Entities.Services.DockerCopyRules.Ports(files.Compose).ToDictionary(p => p.Line, p => p.HostPort + 1));
        DockerStackCopyRequest Request(string name) => new()
        {
            FromDatacenterId = dc, FromVmId = vm.VmId, Stack = "outils", Name = name, Compose = compose, Env = files.Env, Start = true
        };

        var job = await DataAsync<JobDto>(await _Client.PostAsJsonAsync($"{destination}/stacks/copy", Request("outils")));
        var done = await WaitJobAsync(job.Id);
        var copied = await GetAsync<DockerHostReadDto>($"{destination}/read");
        var after = await GetAsync<DockerHostReadDto>($"{source}/read");
        var taken = await _Client.PostAsJsonAsync($"{destination}/stacks/copy", Request("outils"));
        var same = await _Client.PostAsJsonAsync($"{source}/stacks/copy", Request("outils-2"));
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.DockerStackCreate}");

        Assert.Multiple(() =>
        {
            Assert.That((done.State, done.Tool, done.Steps.Count), Is.EqualTo((JobState.Ok, ToolIds.StackCopy, 3)), "fichiers, images, démarrage");
            Assert.That(Outils(copied).Running, Is.EqualTo(Outils(copied).Total).And.GreaterThan(0), "démarrée");
            Assert.That(copied.Containers.Where(c => c.Stack == "outils").SelectMany(c => c.Ports).Select(p => p.HostPort).OfType<int>(),
                Is.EquivalentTo(before.Containers.Where(c => c.Stack == "outils").SelectMany(c => c.Ports).Select(p => p.HostPort).OfType<int>().Select(p => p + 1)),
                "port revu");
            Assert.That(Outils(copied).ComposeChanged, Is.False, "compose appliqué gardé");
            Assert.That(after.Containers.Where(c => c.Stack == "outils").Select(c => (c.Name, c.State)),
                Is.EquivalentTo(before.Containers.Where(c => c.Stack == "outils").Select(c => (c.Name, c.State))), "l'origine n'est pas touchée");
            Assert.That(taken.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "nom déjà pris sur la destination");
            Assert.That(same.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "même hôte");
            Assert.That(audit.Items.Count(e => e.Success == true), Is.EqualTo(1));
        });
    }

    /// <summary>"Update" notes the images (one generation), "Roll back to the previous version" puts them back then no longer keeps them; nothing to restore: refused.</summary>
    [Test]
    public async Task Revert_ShouldUseTheImagesNotedByTheLastUpdateAndKeepNothingAfterwards()
    {
        _Factory = await _Hosts.GetAsync("DevOps", _Simulated);
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var (dc, vm) = await ConnectWebHostAsync();
        var host = $"/api/datacenters/{dc}/guests/{vm.VmId}/docker";
        var empty = await GetAsync<DockerPreviousDto>($"{host}/stacks/outils/previous");
        var nothing = await _Client.PostAsync($"{host}/stacks/outils/revert", JsonContent.Create(new { }));

        var update = await DataAsync<JobDto>(await _Client.PostAsJsonAsync($"{host}/change",
            new DockerActionRequest { Kind = DockerTargetKind.Stack, Name = "outils", Action = DockerAction.Update }));
        var updated = await WaitJobAsync(update.Id);
        var kept = await GetAsync<DockerPreviousDto>($"{host}/stacks/outils/previous");

        var job = await DataAsync<JobDto>(await _Client.PostAsync($"{host}/stacks/outils/revert", JsonContent.Create(new { })));
        var done = await WaitJobAsync(job.Id);
        var after = await GetAsync<DockerPreviousDto>($"{host}/stacks/outils/previous");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.DockerRevert}");

        Assert.Multiple(() =>
        {
            Assert.That(empty.Services, Is.Empty);
            Assert.That(nothing.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "rien de gardé : refusé");
            Assert.That((updated.State, updated.Steps.Count), Is.EqualTo((JobState.Ok, 3)), "lire les images, mettre à jour, garder celles d'avant");
            Assert.That(kept.Services, Is.Not.Empty);
            Assert.That(kept.SavedBy, Is.Not.Empty);
            Assert.That((done.State, done.Tool), Is.EqualTo((JobState.Ok, ToolIds.DockerRevert)));
            Assert.That(after.Services, Is.Empty, "un seul retour en arrière");
            Assert.That(audit.Items.Count(e => e.Success == true), Is.EqualTo(1));
        });
    }

    private static DockerStackDto Outils(DockerHostReadDto read) => read.Stacks.Single(s => s.Name == "outils");

    /// <summary>Datacenter read (services), then the VM whose played host carries the web and tools stacks, connected.</summary>
    private async Task<(string Dc, DockerCandidateDto Vm)> ConnectWebHostAsync()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await _Client.PostAsync("/api/node-ssh/key", null);
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/{node}", null);
        await _Factory.Services.GetRequiredService<INetworkService>().RefreshAllAsync(CancellationToken.None);
        await _Factory.Services.GetRequiredService<IGuestServicesService>().RefreshAllAsync(onlyNew: false, CancellationToken.None);
        var vm = (await GetAsync<DockerOverviewDto>("/api/docker")).Candidates.First(c => SimulatedDockerShell.SeedsWebStacks(c.Address));
        await DataAsync<DockerHostDto>(await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/guests/{vm.VmId}/docker",
            new DockerHostRequest { Address = vm.Address, User = "wilco", StacksDir = "/opt/stacks" }));
        return (dc.Id, vm);
    }

    private Task<JobDto> WaitJobAsync(string id) => _Client.WaitJobAsync(id, 30);

    private async Task<T> GetAsync<T>(string url) => await DataAsync<T>(await _Client.GetAsync(url));

    private static async Task<T> DataAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }
}
