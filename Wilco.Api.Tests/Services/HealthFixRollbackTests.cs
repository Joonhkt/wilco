using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Rollback of a Health action: each restore is attempted, even when the previous one failed.</summary>
[TestFixture]
public sealed class HealthFixRollbackTests
{
    [Test]
    public async Task RetourArriereContinueApresUneErreurDArmement()
    {
        var done = new List<string>();
        var left = await HealthFixRollback.RunAllAsync(
        [
            ("n1", () => throw Wilco.Api.Exceptions.ApiException.Forbidden("armement expiré")),
            ("n2", () => { done.Add("n2"); return Task.CompletedTask; }),
            ("hôte", () => throw new InvalidOperationException("ssh coupé"))
        ]);

        Assert.Multiple(() =>
        {
            Assert.That(done, Is.EqualTo(new[] { "n2" }), "la remise en état suivante est tentée malgré l'échec de la première");
            Assert.That(left, Is.EqualTo(new[] { "n1", "hôte" }), "ce qui n'a pas été remis est dit");
        });
    }

    [Test]
    public async Task RunAllAsync_WhenEverythingIsPutBack_ShouldReportNothingLeft()
    {
        var left = await HealthFixRollback.RunAllAsync([("n1", () => Task.CompletedTask)]);

        Assert.That(left, Is.Empty);
    }

    [Test]
    public async Task RunAllAsync_WhenTheNodeRefusesTheCommand_ShouldSayItIsNotPutBack()
    {
        var left = await HealthFixRollback.RunAllAsync(
        [
            ("n1", () => Task.FromResult(new NodeSshRun(false, "code 1", null))),
            ("n2", () => Task.FromResult(new NodeSshRun(true, null, null)))
        ]);

        Assert.That(left, Is.EqualTo(new[] { "n1" }));
    }

    [Test]
    public async Task RunAllAsync_WhenAStepTimesOut_ShouldNotStopTheOthersAndSayWhichFailed()
    {
        var done = new List<string>();
        var left = await HealthFixRollback.RunAllAsync(
        [
            ("n1", () => throw new TaskCanceledException("délai SSH dépassé")),
            ("n2", () => { done.Add("n2"); return Task.CompletedTask; })
        ]);

        Assert.Multiple(() =>
        {
            Assert.That(done, Is.EqualTo(new[] { "n2" }));
            Assert.That(left, Is.EqualTo(new[] { "n1" }));
        });
    }
}
