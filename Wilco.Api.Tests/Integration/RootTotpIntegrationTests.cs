using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Health, "Set up root 2FA" through the API on the fake Proxmox: wrong code refused, arming required, TOTP and recovery codes
///     set through the SSH key, refusal when root already has a 2FA, neither the secret nor the codes in the audit.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class RootTotpIntegrationTests
{
    [Test]
    public async Task RootTotp_WhenArmedAndTheCodeIsRight_ShouldSetTotpAndRecoveryAndAuditWithoutSecrets()
    {
        await using var factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);
        Assert.That((await client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.PostAsync($"/api/node-ssh/test/{dc.Id}/pve-node-01", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.PostAsync("/api/health/refresh", null)).IsSuccessStatusCode, Is.True);
        var fix = await GetAsync<HealthFixDto>(client, $"/api/health/fix/{"account-2fa"}/-?target={dc.Id}");

        var secret = await PostAsync<RootTotpSecretDto>(client, $"/api/health/root-totp/secret?target={dc.Id}");
        var url = $"/api/health/root-totp?target={dc.Id}";
        var code = TotpRules.Code(secret.Secret, DateTimeOffset.UtcNow)!;
        var request = new RootTotpRequest { Uri = secret.Uri, Code = code };
        var wrong = await client.PostAsJsonAsync(url, request with { Code = code == "000000" ? "111111" : "000000" }, ApiFactory.Json);
        var locked = await client.PostAsJsonAsync(url, request, ApiFactory.Json);
        await client.ArmAsync(dc.Id);
        var done = await PostAsync<RootTotpResultDto>(client, url, request with { Code = TotpRules.Code(secret.Secret, DateTimeOffset.UtcNow)! });
        var again = await client.PostAsync($"/api/health/root-totp/secret?target={dc.Id}", null);
        var audit = JsonSerializer.Serialize(await GetAsync<AuditPage>(client, $"/api/audit?datacenterId={dc.Id}&pageSize=200"));

        Assert.Multiple(() =>
        {
            Assert.That(fix.RootTotp, Is.True, fix.Blocker ?? fix.Cause);
            Assert.That(fix.NoMaintenanceKey, Is.False, "un nœud a la clé : « Poser la 2FA de root » reste le geste principal");
            Assert.That(secret.Node, Is.EqualTo("pve-node-01"), "seul nœud joint par la clé");
            Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "code faux : rien n'est écrit");
            Assert.That(locked.IsSuccessStatusCode, Is.False, "non armé : veto");
            Assert.That(done.RecoveryCodes, Has.Count.EqualTo(10));
            Assert.That(done.RecoveryError, Is.Null);
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "root a déjà une 2FA");
            Assert.That(audit, Does.Contain("root@pam"), "geste audité");
            Assert.That(audit, Does.Not.Contain(secret.Secret).And.Not.Contain(done.RecoveryCodes[0]).And.Not.Contain("otpauth"));
        });
    }

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object? request = null)
    {
        var response = await client.PostAsJsonAsync(url, request ?? new { }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{url} : {body?.Error?.Message}");
        return body!.Data!;
    }
}
