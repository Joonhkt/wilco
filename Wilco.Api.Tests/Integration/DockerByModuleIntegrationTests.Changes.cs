using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats.Modules;

namespace Wilco.Api.Tests.Integration;

/// <summary>What changes something on a Docker host given to its module: ordered from it once, then followed there to its end.</summary>
public sealed partial class DockerByModuleIntegrationTests
{
    private const string _Task = "docker-1-0";
    private const string _PasskeyId = "passkey-of-the-tester";
    private static readonly AppUser _Person = new(DevAuthenticationHandler.PrincipalId("tester@example.com"), "tester@example.com", [], null, null);
    private const string _Compose = "services: {}\n";
    private const string _Env = "KEY=secret-of-the-stack\n";

    // --- Works ---

    [Test]
    public async Task Update_WhenTheHostIsGivenToItsModule_ShouldFollowItsWorkUntilItsEnd()
    {
        await GiveAsync();
        Works("stack.update");
        Uses('a');
        _Far.Values["task.state"] = """{"running":true,"lines":["pulling"]}""";
        _Far.Then["task.state"] = """{"running":false,"result":"succeeded","lines":["pulling","pulled web"]}""";

        var job = await DoneAsync(ActAsync(DockerAction.Update));

        Assert.That(job.State, Is.EqualTo(JobState.Ok));
        Assert.That(_Far.Sent("stack.update").Single().Arguments["stack"].GetString(), Is.EqualTo("web"));
        Assert.That(_Far.Sent("task.state").Select(o => o.Arguments["task"].GetString()), Is.EqualTo(new[] { _Task, _Task }));
        var output = await DataAsync<JobStepOutputDto>(_Client.GetAsync($"/api/jobs/{job.Id}/steps/1/output"));
        Assert.That(output.Lines, Is.EqualTo(new[] { "pulling", "pulled web" }), "each line once");
        Assert.That((await DataAsync<DockerPreviousDto>(_Client.GetAsync($"{_Host}/stacks/web/previous"))).Services, Is.Empty, "the same images: nothing to go back to");
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    // Never told as done, and never sent again.
    [TestCase("""{"running":false,"result":"failed","code":"no-docker","message":"why","lines":[]}""", null)]
    [TestCase("""{"running":false,"result":"stopped","message":"why","lines":[]}""", null)]
    [TestCase("""{"running":false,"result":"perhaps-done","message":"why","lines":[]}""", nameof(Messages.Error_Module_OutcomeUnknown))]
    [TestCase("""{"running":false,"lines":[]}""", nameof(Messages.Error_Module_OutcomeUnknown))]
    [TestCase(null, nameof(Messages.Error_Module_OutcomeUnknown))]
    public async Task Update_WhenItsEndIsNotGood_ShouldSayItAndBeSentOnce(string? state, string? sentence)
    {
        await GiveAsync();
        Uses('a');
        if (state is null)
        {
            _Far.Failing["stack.update"] = "outcome-unknown";
        }
        else
        {
            Works("stack.update");
            _Far.Values["task.state"] = state;
        }

        var job = await DoneAsync(ActAsync(DockerAction.Update));

        Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
        Assert.That(job.Steps[1].State, Is.EqualTo(JobState.Error));
        Assert.That(job.Steps[1].Message, Does.Contain(sentence is null ? "why" : Messages.ResourceManager.GetString(sentence, System.Globalization.CultureInfo.CurrentUICulture)!));
        Assert.That(_Far.Sent("stack.update"), Has.Count.EqualTo(1));
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    // The request of the page ends long before its job: what the job still asks is asked by the same person.
    [TestCase("container.stop")]
    [TestCase("stack.images")]
    public async Task Job_WhenItsRequestEndsMeanwhile_ShouldNameThePersonToTheModuleUntilItsEnd(string during)
    {
        await GiveAsync();
        SeveralContainers();
        Works("stack.update");
        Uses('a');
        _Far.Values["container.stop"] = "[]";
        using var answered = new ManualResetEventSlim();
        _Far.After[during] = () =>
        {
            answered.Wait(TimeSpan.FromSeconds(20));
            // The server gives its context back a moment after its answer.
            Thread.Sleep(300);
            if (during == "container.stop")
                _Far.Values["host.read"] = """{"containers":[],"stacks":[]}""";
        };
        var before = _Far.All.Count;

        var started = await DataAsync<JobDto>(during == "stack.images" ? ActAsync(DockerAction.Update) : _Client.PostAsJsonAsync($"{_Host}/bulk-power",
            new DockerActionRequest { Kind = DockerTargetKind.Container, Names = ["web-app-1", "web-db-1"], Action = DockerAction.Stop }));
        answered.Set();
        var job = await _Client.WaitJobAsync(started.Id, 30);

        Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" / ", job.Steps.Select(s => s.Message)));
        var asked = _Far.All.Skip(before).SkipWhile(o => o.Function != during).ToList();
        Assert.That(asked.Select(o => o.Function), Is.SupersetOf(during == "stack.images" ? new[] { "stack.update", "task.state", "stack.images" } : ["container.stop", "host.read"]));
        Assert.That(asked, Has.Count.GreaterThan(3));
        Assert.That(asked.Select(o => (o.Function, o.By.Id)), Is.All.Matches<(string, string)>(o => o.Item2 == _Person.Id));
    }

