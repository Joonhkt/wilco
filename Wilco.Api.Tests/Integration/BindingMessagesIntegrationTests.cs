using System.Net;
using System.Text;
using Entities.Models;
using Entities.Validation;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Body binding errors (missing field, empty body, unknown enumeration value): short French sentences that name the field,
///     never the framework text; on two controllers. And the refusal to enlarge an EFI or TPM disk.
/// </summary>
[TestFixture]
public sealed class BindingMessagesIntegrationTests
{
    private const string Tags = "/api/datacenters/dc/guests/1/tags";
    private const string Assignments = "/api/rights/assignments";
    private const string Backups = "/api/datacenters/dc/guests/1/backups";

    private ApiFactory _Factory = null!;
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        _Api = _Factory.WithWebHostBuilder(_ => { });
        _Client = _Api.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    [TestCase(Tags, "{\"tags\":null}", "Tags")]
    [TestCase(Assignments, "{\"profile\":null}", "Profile")]
    public async Task Post_WhenARequiredFieldIsMissing_ShouldNameTheFieldInFrench(string url, string json, string field)
    {
        var (status, errors, raw) = await SendAsync(url, json);

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(errors.Keys, Has.Member(field));
            Assert.That(errors[field], Has.Length.EqualTo(1));
            Assert.That(errors[field][0], Does.Contain("obligatoire").And.Contain(field));
            Assert.That(raw, Does.Not.Contain("is required"));
        });
    }

    [TestCase("/api/datacenters/dc/ceph/restart", "node")]
    [TestCase("/api/datacenters/dc/guests/1/backup-files/restore", "volume", "path", "targetDirectory")]
    public async Task Post_WhenARequiredPropertyOfARecordIsMissing_ShouldNameEachFieldNotTheJsonSentence(string url, params string[] fields)
    {
        var (status, errors, raw) = await SendAsync(url, "{}");

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(errors.Keys.Select(k => k.ToLowerInvariant()), Is.EquivalentTo(fields.Select(f => f.ToLowerInvariant())), raw);
            foreach (var field in fields)
                Assert.That(errors.Single(e => string.Equals(e.Key, field, StringComparison.OrdinalIgnoreCase)).Value,
                    Has.Length.EqualTo(1).And.All.Contain("obligatoire").And.All.Contain(field), field);
            Assert.That(raw, Does.Not.Contain("JSON valide").And.Not.Contain("missing required"));
        });
    }

    [TestCase(Tags)]
    [TestCase(Assignments)]
    public async Task Post_WhenTheBodyIsNullOrEmpty_ShouldAnswerOneFrenchSentence(string url)
    {
        foreach (var json in new[] { "null", "" })
        {
            var (status, errors, raw) = await SendAsync(url, json);

            Assert.Multiple(() =>
            {
                Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), json);
                Assert.That(errors.Values.SelectMany(v => v).ToList(), Has.Count.EqualTo(1), raw);
                Assert.That(errors.Values.Single()[0], Does.Contain("corps").And.Contain("vide"), raw);
                Assert.That(raw, Does.Not.Contain("non-empty").And.Not.Contain("is required").And.Not.Contain("JSON valide"));
            });
        }
    }

    [TestCase(Assignments, "{\"principalType\":\"zzz\",\"profile\":\"x\"}", "principalType", "User")]
    [TestCase(Backups, "{\"storage\":\"s\",\"mode\":\"zzz\"}", "mode", "Snapshot")]
    [TestCase("/api/labo/environments", "{\"name\":\"x\",\"size\":9}", "size", "0 (Template)")]
    [TestCase("/api/labo/environments", "{\"name\":\"x\",\"size\":-1}", "size", "3 (Large)")]
    [TestCase("/api/labo/environments/e/power", "{\"action\":9}", "action", "0 (Start)")]
    public async Task Post_WhenAnEnumValueIsUnknown_ShouldNameTheFieldAndListTheAllowedValues(string url, string json, string field, string allowed)
    {
        var (status, errors, raw) = await SendAsync(url, json);

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(errors.Keys, Has.Member(field));
            Assert.That(errors[field][0], Does.Contain(field).And.Contain(allowed));
            Assert.That(raw, Does.Not.Contain("JSON valide").And.Not.Contain("LineNumber").And.Not.Contain("could not be converted"));
        });
    }

    [Test]
    public async Task Post_WhenTheJsonIsBroken_ShouldKeepTheShortJsonSentence()
    {
        var (_, errors, _) = await SendAsync(Tags, "{not json");

        Assert.That(errors["$"], Is.EqualTo(new[] { "Le corps de la requête n'est pas un JSON valide." }));
    }

    [TestCase("efidisk0")]
    [TestCase("tpmstate0")]
    public void ConfigUpdate_WhenAResizeTargetsAFixedSizeDisk_ShouldBeRefused(string disk)
    {
        var request = new GuestConfigUpdateRequest { DiskResizes = [new DiskResize { Disk = disk, AddGb = 1 }] };

        var error = ProxmoxValidator.GuestConfig(request);

        Assert.That(error, Does.Contain(disk).And.Contain("taille"));
    }

    [Test]
    public void ConfigUpdate_WhenAResizeTargetsARegularDisk_ShouldBeAccepted() =>
        Assert.That(ProxmoxValidator.GuestConfig(new GuestConfigUpdateRequest { DiskResizes = [new DiskResize { Disk = "scsi0", AddGb = 1 }] }), Is.Null);

    private async Task<(HttpStatusCode Status, Dictionary<string, string[]> Errors, string Raw)> SendAsync(string url, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = url == Tags ? await _Client.PutAsync(url, content) : await _Client.PostAsync(url, content);
        var raw = await response.Content.ReadAsStringAsync();
        var body = System.Text.Json.JsonSerializer.Deserialize<ApiResponse<object>>(raw, ApiFactory.Json);
        return (response.StatusCode, body?.Error?.ValidationErrors?.ToDictionary(e => e.Key, e => e.Value) ?? [], raw);
    }
}
