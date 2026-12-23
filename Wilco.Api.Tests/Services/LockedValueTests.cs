using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class LockedValueTests
{
    [Test]
    public async Task Update_WhenManyStepsAppendAtTheSameTime_ShouldKeepEveryAnswer()
    {
        // "Skip this VM" answered for several VMs at the same time (parallel migrations): no answer lost.
        var request = new LockedValue<IReadOnlyList<int>>([]);

        await Task.WhenAll(Enumerable.Range(1, 500).Select(vmId => Task.Run(() => request.Update(ids => [.. ids, vmId]))));

        Assert.That(request.Value.Order(), Is.EqualTo(Enumerable.Range(1, 500)));
    }
}
