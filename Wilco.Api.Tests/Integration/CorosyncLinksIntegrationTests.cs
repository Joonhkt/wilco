using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Tests.Support;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Corosync links against the fake Proxmox, one test set per test (the cluster changes): change one node at a time, priority,
///     rollback of the script (.253) and of the application when a node leaves the cluster (.252), removal, refusals (link 0, cluster name, script
///     too old, mute address).
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class CorosyncLinksIntegrationTests
{
    /// <summary>
    ///     API clock: real time, accelerated by the test that waits for the whole quorum delay (at least 10 s, reread every 3 s) and
    ///     put back to real time at each test.
    /// </summary>
    private readonly ScalableTimeProvider _Clock = new();
    private readonly SharedApiHosts _Hosts;

    public CorosyncLinksIntegrationTests() => _Hosts = new SharedApiHosts(_Clock);

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    private const string Cluster = "pve-test";

    private async Task<(ApiFactory Factory, HttpClient Client, string Url)> SetUpAsync(Func<FakePveOptions, FakePveOptions>? options = null)
    {
        _Clock.Reset();
        var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeFakePveAsync(options);
        var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client);
        Assert.That((await client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var (name, _) in factory.FakePveState.NodeStates())
        {
            using var tested = await client.PostAsJsonAsync($"/api/node-ssh/test/{dc.Id}/{name}", new { }, ApiFactory.Json);
            var result = (await tested.Content.ReadFromJsonAsync<ApiResponse<NodeSshTestDto>>(ApiFactory.Json))?.Data;
            Assert.That(result?.Success, Is.True, $"{name} {result?.Message}");
        }
        (await client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.CorosyncCheckSeconds.Key}", new SettingUpdateRequest { Value = "10" }, ApiFactory.Json))
            .EnsureSuccessStatusCode();
        await client.ArmAsync(dc.Id);
        return (factory, client, $"/api/datacenters/{dc.Id}/corosync-links");
    }

    private static async Task<CorosyncLinksDto> GetAsync(HttpClient client, string url) =>
        (await client.GetFromJsonAsync<ApiResponse<CorosyncLinksDto>>(url, ApiFactory.Json))!.Data!;

    private static async Task<(HttpStatusCode Status, ApiResponse<JobDto>? Body)> PostAsync(HttpClient client, string url, object request)
    {
        using var response = await client.PostAsJsonAsync(url, request, ApiFactory.Json);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json));
    }

    private static Task<JobDto> WaitAsync(HttpClient client, string id) => client.PollJobAsync(id, 90);

    /// <summary>Job started, otherwise the failure states the API's reason.</summary>
    private static string Started((HttpStatusCode Status, ApiResponse<JobDto>? Body) post)
    {
        Assert.That(post.Body?.Data, Is.Not.Null, $"{post.Status} {post.Body?.Error?.Message}");
        return post.Body!.Data!.Id;
    }

    private static string Summary(JobDto job) => string.Join(" | ", job.Steps.Select(s => $"{s.Label}: {s.State} {s.Message}"));

    [Test]
    public async Task Edit_WhenTwoNodesAndPriorityChange_ShouldWriteOneNodeAtATimeAndKeepQuorum()
    {
        var (factory, client, url) = await SetUpAsync();
        using var __ = client;
        var before = await GetAsync(client, url);
        var link1 = before.Links.Single(l => l.Number == 1).Addresses;
        var nodes = link1.Keys.Order(StringComparer.Ordinal).ToList();

        var (status, body) = await PostAsync(client, $"{url}/edit", new CorosyncLinkEditRequest
        {
            Link = 1, Addresses = new() { [nodes[0]] = "172.27.1.21", [nodes[1]] = "172.27.1.22" }, Priority = 10, Confirm = Cluster
        });
        var job = await WaitAsync(client, Started((status, body)));
        var after = await GetAsync(client, url);

        Assert.Multiple(() =>
        {
            Assert.That(before.Blocked, Is.Null, before.Blocked);
            Assert.That(before.Links.Select(l => l.Reachable), Is.All.EqualTo(3), "liens joignables de tous les nœuds (corosync-cfgtool -s)");
            Assert.That(before.Links.Single(l => l.Number == 0).RemoveBlocked, Is.EqualTo(Messages.Corosync_Link0Never));
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(job.State, Is.EqualTo(JobState.Ok), Summary(job));
            Assert.That(job.Steps, Has.Count.EqualTo(5), "départ, 2 nœuds, priorité, quorum final");
            Assert.That(after.Links.Single(l => l.Number == 1).Addresses[nodes[0]], Is.EqualTo("172.27.1.21"));
            Assert.That(after.Links.Single(l => l.Number == 1).Addresses[nodes[1]], Is.EqualTo("172.27.1.22"));
            Assert.That(after.Links.Single(l => l.Number == 1).Addresses[nodes[2]], Is.EqualTo(link1[nodes[2]]), "nœud non demandé inchangé");
            Assert.That(after.Links.Single(l => l.Number == 1).Priority, Is.EqualTo(10));
            Assert.That(after.Links.Single(l => l.Number == 0).Addresses, Is.EqualTo(before.Links.Single(l => l.Number == 0).Addresses), "lien 0 intact");
            Assert.That(factory.FakePveState.CorosyncEdited, Does.Contain("knet_link_priority: 10"));
        });
    }

    [Test]
    public async Task Edit_WhenScriptRollsBackOnTheSecondNode_ShouldPutTheFirstBackAndStop()
    {
        var (factory, client, url) = await SetUpAsync();
        using var __ = client;
        var link1 = (await GetAsync(client, url)).Links.Single(l => l.Number == 1).Addresses;
        var nodes = link1.Keys.Order(StringComparer.Ordinal).ToList();

        var (status, body) = await PostAsync(client, $"{url}/edit", new CorosyncLinkEditRequest
        {
            Link = 1, Addresses = new() { [nodes[0]] = "172.27.1.21", [nodes[1]] = "172.27.1.253" }, Confirm = Cluster
        });
        var job = await WaitAsync(client, Started((status, body)));
        var after = (await GetAsync(client, url)).Links.Single(l => l.Number == 1).Addresses;

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok), Summary(job));
            Assert.That(job.IsFinished, Is.True, "fini sans attendre de décision");
            Assert.That(Summary(job), Does.Contain(nodes[0] + " → " + link1[nodes[0]]), "ce qui a été remis est dit");
            Assert.That(after, Is.EqualTo(link1), "tout est comme avant");
            Assert.That(job.Steps[^1].State, Is.Not.EqualTo(JobState.Ok), "quorum final jamais passé après un échec");
        });
    }

    [Test]
    public async Task Edit_WhenTheAnswerOfAWriteIsLost_ShouldPutThatNodeBackToo()
    {
        var (factory, client, url) = await SetUpAsync();
        using var __ = client;
        var link1 = (await GetAsync(client, url)).Links.Single(l => l.Number == 1).Addresses;
        var nodes = link1.Keys.Order(StringComparer.Ordinal).ToList();
        factory.FakePveState.LoseSshAnswer.Add((nodes[1], "corosync-link-edit"));

        var job = await WaitAsync(client, Started(await PostAsync(client, $"{url}/edit", new CorosyncLinkEditRequest
        {
            Link = 1, Addresses = new() { [nodes[0]] = "172.27.1.21", [nodes[1]] = "172.27.1.22" }, Confirm = Cluster
        })));
        var after = (await GetAsync(client, url)).Links.Single(l => l.Number == 1).Addresses;

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok), Summary(job));
            Assert.That(after, Is.EqualTo(link1), "le nœud écrit sans réponse revient aussi : " + Summary(job));
            Assert.That(Summary(job), Does.Contain(nodes[1] + " → " + link1[nodes[1]]));
        });
    }

    [Test]
    public async Task Edit_WhenInterruptedBetweenTwoNodes_ShouldPutTheChangedNodesBack()
    {
        var (factory, client, url) = await SetUpAsync();
        using var __ = client;
        var link1 = (await GetAsync(client, url)).Links.Single(l => l.Number == 1).Addresses;
        var nodes = link1.Keys.Order(StringComparer.Ordinal).ToList();
        // Write of the second node held on the node: "Stop" is sure to land after the first node (done) and before the third
        // (never started). No delay or clock: no slowed API, no read of the job state racing with it (its steps only exist
        // once the subtask is scheduled, after the launch response).
        var hold = new FakeCorosyncHold(nodes[1]);
        factory.FakePveState.CorosyncEditHold = hold;

        var id = Started(await PostAsync(client, $"{url}/edit", new CorosyncLinkEditRequest
        {
            Link = 1, Addresses = new() { [nodes[0]] = "172.27.1.21", [nodes[1]] = "172.27.1.22", [nodes[2]] = "172.27.1.23" }, Confirm = Cluster
        }));
        await hold.Arrived.WaitAsync(TimeSpan.FromSeconds(90));
        var held = (await client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{id}", ApiFactory.Json))!.Data!;
        using var cancel = await client.PostAsJsonAsync($"/api/jobs/{id}/cancel", new { }, ApiFactory.Json);
        hold.Release();
        var job = await WaitAsync(client, id);
        var after = (await GetAsync(client, url)).Links.Single(l => l.Number == 1).Addresses;

        Assert.Multiple(() =>
        {
            Assert.That(cancel.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(held.Steps.Select(s => s.State), Is.EqualTo(new[] { JobState.Ok, JobState.Ok, JobState.Running, JobState.Pending, JobState.Pending }),
                "interrompu pendant l'écriture du deuxième nœud");
            Assert.That(job.IsFinished, Is.True, Summary(job));
            Assert.That(job.Steps.Take(3).Select(s => s.State), Is.All.EqualTo(JobState.Ok), "le nœud en cours d'écriture va à son terme : " + Summary(job));
            Assert.That(job.Steps[3].StartedAt, Is.Null, "troisième nœud jamais lancé : " + Summary(job));
            Assert.That(after, Is.EqualTo(link1), "lien jamais laissé à moitié changé : " + Summary(job));
            Assert.That(job.Steps[^1].State, Is.EqualTo(JobState.Error), Summary(job));
            Assert.That(job.Steps[^1].Message, Does.Contain("interrompue").And.Contain(nodes[0] + " → " + link1[nodes[0]]).And.Contain(nodes[1] + " → " + link1[nodes[1]]),
                Summary(job));
        });
    }

    [Test]
    public async Task Edit_WhenANodeLeavesTheClusterAfterItsWrite_ShouldRollBackEveryNode()
    {
        var (factory, client, url) = await SetUpAsync();
        using var __ = client;
        var link1 = (await GetAsync(client, url)).Links.Single(l => l.Number == 1).Addresses;
        var nodes = link1.Keys.Order(StringComparer.Ordinal).ToList();
        // Quorum does not come back: the whole delay is waited before the rollback, played in half a second.
        _Clock.Speed = 20;

        var (status, body) = await PostAsync(client, $"{url}/edit", new CorosyncLinkEditRequest
        {
            Link = 1, Addresses = new() { [nodes[0]] = "172.27.1.21", [nodes[1]] = "172.27.1.252", [nodes[2]] = "172.27.1.23" }, Confirm = Cluster
        });
        var job = await WaitAsync(client, Started((status, body)));
        var after = await GetAsync(client, url);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok), Summary(job));
            Assert.That(job.IsFinished, Is.True, "fini sans attendre de décision");
            Assert.That(Summary(job), Does.Contain(nodes[1]).And.Contain("Changement annulé"));
            Assert.That(after.Links.Single(l => l.Number == 1).Addresses, Is.EqualTo(link1), "les deux nœuds écrits sont remis");
            Assert.That(after.Nodes.All(n => n.Online), Is.True, "le nœud est revenu");
            Assert.That(factory.FakePveState.CorosyncEdited, Does.Not.Contain("172.27.1.23"), "le troisième nœud n'a jamais été écrit");
        });
    }

    [Test]
    public async Task Remove_WhenLink1ThenLink0_ShouldRemoveOnlyTheFirstAndRefuseTheLast()
    {
        var (factory, client, url) = await SetUpAsync();
        using var __ = client;

        var wrongName = await PostAsync(client, $"{url}/remove", new CorosyncLinkRemoveRequest { Link = 1, Confirm = "autre" });
        var link0 = await PostAsync(client, $"{url}/remove", new CorosyncLinkRemoveRequest { Link = 0, Confirm = Cluster });
        var (status, body) = await PostAsync(client, $"{url}/remove", new CorosyncLinkRemoveRequest { Link = 1, Confirm = Cluster });
        var job = await WaitAsync(client, Started((status, body)));
        var after = await GetAsync(client, url);

        Assert.Multiple(() =>
        {
            Assert.That(wrongName.Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(link0.Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(link0.Body!.Error!.Message, Is.EqualTo(Messages.Corosync_Link0Never));
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(job.State, Is.EqualTo(JobState.Ok), Summary(job));
            Assert.That(after.Links.Select(l => l.Number), Is.EqualTo(new[] { 0 }));
            Assert.That(after.Links.Single().RemoveBlocked, Is.Not.Null, "plus qu'un lien : jamais retiré");
        });
    }

    [Test]
    public async Task Edit_WhenScriptTooOldOrAddressSilent_ShouldRefuseBeforeWriting()
    {
        var (factory, client, url) = await SetUpAsync(o => o with { SshScriptVersion = 64 });
        using var __ = client;
        var state = await GetAsync(client, url);
        var node = state.Links.Single(l => l.Number == 1).Addresses.Keys.Order(StringComparer.Ordinal).First();

        var old = await PostAsync(client, $"{url}/edit", new CorosyncLinkEditRequest { Link = 1, Addresses = new() { [node] = "172.27.1.21" }, Confirm = Cluster });

        Assert.Multiple(() =>
        {
            Assert.That(state.Blocked, Does.Contain("65"));
            Assert.That(state.ScriptOutdated, Is.Not.Empty);
            Assert.That(old.Status, Is.EqualTo(HttpStatusCode.Conflict), old.Body?.Error?.Message);
            Assert.That(factory.FakePveState.CorosyncEdited, Is.Null, "rien d'écrit");
        });
    }

    [Test]
    public async Task Edit_WhenNewAddressDoesNotAnswer_ShouldStopAtTheStartCheck()
    {
        var (factory, client, url) = await SetUpAsync();
        using var __ = client;
        var node = (await GetAsync(client, url)).Links.Single(l => l.Number == 1).Addresses.Keys.Order(StringComparer.Ordinal).First();

        var (status, body) = await PostAsync(client, $"{url}/edit", new CorosyncLinkEditRequest { Link = 1, Addresses = new() { [node] = "172.27.1.254" }, Confirm = Cluster });
        var job = await WaitAsync(client, Started((status, body)));

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok), Summary(job));
            Assert.That(job.IsFinished, Is.True, "fini sans attendre de décision");
            Assert.That(job.Steps[0].State, Is.EqualTo(JobState.Error), Summary(job));
            Assert.That(factory.FakePveState.CorosyncEdited, Is.Null, "rien d'écrit");
        });
    }
}
