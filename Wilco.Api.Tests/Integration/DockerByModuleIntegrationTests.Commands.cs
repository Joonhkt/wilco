using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.LinkedModules;
using Wilco.Contrats.Modules;

namespace Wilco.Api.Tests.Integration;

/// <summary>Root in a container of a Docker host given to its module: a terminal or a command, through the module or not at all.</summary>
public sealed partial class DockerByModuleIntegrationTests
{
    private const string _Shell = "container.terminal";
    private const string _Exec = "container.exec";

    // --- Terminal ---

    [Test]
    public async Task Terminal_WhenTheHostIsGivenToItsModule_ShouldBeOpenedByItAndEndWithIt()
    {
        await GiveAsync();

        var opened = await DataAsync<DockerSessionDto>(OpenedAsync("web-app-1"));
        Assert.That(_Far.Sent(_Shell), Is.Empty, "opened with the window, not before");
        Assert.That(await FollowedAsync(opened.SessionId, "r100x40", "iid"), Is.EqualTo(("$ typed id", "")));

        Assert.That(_Far.Sent(_Shell).Single().Arguments.Single().Value.GetString(), Is.EqualTo("web-app-1"));
        Assert.That(_Far.Terminals.Single().Typed, Is.EqualTo(new[] { "120x32", "100x40", "id" }));
        Assert.That(_Far.Terminals.Single().IsClosed, Is.True);
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    [Test]
    public async Task Terminal_WhenTheModuleRefuses_ShouldSayWhy()
    {
        await GiveAsync();
        _Far.Failing[_Shell] = "not-running";

        var opened = await DataAsync<DockerSessionDto>(OpenedAsync("web-app-1"));

        Assert.That((await FollowedAsync(opened.SessionId)).Reason, Does.EndWith("the product said no"));
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    // The window has no way to ask for a signature: the page signs before it opens.
    [Test]
    public async Task Terminal_WhenAPasskeyIsAsked_ShouldBeSignedBeforeItsWindowOpens()
    {
        await SignedAsync();

        var toSign = await ToSignAsync(OpenedAsync("web-app-1"));
        Assert.That(toSign.Steps, Is.EqualTo(new[] { _Shell }));
        Proven(toSign);
        var opened = await DataAsync<DockerSessionDto>(OpenedAsync("web-app-1"));
        Assert.That((await FollowedAsync(opened.SessionId, "iid")).Text, Is.EqualTo("$ typed id"));

        Assert.That(_Far.Sent(_Shell).Single().Proof, Is.TypeOf<Proof.Signed>());
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    // --- Command ---

    [TestCase(false)]
    [TestCase(true)]
    public async Task Exec_WhenTheHostIsGivenToItsModule_ShouldGiveWhatItsModuleRan(bool isLong)
    {
        await GiveAsync();
        const string ran = """{"code":3,"text":"uid=0","partial":true,"timedOut":false}""";
        _Far.Values[_Exec] = ran;
        if (isLong)
        {
            _Far.Starting.Add(_Exec);
            _Far.Values["task.state"] = $$"""{"running":false,"result":"succeeded","lines":[],"data":{{ran}}}""";
        }

        var result = await DataAsync<GuestCommandResultDto>(RunAsync("web-app-1", "id"));

        Assert.That((result.ExitCode, result.Output, result.Truncated, result.TimedOut), Is.EqualTo(((int?)3, "uid=0", true, false)));
        var order = _Far.Sent(_Exec).Single();
        Assert.That((order.Arguments["container"].GetString(), order.Arguments["command"].GetString(), order.Arguments["seconds"].GetInt32()),
            Is.EqualTo(("web-app-1", "id", 60)));
        Assert.That((await CommandsAsync()).Select(e => e.Success), Is.EqualTo(new[] { true }));
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    [Test]
    public async Task Exec_WhenTheModuleRefusesOrItsEndIsUnknown_ShouldBeSentOnceAndAuditedAsAFailure()
    {
        await GiveAsync();
        _Far.Failing[_Exec] = "not-running";
        Assert.That((await RefusedAsync(RunAsync("web-app-1", "id"))).Context, Is.EqualTo("the product said no"));

        _Far.Failing.Clear();
        _Far.Starting.Add(_Exec);
        _Far.Values["task.state"] = """{"running":false,"result":"perhaps-done","lines":[]}""";
        Assert.That((await RefusedAsync(RunAsync("web-app-1", "id"))).Code, Is.EqualTo(ModuleErrorCodes.OutcomeUnknown));

        Assert.That(_Far.Sent(_Exec), Has.Count.EqualTo(2));
        Assert.That((await CommandsAsync()).Select(e => e.Success), Is.EqualTo(new[] { false, false }));
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    [Test]
    public async Task Exec_WhenItWaitsForItsSignature_ShouldNotBeAudited()
    {
        await SignedAsync();

        Assert.That((await ToSignAsync(RunAsync("web-app-1", "id"))).Steps, Is.EqualTo(new[] { _Exec }));

        Assert.That(await CommandsAsync(), Is.Empty);
        Assert.That(_Far.Changes, Is.Empty);
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    // The state of a work holds what a command wrote: not for everybody who may ask something of a module.
    [Test]
    public async Task WorkOutput_WhenSomebodyMayRunNoCommandThere_ShouldLeaveTheStateOfTheWorkAlone()
    {
        await GiveAsync();
        var output = _Factory.Services.GetRequiredService<DockerWorkOutput>();
        var state = new Answer.Done(JsonSerializer.Deserialize<JsonElement>("""{"task":"docker-1-0","running":false,"result":"succeeded","lines":["uid=0"],"data":{"text":"uid=0"}}"""));
        var asked = ModuleOrders.Of(_Place, "task.state", new { task = _Task });

        Assert.That(await output.WithoutItAsync(_Person with { TokenId = 7 }, asked, state, CancellationToken.None), Is.InstanceOf<Answer.Done>()
            .With.Property(nameof(Answer.Done.Data)).Matches<JsonElement>(d => d.GetRawText() == """{"task":"docker-1-0","running":false,"result":"succeeded","isOutputHidden":true}"""));
        Assert.That(await output.WithoutItAsync(_Person with { TokenId = 7 }, ModuleOrders.Of(_Place, "host.read", new { }), state, CancellationToken.None), Is.SameAs(state));

        _Far.Values["task.state"] = state.Data.GetRawText();
        var shown = await DataAsync<ModuleAnswerDto>(_Client.PostAsJsonAsync("/api/modules/call", asked));
        Assert.That(((ModuleAnswerDto.Done)shown).Data.GetProperty("lines")[0].GetString(), Is.EqualTo("uid=0"), "an administrator may run commands there");
    }

    // --- Steps ---

    private Task<HttpResponseMessage> OpenedAsync(string container) => _Client.PostAsJsonAsync($"{_Host}/terminal", new DockerSessionRequest { Name = container });

    private Task<HttpResponseMessage> RunAsync(string container, string command) =>
        _Client.PostAsJsonAsync($"{_Host}-command/exec", new DockerExecRequest { Container = container, Command = command });

    private async Task<IReadOnlyList<AuditEntryDto>> CommandsAsync() => (await DataAsync<AuditPage>(_Client.GetAsync($"/api/audit?action={AuditActions.DockerTerminal}"))).Items;
}
