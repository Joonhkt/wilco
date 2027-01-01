using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Ready-to-use template against the fake Proxmox: from an image (checksum passed to the node, disk enlarged, key, tag),
///     from a VM (marked copy, failure at cleanup without the nodes' SSH key), then "Undo", which only deletes the copy.
/// </summary>
[TestFixture]
public sealed class ReadyTemplatesIntegrationTests
{
    private const string Key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl wilco@test";

    private ApiFactory _Factory = null!;
    private WebApplicationFactoryClient _Api = null!;
    private DatacenterDto _Datacenter = null!;

    private sealed record WebApplicationFactoryClient(HttpClient Client, IAsyncDisposable Host);

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        var host = _Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IReadyImageIndex>(new TestIndex())));
        _Api = new WebApplicationFactoryClient(host.CreateClient(), host);
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Api.Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Api.Client.Dispose();
        await _Api.Host.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    private string Root => $"/api/datacenters/{_Datacenter.Id}/ready-templates";

    [Test]
    public async Task Start_WhenCloudImage_ShouldMakeATaggedTemplateWithTheKeyAndAGrownDisk()
    {
        var options = (await _Api.Client.GetFromJsonAsync<ApiResponse<ReadyTemplateOptionsDto>>($"{Root}/options", ApiFactory.Json))!.Data!;
        var node = options.Nodes.First(n => n.Online).Name;
        var storage = options.Storages.First(s => s.Node == node && s.Shared).Storage;
        var request = new ReadyTemplateRequest
        {
            Source = ReadyTemplateSource.CloudImage, Image = "debian-13", Node = node, Storage = storage, VmId = 9060, NoAgent = true, SshKey = Key
        };

        var review = await PostAsync<ReadyTemplateReviewDto>($"{Root}/review", request);
        var job = await RunAsync(await PostAsync<JobDto>(Root, request));
        var config = await ReadConfigAsync(node, 9060);

        Assert.Multiple(() =>
        {
            Assert.That(review is { Name: "tpl-debian-13", Blocked: false }, Is.True);
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(config.GetValueOrDefault("tags"), Does.Contain(ReadyTemplateRules.Tag));
            Assert.That(config.GetValueOrDefault("template"), Is.EqualTo("1"));
            Assert.That(config.GetValueOrDefault("ciuser"), Is.EqualTo("debian"));
            Assert.That(Uri.UnescapeDataString(config.GetValueOrDefault("sshkeys") ?? ""), Does.Contain("AAAAC3NzaC1lZDI1NTE5"));
            Assert.That(config.GetValueOrDefault("scsi0"), Does.Contain("size=20G"), "disque de l'image agrandi au réglage");
        });
    }

    /// <summary>A name with an invisible or control character is refused as early as the checks ("Next"), not only at launch.</summary>
    [Test]
    public async Task Review_WhenTheNameHoldsAHiddenOrControlCharacter_ShouldRefuseItLikeTheLaunch()
    {
        var options = (await _Api.Client.GetFromJsonAsync<ApiResponse<ReadyTemplateOptionsDto>>($"{Root}/options", ApiFactory.Json))!.Data!;
        var node = options.Nodes.First(n => n.Online).Name;
        var storage = options.Storages.First(s => s.Node == node && s.Shared).Storage;
        ReadyTemplateRequest Named(string name) => new()
        {
            Source = ReadyTemplateSource.CloudImage, Image = "debian-13", Node = node, Storage = storage, VmId = 9061, Name = name, NoAgent = true
        };

        using var hidden = await _Api.Client.PostAsJsonAsync($"{Root}/review", Named("tpl\u202ex"), ApiFactory.Json);
        using var control = await _Api.Client.PostAsJsonAsync($"{Root}/review", Named("tpl\u0000x"), ApiFactory.Json);

        Assert.That((hidden.StatusCode, control.StatusCode), Is.EqualTo((System.Net.HttpStatusCode.BadRequest, System.Net.HttpStatusCode.BadRequest)));
    }

    /// <summary>
    ///     The manual step can wait for days: another VM that took the number in the meantime is neither seen as "done" nor converted, which
    ///     cannot be undone.
    /// </summary>
    [Test]
    public async Task Start_WhenAnotherVmTookTheNumberDuringTheManualStep_ShouldNeverConvertIt()
    {
        (await _Api.Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" })).EnsureSuccessStatusCode();
        var options = (await _Api.Client.GetFromJsonAsync<ApiResponse<ReadyTemplateOptionsDto>>($"{Root}/options", ApiFactory.Json))!.Data!;
        // The list knows the system of a VM only once it was read in the background: the configuration says it at once.
        var source = options.Vms.Where(v => _Factory.FakePveState.Guest(v.Node, "qemu", v.VmId).Config.GetValueOrDefault("ostype")?.StartsWith("win", StringComparison.Ordinal) == true)
            .OrderByDescending(v => v.Running).First();
        using var pve = _Factory.CreateFakePveClient();
        if (!source.Running)
        {
            await UntilAsync(async () => (await pve.PostAsync($"api2/json/nodes/{source.Node}/qemu/{source.VmId}/status/start", null)).IsSuccessStatusCode);
            await Task.Delay(2000);
        }

        var storage = options.Storages.First(s => s.Node == source.Node).Storage;
        var started = await PostAsync<JobDto>(Root, new ReadyTemplateRequest
        {
            Source = ReadyTemplateSource.Vm, SourceVmId = source.VmId, Copy = false, Node = source.Node, Storage = storage, ConfirmName = source.Name
        });
        var waiting = await _Api.Client.WaitJobAsync(started.Id, 60, j => j.IsFinished || j.Steps.Any(s => s.Manual is not null && s.State == JobState.Waiting));
        var manual = waiting.Steps.FirstOrDefault(s => s.Manual is not null);
        Assert.That(manual, Is.Not.Null, string.Join(" | ", waiting.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));

        // Deleted in Proxmox, then another VM created stopped under the same number.
        var qemu = $"api2/json/nodes/{source.Node}/qemu";
        await pve.PostAsync($"{qemu}/{source.VmId}/status/stop", null);
        // The detection must not see the original stopped: the deletion follows at once.
        await UntilAsync(async () => (await pve.DeleteAsync($"{qemu}/{source.VmId}")).IsSuccessStatusCode);
        await UntilAsync(async () => (await pve.PostAsync(qemu, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["vmid"] = source.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture), ["name"] = "autre-machine", ["ostype"] = "l26", ["net0"] = "virtio,bridge=vmbr0"
        }))).IsSuccessStatusCode);
        await Task.Delay(3000);
        await _Api.Client.PostAsJsonAsync($"/api/jobs/{started.Id}/steps/{manual!.Index}/manual", new JobManualRequest { Resolution = JobManualResolution.Done }, ApiFactory.Json);
        var done = await RunAsync(started);
        var config = await ReadConfigAsync(source.Node, source.VmId);
        _Factory.FakePveState.RemoveVmForTest(source.VmId);

        Assert.Multiple(() =>
        {
            Assert.That(config["name"], Is.EqualTo("autre-machine"));
            Assert.That(config.GetValueOrDefault("template"), Is.Not.EqualTo("1"), "jamais convertie");
            Assert.That(done.Steps.Select(s => s.State), Has.Some.EqualTo(JobState.Error), string.Join(" | ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
        });
    }

    /// <summary>What the creation of a VM writes in the audit never carries the password nor the keys of its account.</summary>
    [Test]
    public async Task CreateVm_WhenTheValuesCarryAPasswordOrKeys_ShouldKeepThemOutOfTheAudit()
    {
        var options = (await _Api.Client.GetFromJsonAsync<ApiResponse<ReadyTemplateOptionsDto>>($"{Root}/options", ApiFactory.Json))!.Data!;
        using var scope = _Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<Wilco.Api.Services.IGuestOperationsService>().CreateVmAsync(_Datacenter.Id, options.Nodes.First(n => n.Online).Name,
            new Dictionary<string, string?> { ["vmid"] = "9067", ["name"] = "avec-secret", ["memory"] = "2048", ["cipassword"] = "S3cret-1", ["sshkeys"] = "ssh-ed25519%20AAAA" },
            Wilco.Api.Auth.AppUser.System, CancellationToken.None);
        var audit = await _Api.Client.GetStringAsync($"/api/audit?action={AuditActions.VmCreate}&datacenterId={_Datacenter.Id}&pageSize=200");
        _Factory.FakePveState.RemoveVmForTest(9067);

        Assert.Multiple(() =>
        {
            Assert.That(audit, Does.Contain("memory=2048"));
            Assert.That(audit, Does.Not.Contain("S3cret-1").And.Not.Contain("ssh-ed25519%20AAAA"));
        });
    }

    private static async Task UntilAsync(Func<Task<bool>> done)
    {
        for (var i = 0; i < 100; i++)
        {
            if (await done())
                return;
            await Task.Delay(50);
        }

        Assert.Fail("jamais accepté par le faux Proxmox");
    }

    [Test]
    public async Task Undo_WhenNotACopyOrWrongName_ShouldRefuseAndDeleteOnlyTheAssistantsCopy()
    {
        var options = (await _Api.Client.GetFromJsonAsync<ApiResponse<ReadyTemplateOptionsDto>>($"{Root}/options", ApiFactory.Json))!.Data!;
        var source = options.Vms.First(v => !v.Windows);
        var refusedOriginal = await _Api.Client.PostAsJsonAsync($"{Root}/undo", new ReadyTemplateUndoRequest { VmId = source.VmId, ConfirmName = source.Name }, ApiFactory.Json);
        var storage = options.Storages.First(s => s.Node == source.Node).Storage;
        var request = new ReadyTemplateRequest { Source = ReadyTemplateSource.Vm, SourceVmId = source.VmId, Copy = true, Node = source.Node, Storage = storage, VmId = 9070 };
        var failed = await RunAsync(await PostAsync<JobDto>(Root, request));
        var copy = await ReadConfigAsync(source.Node, 9070);
        var refusedName = await _Api.Client.PostAsJsonAsync($"{Root}/undo", new ReadyTemplateUndoRequest { VmId = 9070, ConfirmName = "autre" }, ApiFactory.Json);
        var name = copy["name"];
        var undo = await RunAsync(await PostAsync<JobDto>($"{Root}/undo", new ReadyTemplateUndoRequest { VmId = 9070, ConfirmName = name }));
        using var pve = _Factory.CreateFakePveClient();
        var gone = await pve.GetAsync($"api2/json/nodes/{source.Node}/qemu/9070/config");
        var original = await pve.GetAsync($"api2/json/nodes/{source.Node}/qemu/{source.VmId}/config");

        Assert.Multiple(() =>
        {
            Assert.That((int)refusedOriginal.StatusCode, Is.EqualTo(400), "la VM d'origine n'est pas une copie");
            Assert.That(failed.State, Is.Not.EqualTo(JobState.Ok), "nettoyage impossible sans clé SSH des nœuds");
            Assert.That(copy.GetValueOrDefault("template"), Is.Not.EqualTo("1"), "un échec arrête le job : jamais converti sans nettoyage");
            Assert.That(ReadyTemplateRules.CopyOf(copy.GetValueOrDefault("description")), Is.EqualTo(source.VmId));
            Assert.That(copy.GetValueOrDefault("net0"), Does.Contain("link_down=1"), "copie débranchée");
            Assert.That((int)refusedName.StatusCode, Is.EqualTo(400));
            Assert.That(undo.State, Is.EqualTo(JobState.Ok), string.Join(" | ", undo.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(gone.IsSuccessStatusCode, Is.False, "copie supprimée");
            Assert.That(original.IsSuccessStatusCode, Is.True, "VM d'origine intacte");
        });
    }

    [Test]
    public async Task Start_WhenWindowsIsoJobInterruptedDuringSetup_ShouldStopAtOnceAndDeleteTheAnswerIso()
    {
        var options = (await _Api.Client.GetFromJsonAsync<ApiResponse<ReadyTemplateOptionsDto>>($"{Root}/options", ApiFactory.Json))!.Data!;
        var node = options.Nodes.First(n => n.Online).Name;
        var storage = options.Storages.First(s => s.Node == node && s.Shared).Storage;
        var request = new ReadyTemplateRequest
        {
            Source = ReadyTemplateSource.WindowsIso, WindowsIso = "local:iso/fr-fr_windows_server_2022.iso", Node = node, Storage = storage, VmId = 9071,
            AdminPassword = "S3cret-Pass1", WindowsEdition = 2, ProductKey = "VDYBN-27WPP-V4HQT-9VMD4-VMK7H"
        };

        var started = await PostAsync<JobDto>(Root, request);
        // The install step is the one that has an estimated end (its rank changes if the virtio driver must be sent first); the wait
        // for its start is generous (loaded machine) and says where the job was if it does not start, instead of interrupting an already finished job.
        var install = started.Steps.Single(s => s.ExpectedSeconds is not null);
        var deadline = DateTime.UtcNow.AddSeconds(180);
        JobDto live;
        do
        {
            await Task.Delay(50);
            live = (await _Api.Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{started.Id}", ApiFactory.Json))!.Data!;
        } while (live.Steps[install.Index].State != JobState.Running && !live.IsFinished && DateTime.UtcNow < deadline);

        Assert.That(live.Steps[install.Index].State, Is.EqualTo(JobState.Running),
            "l'installation doit être en attente avant l'interruption : " + string.Join(" | ", live.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
        var answerUploaded = await IsosAsync(node);
        (await _Api.Client.PostAsync($"/api/jobs/{started.Id}/cancel", null)).EnsureSuccessStatusCode();
        var job = await RunAsync(started);
        var left = await IsosAsync(node);

        Assert.Multiple(() =>
        {
            Assert.That(install.ExpectedSeconds, Is.EqualTo(150 * 60), "fin estimée d'après le réglage de l'installation");
            Assert.That(answerUploaded, Does.Contain("local:iso/wilco-answer-9071.iso"), "ISO de réponse envoyée avant l'attente");
            Assert.That(job.IsFinished, Is.True, "« Interrompre » arrête l'attente de l'installation aussitôt");
            Assert.That(left, Does.Not.Contain("local:iso/wilco-answer-9071.iso"), "mot de passe administrateur jamais laissé sur le stockage");
            Assert.That(job.Steps[^1].State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
        });
    }

    /// <summary>Storage unreadable at the last step: the answer ISO (administrator password) is not said to be gone, the step fails.</summary>
    [Test]
    public async Task Start_WhenTheStorageCannotBeReadAtTheCleanup_ShouldSayTheAnswerIsoMayRemain()
    {
        var options = (await _Api.Client.GetFromJsonAsync<ApiResponse<ReadyTemplateOptionsDto>>($"{Root}/options", ApiFactory.Json))!.Data!;
        var node = options.Nodes.First(n => n.Online).Name;
        var storage = options.Storages.First(s => s.Node == node && s.Shared).Storage;
        var started = await PostAsync<JobDto>(Root, new ReadyTemplateRequest
        {
            Source = ReadyTemplateSource.WindowsIso, WindowsIso = "local:iso/fr-fr_windows_server_2022.iso", Node = node, Storage = storage, VmId = 9074,
            AdminPassword = "S3cret-Pass1", WindowsEdition = 2, ProductKey = "VDYBN-27WPP-V4HQT-9VMD4-VMK7H"
        });
        var install = started.Steps.Single(s => s.ExpectedSeconds is not null);
        await _Api.Client.WaitJobAsync(started.Id, 180, j => j.IsFinished || j.Steps[install.Index].State == JobState.Running);
        JobDto job;
        try
        {
            _Factory.FakePveState.UnreadablePath = "/storage/local/content";
            (await _Api.Client.PostAsync($"/api/jobs/{started.Id}/cancel", null)).EnsureSuccessStatusCode();
            job = await RunAsync(started);
        }
        finally
        {
            _Factory.FakePveState.UnreadablePath = null;
        }

        var left = await IsosAsync(node);

        Assert.Multiple(() =>
        {
            Assert.That(left, Does.Contain("local:iso/wilco-answer-9074.iso"), "toujours là");
            Assert.That(job.Steps[^1].State, Is.EqualTo(JobState.Error), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
        });
    }

    private async Task<List<string>> IsosAsync(string node)
    {
        using var pve = _Factory.CreateFakePveClient();
        using var document = JsonDocument.Parse(await pve.GetStringAsync($"api2/json/nodes/{node}/storage/local/content?content=iso"));
        return [.. document.RootElement.GetProperty("data").EnumerateArray().Select(e => e.GetProperty("volid").GetString()!)];
    }

    private Task<T> PostAsync<T>(string path, object request) => _Api.Client.PostDataAsync<T>(path, request);

    private Task<JobDto> RunAsync(JobDto started) => _Api.Client.PollJobAsync(started.Id, 180);

    private async Task<Dictionary<string, string>> ReadConfigAsync(string node, int vmId)
    {
        using var pve = _Factory.CreateFakePveClient();
        using var document = JsonDocument.Parse(await pve.GetStringAsync($"api2/json/nodes/{node}/qemu/{vmId}/config"));
        return document.RootElement.GetProperty("data").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString());
    }

    /// <summary>Versions and checksums without Internet: Debian 13, checksum accepted by the fake node.</summary>
    private sealed class TestIndex : IReadyImageIndex
    {
        public Task<IReadOnlyList<ReadyImageVersion>> VersionsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ReadyImageVersion>>(
                [new ReadyImageVersion(ReadyTemplateRules.ParseSources(ReadyTemplateRules.DefaultSources)[0], "13", "trixie")]);

        public Task<string> ChecksumsAsync(ReadyImageVersion version, CancellationToken ct) =>
            Task.FromResult($"{new string('a', 128)}  {version.FileName}\n");
    }

    [Test]
    public async Task Start_WhenTheStorageIsNotOnTheNode_ShouldRefuseAndStartNothing()
    {
        var options = (await _Api.Client.GetFromJsonAsync<ApiResponse<ReadyTemplateOptionsDto>>($"{Root}/options", ApiFactory.Json))!.Data!;
        var node = options.Nodes.First(n => n.Online).Name;
        var request = new ReadyTemplateRequest
        {
            Source = ReadyTemplateSource.CloudImage, Image = "debian-13", Node = node, Storage = "zfs-absent", VmId = 9066, NoAgent = true, SshKey = Key
        };

        var response = await _Api.Client.PostAsJsonAsync(Root, request, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        using var pve = _Factory.CreateFakePveClient();
        var created = await pve.GetAsync($"api2/json/nodes/{node}/qemu/9066/config");

        Assert.Multiple(() =>
        {
            Assert.That(body?.Success, Is.False, "stockage absent de la liste du nœud : refusé avant le job");
            Assert.That(body?.Error?.Message, Is.EqualTo("Stockage indisponible sur ce nœud."));
            Assert.That(created.IsSuccessStatusCode, Is.False, "aucune VM créée");
        });
    }
}
