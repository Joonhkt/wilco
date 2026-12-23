using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Log of a task to paste into a ticket, author and target in business words.</summary>
[TestFixture]
public sealed class TaskLinksTests
{
    private const string PveUpid = "UPID:pve-node-01:0001A2B3:0123ABCD:67000000:qmstart:122:root@pam:";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("WhoAndTarget_WhenLaunchedHereOrInProxmox_ShouldGivePersonAndVmName", WhoAndTarget_WhenLaunchedHereOrInProxmox_ShouldGivePersonAndVmName),
            ("FromUpid_WhenPveOrPbs_ShouldReadNodeTypeTargetAndUser", FromUpid_WhenPveOrPbs_ShouldReadNodeTypeTargetAndUser),
            ("Href_WhenUpid_ShouldEscapeIt", Href_WhenUpid_ShouldEscapeIt),
            ("""ProxmoxUser_WhenAccount_ShouldSayItInPlainWords ("root@pam", "Proxmox")""", () => ProxmoxUser_WhenAccount_ShouldSayItInPlainWords("root@pam", "Proxmox")),
            ("""ProxmoxUser_WhenAccount_ShouldSayItInPlainWords ("wilco@pve!wilco", "Wilco")""", () => ProxmoxUser_WhenAccount_ShouldSayItInPlainWords("wilco@pve!wilco", "Wilco")),
            ("""ProxmoxUser_WhenAccount_ShouldSayItInPlainWords ("jean.dupont@pve", "Jean Dupont")""", () => ProxmoxUser_WhenAccount_ShouldSayItInPlainWords("jean.dupont@pve", "Jean Dupont")),
            ("""ProxmoxUser_WhenAccount_ShouldSayItInPlainWords ("", "Automatique")""", () => ProxmoxUser_WhenAccount_ShouldSayItInPlainWords("", "Automatique")));

        void WhoAndTarget_WhenLaunchedHereOrInProxmox_ShouldGivePersonAndVmName()
        {
            var task = TaskLinks.FromUpid("paris", "Paris", PveUpid)!;

            Assert.Multiple(() =>
            {
                Assert.That(TaskDisplay.Who(task), Is.EqualTo("Proxmox"));
                Assert.That(TaskDisplay.Who(task with { RequestedBy = "sophie.laurent@example.com" }), Is.EqualTo("Sophie Laurent"));
                Assert.That(TaskDisplay.Title(task), Is.EqualTo("Démarrer"));
                Assert.That(TaskDisplay.Target(task), Is.EqualTo("122"));
                Assert.That(TaskDisplay.Target(task with { TargetName = "web-demo1" }), Is.EqualTo("web-demo1"));
            });
        }

        void FromUpid_WhenPveOrPbs_ShouldReadNodeTypeTargetAndUser()
        {
            var pve = TaskLinks.FromUpid("paris", "Paris", PveUpid);
            var pbs = TaskLinks.FromUpid("pbs", "PBS", "UPID:pbs-01:00001234:0000ABCD:00000002:67000000:garbage_collection:store1:root@pam:");

            Assert.Multiple(() =>
            {
                Assert.That(pve is { Node: "pve-node-01", Type: "qmstart", TargetId: "122", ProxmoxUser: "root@pam", DatacenterName: "Paris" }, Is.True);
                Assert.That(pve!.StartedAt, Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(0x67000000)));
                Assert.That(pbs is { Node: "pbs-01", Type: "garbage_collection", TargetId: "store1" }, Is.True);
                Assert.That(TaskLinks.FromUpid("paris", "Paris", "pas-un-upid"), Is.Null);
            });
        }

        void Href_WhenUpid_ShouldEscapeIt() =>
            Assert.That(TaskLinks.Href("paris", PveUpid), Is.EqualTo("/tasks?dc=paris&upid=UPID%3Apve-node-01%3A0001A2B3%3A0123ABCD%3A67000000%3Aqmstart%3A122%3Aroot%40pam%3A"));

        void ProxmoxUser_WhenAccount_ShouldSayItInPlainWords(string user, string expected) =>
            Assert.That(PersonNames.ProxmoxUser(user), Is.EqualTo(expected));
    }
}
