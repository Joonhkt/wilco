using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>Saved value refused by this version ("ignored value"): the default applies, the page says so, saving it fixes it.</summary>
[TestFixture]
public sealed class SettingIgnoredIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Settings_WhenASavedValueIsOutOfTheNewBounds_ShouldSayItIsIgnoredUntilCorrected()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var key = PbsSettings.AgeAlertHours.Key;
        await using (var db = await factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.AppSettings.Add(new SettingRow { Key = key, Value = "9000", UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = "admin" });
            await db.SaveChangesAsync();
        }

        await factory.Services.GetRequiredService<Wilco.Api.Services.ISettingsService>().ReloadAsync(CancellationToken.None);
        var ignored = await FindAsync(client, key);
        var saved = await client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = SettingRules.NearestAccepted(ignored)! });
        var corrected = await FindAsync(client, key);

        Assert.Multiple(() =>
        {
            Assert.That((ignored.Value, ignored.Source, ignored.IgnoredValue), Is.EqualTo(("72", SettingSource.Default, (string?)"9000")));
            Assert.That(saved.IsSuccessStatusCode, Is.True);
            Assert.That((corrected.Value, corrected.IgnoredValue), Is.EqualTo(("8760", (string?)null)));
        });
    }

    [Test]
    public async Task Settings_WhenSavedBackToTheDefault_ShouldDropTheSavedRow()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var key = PbsSettings.AgeAlertHours.Key;

        await client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = "50" });
        await client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = PbsSettings.AgeAlertHours.Default });
        var back = await FindAsync(client, key);

        Assert.That((back.Source, back.Value), Is.EqualTo((SettingSource.Default, PbsSettings.AgeAlertHours.Default)));
    }

    [Test]
    public async Task ReloadAsync_WhenAValueChangedInTheDatabase_ShouldRaiseChangedForThatKeyOnly()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var settings = factory.Services.GetRequiredService<Wilco.Api.Services.ISettingsService>();
        var raised = new List<string>();
        settings.Changed += definition => raised.Add(definition.Key);
        await using (var db = await factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.AppSettings.Add(new SettingRow { Key = PbsSettings.AgeAlertHours.Key, Value = "48", UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = "admin" });
            await db.SaveChangesAsync();
        }

        await settings.ReloadAsync(CancellationToken.None);
        var first = raised.ToList();
        await settings.ReloadAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first, Does.Contain(PbsSettings.AgeAlertHours.Key));
            Assert.That(raised, Is.EqualTo(first), "une relecture sans changement ne signale rien");
        });
    }

    private static async Task<SettingDto> FindAsync(HttpClient client, string key) =>
        (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<SettingDto>>>("/api/settings", ApiFactory.Json))!.Data!.Single(s => s.Key == key);
}
