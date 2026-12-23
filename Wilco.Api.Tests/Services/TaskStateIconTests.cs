using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>A task stopped on request is called "Interrupted" in lists, the icon and copies, never "Warnings".</summary>
[TestFixture]
public sealed class TaskStateIconTests
{
    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", .. path]));

    [Test]
    public void Interrupted_ShouldShowInterrupted()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClipboardText.TaskStateText(TaskState.Warning, "interrupted by signal"), Is.EqualTo(Messages.Clipboard_TaskState_Interrupted));
            Assert.That(ClipboardText.TaskStateText(TaskState.Warning, "WARNINGS: 2"), Is.EqualTo(Messages.Clipboard_TaskState_Warning));
            Assert.That(ClipboardText.TaskStateText(TaskState.Error, "interrupted by signal"), Is.EqualTo(Messages.Clipboard_TaskState_Error), "seul l'état d'avertissement porte l'arrêt à la demande");
            Assert.That(Read("Shared", "Components", "Proxmox", "TaskStateIcon.razor"), Does.Contain("TaskExitRules.IsInterrupted(ExitStatus)").And.Contain("TaskStateText(State, ExitStatus)"));
            Assert.That(Read("Shared", "Components", "Proxmox", "TaskTable.razor"), Does.Contain("TaskExitRules.IsInterrupted(task.ExitStatus)").And.Contain("TaskStateText(t.State, t.ExitStatus)"));
        });
    }
}
