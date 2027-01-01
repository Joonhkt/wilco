using System.Collections.Concurrent;
using Entities.Models;
using Entities.Resources;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>The connection badge of a PBS that a module serves: what the module reads, never what the PBS answers to wilco itself.</summary>
public sealed partial class ModuleServersIntegrationTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task Badge_WhenTheModuleServesThePbs_ShouldBeWhatTheModuleReads(bool isErased)
    {
        var record = await DeclaredHereAsync("pbs");
        Assert.That((await LinkedByHandAsync("pbs", record, r => r with { ForgetSecret = isErased })).Data?.SecretForgotten, Is.EqualTo(isErased));
        var direct = DirectRequests();

        var badge = await BadgeAsync();

        Assert.Multiple(() =>
        {
            Assert.That((badge.State, badge.Reason, badge.Version, badge.DatastoreCount > 0), Is.EqualTo((InfraState.Up, (string?)null, "4.0", true)));
            Assert.That(badge.LatencyMs, Is.Not.Null);
            Assert.That(direct, Is.Empty, "nothing is asked of the PBS itself");
        });
    }

    [Test]
    public async Task Badge_WhenNoModuleServesThePbs_ShouldBeWhatThePbsAnswers()
    {
        await DeclaredHereAsync("pbs");
        _Far.Orders.Clear();
        var direct = DirectRequests();

        var badge = await BadgeAsync();

        Assert.That((badge.State, badge.LatencyMs is not null), Is.EqualTo((InfraState.Up, true)), badge.Reason);
        Assert.That(direct, Has.Some.EndsWith("/version"));
        Assert.That(_Far.Orders, Is.Empty);
    }

    // Nothing is known of the PBS then: neither its token nor its availability is to blame.
    [TestCase(false)]
    [TestCase(true)]
    public async Task Badge_WhenTheModuleIsSilentOrGone_ShouldSayTheModuleNotThePbs(bool isGone)
    {
        var record = await SecretLessAsync();
        var direct = DirectRequests();
        Assert.That((await BadgeAsync()).State, Is.EqualTo(InfraState.Up));

        await Links.Hub.ClosedAsync(_Far.Session, CancellationToken.None);
        if (isGone)
            await Links.RemoveAsync(_Module);
        InfraStatusDto badge;
        var passes = 0;
        do
            badge = await BadgeAsync();
        while (badge.State != InfraState.Down && ++passes < 20);

        var issue = badge.Issues.Single();
        await using var db = await _Api.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var outages = await db.AvailabilitySpans.CountAsync(s => s.OwnerId == record && s.State == AvailabilityState.Down);
        Assert.Multiple(() =>
        {
            Assert.That((badge.State, issue.Kind, issue.Text), Is.EqualTo((InfraState.Down, ConnectivityIssueKind.ModuleUnreachable, Messages.Connectivity_Short_ModuleUnreachable)));
            Assert.That(issue.Detail, Does.Contain(isGone ? Messages.Error_Module_RecordLeft.Split('{')[0] : Messages.Error_Module_Unreachable));
            Assert.That(outages, Is.Zero, "no outage of the PBS is counted");
            Assert.That(direct, Is.Empty);
        });
    }

    [TestCase("no-right", ConnectivityIssueKind.TokenRefused)]
    [TestCase("certificate", ConnectivityIssueKind.CertificateRefused)]
    [TestCase("unreachable", ConnectivityIssueKind.Unreachable)]
    public async Task Badge_WhenTheModuleCannotReadThePbs_ShouldSayWhy(string code, ConnectivityIssueKind kind)
    {
        await SecretLessAsync();
        _Far.Failing["server.status"] = code;
        InfraStatusDto badge;
        var passes = 0;
        do
            badge = await BadgeAsync();
        while (badge.State != InfraState.Down && ++passes < 20);

        Assert.That((badge.State, badge.Issues.Single().Kind), Is.EqualTo((InfraState.Down, kind)), badge.Reason);
    }

    /// <summary>One more check, then the badge as the header reads it.</summary>
    private async Task<InfraStatusDto> BadgeAsync()
    {
        await _Api.Services.GetRequiredService<IConnectivityService>().CheckAllAsync(CancellationToken.None);
        return (await SendAsync<IReadOnlyList<InfraStatusDto>>(HttpMethod.Get, "/api/connectivity")).Data!.Single(s => s.Kind == EndpointKind.Pbs);
    }

    /// <summary>Everything that wilco asks of the PBS itself, its version included.</summary>
    private ConcurrentQueue<string> DirectRequests()
    {
        var asked = new ConcurrentQueue<string>();
        _Api.Network.Tamper("/api2/json/", uri =>
        {
            if (uri.Host == "fake-pbs.test")
                asked.Enqueue(uri.AbsolutePath);
            return null;
        });
        return asked;
    }
}
