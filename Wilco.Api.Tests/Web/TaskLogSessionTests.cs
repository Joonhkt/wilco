extern alias WilcoWeb;

using Entities.Interfaces;
using Entities.Models;
using WilcoWeb::Wilco.Services;
using WilcoWeb::Wilco.Shared.Components.Proxmox;

namespace Wilco.Api.Tests.Web;

/// <summary>Log of a task on screen: read again as long as it is missing or the task is running.</summary>
[TestFixture]
public sealed class TaskLogSessionTests
{
    private static readonly TaskDto _Task = new()
    {
        Upid = "UPID:pve1:00001000:00000001:6A000001:qmstart:100:root@pam:", DatacenterId = "dc1", DatacenterName = "Metz", Node = "pve1", Type = "qmstart",
        State = TaskState.Running, StartedAt = new DateTimeOffset(2026, 10, 3, 10, 0, 0, TimeSpan.Zero)
    };

    private static TaskLogSession Session(IProxmoxApiClient api) =>
        new(api, new DialogService(), new ToastService(), new PublicSettingsState(api), new AccessState(api, new ViewAsState()), work => work(), () => { });

    [Test]
    public async Task Load_WhenFirstReadFails_ShouldRetry()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetPublicSettingsAsync().Returns(ApiResponse<Dictionary<string, string>>.Fail("UNAVAILABLE", "réglages illisibles"));
        api.GetTaskLogAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(ApiResponse<TaskLogDto>.Fail(ApiErrorCodes.TransportError, "API en redémarrage"));
        using var session = Session(api);

        await session.ShowWithoutLogAsync(_Task);
        Assert.That(session.ShouldReload, Is.True, "journal jamais lu : la minuterie relit");

        await session.OpenAsync(_Task);
        Assert.That(session.Log, Is.Null);
        Assert.That(session.ShouldReload, Is.True, "première lecture en échec : un nouvel essai au tour suivant");

        api.GetTaskLogAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(ApiResponse<TaskLogDto>.Fail(ApiErrorCodes.TaskNotFound, "Tâche introuvable"));
        await session.OpenAsync(_Task);
        Assert.That(session.ShouldReload, Is.False, "une tâche que Proxmox ne connaît plus n'est pas relue sans fin");
    }
}
