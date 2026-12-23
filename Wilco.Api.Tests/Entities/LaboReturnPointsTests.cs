using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LaboReturnPointsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CanStart_WhenAllRunning_ShouldBeFalse", CanStart_WhenAllRunning_ShouldBeFalse),
            ("CanStop_WhenAllStopped_ShouldBeFalse", CanStop_WhenAllStopped_ShouldBeFalse),
            ("CanStartAndStop_WhenPartlyRunning_ShouldBothBeTrue", CanStartAndStop_WhenPartlyRunning_ShouldBothBeTrue));

        void CanStart_WhenAllRunning_ShouldBeFalse()
        {
            LaboVmDto[] vms = [new() { Status = "running" }, new() { Status = "running" }];

            Assert.That(LaboReturnPoints.CanStart(vms), Is.False);
            Assert.That(LaboReturnPoints.CanStop(vms), Is.True);
        }

        void CanStop_WhenAllStopped_ShouldBeFalse()
        {
            LaboVmDto[] vms = [new() { Status = "stopped" }, new() { Status = "stopped" }];

            Assert.That(LaboReturnPoints.CanStop(vms), Is.False);
            Assert.That(LaboReturnPoints.CanStart(vms), Is.True);
        }

        void CanStartAndStop_WhenPartlyRunning_ShouldBothBeTrue()
        {
            LaboVmDto[] vms = [new() { Status = "running" }, new() { Status = "stopped" }];

            Assert.That(LaboReturnPoints.CanStart(vms) && LaboReturnPoints.CanStop(vms), Is.True);
        }
    }
}
