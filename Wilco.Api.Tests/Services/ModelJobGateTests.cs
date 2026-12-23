using Entities.Models;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Refreshing a template twice in a row: the second job is refused while the first one runs.</summary>
[TestFixture]
public sealed class ModelJobGateTests
{
    private static JobDto Job(string id, JobState state = JobState.Running) =>
        new() { Id = id, Tool = ToolIds.CloudModel, Title = "t", DatacenterId = "dc", DatacenterName = "DC", RequestedBy = "x", State = state };

    [Test]
    public async Task RunAsync_WhenTheSameModelIsStartedTwice_ShouldRefuseTheSecondWhileTheFirstRuns()
    {
        var datacenter = new DatacenterRecord { Id = "dc", Name = "DC", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };
        var jobs = Substitute.For<IJobRunner>();
        jobs.GetRecent().Returns([Job("j1")]);
        var gate = new ModelJobGate();
        var starts = 0;

        await gate.RunAsync(jobs, datacenter, 9000, () => { starts++; return Task.FromResult(Job("j1")); });
        var second = await Assert.ThrowsAsync<ApiException>(() => gate.RunAsync(jobs, datacenter, 9000, () => { starts++; return Task.FromResult(Job("j2")); }));
        await gate.RunAsync(jobs, datacenter, 9001, () => { starts++; return Task.FromResult(Job("j3")); });
        jobs.GetRecent().Returns([Job("j1", JobState.Ok)]);
        await gate.RunAsync(jobs, datacenter, 9000, () => { starts++; return Task.FromResult(Job("j4")); });

        Assert.Multiple(() =>
        {
            Assert.That(second!.Code, Is.EqualTo(ApiErrorCodes.Conflict));
            Assert.That(starts, Is.EqualTo(3), "un autre modèle, ou le premier fini : permis");
        });
    }
}
