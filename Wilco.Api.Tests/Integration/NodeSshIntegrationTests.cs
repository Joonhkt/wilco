using Wilco.Connecteur.Ssh;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Maintenance SSH key seen from the Integrations page: trial on a node, fingerprint retained.</summary>
[TestFixture]
public sealed class NodeSshIntegrationTests
{
    private ScriptedShell _Shell = null!;
    private ApiFactory _Base = null!;
    private WebApplicationFactory<Program> _Factory = null!;
    private HttpClient _Client = null!;

    [SetUp]
    public async Task SetUp()
    {
        _Shell = new ScriptedShell();
        _Base = new ApiFactory();
        await _Base.InitializeFakePveAsync();
        _Factory = _Base.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<INodeShell>(_Shell)));
        _Client = _Factory.CreateClient();
    }

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Base.DisposeAsync();
    }

    [Test]
    public async Task Test_WhenTheAddressAnswersForAnotherNode_ShouldNotPinItsHostKey()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        _Shell.AnsweringNode = "pve-node-02";

        var test = await (await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/pve-node-01", null))
            .Content.ReadFromJsonAsync<ApiResponse<NodeSshTestDto>>(ApiFactory.Json);
        var status = await _Client.GetFromJsonAsync<ApiResponse<NodeSshStatusDto>>("/api/node-ssh", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(test!.Data!.Success, Is.False, "l'adresse répond pour un autre nœud");
            Assert.That(status!.Data!.Hosts, Is.Empty, "l'empreinte d'une autre machine n'est pas retenue : le nœud n'est pas joint");
        });
    }

    [Test]
    public async Task Test_WhenAnotherTryPinsADifferentHostKeyMeanwhile_ShouldRefuseTheKeySeenHere()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        // Simultaneous trial (double click, another tab): it retains its key while this one is still running.
        _Shell.DuringCommand = async () =>
        {
            await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
            db.NodeSshHosts.Add(new NodeSshHostRow
            {
                DatacenterId = dc.Id, Node = "pve-node-01", Address = "10.0.0.1", Fingerprint = "SHA256:autre-cle", PinnedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        };

        var test = await (await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/pve-node-01", null))
            .Content.ReadFromJsonAsync<ApiResponse<NodeSshTestDto>>(ApiFactory.Json);
        var status = await _Client.GetFromJsonAsync<ApiResponse<NodeSshStatusDto>>("/api/node-ssh", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(test!.Data!.Success, Is.False, "la clé vue ici n'est pas celle retenue");
            Assert.That(test.Data.Message, Does.Contain("SHA256:autre-cle"));
            Assert.That(status!.Data!.Hosts.Select(h => h.Fingerprint), Is.EqualTo(new[] { "SHA256:autre-cle" }), "la première retenue fait foi");
        });
    }

    [TestCase(false, TestName = "UpdateScript_WhenTheConnectionDropsDuringTheCommand_ShouldAuditTheFailure")]
    [TestCase(true, TestName = "UpdateScript_WhenTheCommandIsCanceled_ShouldAuditTheFailure")]
    public async Task UpdateScript_WhenTheCommandDoesNotFinish_ShouldAuditTheFailure(bool canceled)
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/pve-node-01", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        _Shell.FailingCommand = NodeSshRules.Wire(NodeSshCommand.SelfUpdate);
        _Shell.Failure = canceled ? new OperationCanceledException() : new NodeShellInterruptedException("connexion perdue");

        var response = await _Client.PostAsync($"/api/node-ssh/script/{dc.Id}/pve-node-01", null);
        var audit = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.NodeSshScript}", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            if (!canceled)
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), "connexion coupée : un échec rendu, pas une erreur brute");
            Assert.That(audit!.Data!.Items.Select(i => i.Success), Is.EqualTo(new[] { false }), "la commande lancée est auditée en échec");
        });
    }

    [Test]
    public async Task Test_WhenTheKeyIsNotInstalledOnTheMachine_ShouldSayWhatToDo()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        _Shell.FailingCommand = NodeSshRules.Wire(NodeSshCommand.Check);
        _Shell.Failure = new NodeShellUnreachableException("Permission denied (publickey).");

        var test = await (await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/pve-node-01", null))
            .Content.ReadFromJsonAsync<ApiResponse<NodeSshTestDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(test!.Data!.Reason, Is.EqualTo(NodeSshVerifyReason.KeyMissing));
            Assert.That(test.Data.Message, Does.Contain("refuse la clé SSH").And.Contain("Collez la commande d'installation"), "the way out, not the raw answer of ssh");
        });
    }

    [Test]
    public async Task UpdateScript_WhenTheNodeScriptIsNewer_ShouldRefuseAndAuditWithoutRollingBack()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        _Shell.Version = NodeSshRules.ScriptVersion + 1;
        Assert.That((await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/pve-node-01", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var response = await _Client.PostAsync($"/api/node-ssh/script/{dc.Id}/pve-node-01", null);
        var raw = await response.Content.ReadAsStringAsync();
        var audit = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.NodeSshScript}", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), raw);
            Assert.That(raw, Does.Contain("plus récent").And.Contain($"version {NodeScriptVersion.Text(NodeSshRules.ScriptVersion + 1)}"));
            Assert.That(_Shell.Commands, Has.None.EqualTo(NodeSshRules.Wire(NodeSshCommand.SelfUpdate)), "le script n'est pas remplacé");
            Assert.That(audit!.Data!.Items.Select(i => i.Success), Is.EqualTo(new[] { false }), "refus audité");
        });
    }

    [Test]
    public async Task PackagesBusy_WhenARemoteConnectorDoesNotKnowTheCommand_ShouldNotStopTheAction()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/pve-node-01", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var record = await _Factory.Services.GetRequiredService<IInventoryService>().GetDatacenterAsync(dc.Id, CancellationToken.None);
        _Shell.FailingCommand = NodeSshRules.Wire(NodeSshCommand.PackagesBusy);
        _Shell.Failure = Wilco.Api.Exceptions.ApiException.Forbidden("Ordre refusé par le connecteur (HorsCatalogue)");

        var busy = await _Factory.Services.GetRequiredService<NodeSshService>().PackagesBusyAsync(record, "pve-node-01", CancellationToken.None);

        Assert.That((busy, _Shell.Commands[^1]), Is.EqualTo((false, _Shell.FailingCommand)));
    }

    /// <summary>Answer of the script to "check" in the name of a chosen node, with a host key of its own.</summary>
    private sealed class ScriptedShell : INodeShell
    {
        public string AnsweringNode { get; set; } = "pve-node-01";

        /// <summary>Script version announced by "check".</summary>
        public int Version { get; set; } = NodeSshRules.ScriptVersion;

        /// <summary>Commands received, in order.</summary>
        public List<string> Commands { get; } = [];

        /// <summary>Command that never finishes (connection cut, cancellation): the exception thrown.</summary>
        public string? FailingCommand { get; set; }

        public Exception? Failure { get; set; }

        /// <summary>What happens elsewhere during the command (simultaneous trial).</summary>
        public Func<Task>? DuringCommand { get; set; }

        public async Task<NodeShellResult> ExecuteAsync(NodeShellTarget target, string command, Func<IReadOnlyList<string>, Task> onLines,
            CancellationToken ct)
        {
            Commands.Add(command);
            if (command == FailingCommand && Failure is not null)
                throw Failure;
            if (DuringCommand is { } during)
            {
                DuringCommand = null;
                await during();
            }

            await onLines([$"{NodeSshRules.CheckAnswer}{NodeScriptVersion.Text(Version)} {AnsweringNode}"]);
            return new NodeShellResult(0, "SHA256:cle-de-" + AnsweringNode);
        }
    }
}
