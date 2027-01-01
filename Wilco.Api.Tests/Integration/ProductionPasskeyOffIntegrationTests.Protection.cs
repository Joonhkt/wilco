using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Production by passkey: taking a datacenter out of production is signed for that change; a passkey used for something else opens nothing more.</summary>
public sealed partial class ProductionPasskeyOffIntegrationTests
{
    [TestCase("/api/datacenters")]
    [TestCase("/api/pbs")]
    public async Task Update_WhenLeavingProductionWithoutASignatureForIt_ShouldRefuseEvenAfterASignedGesture(string path)
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        await TurnOnAsync(factory);
        await AddTesterPasskeyAsync(factory);
        var form = path == "/api/pbs"
            ? ApiFactory.FakePbsServer("PBS " + Guid.NewGuid().ToString("N")[..6], DatacenterProtection.Production)
            : ApiFactory.FakeDatacenter("DC " + Guid.NewGuid().ToString("N")[..6]);
        var created = await (await client.PostAsJsonAsync(path, form)).Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        Assert.That(created?.Success, Is.True, created?.Error?.Message);
        var id = created!.Data!.Id;
        var other = await ApiFactory.CreateDatacenterAsync(client);
        await SignScopeAsync(client, id, new PasskeyScopeRequest { Gestures = ["1111"], Targets = ["qemu/104"], Count = 1 });

        var lowered = JsonSerializer.SerializeToNode(form with { TokenSecret = null, Protection = DatacenterProtection.Test }, ApiFactory.Json)!.AsObject();
        var unsigned = await client.PutAsJsonAsync($"{path}/{id}", lowered);
        var elsewhere = await LowerAsync(client, path, id, lowered, await TryChallengeAsync(client, other.Id));
        var kept = await ProtectionAsync(factory, id);
        var defi = await TryChallengeAsync(client, id);
        var signed = await LowerAsync(client, path, id, lowered, defi);
        var after = await ProtectionAsync(factory, id);

        Assert.Multiple(() =>
        {
            Assert.That(unsigned.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "un démarrage signé n'ouvre pas ce changement");
            Assert.That(elsewhere.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "signature donnée pour un autre datacenter");
            Assert.That(kept, Is.EqualTo(DatacenterProtection.Production));
            Assert.That(signed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after, Is.EqualTo(DatacenterProtection.Test));
        });
    }

    [Test]
    public async Task Import_WhenItWouldTakeAProductionOut_ShouldRefuseTheFile()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        await TurnOnAsync(factory);
        var dc = await ApiFactory.CreateDatacenterAsync(client);

        var kept = await VerifyAsync(client, dc, DatacenterProtection.Production);
        var lowered = await VerifyAsync(client, dc, DatacenterProtection.Test);

        Assert.That((kept.StatusCode, lowered.StatusCode), Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.BadRequest)),
            await kept.Content.ReadAsStringAsync());
    }

    [Test]
    public async Task Arm_WhenOnlyTheConsoleIsSigned_ShouldNotArmTheWrites()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        await TurnOnAsync(factory);
        await AddTesterPasskeyAsync(factory);
        var dc = await ApiFactory.CreateDatacenterAsync(client);
        var door = $"/api/datacenters/{dc.Id}/guests/100/console/passkey";

        var defi = await ChallengeAsync(client, door + "/challenge", new ConsolePasskeyRequest { Modes = [ConsoleMode.Vnc] });
        var signed = await client.PostAsJsonAsync(door, new PasskeyResponseRequest { ChallengeId = defi.ChallengeId, Response = Simulated(defi.Options) });
        var read = await client.GetFromJsonAsync<ApiResponse<DatacenterDto>>($"/api/datacenters/{dc.Id}", ApiFactory.Json);

        Assert.That((signed.StatusCode, read!.Data!.Arming.IsArmed), Is.EqualTo((HttpStatusCode.OK, false)), "les écritures demandent toujours leur signature");
    }

    private static async Task SignScopeAsync(HttpClient client, string datacenterId, PasskeyScopeRequest scope)
    {
        var defi = await ChallengeAsync(client, $"/api/datacenters/{datacenterId}/arming/passkey/challenge", scope);
        var signed = await client.PostAsJsonAsync($"/api/datacenters/{datacenterId}/arming/passkey",
            new PasskeyResponseRequest { ChallengeId = defi.ChallengeId, Response = Simulated(defi.Options) });
        Assert.That(signed.StatusCode, Is.EqualTo(HttpStatusCode.OK), await signed.Content.ReadAsStringAsync());
    }

    private static async Task<PasskeyChallengeDto?> TryChallengeAsync(HttpClient client, string datacenterId)
    {
        var response = await client.PostAsync($"/api/datacenters/{datacenterId}/protection/challenge", null);
        return response.IsSuccessStatusCode ? (await response.Content.ReadFromJsonAsync<ApiResponse<PasskeyChallengeDto>>(ApiFactory.Json))!.Data : null;
    }

    private static Task<HttpResponseMessage> LowerAsync(HttpClient client, string path, string id, JsonObject form, PasskeyChallengeDto? defi)
    {
        var body = (JsonObject)form.DeepClone();
        if (defi is not null)
            body["signature"] = new JsonObject { ["challengeId"] = defi.ChallengeId, ["response"] = Simulated(defi.Options) };
        return client.PutAsJsonAsync($"{path}/{id}", body);
    }

    private static async Task<DatacenterProtection> ProtectionAsync(ApiFactory factory, string id) =>
        (await factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(id, CancellationToken.None)
         ?? await factory.Services.GetRequiredService<IPbsServerRepository>().GetAsync(id, CancellationToken.None))!.Protection;

    private static Task<HttpResponseMessage> VerifyAsync(HttpClient client, DatacenterDto dc, DatacenterProtection protection)
    {
        var manifest = new ConfigurationManifest
        {
            AppVersion = BuildVersion.Of(typeof(ConfigurationTransferService).Assembly), Secrets = ConfigurationSecrets.Excluded,
            Parts = [new ConfigurationPartInfo(ConfigurationParts.Datacenters, ConfigurationParts.FileOf(ConfigurationParts.Datacenters), 1)]
        };
        var rows = new JsonObject { ["Endpoints"] = new JsonArray(new JsonObject { ["Id"] = dc.Id, ["Name"] = dc.Name, ["ApiUrl"] = dc.ApiUrl, ["TokenSecret"] = "", ["Protection"] = (int)protection }) };
        return client.PostAsJsonAsync("/api/configuration/verifier", new ConfigurationImportRequest
        {
            ContentBase64 = Convert.ToBase64String(ConfigurationPackage.Write(manifest, new Dictionary<string, JsonObject> { [ConfigurationParts.Datacenters] = rows })),
            Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Datacenters] = ConfigurationImportMode.Merge }
        }, ApiFactory.Json);
    }
}