    // Nothing more will be said of this work: the job does not wait for its limit.
    [TestCase(false)]
    [TestCase(true)]
    public async Task Update_WhenItsModuleForgotItOrLeft_ShouldStopThereAndNeverBeSentAgain(bool left)
    {
        await GiveAsync();
        Works("stack.update");
        if (left)
            _Far.After["stack.update"] = () => Task.Run(() => Links.RemoveAsync(_Module));
        else
            _Far.Failing["task.state"] = "unknown-work";

        var job = await DoneAsync(ActAsync(DockerAction.Update));

        Assert.That(job.Steps[1].State, Is.EqualTo(JobState.Error));
        Assert.That(job.Steps[1].Message, Does.Contain(Messages.Error_Module_OutcomeUnknown));
        Assert.That(_Far.Sent("stack.update"), Has.Count.EqualTo(1));
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    // The work goes on there.
    [Test]
    public async Task Update_WhenItsModuleIsAwayForAMoment_ShouldBeFollowedToItsEnd()
    {
        await GiveAsync();
        Works("stack.update");
        _Far.Failing["task.state"] = "busy";
        _Far.After["task.state"] = () => _Far.Failing.Clear();

        Assert.That((await DoneAsync(ActAsync(DockerAction.Update))).Steps[1].State, Is.EqualTo(JobState.Ok));
        Assert.That(_Far.Sent("stack.update"), Has.Count.EqualTo(1));
    }

    [TestCase(DockerTargetKind.Stack, DockerAction.Stop, "stack.stop")]
    [TestCase(DockerTargetKind.Stack, DockerAction.Remove, "stack.remove")]
    [TestCase(DockerTargetKind.Container, DockerAction.Restart, "container.restart")]
    [TestCase(DockerTargetKind.Container, DockerAction.Kill, "container.kill")]
    public async Task Change_WhenTheHostIsGivenToItsModule_ShouldBeItsFunction(DockerTargetKind kind, DockerAction action, string function)
    {
        await GiveAsync();
        var (name, target) = kind == DockerTargetKind.Stack ? ("web", "stack") : ("web-app-1", "container");
        _Far.Values[function] = """["one line"]""";
        _Far.After[function] = () => _Far.Values["host.read"] = """{"containers":[],"stacks":[]}""";

        var job = await DoneAsync(ActAsync(action, kind, name));

        Assert.That(job.State, Is.EqualTo(JobState.Ok), job.Steps[0].Message);
        Assert.That(_Far.Sent(function).Single().Arguments[target].GetString(), Is.EqualTo(name));
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    [Test]
    public async Task Remove_WhenTheStackIsEmpty_ShouldEraseItsFolder()
    {
        await GiveAsync();
        _Far.Values["host.read"] = JsonNode.Parse(_Read) is { } read && Empty(read) ? read.ToJsonString() : "";
        _Far.Values["stack.erase"] = "[]";

        var job = await DoneAsync(_Client.PostAsJsonAsync($"{_Host}/change",
            new DockerActionRequest { Kind = DockerTargetKind.Stack, Name = "web", Action = DockerAction.Remove, Confirm = "web", WithFolder = true }));

        Assert.That(job.State, Is.EqualTo(JobState.Ok), job.Steps[0].Message);
        Assert.That((_Far.Sent("stack.erase").Count, _Far.Sent("stack.remove").Count, _Direct.Scripts.Count), Is.EqualTo((1, 0, 0)));

        static bool Empty(JsonNode read)
        {
            read["containers"] = new JsonArray();
            (read["stacks"]![0]!["running"], read["stacks"]![0]!["total"], read["stacks"]![0]!["state"]) = (0, 0, "empty");
            return true;
        }
    }

    [Test]
    public async Task CleanAndRevert_WhenTheHostIsGivenToItsModule_ShouldBeItsWorks()
    {
        await GiveAsync();
        Works("host.clean", "stack.update", "stack.revert");
        Uses('a');
        _Far.After["stack.update"] = () => Uses('b');
        _Far.Values["task.state"] = """{"running":false,"result":"succeeded","lines":["Total reclaimed space: 5MB"]}""";

        var clean = await DoneAsync(_Client.PostAsync($"{_Host}/clean", null));
        var update = await DoneAsync(ActAsync(DockerAction.Update));
        var previous = await DataAsync<DockerPreviousDto>(_Client.GetAsync($"{_Host}/stacks/web/previous"));
        var revert = await DoneAsync(_Client.PostAsync($"{_Host}/stacks/web/revert", null));

        Assert.That((clean.State, update.State, revert.State), Is.EqualTo((JobState.Ok, JobState.Ok, JobState.Ok)));
        Assert.That(clean.Steps[0].Message, Does.Contain("5"));
        Assert.That(previous.Services.Select(s => s.Service), Is.EqualTo(new[] { "app" }));
        Assert.That(_Far.Sent("host.clean").Single().Arguments, Is.Empty);
        Assert.That(_Far.Sent("stack.revert").Single().Arguments["images"].GetString(), Is.EqualTo($"app|web:1|sha256:{new string('a', 64)}|"));
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    // --- Files ---

    [Test]
    public async Task Files_WhenTheHostIsGivenToItsModule_ShouldBeOpenedSavedAndAppliedByIt()
    {
        await GiveAsync();
        Works("stack.pull", "stack.update", "stack.create");
        _Far.Values["task.state"] = """{"running":false,"result":"succeeded","lines":["KEY=secret-of-the-stack"]}""";
        _Far.Values["stack.edit"] = """{"compose":"services: {}\n","env":"A=1\n","applied":"services: { old: {} }\n"}""";
        _Far.Values["stack.save"] = """["saved"]""";
        var files = new DockerStackFilesRequest { Compose = _Compose, Env = _Env };

        var read = await DataAsync<DockerStackFilesDto>(_Client.GetAsync($"{_Host}/stacks/web/files"));
        var applied = await DataAsync<DockerAppliedDto>(_Client.GetAsync($"{_Host}/stacks/web/applied"));
        var saved = await DataAsync<DockerStackFilesDto>(_Client.PutAsJsonAsync($"{_Host}/stacks/web/files", files));
        var apply = await DoneAsync(_Client.PostAsJsonAsync($"{_Host}/stacks/web/apply", files));
        var create = await DoneAsync(_Client.PostAsJsonAsync($"{_Host}/stacks", new NewStackRequest { Name = "blog", Compose = _Compose, Env = _Env }));

        Assert.That((read.Compose, read.Env), Is.EqualTo((_Compose, "A=1\n")));
        Assert.That(applied.Compose, Is.EqualTo("services: { old: {} }\n"), "what the module applied last");
        Assert.That(saved.Env, Is.EqualTo(_Env));
        Assert.That((apply.State, create.State), Is.EqualTo((JobState.Ok, JobState.Ok)));
        Assert.That(_Far.Changes.Where(f => f.StartsWith("stack.", StringComparison.Ordinal)),
            Is.EqualTo(new[] { "stack.edit", "stack.save", "stack.save", "stack.pull", "stack.update", "stack.create" }));
        Assert.That(_Far.Sent("stack.save")[0].Arguments["env"].GetString(), Is.EqualTo(_Env));
        Assert.That(_Far.Sent("stack.create").Single().Arguments["start"].GetBoolean(), Is.True);
        var output = await DataAsync<JobStepOutputDto>(_Client.GetAsync($"/api/jobs/{create.Id}/steps/0/output"));
        Assert.That(string.Concat(output.Lines), Does.Not.Contain("secret-of-the-stack").And.Not.Empty);
        Assert.That(await _Client.GetStringAsync("/api/audit"), Does.Not.Contain("secret-of-the-stack"));
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    [Test]
    public async Task Save_WhenTheModuleRefuses_ShouldBeAuditedAsAFailure()
    {
        await GiveAsync();
        _Far.Failing["stack.save"] = "no-docker";

        var refused = await RefusedAsync(_Client.PutAsJsonAsync($"{_Host}/stacks/web/files", new DockerStackFilesRequest { Compose = _Compose, Env = _Env }));

        Assert.That(refused.Context, Is.EqualTo("the product said no"));
        Assert.That((await DataAsync<AuditPage>(_Client.GetAsync($"/api/audit?action={AuditActions.DockerFiles}"))).Items.Select(e => e.Success), Is.EqualTo(new[] { false }));
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    [Test]
    public async Task Copy_WhenTheDestinationIsGivenToItsModule_ShouldBeOneOrder()
    {
        var other = (await DataAsync<DockerOverviewDto>(_Client.GetAsync("/api/docker"))).Candidates.First(c => c.Address.Length > 0);
        var (datacenter, vm) = (_Record.Split('/')[0], int.Parse(_Record.Split('/')[1], System.Globalization.CultureInfo.InvariantCulture));
        var destination = $"/api/datacenters/{datacenter}/guests/{other.VmId}/docker";
        await DataAsync<DockerHostDto>(_Client.PutAsJsonAsync(destination, _Connection with { Address = other.Address }));
        await Places.GiveAsync("docker", $"{datacenter}/{other.VmId}", _Place, CancellationToken.None);
        _Direct.Scripts.Clear();
        _Far.Values["host.read"] = """{"containers":[],"stacks":[]}""";
        _Far.Values["stack.create"] = "{}";

        var job = await DoneAsync(_Client.PostAsJsonAsync($"{destination}/stacks/copy", new DockerStackCopyRequest
        {
            FromDatacenterId = datacenter, FromVmId = vm, Stack = "web", Name = "web-2", Compose = _Compose, Env = _Env, Start = false
        }));

        Assert.That((job.State, job.Steps.Count), Is.EqualTo((JobState.Ok, 1)));
        var order = _Far.Sent("stack.create").Single();
        Assert.That((order.Arguments["stack"].GetString(), order.Arguments["start"].GetBoolean()), Is.EqualTo(("web-2", false)));
        Assert.That(_Direct.Scripts, Has.Count.EqualTo(1), "the read of the origin, which has no module");
    }

    // The values that the module hides are never written elsewhere in place of the true ones.
    [Test]
    public async Task Files_WhenTheHostIsConnectedForReading_ShouldBeShownWithoutTheirSecretsAndNeverCopied()
    {
        await DataAsync<DockerHostDto>(_Client.PutAsJsonAsync(_Host, _Connection with { Access = DockerAccessLevel.Read }));
        await GiveAsync();
        Shown();

        var read = await DataAsync<DockerStackFilesDto>(_Client.GetAsync($"{_Host}/stacks/web/files"));

        Assert.That(read.Compose, Does.Contain("A: '***'"));
        Assert.That(read.Env, Is.EqualTo("# a value of several lines\nHIDDEN=***\n"));
        Assert.That((await DataAsync<DockerAppliedDto>(_Client.GetAsync($"{_Host}/stacks/web/applied"))).Compose, Is.Empty, "hidden, it is not what was applied");
        Assert.That(_Far.Sent("stack.edit"), Is.Empty);

        var other = (await DataAsync<DockerOverviewDto>(_Client.GetAsync("/api/docker"))).Candidates.First(c => c.Address.Length > 0);
        var (datacenter, vm) = (_Record.Split('/')[0], int.Parse(_Record.Split('/')[1], System.Globalization.CultureInfo.InvariantCulture));
        var destination = $"/api/datacenters/{datacenter}/guests/{other.VmId}/docker";
        await DataAsync<DockerHostDto>(_Client.PutAsJsonAsync(destination, _Connection with { Address = other.Address }));
        _Direct.Scripts.Clear();
        var refused = await RefusedAsync(_Client.PostAsJsonAsync($"{destination}/stacks/copy", new DockerStackCopyRequest
        {
            FromDatacenterId = datacenter, FromVmId = vm, Stack = "web", Name = "web-2", Compose = _Compose, Env = read.Env
        }));
        Assert.That(refused.Message, Does.Contain(".env"));
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    [Test]
    public async Task WriteHostFile_WhenTheHostIsGivenToItsModule_ShouldBeItsOrder()
    {
        await GiveAsync();
        _Far.Values["host.write-file"] = "[]";

        await _Factory.Services.GetRequiredService<IDockerService>().WriteHostFileAsync(_Record.Split('/')[0],
            int.Parse(_Record.Split('/')[1], System.Globalization.CultureInfo.InvariantCulture), "/opt/gatus/wilco.yaml", "a: 1\n", _Person, CancellationToken.None);

        var order = _Far.Sent("host.write-file").Single();
        Assert.That((order.Arguments["path"].GetString(), order.Arguments["content"].GetString()), Is.EqualTo(("/opt/gatus/wilco.yaml", "a: 1\n")));
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    // --- Signatures ---

    [Test]
    public async Task Change_WhenAPasskeyIsAsked_ShouldShowItsStepsThenLeaveOnceInAJob()
    {
        await SignedAsync();
        Uses('a');
        _Far.Values["stack.update"] = "{}";

        var toSign = await ToSignAsync(ActAsync(DockerAction.Update));
        Assert.That(toSign.Steps, Is.EqualTo(new[] { "stack.update" }));
        Assert.That(_Far.Sent("stack.update"), Is.Empty);
        Assert.That((await DataAsync<IReadOnlyList<JobDto>>(_Client.GetAsync("/api/jobs"))).Where(j => j.Tool == ToolIds.Docker), Is.Empty, "no job before the signature");

        Proven(toSign);
        var job = await DoneAsync(ActAsync(DockerAction.Update));

        Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" / ", job.Steps.Select(s => s.Message)));
        Assert.That(_Far.Sent("stack.update").Single().Proof, Is.TypeOf<Proof.Signed>());
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    [Test]
    public async Task OpenedFiles_WhenAPasskeyIsAsked_ShouldBeSignedFirst()
    {
        await SignedAsync();
        _Far.Values["stack.edit"] = """{"compose":"services: {}\n","env":"A=1\n"}""";
        Task<HttpResponseMessage> OpenedAsync() => _Client.GetAsync($"{_Host}/stacks/web/files");

        Proven(await ToSignAsync(OpenedAsync()));

        Assert.That((await DataAsync<DockerStackFilesDto>(OpenedAsync())).Env, Is.EqualTo("A=1\n"));
        Assert.That(_Far.Sent("stack.edit"), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Save_WhenItWaitsForItsSignature_ShouldNotBeAudited()
    {
        await SignedAsync();

        await ToSignAsync(_Client.PutAsJsonAsync($"{_Host}/stacks/web/files", new DockerStackFilesRequest { Compose = _Compose, Env = _Env }));

        Assert.That((await DataAsync<AuditPage>(_Client.GetAsync($"/api/audit?action={AuditActions.DockerFiles}"))).Items, Is.Empty);
        Assert.That(_Far.Sent("stack.save"), Is.Empty);
    }

    // One signature covers one order.
    [Test]
    public async Task SeveralOrders_WhenAPasskeyIsAsked_ShouldBeRefusedBeforeTheFirst()
    {
        await SignedAsync();
        SeveralContainers();

        var bulk = await RefusedAsync(_Client.PostAsJsonAsync($"{_Host}/bulk-power",
            new DockerActionRequest { Kind = DockerTargetKind.Container, Names = ["web-app-1", "web-db-1"], Action = DockerAction.Restart }));
        var apply = await RefusedAsync(_Client.PostAsJsonAsync($"{_Host}/stacks/web/apply", new DockerStackFilesRequest { Compose = _Compose, Env = _Env }));

        Assert.That((bulk.Message, apply.Message), Is.EqualTo((Messages.Error_Module_SeveralSignatures, Messages.Error_Module_SeveralSignatures)));
        Assert.That(_Far.Changes, Is.Empty);
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    [Test]
    public async Task Change_WhenNobodyIsArmed_ShouldBeRefusedByBothWays()
    {
        await LinkAsync(Protection.Production, ProofBy.Core);
        await DataAsync<DatacenterDto>(_Client.PutAsJsonAsync($"/api/datacenters/{_Record.Split('/')[0]}", ApiFactory.FakeDatacenter("DC production", DatacenterProtection.Production)));
        await GiveAsync();

        Assert.That((await RefusedAsync(ActAsync(DockerAction.Update))).Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
        Assert.That((await RefusedAsync(_Client.PutAsJsonAsync($"{_Host}/stacks/web/files", new DockerStackFilesRequest { Compose = _Compose }))).Code,
            Is.EqualTo(ApiErrorCodes.DatacenterLocked));

        Assert.That(_Far.Changes, Is.Empty);
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    // --- Steps ---

    /// <summary>These orders start a work, whose end is in "task.state".</summary>
    private void Works(params string[] functions)
    {
        foreach (var function in functions)
            _Far.Starting.Add(function);
        _Far.Values["task.state"] = """{"running":false,"result":"succeeded","lines":[]}""";
    }

    /// <summary>"web-app-1" and "web-db-1".</summary>
    private void SeveralContainers()
    {
        var read = JsonNode.Parse(_Read)!;
        var second = read["containers"]![0]!.DeepClone();
        second["name"] = "web-db-1";
        read["containers"]!.AsArray().Add(second);
        _Far.Values["host.read"] = read.ToJsonString();
    }

    private void Uses(char id) => _Far.Values["stack.images"] = $$"""[{"service":"app","image":"web:1","id":"sha256:{{new string(id, 64)}}","digest":""}]""";

    private void Shown() => _Far.Values["stack.files"] = """
        {"compose":"services:\n  web:\n    environment:\n      A: '***'\n","env":null,"applied":"services: {}\n",
         "notShown":{"compose":null,"env":"a value of several lines","applied":null},"shown":"f1"}
        """;

    /// <summary>The place is a production whose module asks for the passkey of the person.</summary>
    private async Task SignedAsync()
    {
        await LinkAsync(Protection.Production, ProofBy.Passkey);
        await _Factory.Services.GetRequiredService<IStockPasskeys>().EcrireAsync(
            new PasskeyConnue(_PasskeyId, _Person.Id, "Key", [1], [2], 0, true,
                EtatPasskey.Active, DateTimeOffset.UtcNow, null, true), CancellationToken.None);
        await GiveAsync();
        _Direct.Scripts.Clear();
    }

    private static async Task<ModuleToSignDto> ToSignAsync(Task<HttpResponseMessage> sent)
    {
        var refused = await RefusedAsync(sent);
        Assert.That(refused.Code, Is.EqualTo(ApiErrorCodes.PasskeySignatureRequired), refused.Message);
        return JsonSerializer.Deserialize<ModuleToSignDto>(refused.Context!)!;
    }

    /// <summary>What the client sends from now on is signed.</summary>
    private void Proven(ModuleToSignDto toSign)
    {
        var answer = new JsonObject
        {
            ["simule"] = true, ["id"] = _PasskeyId, ["challenge"] = JsonNode.Parse(toSign.Challenge.Options)!["challenge"]!.GetValue<string>()
        };
        _Client.DefaultRequestHeaders.Remove(ApiHeaders.ModuleProof);
        _Client.DefaultRequestHeaders.Add(ApiHeaders.ModuleProof,
            JsonSerializer.Serialize(new ModuleProofDto { ChallengeId = toSign.Challenge.ChallengeId, Response = answer.ToJsonString() }));
    }

    private async Task<JobDto> DoneAsync(Task<HttpResponseMessage> sent) => await _Client.WaitJobAsync((await DataAsync<JobDto>(sent)).Id, 30);
}
