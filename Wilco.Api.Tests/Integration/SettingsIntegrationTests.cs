using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Tests.Integration;

/// <summary>Settings page: default values, validated save, reset, one-time takeover of the old configuration, rights, audit.</summary>
[TestFixture]
public sealed class SettingsIntegrationTests
{
    private static readonly string _Parallel = OperationsSettings.MigrationParallelDefault.Key;

    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Admin = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Save_WhenValidThenReset_ShouldApplyAuditAndComeBackToTheDefault()
    {
        var before = await FindAsync(_Parallel);
        var saved = await SendAsync(HttpMethod.Put, $"/api/settings/{_Parallel}", new SettingUpdateRequest { Value = " 3 " });
        var publicValues = await _Admin.GetFromJsonAsync<ApiResponse<Dictionary<string, string>>>("/api/settings/public", ApiFactory.Json);
        var audit = await _Admin.GetFromJsonAsync<ApiResponse<AuditPage>>("/api/audit?action=SettingUpdate", ApiFactory.Json);
        var reset = await SendAsync(HttpMethod.Delete, $"/api/settings/{_Parallel}", null);

        Assert.Multiple(() =>
        {
            Assert.That(before, Is.EqualTo(("2", SettingSource.Default)));
            Assert.That((saved.Value, saved.Source, saved.UpdatedBy), Is.EqualTo(("3", SettingSource.Saved, "tester@example.com")));
            Assert.That(publicValues!.Data![_Parallel], Is.EqualTo("3"));
            Assert.That(audit!.Data!.Items.Any(e => e.EntityId == _Parallel && e.Details!.Contains("2 à la fois → 3 à la fois", StringComparison.Ordinal)), Is.True);
            Assert.That((reset.Value, reset.Source), Is.EqualTo(("2", SettingSource.Default)));
        });
    }

    [TestCase("0")]
    [TestCase("beaucoup")]
    public async Task Save_WhenInvalid_ShouldRefuseWithAFrenchMessage(string value)
    {
        var response = await _Admin.PutAsJsonAsync($"/api/settings/{_Parallel}", new SettingUpdateRequest { Value = value });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<SettingDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Error!.Message, Does.Contain("Déplacements en parallèle"));
        });
    }

    [Test]
    public async Task Save_WhenNothingChanges_ShouldTraceNothing()
    {
        var key = InterfaceSettings.PeakParallelReads.Key;
        await SendAsync(HttpMethod.Put, $"/api/settings/{key}", new SettingUpdateRequest { Value = "4" });
        await SendAsync(HttpMethod.Delete, $"/api/settings/{key}", null);
        var untouched = await CountAuditAsync(key);
        await SendAsync(HttpMethod.Put, $"/api/settings/{key}", new SettingUpdateRequest { Value = "6" });
        await SendAsync(HttpMethod.Put, $"/api/settings/{key}", new SettingUpdateRequest { Value = " 6 " });
        var once = await CountAuditAsync(key);
        await SendAsync(HttpMethod.Delete, $"/api/settings/{key}", null);

        Assert.Multiple(() =>
        {
            Assert.That(untouched, Is.Zero, "valeur par défaut enregistrée, puis réinitialisée alors qu'elle l'était : rien de tracé");
            Assert.That(once, Is.EqualTo(1), "le même 6 enregistré deux fois : une seule entrée");
        });
    }

    [Test]
    public async Task Save_WhenSentSeveralTimesAtOnce_ShouldSaveOnceWithoutError()
    {
        // Double click on "Save": the same value was sent twice, the second write ended in an internal error.
        var key = InterfaceSettings.PeakParallelReads.Key;
        var before = await CountAuditAsync(key);

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => _Admin.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = "5" })));
        var traced = await CountAuditAsync(key) - before;
        await SendAsync(HttpMethod.Delete, $"/api/settings/{key}", null);

        Assert.Multiple(() =>
        {
            Assert.That(answers.Select(a => a.StatusCode), Is.All.EqualTo(HttpStatusCode.OK));
            Assert.That(traced, Is.EqualTo(1), "une seule écriture, une seule ligne d'audit");
        });
    }

    private async Task<int> CountAuditAsync(string key)
    {
        var audit = await _Admin.GetFromJsonAsync<ApiResponse<AuditPage>>("/api/audit?action=SettingUpdate&pageSize=500", ApiFactory.Json);
        return audit!.Data!.Items.Count(e => e.EntityId == key);
    }

    [Test]
    public async Task Save_WhenKeyIsUnknown_ShouldAnswerNotFound()
    {
        var response = await _Admin.PutAsJsonAsync("/api/settings/inconnu.cle", new SettingUpdateRequest { Value = "1" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task Arm_WhenDurationChangedInTheSettings_ShouldUseTheNewDuration()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Admin);
        await SendAsync(HttpMethod.Put, $"/api/settings/{SecuritySettings.ArmingMinutes.Key}", new SettingUpdateRequest { Value = "90" });

        var status = await _Admin.ArmAsync(dc.Id);
        await SendAsync(HttpMethod.Delete, $"/api/settings/{SecuritySettings.ArmingMinutes.Key}", null);

        Assert.That(status.ArmedUntil!.Value - DateTimeOffset.UtcNow, Is.GreaterThan(TimeSpan.FromMinutes(85)));
    }

    [Test]
    public async Task List_WhenNotAnAdmin_ShouldBeRefusedButPublicValuesStayReadable()
    {
        await using var factory = new ApiFactory("Support");
        using var client = factory.CreateClient();

        var list = await client.GetAsync("/api/settings");
        var publicValues = await client.GetAsync("/api/settings/public");
        var save = await client.PutAsJsonAsync($"/api/settings/{_Parallel}", new SettingUpdateRequest { Value = "4" });

        Assert.Multiple(() =>
        {
            Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(publicValues.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(save.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    private async Task<(string Value, SettingSource Source)> FindAsync(string key)
    {
        var all = await _Admin.GetFromJsonAsync<ApiResponse<IReadOnlyList<SettingDto>>>("/api/settings", ApiFactory.Json);
        var setting = all!.Data!.Single(s => s.Key == key);
        return (setting.Value, setting.Source);
    }

    private async Task<SettingDto> SendAsync(HttpMethod method, string url, object? body)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
            request.Content = JsonContent.Create(body, options: ApiFactory.Json);
        var response = await _Admin.SendAsync(request);
        var result = await response.Content.ReadFromJsonAsync<ApiResponse<SettingDto>>(ApiFactory.Json);
        Assert.That(result?.Success, Is.True, result?.Error?.Message);
        return result!.Data!;
    }
}
