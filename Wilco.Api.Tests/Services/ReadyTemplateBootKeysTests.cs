using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Enter key sent at boot of a Windows 11 VM from the ready-to-use template: once per instant, a failure does not stop the next
/// ones.</summary>
[TestFixture]
public sealed class ReadyTemplateBootKeysTests
{
    private static readonly TimeSpan[] _Times = [TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(2), TimeSpan.FromMilliseconds(3), TimeSpan.FromMilliseconds(4)];

    [Test]
    public async Task SendBootKeysAsync_WhenFourTimes_ShouldSendFourKeys()
    {
        var sent = 0;

        var count = await ReadyTemplateService.SendBootKeysAsync(_Times, TimeProvider.System, _ => { sent++; return Task.CompletedTask; }, NullLogger.Instance,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(sent, Is.EqualTo(4));
            Assert.That(count, Is.EqualTo(4));
        });
    }

    [Test]
    public async Task SendBootKeysAsync_WhenNoTimes_ShouldSendNothing()
    {
        var sent = 0;

        var count = await ReadyTemplateService.SendBootKeysAsync([], TimeProvider.System, _ => { sent++; return Task.CompletedTask; }, NullLogger.Instance,
            CancellationToken.None);

        Assert.That((sent, count), Is.EqualTo((0, 0)));
    }

    [Test]
    public async Task SendBootKeysAsync_WhenOneKeyFails_ShouldStillSendTheOthers()
    {
        var calls = 0;

        var count = await ReadyTemplateService.SendBootKeysAsync(_Times, TimeProvider.System,
            _ => ++calls == 1 ? throw ApiException.InvalidState("VM 9071 not running") : Task.CompletedTask, NullLogger.Instance, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(calls, Is.EqualTo(4));
            Assert.That(count, Is.EqualTo(3));
        });
    }

    [Test]
    public void SendBootKeysAsync_WhenEveryKeyFails_ShouldThrowTheLastRefusal() =>
        Assert.That(async () => await ReadyTemplateService.SendBootKeysAsync(_Times, TimeProvider.System,
            _ => throw ApiException.InvalidState("armement requis"), NullLogger.Instance, CancellationToken.None), Throws.TypeOf<ApiException>());
}
