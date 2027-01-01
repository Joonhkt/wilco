using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>Failure of the fake Proxmox itself (task effect or handler throwing an unexpected exception): task or response in error, no raw exception.</summary>
[TestFixture]
public sealed class FakePveFailureTests
{
    private const string Token = "wilco@pve!wilco";
    private const string Secret = "11111111-2222-3333-4444-555555555555";

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("Tick_WhenATaskEffectThrowsAnyException_ShouldFailThatTaskOnlyAndNameTheException", () => { Tick_WhenATaskEffectThrowsAnyException_ShouldFailThatTaskOnlyAndNameTheException(); return Task.CompletedTask; }),
            ("AnswerOptions_WhenTheServerStarts_ShouldAlreadyBeComplete", () => { AnswerOptions_WhenTheServerStarts_ShouldAlreadyBeComplete(); return Task.CompletedTask; }),
            ("Request_WhenAHandlerThrowsAnyException_ShouldAnswer500NamingTheException", Request_WhenAHandlerThrowsAnyException_ShouldAnswer500NamingTheException));

        void Tick_WhenATaskEffectThrowsAnyException_ShouldFailThatTaskOnlyAndNameTheException()
        {
            var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });
            var broken = state.NewTask("pve-node-01", "qmstart", "100", () => throw new InvalidCastException("effet cassé"), "démarrage", TimeSpan.Zero);
            var fine = state.NewTask("pve-node-01", "qmstart", "101", () => { }, "démarrage", TimeSpan.Zero);

            Assert.DoesNotThrow(() => state.Resources(), "la lecture suivante ne plante pas");
            var failed = state.TaskStatus("pve-node-01", broken);
            var ok = state.TaskStatus("pve-node-01", fine);

            Assert.Multiple(() =>
            {
                Assert.That(failed["status"], Is.EqualTo("stopped"));
                Assert.That((string?)failed["exitstatus"], Does.Contain("InvalidCastException").And.Contain("effet cassé"));
                Assert.That(ok["exitstatus"], Is.EqualTo("OK"), "les autres tâches ne sont pas touchées");
            });
        }

        // Completed at the first answer otherwise: two first answers at once, one of them failed (seen once in the full suite).
        void AnswerOptions_WhenTheServerStarts_ShouldAlreadyBeComplete()
        {
            var options = typeof(FakePveApp).Assembly.GetType("Wilco.FakePve.FakeJson")!.GetFields().Select(f => f.GetValue(null)).OfType<JsonSerializerOptions>().ToList();

            Assert.That(options, Has.Count.EqualTo(2).And.All.Property(nameof(JsonSerializerOptions.IsReadOnly)).True);
        }

        async Task Request_WhenAHandlerThrowsAnyException_ShouldAnswer500NamingTheException()
        {
            var app = FakePveApp.Build(new FakePveOptions { ClusterName = "pve-test", TokenId = Token, TokenSecret = Secret, Seed = 1 },
                configure: builder => builder.WebHost.UseTestServer());
            await using var _ = app;
            ((IEndpointRouteBuilder)app).MapGet("/api2/json/nodes/pve-node-01/boom", (Func<string>)(() => throw new InvalidCastException("boom")));
            await app.StartAsync();
            using var client = app.GetTestClient();
            client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"PVEAPIToken={Token}={Secret}");

            var response = await client.GetAsync("/api2/json/nodes/pve-node-01/boom");
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();

            Assert.Multiple(() =>
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError));
                Assert.That(body.GetProperty("message").GetString(), Does.Contain("InvalidCastException").And.Contain("boom"));
            });
        }
    }
}
