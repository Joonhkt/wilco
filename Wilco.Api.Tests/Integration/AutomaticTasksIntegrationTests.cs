using System.Net;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>"Allow the automatic tasks", through its door: nothing starts by itself on an access just added.</summary>
[TestFixture]
[Category("Integration")]
public sealed class AutomaticTasksIntegrationTests
{
    [Test]
    public async Task Allow_WhenADatacenterIsJustAdded_ShouldBeWhatLetsWilcoActAloneThere()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var added = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var points = factory.Services.GetRequiredService<IDatacenterRepository>();
        async Task<bool> IsAutomaticAsync() => (await points.GetAutomaticAsync(CancellationToken.None)).Any(d => d.Id == added.Id);
        async Task<bool> HasAccountsAsync() => (await points.GetWithAccountsAsync(CancellationToken.None)).Any(d => d.Id == added.Id);

        Assert.That((added.AutomaticWaiting, await IsAutomaticAsync(), await HasAccountsAsync()), Is.EqualTo((true, false, false)));

        await points.KeepAccountsAsync(added.Id, CancellationToken.None);
        Assert.That((await IsAutomaticAsync(), await HasAccountsAsync()), Is.EqualTo((false, true)), "the accounts asked for by a person, the rest waits");

        // The second click finds nothing left to allow.
        for (var click = 0; click < 2; click++)
            Assert.That((await ApiFactory.AllowAutomaticTasksAsync(client, added.Id)).AutomaticWaiting, Is.False);
        Assert.That((await client.GetDataAsync<DatacenterDto>($"/api/datacenters/{added.Id}")).AutomaticWaiting, Is.False);
        Assert.That(await IsAutomaticAsync(), Is.True);
        var audit = await client.GetDataAsync<AuditPage>($"/api/audit?action={AuditActions.Update}&datacenterId={added.Id}");
        Assert.That(audit.Items, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Delete_WhenThePbsStillWaits_ShouldLeaveNothingBehind()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var added = await client.PostDataAsync<DatacenterDto>("/api/pbs", ApiFactory.FakePbsServer());
        var points = factory.Services.GetRequiredService<IPbsServerRepository>();
        Assert.That((await points.GetAutomaticWaitsAsync(CancellationToken.None)).ContainsKey(added.Id), Is.True);

        Assert.That((await client.DeleteAsync($"/api/pbs/{added.Id}")).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        Assert.That(await points.GetAutomaticWaitsAsync(CancellationToken.None), Is.Empty);
    }
}
