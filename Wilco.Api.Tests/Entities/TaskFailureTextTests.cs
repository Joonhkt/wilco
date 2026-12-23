using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Short cause of a failed task (TaskFailureText): clear French for known errors, "Failed" otherwise.</summary>
[TestFixture]
public sealed class TaskFailureTextTests
{
    [TestCase("received interrupt", "Interrompue")]
    [TestCase("command 'apt-get update' failed: exit code 100", "Commande en échec (code 100)")]
    [TestCase("VM 114 qmp command failed - VM is locked (backup)", "VM verrouillée")]
    [TestCase("got timeout", "Délai dépassé")]
    [TestCase("no such logical volume pve/vm-114-disk-0", "Introuvable")]
    [TestCase("job errors", "Échec")]
    [TestCase("something exotic", "Échec")]
    [TestCase("", "Échec")]
    [TestCase(null, "Échec")]
    public void Label_WhenStatusIsKnownOrNot_ShouldGiveShortFrenchCauseOrEchec(string? status, string expected)
    {
        Assert.That(TaskFailureText.Label(status), Is.EqualTo(expected));
    }

    [Test]
    public void Tip_WhenStatusIsRaw_ShouldGiveTheDateThenTheRawText()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TaskFailureText.Tip("05/11 09:12", " received interrupt "), Is.EqualTo("05/11 09:12 : received interrupt"));
            Assert.That(TaskFailureText.Tip("05/11 09:12", null), Is.EqualTo("05/11 09:12"));
        });
    }
}
