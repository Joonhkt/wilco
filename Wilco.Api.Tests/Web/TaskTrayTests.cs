extern alias WilcoWeb;

using Entities.Models;
using WilcoWeb::Wilco.Shared.Components.Proxmox;

namespace Wilco.Api.Tests.Web;

/// <summary>"Stop" a job or a task from a list: the same confirmation as the operation page, and feedback.</summary>
[TestFixture]
public sealed class TaskTrayTests
{
    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", .. path]));

    [Test]
    public void Cancel_ShouldAskSameConfirmationAsJobPage()
    {
        var job = new JobDto
        {
            Id = "j1", Tool = "maintenance", Title = "Maintenance de pve1", DatacenterId = "dc1", DatacenterName = "Metz", RequestedBy = "alice@example.com"
        };
        var datacenter = new DatacenterDto { Id = "dc1", Name = "Metz", ApiUrl = "https://203.0.113.10:8006", TokenId = "wilco@pve!wilco", Protection = DatacenterProtection.Test };

        var asked = JobCancelGesture.Request(job, datacenter);

        Assert.Multiple(() =>
        {
            Assert.That(asked.Target?.Datacenter.Name, Is.EqualTo("Metz"), "la fenêtre nomme le datacenter visé");
            Assert.That(asked.Target?.Datacenter.Protection, Is.EqualTo(DatacenterProtection.Test), "et sa protection");
            Assert.That(asked.Target?.ArmingRequired, Is.False, "interrompre n'écrit pas vers Proxmox");
            Assert.That(asked.Danger, Is.True);
            Assert.That(JobCancelGesture.Request(job, null).Target, Is.Null, "datacenter illisible : la confirmation reste, sans cible");
            Assert.That(Read("Pages", "Jobs", "JobPage.razor"), Does.Contain("JobCancelGesture.RunAsync"));
            Assert.That(Read("Shared", "Components", "Proxmox", "JobTree.razor"), Does.Contain("JobCancelGesture.RunAsync").And.Not.Contain("Ui_SousTaches_CancelTitle"));
            Assert.That(Read("Shared", "Components", "Proxmox", "TaskTray.razor"), Does.Contain("JobCancelGesture.RunAsync").And.Not.Contain("Ui_SousTaches_CancelTitle"));
            Assert.That(Read("Shared", "Components", "Proxmox", "TaskTable.razor"), Does.Contain("OnStopped.InvokeAsync").And.Contain("Ui_TaskStop_Done"), "la liste dit que la tâche est arrêtée");
        });
    }
}
