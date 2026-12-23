using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Restore" from PBS on a node without KVM (fake Proxmox): a VM is not offered there, a container is (it starts
///     without KVM, as at creation, clone and NAS restore of a container).
/// </summary>
[TestFixture]
public sealed class PbsRestoreNoKvmIntegrationTests
{
    private const string Ns = "pve-test";
    private const string NoKvm = "pve-node-02";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _Test = null!;
    private DatacenterDto _Server = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local",
            ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key),
            ["Authentication:ReservedLogins"] = "admin"
        });
        await _Factory.InitializeFakePveAsync(pve => pve with { PbsServer = "fake-pbs.test", NoKvmNodes = [NoKvm] }, pbs => pbs with { PbsNamespaces = [Ns] });
        _Admin = _Factory.CreateClient();
        var now = DateTime.UtcNow;
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer,
            Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = "local:admin", ["preferred_username"] = "admin", ["roles"] = new[] { UserRoles.DevOps } },
            NotBefore = now,
            IssuedAt = now,
            Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
        _Admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _Test = await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("DC test", DatacenterProtection.Test));
        _Server = await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer("PBS restauration"));
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Options_WhenANodeHasNoKvm_ShouldDropItForAVmAndKeepItForAContainer()
    {
        var vm = await OptionsAsync("vm", "100");
        var container = await OptionsAsync("ct", "200");

        Assert.Multiple(() =>
        {
            Assert.That(vm.Nodes, Does.Not.Contain(NoKvm), "aucune VM n'y démarrerait");
            Assert.That(container.Nodes, Does.Contain(NoKvm), "un conteneur démarre sans KVM");
        });
    }

    private async Task<PbsRestoreOptionsDto> OptionsAsync(string type, string id)
    {
        var snapshot = (await SendAsync<IReadOnlyList<PbsSnapshotDto>>(HttpMethod.Get,
            $"/api/pbs/{_Server.Id}/datastores/backups/snapshots?type={type}&backupId={id}&ns={Ns}", null))[0];
        return await SendAsync<PbsRestoreOptionsDto>(HttpMethod.Get,
            $"/api/datacenters/{_Test.Id}/pbs-restore/{_Server.Id}/backups/options?ns={Ns}&type={snapshot.BackupType}&id={snapshot.BackupId}&time={snapshot.Time.ToUnixTimeSeconds()}", null);
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url);
        if (payload is not null)
            request.Content = JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json);
        var response = await _Admin.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{method} {url} : {(int)response.StatusCode} {body?.Error?.Message}");
        return body!.Data!;
    }
}
