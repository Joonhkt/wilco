using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     End of the Ceph maintenance: noout set by wilco (removed without asking), or already set before it (kept without an answer, "remove" on request:
///     the window asks the question); against the fake Proxmox.
/// </summary>
[TestFixture]
public sealed class CephPauseNooutIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        // noout and norebalance already set before any wilco maintenance.
        await _Factory.InitializeFakePveAsync(o => o with { CephFlags = ["noout", "norebalance"], CephRecovery = TimeSpan.Zero });
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public async Task SetUp() => await _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task SetPause_WhenResumingANooutWilcoDidNotSetWithoutAnswer_ShouldKeepItAsTheDefault()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var state = await GetAsync<CephPauseDto>($"/api/datacenters/{dc.Id}/ceph/pause");

        var kept = await PostAsync(dc.Id, new CephPauseRequest { Pause = false });
        var after = await WaitAsync(dc.Id, p => p.Flags.Any(f => f is { Name: "norebalance", Set: false }));

        Assert.Multiple(() =>
        {
            Assert.That(state.AskNoout, Is.True, "noout était là avant : la fenêtre pose la question");
            Assert.That(state.NooutQuestionSeconds, Is.EqualTo(60), "attente du choix = réglage ceph.pause.noout-question.attente (60 s)");
            Assert.That(kept.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.Flags.Where(f => f.Set).Select(f => f.Name), Is.EqualTo(new[] { "noout" }), "sans réponse : seul noout reste, norebalance est retiré (plus de 400)");
            Assert.That(after.AskNoout, Is.True, "noout n'est toujours pas celui de wilco");
        });
    }

    [Test]
    public async Task SetPause_WhenTheWaitRanOutWithoutAChoice_ShouldKeepNooutAndAuditTheDefault()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var kept = await PostAsync(dc.Id, new CephPauseRequest { Pause = false, RemoveNoout = false, NooutAnsweredByDefault = true });
        var after = await WaitAsync(dc.Id, p => p.Flags.Any(f => f is { Name: "norebalance", Set: false }));
        var audit = await _Client.GetStringAsync($"/api/audit?action={AuditActions.CephFlag}");

        Assert.Multiple(() =>
        {
            Assert.That(kept.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.Flags.Where(f => f.Set).Select(f => f.Name), Is.EqualTo(new[] { "noout" }));
            Assert.That(audit, Does.Contain("choix par défaut après l'attente"), "l'audit dit que le choix est automatique");
        });
    }

    [Test]
    public async Task SetPause_WhenResumingANooutWilcoDidNotSetAndTheAnswerIsRemove_ShouldRemoveItWithTheOthers()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var removed = await PostAsync(dc.Id, new CephPauseRequest { Pause = false, RemoveNoout = true });
        var after = await WaitAsync(dc.Id, p => !p.Paused);

        Assert.Multiple(() =>
        {
            Assert.That(removed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.Flags.Any(f => f.Set), Is.False, "retirer : noout et norebalance partent");
            Assert.That(after.AskNoout, Is.False);
        });
    }

    [Test]
    public async Task SetPause_WhenOnlyNooutRemainsAndTheAnswerIsKeep_ShouldRefuseBecauseThereIsNothingToRemove()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await PostAsync(dc.Id, new CephPauseRequest { Pause = false, RemoveNoout = false });
        await WaitAsync(dc.Id, p => p.Flags.Any(f => f is { Name: "norebalance", Set: false }));

        var again = await PostAsync(dc.Id, new CephPauseRequest { Pause = false, RemoveNoout = false });

        Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "noout gardé : plus rien à retirer");
    }

    private Task<HttpResponseMessage> PostAsync(string dcId, CephPauseRequest request) =>
        _Client.PostAsJsonAsync($"/api/datacenters/{dcId}/ceph/pause", request, ApiFactory.Json);

    private async Task<CephPauseDto> WaitAsync(string dcId, Func<CephPauseDto, bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            var state = await GetAsync<CephPauseDto>($"/api/datacenters/{dcId}/ceph/pause");
            if (done(state) || DateTime.UtcNow > deadline)
                return state;
            await Task.Delay(200);
        }
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);
}
