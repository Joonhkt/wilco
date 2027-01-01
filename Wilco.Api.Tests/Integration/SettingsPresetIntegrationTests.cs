using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Installation presets (white label): the file given by SETTINGS_PRESET is taken over only once at startup, without
///     touching an already saved value, and traced in the audit.
/// </summary>
[TestFixture]
public sealed class SettingsPresetIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Start_WhenAPresetFileIsGiven_ShouldSaveItsValuesOnceAndNeverReadItAgain()
    {
        var path = Path.Combine(Path.GetTempPath(), $"wilco-prereglages-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, """
            // Trial presets
            { "reglages": { "operations.nouvelle-vm.ip-debut": "50", "operations.nouvelle-vm.ip-fin": "149", "inconnu.cle": "1" } }
            """);
        try
        {
            var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SettingsPreset"] = path });
            using var client = factory.CreateClient();
            var settings = factory.Services.GetRequiredService<Wilco.Api.Services.ISettingsService>();

            var all = await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<SettingDto>>>("/api/settings", ApiFactory.Json);
            var audit = await client.GetFromJsonAsync<ApiResponse<AuditPage>>("/api/audit?action=SettingUpdate", ApiFactory.Json);
            // Reset in the page, then "restart": the file still there is never read again.
            using (var reset = await client.DeleteAsync($"/api/settings/{NouvelleVmSettings.VmIpTo.Key}"))
                Assert.That(reset.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            await settings.ImportPresetAsync(CancellationToken.None);
            await settings.ReloadAsync(CancellationToken.None);
            var afterRestart = await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<SettingDto>>>("/api/settings", ApiFactory.Json);

            SettingDto Find(IReadOnlyList<SettingDto> list, SettingDefinition definition) => list.Single(s => s.Key == definition.Key);
            Assert.Multiple(() =>
            {
                var from = Find(all!.Data!, NouvelleVmSettings.VmIpFrom);
                Assert.That((from.Value, from.Source, from.UpdatedBy), Is.EqualTo(("50", SettingSource.Saved, "system")));
                Assert.That(Find(all.Data!, NouvelleVmSettings.VmIpTo).Value, Is.EqualTo("149"));
                Assert.That(audit!.Data!.Items.Where(e => e.EntityId == NouvelleVmSettings.VmIpFrom.Key).Select(e => e.Details),
                    Is.EqualTo(new[] { $"2 → 50 (préréglage de l'installation : {Path.GetFileName(path)})" }));
                Assert.That(Find(afterRestart!.Data!, NouvelleVmSettings.VmIpTo).Source, Is.EqualTo(SettingSource.Default), "jamais repris une seconde fois");
                Assert.That(afterRestart.Data!.Any(s => s.Key == "systeme.prereglages"), Is.False, "le marqueur n'est pas un paramètre");
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task Start_WhenALanguageIsGiven_ShouldSetItOnANewDatabaseOnly()
    {
        var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:Language"] = "en" });
        using var client = factory.CreateClient();
        var settings = factory.Services.GetRequiredService<Wilco.Api.Services.ISettingsService>();
        Assert.That(settings.GetText(InterfaceSettings.Language), Is.EqualTo("en"), "base neuve");

        // Back to French in Settings, with a datacenter: a restart changes nothing.
        using (var reset = await client.DeleteAsync($"/api/settings/{InterfaceSettings.Language.Key}"))
            Assert.That(reset.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await using (var db = await factory.Services.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<Wilco.Api.Data.WilcoDbContext>>().CreateDbContextAsync())
        {
            db.AppSettings.Add(new Wilco.Api.Data.SettingRow { Key = "systeme.premier-lancement", Value = "2027", UpdatedAt = DateTimeOffset.UnixEpoch, UpdatedBy = "system" });
            await db.SaveChangesAsync();
        }

        await settings.StartInLanguageAsync(CancellationToken.None);
        Assert.That(settings.GetText(InterfaceSettings.Language), Is.EqualTo("fr"), "wilco installé : sa langue reste");
    }

    /// <summary>"Reset" refuses, like save, to cross the pair "VM IP: from / to".</summary>
    [Test]
    public async Task ResetAsync_WhenTheDefaultWouldCrossThePair_ShouldRefuseIt()
    {
        var factory = await _Hosts.GetAsync();
        using var client = factory.CreateClient();
        using (var to = await client.PutAsJsonAsync($"/api/settings/{NouvelleVmSettings.VmIpTo.Key}", new SettingUpdateRequest { Value = "1" }, ApiFactory.Json))
            Assert.That(to.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "2 → 1 : croisée avec « de » = 2");
        using (var from = await client.PutAsJsonAsync($"/api/settings/{NouvelleVmSettings.VmIpFrom.Key}", new SettingUpdateRequest { Value = "1" }, ApiFactory.Json))
            Assert.That(from.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using (var to = await client.PutAsJsonAsync($"/api/settings/{NouvelleVmSettings.VmIpTo.Key}", new SettingUpdateRequest { Value = "1" }, ApiFactory.Json))
            Assert.That(to.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        using var reset = await client.DeleteAsync($"/api/settings/{NouvelleVmSettings.VmIpFrom.Key}");

        Assert.That(reset.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "« de » remis à 2 croiserait « à » = 1");
    }

    /// <summary>A warning threshold never exceeds its critical threshold (integer, decimal, or decreasing reserve), and "Reset" restores the defaults.</summary>
    [Test]
    public async Task Update_WhenAWarningThresholdWouldCrossItsCriticalOne_ShouldRefuseIt()
    {
        var factory = await _Hosts.GetAsync();
        using var client = factory.CreateClient();
        async Task<HttpStatusCode> PutAsync(SettingDefinition definition, string value)
        {
            using var response = await client.PutAsJsonAsync($"/api/settings/{definition.Key}", new SettingUpdateRequest { Value = value }, ApiFactory.Json);
            return response.StatusCode;
        }

        try
        {
            Assert.Multiple(async () =>
            {
                Assert.That(await PutAsync(HealthSettings.StorageWarningPercent, "96"), Is.EqualTo(HttpStatusCode.BadRequest), "avertissement 96 % > critique 95 %");
                Assert.That(await PutAsync(HealthSettings.StorageCriticalPercent, "80"), Is.EqualTo(HttpStatusCode.BadRequest), "critique 80 % < avertissement 85 %");
                Assert.That(await PutAsync(HealthSettings.CpuOvercommitWarning, "8.5"), Is.EqualTo(HttpStatusCode.BadRequest), "décimal : 8,5 × > 8 ×");
                Assert.That(await PutAsync(HealthSettings.CertificateCriticalDays, "31"), Is.EqualTo(HttpStatusCode.BadRequest), "critique de 31 jours > avertissement de 30 jours");
                Assert.That(await PutAsync(HealthSettings.StorageWarningPercent, "90"), Is.EqualTo(HttpStatusCode.OK));
                Assert.That(await PutAsync(HealthSettings.StorageCriticalPercent, "90"), Is.EqualTo(HttpStatusCode.OK), "égaux : permis");
                Assert.That(await PutAsync(HealthSettings.CpuOvercommitWarning, "7.5"), Is.EqualTo(HttpStatusCode.OK));
            });
        }
        finally
        {
            foreach (var definition in new[] { HealthSettings.StorageWarningPercent, HealthSettings.StorageCriticalPercent, HealthSettings.CpuOvercommitWarning })
                using (await client.DeleteAsync($"/api/settings/{definition.Key}"))
                {
                }
        }
    }

    /// <summary>White label: the "Développeur" role of the database takes the name given by the file, rights unchanged.</summary>
    [Test]
    public async Task Start_WhenThePresetNamesABuiltInRole_ShouldShowThatName()
    {
        var path = Path.Combine(Path.GetTempPath(), $"wilco-prereglages-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, """{ "reglages": {}, "roles": { "Developpeur": "Développeur labo" } }""");
        try
        {
            var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SettingsPreset"] = path });
            using var client = factory.CreateClient();

            var roles = await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<RoleDto>>>("/api/rights/roles", ApiFactory.Json);

            var developer = roles!.Data!.Single(r => r.Id == Profiles.Developpeur);
            Assert.Multiple(() =>
            {
                Assert.That(developer.Name, Is.EqualTo("Développeur labo"));
                Assert.That(developer.Functions, Is.EqualTo(new[] { Capabilities.LaboUse }));
                Assert.That(roles.Data!.Single(r => r.Id == Profiles.Direction).Name, Is.EqualTo("Direction"), "les autres gardent leur nom");
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task Start_WhenThePresetFileIsMissing_ShouldKeepTheNeutralDefaults()
    {
        var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SettingsPreset"] = "/nulle-part/reglages.json" });
        using var client = factory.CreateClient();

        var all = await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<SettingDto>>>("/api/settings", ApiFactory.Json);

        Assert.That(all!.Data!.Single(s => s.Key == NouvelleVmSettings.VmIpFrom.Key).Source, Is.EqualTo(SettingSource.Default));
    }

    /// <summary>Reading the list while a value is saved then reset to default must never throw (a single read of the row).</summary>
    [Test]
    public async Task List_WhenAValueIsSavedAndResetMeanwhile_ShouldNeverThrow()
    {
        var factory = await _Hosts.GetAsync();
        var settings = factory.Services.GetRequiredService<Wilco.Api.Services.ISettingsService>();
        var admin = new AppUser("local:admin", "admin@example.com", [UserRoles.DevOps], null, null);
        var key = NouvelleVmSettings.VmIpFrom.Key;
        var writer = Task.Run(async () =>
        {
            for (var i = 0; i < 150; i++)
            {
                await settings.SetAsync(key, "60", admin, CancellationToken.None);
                await settings.ResetAsync(key, admin, CancellationToken.None);
            }
        });

        var errors = new List<string>();
        while (!writer.IsCompleted)
            try
            {
                _ = settings.List();
            }
            catch (Exception ex)
            {
                errors.Add(ex.GetType().Name);
            }

        await writer;
        Assert.That(errors, Is.Empty);
    }
}
