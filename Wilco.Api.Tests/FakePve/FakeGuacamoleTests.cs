using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     Fake Guacamole for writes, in the format of the Guacamole 1.5 REST API: identifier returned at creation, 204 for an update,
///     a deletion or permissions, <c>{message, type}</c> errors (duplicate name, unknown account, read-only source).
/// </summary>
[TestFixture]
public sealed class FakeGuacamoleTests
{
    private WebApplication _App = null!;
    private FakeGuacamoleState _State = null!;
    private HttpClient _Client = null!;
    private string _Token = "";

    private static string Connections => $"/guacamole/api/session/data/{FakeGuacamoleState.DataSource}/connections";

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        var options = new FakeServicesOptions { SmtpPort = -1 };
        _App = FakeServicesApp.Build(options, configure: builder => builder.WebHost.UseTestServer());
        await _App.StartAsync();
        _State = _App.Services.GetRequiredService<FakeGuacamoleState>();
        _Client = _App.GetTestServer().CreateClient();
        using var login = await _Client.PostAsync("/guacamole/api/tokens", new FormUrlEncodedContent([
            KeyValuePair.Create("username", options.GuacamoleUser), KeyValuePair.Create("password", options.GuacamolePassword)
        ]));
        _Token = JsonNode.Parse(await login.Content.ReadAsStringAsync())!["authToken"]!.GetValue<string>();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _App.DisposeAsync();
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("Connection_WhenCreatedUpdatedThenDeleted_ShouldAnswerLikeGuacamole", Connection_WhenCreatedUpdatedThenDeleted_ShouldAnswerLikeGuacamole),
            ("Connection_WhenNameIsTakenOrAttributesAreMissingOrSourceIsReadOnly_ShouldRefuse", Connection_WhenNameIsTakenOrAttributesAreMissingOrSourceIsReadOnly_ShouldRefuse),
            ("Permissions_ShouldGiveAndTakeReadToAKnownAccountOnly", Permissions_ShouldGiveAndTakeReadToAKnownAccountOnly),
            ("Permissions_WhenAccountOfTheDemoCompanyDomain_ShouldGiveRead", Permissions_WhenAccountOfTheDemoCompanyDomain_ShouldGiveRead));

        async Task Connection_WhenCreatedUpdatedThenDeleted_ShouldAnswerLikeGuacamole()
        {
            using var created = await SendAsync(HttpMethod.Post, Connections, Body("labo-vm-1 (test, abc123)", "172.21.30.12"));
            var connection = JsonNode.Parse(await created.Content.ReadAsStringAsync())!;
            var id = connection["identifier"]!.GetValue<string>();
            var listed = JsonNode.Parse(await _Client.GetStringAsync($"{Connections}?token={_Token}"))![id];
            using var updated = await SendAsync(HttpMethod.Put, $"{Connections}/{id}", Body("labo-vm-1 (test, abc123)", "172.21.30.40"));
            var hostname = _State.ConnectionParameters(id)!["hostname"];
            var named = _State.ConnectionNames[id];
            var page = await _Client.GetStringAsync("/guacamole/");
            using var read = await _Client.GetAsync($"{Connections}/{id}?token={_Token}");
            using var deleted = await SendAsync(HttpMethod.Delete, $"{Connections}/{id}", null);
            using var again = await SendAsync(HttpMethod.Delete, $"{Connections}/{id}", null);
            var error = JsonNode.Parse(await again.Content.ReadAsStringAsync())!;

            Assert.Multiple(() =>
            {
                Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(connection["parentIdentifier"]!.GetValue<string>(), Is.EqualTo(_State.LaboGroupId));
                Assert.That(connection["parameters"], Is.Null, "les paramètres ne sont jamais rendus");
                Assert.That(listed?["name"]!.GetValue<string>(), Is.EqualTo("labo-vm-1 (test, abc123)"), "connexion créée listée");
                Assert.That(named, Is.EqualTo("labo-vm-1 (test, abc123)"));
                Assert.That(page, Does.Contain($"\"{id}\":\"labo-vm-1 (test, abc123)\""), "nommée par la page « Faux Guacamole »");
                Assert.That(_State.ConnectionNames.ContainsKey(id), Is.False, "supprimée");
                Assert.That(updated.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
                Assert.That(hostname, Is.EqualTo("172.21.30.40"));
                Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
                Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
                Assert.That(error["type"]!.GetValue<string>(), Is.EqualTo("NOT_FOUND"));
                Assert.That(error["message"]!.GetValue<string>(), Is.EqualTo($"Not found: \"{id}\""));
            });
        }

        async Task Connection_WhenNameIsTakenOrAttributesAreMissingOrSourceIsReadOnly_ShouldRefuse()
        {
            using var first = await SendAsync(HttpMethod.Post, Connections, Body("doublon", "172.21.30.12"));
            using var duplicate = await SendAsync(HttpMethod.Post, Connections, Body("doublon", "172.21.30.13"));
            var duplicateError = JsonNode.Parse(await duplicate.Content.ReadAsStringAsync())!;
            var withoutAttributes = Body("sans-attributs", "172.21.30.14");
            withoutAttributes.Remove("attributes");
            using var missing = await SendAsync(HttpMethod.Post, Connections, withoutAttributes);
            using var shared = await SendAsync(HttpMethod.Post, "/guacamole/api/session/data/mysql-shared/connections", Body("partagee", "172.21.30.15"));
            using var unknownGroup = await SendAsync(HttpMethod.Post, Connections, Body("ailleurs", "172.21.30.16", parent: "404"));
            using var noToken = await _Client.PostAsync(Connections, new StringContent(Body("x", "1.2.3.4").ToJsonString(), Encoding.UTF8, "application/json"));

            Assert.Multiple(() =>
            {
                Assert.That(duplicate.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That(duplicateError["message"]!.GetValue<string>(), Is.EqualTo("The connection \"doublon\" already exists."));
                Assert.That(duplicateError["type"]!.GetValue<string>(), Is.EqualTo("BAD_REQUEST"));
                Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError), "Guacamole lit les attributs à chaque écriture");
                Assert.That(shared.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "source partagée en lecture seule");
                Assert.That(unknownGroup.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That(noToken.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            });
        }

        async Task Permissions_ShouldGiveAndTakeReadToAKnownAccountOnly()
        {
            using var created = await SendAsync(HttpMethod.Post, Connections, Body("permissions", "172.21.30.20"));
            var id = JsonNode.Parse(await created.Content.ReadAsStringAsync())!["identifier"]!.GetValue<string>();
            var users = $"/guacamole/api/session/data/{FakeGuacamoleState.DataSource}/users";

            using var granted = await SendAsync(HttpMethod.Patch, $"{users}/{Uri.EscapeDataString("julie.martin@example.com")}/permissions", Patch("add", id));
            var readable = _State.ReadableBy("julie.martin@example.com");
            using var revoked = await SendAsync(HttpMethod.Patch, $"{users}/{Uri.EscapeDataString("julie.martin@example.com")}/permissions", Patch("remove", id));
            using var unknown = await SendAsync(HttpMethod.Patch, $"{users}/inconnu/permissions", Patch("add", id));
            using var badPath = await SendAsync(HttpMethod.Patch, $"{users}/demo%40local/permissions",
                new JsonArray(new JsonObject { ["op"] = "add", ["path"] = "/systemPermissions", ["value"] = "ADMINISTER" }));

            Assert.Multiple(() =>
            {
                Assert.That(granted.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
                Assert.That(readable, Does.Contain(id));
                Assert.That(revoked.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
                Assert.That(_State.ReadableBy("julie.martin@example.com"), Has.None.EqualTo(id));
                Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "compte inconnu");
                Assert.That(badPath.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            });
        }

        async Task Permissions_WhenAccountOfTheDemoCompanyDomain_ShouldGiveRead()
        {
            using var created = await SendAsync(HttpMethod.Post, Connections, Body("annuaire", "172.21.30.21"));
            var id = JsonNode.Parse(await created.Content.ReadAsStringAsync())!["identifier"]!.GetValue<string>();
            var presenter = "claire.dubois@" + FakeGuacamoleState.DemoDomain;

            using var granted = await SendAsync(HttpMethod.Patch,
                $"/guacamole/api/session/data/{FakeGuacamoleState.DataSource}/users/{Uri.EscapeDataString(presenter)}/permissions", Patch("add", id));

            Assert.Multiple(() =>
            {
                Assert.That(granted.StatusCode, Is.EqualTo(HttpStatusCode.NoContent), "Guacamole branché sur l'annuaire de la société");
                Assert.That(_State.ReadableBy(presenter), Does.Contain(id));
            });
        }
    }

    private JsonObject Body(string name, string host, string? parent = null) => new()
    {
        ["parentIdentifier"] = parent ?? _State.LaboGroupId,
        ["name"] = name,
        ["protocol"] = "rdp",
        ["parameters"] = new JsonObject { ["hostname"] = host, ["port"] = "3389", ["username"] = @".\Administrateur", ["password"] = "secret" },
        ["attributes"] = new JsonObject { ["max-connections"] = "", ["max-connections-per-user"] = "" }
    };

    private static JsonArray Patch(string op, string id) => new(new JsonObject { ["op"] = op, ["path"] = "/connectionPermissions/" + id, ["value"] = "READ" });

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, JsonNode? body)
    {
        var request = new HttpRequestMessage(method, $"{path}?token={_Token}");
        if (body is not null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return _Client.SendAsync(request);
    }
}
