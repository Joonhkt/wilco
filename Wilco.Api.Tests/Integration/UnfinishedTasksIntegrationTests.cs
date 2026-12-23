using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     API restart: the tasks started before and left "running" in the audit are found again to be followed once more
///     (the launch notes them "Running", resumption only looked for tasks without a state, none was resumed and they
///     stayed "running" forever).
/// </summary>
[TestFixture]
public sealed class UnfinishedTasksIntegrationTests
{
    private const string Upid = "UPID:pve-node-02:0000130F:00008569:6ADAB00E:qmreboot:104:wilco@pve!wilco:";
    private const string DoneUpid = "UPID:pve-node-02:00001310:00008570:6ADAB00F:qmreboot:105:wilco@pve!wilco:";

    private ApiFactory _Factory = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory();

    // One API per class: database reset and fake Proxmox rebuilt before each test, without restart.
    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    [Test]
    public async Task GetUnfinishedTasks_WhenATaskWasLaunchedAndNeverEnded_ShouldFindIt()
    {
        var audit = _Factory.Services.GetRequiredService<IAuditService>();
        var user = new AppUser("user:am", "am@example.com", [], null, null);
        await audit.LogAsync(user, AuditActions.Reboot, AuditEntityTypes.VirtualMachine, "104", new AuditContext { EntityName = "web-01", Upid = Upid });
        await audit.LogAsync(user, AuditActions.Reboot, AuditEntityTypes.VirtualMachine, "105", new AuditContext { EntityName = "web-02", Upid = DoneUpid });
        await audit.CompleteTaskAsync(DoneUpid, TaskState.Ok, "OK");

        var pending = await _Factory.Services.GetRequiredService<IAuditRepository>()
            .GetUnfinishedTasksAsync(DateTimeOffset.UtcNow.AddDays(-1), 50, CancellationToken.None);

        Assert.That(pending.Select(e => e.Upid), Is.EqualTo(new[] { Upid }), "la tâche lancée, pas celle déjà finie");
    }
}
