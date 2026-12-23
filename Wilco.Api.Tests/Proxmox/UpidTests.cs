using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class UpidTests
{
    [Test]
    public void TaskStateMapper_From_WhenTheTaskWasInterruptedOnRequest_ShouldNotBeAnError() =>
        Assert.That(TaskStateMapper.From("stopped", "interrupted by signal"), Is.Not.EqualTo(TaskState.Error));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("TryParse_WhenProxmoxUpid_ShouldExtractNodeTypeIdUserAndStart", TryParse_WhenProxmoxUpid_ShouldExtractNodeTypeIdUserAndStart),
            ("TaskStateMapper_FromListStatus_WhenAPbsReaderSessionIsClosedByItsClient_ShouldNotBeAnError", TaskStateMapper_FromListStatus_WhenAPbsReaderSessionIsClosedByItsClient_ShouldNotBeAnError),
            ("""TaskStateMapper_From_ShouldMapExitStatus ("running", null, TaskState.Running)""", () => TaskStateMapper_From_ShouldMapExitStatus("running", null, TaskState.Running)),
            ("""TaskStateMapper_From_ShouldMapExitStatus ("stopped", "OK", TaskState.Ok)""", () => TaskStateMapper_From_ShouldMapExitStatus("stopped", "OK", TaskState.Ok)),
            ("""TaskStateMapper_From_ShouldMapExitStatus ("stopped", "WARNINGS: 2", TaskState.Warning)""", () => TaskStateMapper_From_ShouldMapExitStatus("stopped", "WARNINGS: 2", TaskState.Warning)),
            ("""TaskStateMapper_From_ShouldMapExitStatus ("stopped", "VM 100 already running", TaskState.Error)""", () => TaskStateMapper_From_ShouldMapExitStatus("stopped", "VM 100 already running", TaskState.Error)),
            ("TaskStateMapper_FromListStatus_WhenNoEndTime_ShouldBeRunning", TaskStateMapper_FromListStatus_WhenNoEndTime_ShouldBeRunning),
            ("""TaskStateMapper_FromListStatus_WhenNodeListMarksRunningWithEndTime_ShouldBeRunning ("RUNNING")""", () => TaskStateMapper_FromListStatus_WhenNodeListMarksRunningWithEndTime_ShouldBeRunning("RUNNING")),
            ("""TaskStateMapper_FromListStatus_WhenNodeListMarksRunningWithEndTime_ShouldBeRunning ("running")""", () => TaskStateMapper_FromListStatus_WhenNodeListMarksRunningWithEndTime_ShouldBeRunning("running")),
            ("""TaskStateMapper_FromListStatus_WhenFinished_ShouldMapExitStatus ("OK", TaskState.Ok)""", () => TaskStateMapper_FromListStatus_WhenFinished_ShouldMapExitStatus("OK", TaskState.Ok)),
            ("""TaskStateMapper_FromListStatus_WhenFinished_ShouldMapExitStatus ("unexpected status", TaskState.Error)""", () => TaskStateMapper_FromListStatus_WhenFinished_ShouldMapExitStatus("unexpected status", TaskState.Error)),
            ("TryParse_WhenInvalid_ShouldFail (null)", () => TryParse_WhenInvalid_ShouldFail(null)),
            ("""TryParse_WhenInvalid_ShouldFail ("")""", () => TryParse_WhenInvalid_ShouldFail("")),
            ("""TryParse_WhenInvalid_ShouldFail ("pas un upid")""", () => TryParse_WhenInvalid_ShouldFail("pas un upid")),
            ("""TryParse_WhenInvalid_ShouldFail ("UPID:node:1:2")""", () => TryParse_WhenInvalid_ShouldFail("UPID:node:1:2")),
            ("""TryParse_WhenInvalid_ShouldFail ("UPID:node:1:2:ZZZZ:qmstart:100:root@pam:")""", () => TryParse_WhenInvalid_ShouldFail("UPID:node:1:2:ZZZZ:qmstart:100:root@pam:")));

        void TryParse_WhenProxmoxUpid_ShouldExtractNodeTypeIdUserAndStart()
        {
            const string value = "UPID:pve-node-02:0003A1B2:01C2D3E4:66F0A1B0:qmigrate:103:wilco@pve!wilco:";

            Assert.That(Upid.TryParse(value, out var upid), Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(upid!.Node, Is.EqualTo("pve-node-02"));
                Assert.That(upid.Type, Is.EqualTo("qmigrate"));
                Assert.That(upid.Id, Is.EqualTo("103"));
                Assert.That(upid.User, Is.EqualTo("wilco@pve!wilco"));
                Assert.That(upid.StartTime, Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(0x66F0A1B0)));
            });
        }

        // Each folder browsed in "Files of a backup" leaves a PBS "reader" session closed without finishing
        // the protocol ("connection error"), recorded as failed at 0 s; it no longer is, a real failure of another task still is.
        void TaskStateMapper_FromListStatus_WhenAPbsReaderSessionIsClosedByItsClient_ShouldNotBeAnError() =>
            Assert.Multiple(() =>
            {
                Assert.That(TaskStateMapper.FromListStatus("connection error: connection closed", 1_791_400_000, "reader"), Is.EqualTo(TaskState.Ok));
                Assert.That(TaskStateMapper.FromListStatus("connection error: connection closed", 1_791_400_000, "verify"), Is.EqualTo(TaskState.Error));
                Assert.That(TaskStateMapper.FromListStatus("RUNNING", 1_791_400_000, "reader"), Is.EqualTo(TaskState.Running));
                Assert.That(TaskStateMapper.From("stopped", "connection error", "reader"), Is.EqualTo(TaskState.Ok));
            });

        void TaskStateMapper_From_ShouldMapExitStatus(string status, string? exit, TaskState expected) =>
            Assert.That(TaskStateMapper.From(status, exit), Is.EqualTo(expected));

        void TaskStateMapper_FromListStatus_WhenNoEndTime_ShouldBeRunning() =>
            Assert.That(TaskStateMapper.FromListStatus(null, null), Is.EqualTo(TaskState.Running));

        // /nodes/{n}/tasks?source=all (pve-manager Tasks.pm): a running task carries "RUNNING" and the current time as its end.
        void TaskStateMapper_FromListStatus_WhenNodeListMarksRunningWithEndTime_ShouldBeRunning(string status) =>
            Assert.That(TaskStateMapper.FromListStatus(status, 1_791_400_000), Is.EqualTo(TaskState.Running));

        void TaskStateMapper_FromListStatus_WhenFinished_ShouldMapExitStatus(string status, TaskState expected) =>
            Assert.That(TaskStateMapper.FromListStatus(status, 1_791_400_000), Is.EqualTo(expected));

        void TryParse_WhenInvalid_ShouldFail(string? value) => Assert.That(Upid.TryParse(value, out _), Is.False);
    }

    [Test]
    public void TryParse_WhenTheStartTimeIsBeyondYear9999_ShouldFailWithoutException() =>
        Assert.That(Upid.TryParse("UPID:pve1:00000001:00000001:FFFFFFFFFFFF:qmstart:100:root@pam:", out _), Is.False);
}
