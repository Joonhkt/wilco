using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Http;
using Wilco.Api.Middleware;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     The prefix of the Logs page reads never comes from the caller: otherwise its repeated writes would be throttled in the audit and
///     folded into a "log reading" line.
/// </summary>
[TestFixture]
public sealed class CorrelationIdMiddlewareTests
{
    private static async Task<string> ChosenAsync(string? sent)
    {
        var context = new DefaultHttpContext();
        if (sent is not null)
            context.Request.Headers["X-Correlation-ID"] = sent;
        await new CorrelationIdMiddleware(_ => Task.CompletedTask).InvokeAsync(context);
        return (string)context.Items["CorrelationId"]!;
    }

    [Test]
    public async Task ReceivedIdWithLogsPrefix_IsReplaced()
    {
        var chosen = await ChosenAsync(AuditLogsRead.NewId(Guid.NewGuid()));

        Assert.That(AuditLogsRead.IsRead(chosen), Is.False);
    }

    [Test]
    public async Task ReceivedIdWithoutLogsPrefix_IsKept()
    {
        Assert.That(await ChosenAsync("semaphore-42"), Is.EqualTo("semaphore-42"));
    }

    [Test]
    public void ShouldWrite_WhenTheActionIsNotALogsRead_ShouldNeverThrottle()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(JournauxSettings.AuditReadMinutes).Returns(60);
        var services = new ServiceCollection().AddSingleton(settings).BuildServiceProvider();
        var throttle = new AuditReadThrottle(services, TimeProvider.System);
        var id = AuditLogsRead.NewId(Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(throttle.ShouldWrite("u1", id, AuditActions.Reboot, AuditEntityTypes.VirtualMachine, "100", "dc1", true), Is.True);
            Assert.That(throttle.ShouldWrite("u1", id, AuditActions.Reboot, AuditEntityTypes.VirtualMachine, "100", "dc1", true), Is.True, "un redémarrage répété reste écrit");
            Assert.That(throttle.ShouldWrite("u1", id, AuditActions.GuestCommand, AuditEntityTypes.VirtualMachine, "100", "dc1", true), Is.True);
            Assert.That(throttle.ShouldWrite("u1", id, AuditActions.GuestCommand, AuditEntityTypes.VirtualMachine, "100", "dc1", true), Is.False, "la lecture répétée est freinée");
        });
    }
}
