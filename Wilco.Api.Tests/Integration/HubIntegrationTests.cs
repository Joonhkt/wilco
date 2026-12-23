using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

namespace Wilco.Api.Tests.Integration;

/// <summary>The frontend only sees tasks progress through the hub: the state must reach it, enums included.</summary>
[TestFixture]
public sealed class HubIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Hub_WhenGuestStarted_ShouldPushTaskRunningThenOkAndInventoryChanged()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);

        var updates = new ConcurrentQueue<TaskDto>();
        var inventory = new ConcurrentQueue<string>();
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(client.BaseAddress!, HubMethods.HubPath), options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
            })
            .Build();
        hub.On<TaskDto>(HubMethods.TaskUpdated, updates.Enqueue);
        hub.On<string>(HubMethods.InventoryChanged, inventory.Enqueue);
        await hub.StartAsync();

        var response = await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/111/power", new PowerRequest { Action = PowerAction.Start });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        var upid = body.Data!.Upid!;

        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline && !updates.Any(u => u.Upid == upid && u.IsFinished))
            await Task.Delay(100);

        var mine = updates.Where(u => u.Upid == upid).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(mine.First().State, Is.EqualTo(TaskState.Running));
            Assert.That(mine.Last().State, Is.EqualTo(TaskState.Ok));
            Assert.That(mine.Last().RequestedBy, Is.EqualTo("tester@example.com"));
            Assert.That(mine.Last().Description, Does.Contain("old-crm"));
            Assert.That(inventory, Does.Contain(dc.Id));
        });
    }

    [Test]
    public async Task Hub_WhenCalledWithAPersonalToken_ShouldRefuseItWithAReason()
    {
        var factory = await _Hosts.GetAsync();
        using var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "hub", Days = 7, Scope = global::Entities.Services.ApiTokenScopes.WriteAll });
        var token = (await created.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json))!.Data!.Token;
        using var byToken = factory.CreateClient();
        byToken.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var refused = await byToken.PostAsync($"{HubMethods.HubPath}/negotiate?negotiateVersion=1", null);
        var body = await refused.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);
        var person = await client.PostAsync($"{HubMethods.HubPath}/negotiate?negotiateVersion=1", null);
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(client.BaseAddress!, HubMethods.HubPath), options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();
        var start = await Assert.CatchAsync<HttpRequestException>(() => hub.StartAsync());

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(body?.Error?.Message, Is.EqualTo(Messages.Error_ApiToken_NoHub));
            Assert.That(person.StatusCode, Is.EqualTo(HttpStatusCode.OK), "la connexion de l'interface reste ouverte");
            Assert.That(start?.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }
}
