using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Contrats.Modules;

namespace Wilco.Api.Tests.Integration;

/// <summary>An API key and a job have no passkey: what they do on a Docker host given to its module.</summary>
public sealed partial class DockerByModuleIntegrationTests
{
    private static readonly AppUser _Job = _Person with { Automated = true };
    private Warnings _Warnings = null!;

    private IDockerService Docker => _Factory.Services.GetRequiredService<IDockerService>();
    private string Datacenter => _Record.Split('/')[0];
    private int Vm => int.Parse(_Record.Split('/')[1], System.Globalization.CultureInfo.InvariantCulture);

    [TestCase(false)]
    [TestCase(true)]
    public async Task Change_WhenAKeyOrAJobAsksWithoutAnyPasskey_ShouldGoThroughTheModule(bool isKey)
    {
        await GiveAsync();
        Works("stack.update");
        Uses('a');

        var key = await KeyAsync();
        _Direct.Scripts.Clear();
        var job = await UpdatedAsync(isKey ? key : _Job);

        Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" / ", job.Steps.Select(s => s.Message)));
        Assert.That(_Far.Sent("stack.update"), Has.Count.EqualTo(1));
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    // They have no passkey: the client of the core goes on, under the same arming as before, and the log says it.
    [TestCase(false)]
    [TestCase(true)]
    public async Task Change_WhenAKeyOrAJobAsksAndAPasskeyIsAsked_ShouldBeMadeByTheCoreAndSaidInTheLog(bool isKey)
    {
        await SignedAsync();
        Uses('a');

        var key = await KeyAsync();
        _Direct.Scripts.Clear();
        var job = await UpdatedAsync(isKey ? key : _Job);

        Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" / ", job.Steps.Select(s => s.Message)));
        Assert.That(_Far.Changes, Is.Empty);
        Assert.That(_Direct.Scripts, Has.Some.Contains(" pull"));
        Assert.That(_Warnings.All, Has.Some.Contains(_Record).And.Contain("passkey"));
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task Change_WhenAKeyOrAJobIsNotArmed_ShouldBeRefusedByBothWays(bool isKey, bool signed)
    {
        await LinkAsync(Protection.Production, signed ? ProofBy.Passkey : ProofBy.Core);
        await DataAsync<DatacenterDto>(_Client.PutAsJsonAsync($"/api/datacenters/{Datacenter}", ApiFactory.FakeDatacenter("DC production", DatacenterProtection.Production)));
        await GiveAsync();
        var key = await KeyAsync();
        _Direct.Scripts.Clear();

        var refused = await Assert.ThrowsAsync<ApiException>(() => UpdatedAsync(isKey ? key : _Job));

        Assert.That(refused!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
        Assert.That(_Far.Changes, Is.Empty);
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    // Nobody can sign for a key, and the client of the core would go round the module.
    [TestCase(false)]
    [TestCase(true)]
    public async Task Root_WhenAKeyAsks_ShouldBeRefusedEverywhere(bool signed)
    {
        if (signed)
            await SignedAsync();
        else
            await GiveAsync();
        var files = new DockerStackFilesRequest { Compose = _Compose, Env = _Env };
        await RememberedAsync();
        var key = await KeyAsync();

        foreach (var ask in new Func<Task>[]
                 {
                     () => Docker.ExecAsync(Datacenter, Vm, "web-app-1", "id", key, CancellationToken.None),
                     () => Docker.OpenSessionAsync(Datacenter, Vm, DockerTargetKind.Container, "web-app-1", true, key, CancellationToken.None),
                     () => Docker.GetFilesAsync(Datacenter, Vm, "web", key, CancellationToken.None, whole: true),
                     () => Docker.SaveFilesAsync(Datacenter, Vm, "web", files, key, CancellationToken.None),
                     () => Docker.ApplyAsync(Datacenter, Vm, "web", files, key, CancellationToken.None),
                     () => Docker.RevertAsync(Datacenter, Vm, "web", key, CancellationToken.None),
                     () => Docker.CreateStackAsync(Datacenter, Vm, new NewStackRequest { Name = "new", Compose = _Compose, Env = "" }, key, CancellationToken.None)
                 })
            Assert.That((await Assert.ThrowsAsync<ApiException>(() => ask()))!.Code, Is.EqualTo(ModuleErrorCodes.RootByKey));

        Assert.That(_Far.Changes, Is.Empty);
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    // Masked by the module, or refused: never read by the client of the core.
    [TestCase(false)]
    [TestCase(true)]
    public async Task Files_WhenAKeyReadsThem_ShouldBeShownWithoutTheirSecrets(bool signed)
    {
        if (signed)
            await SignedAsync();
        else
            await GiveAsync();
        Shown();
        var key = await KeyAsync();

        var read = await Docker.GetFilesAsync(Datacenter, Vm, "web", key, CancellationToken.None);

        Assert.That(read.Compose, Does.Contain("A: '***'"));
        Assert.That(read.Env, Does.Contain("a value of several lines").And.Contain("HIDDEN=***"));
        Assert.That(_Far.Changes, Is.Empty, "never opened whole");
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    // --- Steps ---

    private async Task<AppUser> KeyAsync() => _Person with
    {
        TokenId = (await DataAsync<ApiTokenCreatedDto>(_Client.PostAsJsonAsync("/api/me/tokens",
            new ApiTokenCreateRequest { Name = "ci", Days = 7, Scope = ApiTokenScopes.WriteAll }))).Info.Id
    };

    /// <summary>There is a version to go back to.</summary>
    private async Task RememberedAsync()
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        db.DockerPreviousImages.Add(new DockerPreviousImageRow { DatacenterId = Datacenter, VmId = Vm, Stack = "web", Service = "app", Image = "web:1", ImageId = "sha256:a" });
        await db.SaveChangesAsync();
    }

    private async Task<JobDto> UpdatedAsync(AppUser user) => await _Client.WaitJobAsync((await Docker.RunAsync(Datacenter, Vm,
        new DockerActionRequest { Kind = DockerTargetKind.Stack, Name = "web", Action = DockerAction.Update }, false, false, user, CancellationToken.None)).Id, 30);

    private sealed class Warnings : ILoggerProvider, ILogger
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _All = new();

        public IReadOnlyList<string> All => [.. _All];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                _All.Enqueue(formatter(state, exception));
        }

        public void Dispose()
        {
        }
    }
}
