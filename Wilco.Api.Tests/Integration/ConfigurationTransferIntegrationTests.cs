using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Export and import of the configuration end to end: no secret in clear, check without write, import, password.</summary>
[TestFixture]
public sealed class ConfigurationTransferIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var created = await _Client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter("Export", DatacenterProtection.Test));
        Assert.That(created.IsSuccessStatusCode, Is.True, await created.Content.ReadAsStringAsync());
        await using var db = await DbAsync();
        var encryption = _Factory.Services.GetRequiredService<IEncryptionService>();
        db.Integrations.Add(new IntegrationRow
        {
            Type = IntegrationType.Teams, Url = "teams.exemple", Secret = encryption.Encrypt("https://teams.exemple/webhook/secret-teams-241")
        });
        db.NodeSshKeys.Add(new NodeSshKeyRow
        {
            PrivateKey = encryption.Encrypt("-----BEGIN EC PRIVATE KEY----- cle-privee-noeud-241")!, PublicKey = "ecdsa-sha2-nistp256 AAAA241", Fingerprint = "SHA256:241"
        });
        await db.SaveChangesAsync();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private async Task<T> PostAsync<T>(string path, object body)
    {
        var response = await _Client.PostAsJsonAsync(path, body, ApiFactory.Json);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json))!.Data!;
    }

    /// <summary>The token of a file check: the import always requires it.</summary>
    private async Task<ConfigurationImportRequest> VerifiedAsync(ConfigurationImportRequest request) =>
        request with { VerificationToken = (await PostAsync<ConfigurationImportReportDto>("/api/configuration/verifier", request)).VerificationToken };

    private async Task<ConfigurationImportReportDto> ImportVerifiedAsync(ConfigurationImportRequest request) =>
        await PostAsync<ConfigurationImportReportDto>("/api/configuration/importer", await VerifiedAsync(request));

    private async Task<IReadOnlyList<string>> PlainSecretsAsync()
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var encryption = _Factory.Services.GetRequiredService<IEncryptionService>();
        // Access point tokens: in the connector vault, empty column; put back encrypted for the common read below.
        var coffre = _Factory.Services.GetRequiredService<Wilco.Connecteur.Coffre.ICoffreSecrets>();
        var stored = (await db.Endpoints.Select(e => new { e.Id, e.TokenSecret }).ToListAsync())
            .Select(e => e.TokenSecret.Length > 0 ? e.TokenSecret : encryption.Encrypt(coffre.Lire(Wilco.Connecteur.Coffre.CleSecret.DuPointAcces(e.Id)) ?? "")!)
            .ToList();
        // Integrations and private SSH keys, in the export in turn.
        // Their secrets: in the vault too, empty column.
        stored.AddRange((await db.Integrations.Where(i => i.Secret != null).Select(i => new { i.Type, i.Secret }).ToListAsync())
            .Select(i => i.Secret!.Length > 0 ? i.Secret : encryption.Encrypt(coffre.Lire(SecretsIntegrations.Cle(SecretsIntegrations.Integrations, i.Type.ToString())) ?? "")!));
        // Maintenance SSH key: in the vault too, empty column.
        stored.AddRange((await db.NodeSshKeys.Select(k => k.PrivateKey).ToListAsync())
            .Select(k => k.Length > 0 ? k : encryption.Encrypt(coffre.Lire(Wilco.Connecteur.Coffre.CleSecret.DeLaCleSsh()) ?? "")!));
        return [.. stored.Select(encryption.Decrypt).Where(s => s.Length >= 6)];
    }

    private static string AllText(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip));
        return string.Concat(archive.Entries.Select(e => new StreamReader(e.Open()).ReadToEnd()));
    }

    private static object Export(ConfigurationSecrets secrets, string? password = null) =>
        new ConfigurationExportRequest { Parts = ConfigurationParts.All, Secrets = secrets, Password = password };

    [TestCase(ConfigurationSecrets.Excluded, null)]
    [TestCase(ConfigurationSecrets.Encrypted, "mot-de-passe-export")]
    public async Task Export_WhenAnySecretMode_ShouldNeverWriteASecretInClear(ConfigurationSecrets secrets, string? password)
    {
        var plain = await PlainSecretsAsync();

        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(secrets, password));
        var text = AllText(Convert.FromBase64String(export.ContentBase64));

        Assert.Multiple(() =>
        {
            Assert.That(plain, Is.Not.Empty, "un datacenter avec son jeton");
            Assert.That(text, Does.Contain("Endpoints"));
            foreach (var secret in plain)
                Assert.That(text, Does.Not.Contain(secret), "jeton en clair");
            Assert.That(text.Contains(ConfigurationCipher.Prefix, StringComparison.Ordinal), Is.EqualTo(secrets == ConfigurationSecrets.Encrypted));
            Assert.That(text, Does.Contain("Integrations").And.Contain("teams.exemple"), "intégrations exportées");
            Assert.That(text.Contains("NodeSshKeys", StringComparison.Ordinal), Is.EqualTo(secrets == ConfigurationSecrets.Encrypted),
                "clé SSH privée : seulement avec le mot de passe d'export");
            Assert.That(export.FileName, Does.StartWith("wilco-config-").And.EndWith(".zip"));
        });
    }

    /// <summary>The file carries the tokens of the PBS servers too: each must be armed, like the datacenters.</summary>
    [Test]
    public async Task ExportAndImport_WhenAPbsServerIsNotArmed_ShouldRefuseAndNameItUntilArmed()
    {
        // Production: not armed by default, unlike a test server.
        var created = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer("PBS export") with { Protection = DatacenterProtection.Production }, ApiFactory.Json);
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created), await created.Content.ReadAsStringAsync());
        var pbs = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
        try
        {
            var secrets = await _Client.PostAsJsonAsync("/api/configuration/export", Export(ConfigurationSecrets.Encrypted, "mot-de-passe-export"), ApiFactory.Json);
            var database = await _Client.PostAsJsonAsync("/api/configuration/export",
                new ConfigurationExportRequest { Database = true, Secrets = ConfigurationSecrets.Encrypted, Password = "mot-de-passe-export" }, ApiFactory.Json);
            var plain = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Excluded));
            var import = await _Client.PostAsJsonAsync("/api/configuration/importer", await VerifiedAsync(new ConfigurationImportRequest
            {
                ContentBase64 = plain.ContentBase64, Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Datacenters] = ConfigurationImportMode.Merge }
            }), ApiFactory.Json);
            var refusals = new[] { secrets, database, import };
            var texts = new List<string>();
            foreach (var refusal in refusals)
                texts.Add(await refusal.Content.ReadAsStringAsync());
            await _Client.ArmPbsAsync(pbs.Id);
            var armed = await _Client.PostAsJsonAsync("/api/configuration/export", Export(ConfigurationSecrets.Encrypted, "mot-de-passe-export"), ApiFactory.Json);

            Assert.Multiple(() =>
            {
                Assert.That(refusals.Select(r => r.StatusCode), Is.All.EqualTo(HttpStatusCode.Forbidden), string.Join('\n', texts));
                Assert.That(texts, Is.All.Contain("PBS export"));
                Assert.That(armed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            });
        }
        finally
        {
            await _Client.DeleteAsync($"/api/pbs/{pbs.Id}");
        }
    }

    [Test]
    public async Task Verify_WhenSameConfiguration_ShouldSayUnchangedAndWriteNothing()
    {
        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Excluded));

        var report = await PostAsync<ConfigurationImportReportDto>("/api/configuration/verifier", new ConfigurationImportRequest
        {
            ContentBase64 = export.ContentBase64, Modes = ConfigurationParts.All.ToDictionary(p => p, _ => ConfigurationImportMode.Merge)
        });

        Assert.Multiple(() =>
        {
            Assert.That(report.Applied, Is.False);
            Assert.That(report.Version, Is.EqualTo(ConfigurationVersionStatus.Same));
            Assert.That(report.Parts.Sum(p => p.Diff.Added + p.Diff.Replaced + p.Diff.Removed), Is.Zero);
            Assert.That(report.Parts.Single(p => p.Key == ConfigurationParts.Datacenters).Diff.Unchanged, Is.GreaterThan(0));
        });
    }

    [Test]
    public async Task Import_WhenEncryptedAndSecretsChanged_ShouldRestoreThemWithTheRightPasswordOnly()
    {
        var before = await PlainSecretsAsync();
        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Encrypted, "mot-de-passe-export"));
        var request = new ConfigurationImportRequest
        {
            ContentBase64 = export.ContentBase64, Password = "mauvais-mot", Modes = new Dictionary<string, ConfigurationImportMode>
            {
                [ConfigurationParts.Datacenters] = ConfigurationImportMode.Merge, [ConfigurationParts.Settings] = ConfigurationImportMode.Merge
            }
        };
        var wrong = await _Client.PostAsJsonAsync("/api/configuration/importer", request, ApiFactory.Json);
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            var encryption = _Factory.Services.GetRequiredService<IEncryptionService>();
            foreach (var row in await db.Endpoints.ToListAsync())
                row.TokenSecret = encryption.Encrypt("change-apres-export")!;
            await db.SaveChangesAsync();
        }

        var report = await ImportVerifiedAsync(request with { Password = "mot-de-passe-export" });

        Assert.Multiple(async () =>
        {
            Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "mauvais mot de passe : rien n'est lu");
            Assert.That(report.Applied, Is.True);
            Assert.That(report.Parts.Single(p => p.Key == ConfigurationParts.Datacenters).Diff.Replaced, Is.GreaterThan(0));
            Assert.That(await PlainSecretsAsync(), Is.EquivalentTo(before), "jetons remis, chiffrés par la clé de l'API");
        });
    }

    [Test]
    public async Task Export_WhenPasswordTooShort_ShouldRefuse()
    {
        var response = await _Client.PostAsJsonAsync("/api/configuration/export", Export(ConfigurationSecrets.Encrypted, "court"), ApiFactory.Json);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    private async Task<WilcoDbContext> DbAsync() =>
        await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    private static Dictionary<string, ConfigurationImportMode> Modes(string part, ConfigurationImportMode mode = ConfigurationImportMode.Merge) =>
        new() { [part] = mode };

    [Test]
    public async Task Export_WhenSecretsExcluded_ShouldCarryNoSystemRowAndImportShouldKeepThem()
    {
        await using (var db = await DbAsync())
        {
            db.AppSettings.RemoveRange(db.AppSettings.Where(r => r.Key == AiKeyStore.RowKey));
            db.AppSettings.Add(new SettingRow { Key = AiKeyStore.RowKey, Value = _Factory.Services.GetRequiredService<IEncryptionService>().Encrypt("sk-ant-test-cle")! });
            await db.SaveChangesAsync();
        }

        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Excluded));
        var text = AllText(Convert.FromBase64String(export.ContentBase64));
        var report = await ImportVerifiedAsync(new ConfigurationImportRequest
        {
            ContentBase64 = export.ContentBase64, Modes = Modes(ConfigurationParts.Settings, ConfigurationImportMode.Replace)
        });
        await using var after = await DbAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(text, Does.Not.Contain(SettingsService.SystemPrefix), "aucune ligne systeme.*, ni la clé Claude chiffrée (S13)");
            Assert.That(report.Applied, Is.True);
            Assert.That(await after.AppSettings.AnyAsync(r => r.Key == AiKeyStore.RowKey), Is.True, "remplacer ne retire pas la clé gardée");
        });
    }

    [Test]
    public async Task Import_WhenFileCarriesTheApplicationAddress_ShouldNeverApplyItAndSaySo()
    {
        var key = global::Entities.Settings.SecuritySettings.PublicAddress.Key;
        async Task SetAsync(string value)
        {
            await using var db = await DbAsync();
            db.AppSettings.RemoveRange(db.AppSettings.Where(r => r.Key == key));
            db.AppSettings.Add(new SettingRow { Key = key, Value = value });
            await db.SaveChangesAsync();
        }

        await SetAsync("https://ancienne.example");
        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Excluded));
        await SetAsync("https://actuelle.example");
        var report = await ImportVerifiedAsync(new ConfigurationImportRequest
        {
            ContentBase64 = export.ContentBase64, Modes = Modes(ConfigurationParts.Settings, ConfigurationImportMode.Replace)
        });
        await using var after = await DbAsync();
        var settings = report.Parts.Single(p => p.Key == ConfigurationParts.Settings);

        Assert.Multiple(async () =>
        {
            Assert.That(report.Applied, Is.True);
            Assert.That((await after.AppSettings.SingleAsync(r => r.Key == key)).Value, Is.EqualTo("https://actuelle.example"), "ni écrasée ni retirée : armée seulement");
            Assert.That(settings.PublicAddressWithheld, Is.True, "le bouton qui la règle");
            Assert.That(settings.Warnings, Has.Some.Contains("Paramètres › Sécurité"));
        });
        await using var cleanup = await DbAsync();
        cleanup.AppSettings.RemoveRange(cleanup.AppSettings.Where(r => r.Key == key));
        await cleanup.SaveChangesAsync();
    }

    [Test]
    public async Task Import_WhenSecretsExcludedAndAddressChanged_ShouldClearTheTokenInsteadOfSendingItElsewhere()
    {
        await using var db = await DbAsync();
        var endpoint = await db.Endpoints.OrderBy(e => e.Id).FirstAsync();
        var (url, secret) = (endpoint.ApiUrl, endpoint.TokenSecret);
        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Excluded));
        endpoint.ApiUrl = "https://ailleurs.test:8006";
        await db.SaveChangesAsync();

        var report = await ImportVerifiedAsync(new ConfigurationImportRequest
        {
            ContentBase64 = export.ContentBase64, Modes = Modes(ConfigurationParts.Datacenters)
        });
        await using var check = await DbAsync();
        var imported = await check.Endpoints.SingleAsync(e => e.Id == endpoint.Id);
        var (importedUrl, importedSecret) = (imported.ApiUrl, imported.TokenSecret);
        imported.TokenSecret = secret;
        await check.SaveChangesAsync();

        Assert.Multiple(() =>
        {
            Assert.That(importedUrl, Is.EqualTo(url), "adresse du fichier reprise");
            Assert.That(importedSecret, Is.Empty, "ancien jeton effacé, pas envoyé à l'adresse du fichier (S11)");
            Assert.That(report.Parts.Single(p => p.Key == ConfigurationParts.Datacenters).Warnings, Is.Not.Empty, "jeton effacé annoncé");
        });
    }

    [Test]
    public async Task Import_WhenRightsApplied_ShouldInvalidateTheRightsCaches()
    {
        var resolver = _Factory.Services.GetRequiredService<IAccessResolver>();
        var version = resolver.GetType().GetField("_Version", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Excluded));
        var before = (int)version.GetValue(resolver)!;

        var report = await ImportVerifiedAsync(new ConfigurationImportRequest
        {
            ContentBase64 = export.ContentBase64, Modes = Modes(ConfigurationParts.Rights)
        });

        Assert.Multiple(() =>
        {
            Assert.That(report.Applied, Is.True);
            Assert.That((int)version.GetValue(resolver)!, Is.GreaterThan(before), "droits relus après l'import (S12)");
        });
    }

    [Test]
    public async Task Import_WhenRoleNotificationDefaultsAreExported_ShouldRestoreThemAndLeavePersonalChoicesOut()
    {
        string role;
        await using (var db = await DbAsync())
        {
            role = (await db.Roles.OrderBy(r => r.Id).FirstAsync()).Id;
            db.NotificationChoices.Add(new NotificationChoiceRow { IsProfile = true, OwnerId = role, Family = BellFamily.Tasks, Route = NotificationRoute.Mail, Enabled = true, UpdatedAt = DateTimeOffset.UtcNow });
            db.NotificationChoices.Add(new NotificationChoiceRow { IsProfile = false, OwnerId = "perso-t7", Family = BellFamily.Tasks, Route = NotificationRoute.Mail, Enabled = true, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Excluded));
        await using (var db = await DbAsync())
            await db.NotificationChoices.ExecuteDeleteAsync();
        await ImportVerifiedAsync(new ConfigurationImportRequest
        {
            ContentBase64 = export.ContentBase64, Modes = Modes(ConfigurationParts.Rights)
        });

        await using var after = await DbAsync();
        var back = await after.NotificationChoices.AsNoTracking().ToListAsync();
        Assert.That(back.Select(c => (c.IsProfile, c.OwnerId, c.Enabled)), Is.EqualTo(new[] { (true, role, true) }));
    }

    [Test]
    public async Task Import_WhenItFails_ShouldAuditTheFailure()
    {
        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Encrypted, "mot-de-passe-export"));

        var response = await _Client.PostAsJsonAsync("/api/configuration/importer", new ConfigurationImportRequest
        {
            ContentBase64 = export.ContentBase64, Password = "mauvais-mot", Modes = Modes(ConfigurationParts.Settings)
        }, ApiFactory.Json);
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        var last = await db.AuditLog.Where(a => a.Action == AuditActions.ConfigurationImport).OrderByDescending(a => a.Id).FirstAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(last.Success, Is.False, "échec noté au journal d'audit");
        });
    }

    [Test]
    public async Task Import_WhenAFileAccountHasAnExistingLoginUnderAnotherId_ShouldMatchItInsteadOfFailing()
    {
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.Users.Add(new UserRow { Id = "local-b026", Login = "doublon-b026", DisplayName = "Doublon", CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Excluded));
        var foreign = new MemoryStream();
        using (var source = new ZipArchive(new MemoryStream(Convert.FromBase64String(export.ContentBase64))))
        using (var target = new ZipArchive(foreign, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var entry in source.Entries)
            {
                var text = new StreamReader(entry.Open()).ReadToEnd().Replace("local-b026", "autre-instance-b026", StringComparison.Ordinal);
                await using var writer = new StreamWriter(target.CreateEntry(entry.FullName).Open());
                await writer.WriteAsync(text);
            }

        var report = await ImportVerifiedAsync(new ConfigurationImportRequest
        {
            ContentBase64 = Convert.ToBase64String(foreign.ToArray()), Modes = Modes(ConfigurationParts.Rights)
        });

        await using var check = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var accounts = await check.Users.Where(u => u.Login == "doublon-b026").Select(u => u.Id).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(report.Applied, Is.True);
            Assert.That(accounts, Is.EqualTo(new[] { "local-b026" }), "rapproché par Login, pas ajouté sous un autre Id");
        });
    }

    [Test]
    public async Task Import_WhenRightsAreGivenOnObjectGroups_ShouldBringTheGroupsAndMatchTheOnesAlreadyHereByName()
    {
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        var now = DateTimeOffset.UtcNow;
        await using (var db = await contexts.CreateDbContextAsync())
        {
            db.ObjectGroups.AddRange(new ObjectGroupRow { Id = "groupe-web-025", Name = "Équipe web 025", CreatedAt = now, UpdatedAt = now },
                new ObjectGroupRow { Id = "groupe-api-025", Name = "Équipe api 025", CreatedAt = now, UpdatedAt = now });
            db.ObjectGroupMembers.AddRange(new ObjectGroupMemberRow { GroupId = "groupe-web-025", Type = ObjectMemberType.Pool, MemberId = "dc/web" },
                new ObjectGroupMemberRow { GroupId = "groupe-api-025", Type = ObjectMemberType.Group, MemberId = "groupe-web-025" });
            db.RoleAssignments.Add(new RoleAssignmentRow
            {
                PrincipalType = PrincipalType.User, PrincipalId = "user:groupes-025", Profile = Profiles.LectureInfra, ScopeType = ScopeType.Group,
                ScopeId = "groupe-web-025", CreatedAt = now
            });
            await db.SaveChangesAsync();
        }

        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Excluded));
        // Another installation: the "api" group is not there, the "web" group exists there under another identifier, with no object or right.
        await using (var db = await contexts.CreateDbContextAsync())
        {
            await db.RoleAssignments.Where(a => a.PrincipalId == "user:groupes-025").ExecuteDeleteAsync();
            await db.ObjectGroups.Where(g => g.Id == "groupe-web-025" || g.Id == "groupe-api-025").ExecuteDeleteAsync();
            db.ObjectGroups.Add(new ObjectGroupRow { Id = "groupe-web-ici", Name = "Équipe web 025", CreatedAt = now, UpdatedAt = now });
            await db.SaveChangesAsync();
        }

        var report = await ImportVerifiedAsync(new ConfigurationImportRequest
        {
            ContentBase64 = export.ContentBase64, Modes = Modes(ConfigurationParts.Rights)
        });

        await using var check = await contexts.CreateDbContextAsync();
        var groups = await check.ObjectGroups.Where(g => g.Name.EndsWith(" 025")).Select(g => g.Id).OrderBy(id => id).ToListAsync();
        var members = (await check.ObjectGroupMembers.Where(m => m.GroupId == "groupe-web-ici" || m.GroupId == "groupe-api-025").ToListAsync())
            .Select(m => $"{m.GroupId}:{m.Type}:{m.MemberId}").Order().ToList();
        var scope = await check.RoleAssignments.Where(a => a.PrincipalId == "user:groupes-025").Select(a => a.ScopeId).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(report.Applied, Is.True);
            Assert.That(groups, Is.EqualTo(new[] { "groupe-api-025", "groupe-web-ici" }), "groupe absent ajouté, groupe de même nom rapproché");
            Assert.That(members, Is.EqualTo(new[] { "groupe-api-025:Group:groupe-web-ici", "groupe-web-ici:Pool:dc/web" }), "objets importés, sous le groupe d'ici");
            Assert.That(scope, Is.EqualTo(new[] { "groupe-web-ici" }), "le droit importé porte sur un groupe qui existe");
        });
    }

    /// <summary>
    ///     Security: an object group "carried over" from an older file (<c>Imported</c> property, rule gone) would open more than
    ///     in the original installation; it is left aside with its objects and rights, and both the screen and the audit say so. An object of
    ///     a kind unknown here is left aside too; the rest is imported.
    /// </summary>
    [Test]
    public async Task Import_WhenAnOlderFileCarriesALegacyObjectGroup_ShouldSkipItWithItsRightsAndSaySo()
    {
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        var now = DateTimeOffset.UtcNow;
        string[] ids = ["groupe-repris-ancien", "groupe-ordinaire-ancien", "groupe-parent-ancien"];
        await using (var db = await contexts.CreateDbContextAsync())
        {
            db.ObjectGroups.AddRange(new ObjectGroupRow { Id = ids[0], Name = "Repris ancien", CreatedAt = now, UpdatedAt = now },
                new ObjectGroupRow { Id = ids[1], Name = "Ordinaire ancien", CreatedAt = now, UpdatedAt = now },
                new ObjectGroupRow { Id = ids[2], Name = "Parent ancien", CreatedAt = now, UpdatedAt = now });
            db.ObjectGroupMembers.AddRange(new ObjectGroupMemberRow { GroupId = ids[0], Type = ObjectMemberType.Datacenter, MemberId = "dc-ancien" },
                new ObjectGroupMemberRow { GroupId = ids[1], Type = ObjectMemberType.Pool, MemberId = "dc/ancien" },
                new ObjectGroupMemberRow { GroupId = ids[2], Type = ObjectMemberType.Group, MemberId = ids[0] },
                new ObjectGroupMemberRow { GroupId = ids[2], Type = ObjectMemberType.Group, MemberId = ids[1] });
            db.RoleAssignments.AddRange(
                new RoleAssignmentRow
                {
                    PrincipalType = PrincipalType.User, PrincipalId = "user:repris-ancien", Profile = Profiles.LectureInfra, ScopeType = ScopeType.Group,
                    ScopeId = ids[0], CreatedAt = now
                },
                new RoleAssignmentRow
                {
                    PrincipalType = PrincipalType.User, PrincipalId = "user:ordinaire-ancien", Profile = Profiles.LectureInfra, ScopeType = ScopeType.Group,
                    ScopeId = ids[1], CreatedAt = now
                });
            await db.SaveChangesAsync();
        }

        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Excluded));
        // File from an older version: the group still carries the "carried over" badge, and an object of a kind that is gone.
        var content = await RewriteAsync(export.ContentBase64, array =>
        {
            foreach (var row in array.OfType<JsonObject>())
                if (row["Id"] is JsonValue id && id.TryGetValue<string>(out var text) && text == ids[0] && row.ContainsKey("Name"))
                    row["Imported"] = true;
            if (array.OfType<JsonObject>().Any(r => r["GroupId"]?.GetValue<string>() == ids[1]))
                array.Add(new JsonObject { ["GroupId"] = ids[1], ["Type"] = 15, ["MemberId"] = "dc-ancien", ["Label"] = "ressources" });
        });
        await using (var db = await contexts.CreateDbContextAsync())
        {
            await db.RoleAssignments.Where(a => a.PrincipalId.EndsWith("-ancien")).ExecuteDeleteAsync();
            await db.ObjectGroups.Where(g => ids.Contains(g.Id)).ExecuteDeleteAsync();
        }

        var preview = await PostAsync<ConfigurationImportReportDto>("/api/configuration/verifier", new ConfigurationImportRequest
        {
            ContentBase64 = content, Modes = Modes(ConfigurationParts.Rights)
        });
        var report = await ImportVerifiedAsync(new ConfigurationImportRequest
        {
            ContentBase64 = content, Modes = Modes(ConfigurationParts.Rights)
        });

        await using var check = await contexts.CreateDbContextAsync();
        var groups = await check.ObjectGroups.Where(g => ids.Contains(g.Id)).Select(g => g.Id).OrderBy(id => id).ToListAsync();
        var members = (await check.ObjectGroupMembers.Where(m => ids.Contains(m.GroupId)).ToListAsync())
            .Select(m => $"{m.GroupId}:{m.Type}:{m.MemberId}").Order().ToList();
        var rights = await check.RoleAssignments.Where(a => a.PrincipalId.EndsWith("-ancien")).Select(a => a.PrincipalId).ToListAsync();
        await using var audits = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        var last = await audits.AuditLog.Where(a => a.Action == AuditActions.ConfigurationImport).OrderByDescending(a => a.Id).FirstAsync();
        var skipped = "Groupe d'objets « Repris ancien » ignoré : format ancien qui élargirait les droits ; à recréer à la main.";
        Assert.Multiple(() =>
        {
            Assert.That(report.Applied, Is.True, "le reste s'importe");
            Assert.That(groups, Is.EqualTo(new[] { "groupe-ordinaire-ancien", "groupe-parent-ancien" }), "groupe repris laissé de côté");
            Assert.That(members, Is.EqualTo(new[] { "groupe-ordinaire-ancien:Pool:dc/ancien", "groupe-parent-ancien:Group:groupe-ordinaire-ancien" }),
                "ni ses objets, ni sa place dans un autre groupe, ni l'objet de nature inconnue");
            Assert.That(rights, Is.EqualTo(new[] { "user:ordinaire-ancien" }), "le droit sur le groupe repris n'est pas importé");
            Assert.That(preview.Parts.Single(p => p.Key == ConfigurationParts.Rights).Warnings, Has.Member(skipped), "dit dès la vérification");
            Assert.That(report.Parts.Single(p => p.Key == ConfigurationParts.Rights).Warnings, Has.Member(skipped));
            Assert.That(last.DetailParts, Does.Contain("Repris ancien"), "noté au journal d'audit");
        });
    }

    /// <summary>Security: a right already there under another number, or duplicated in the file, cancelled the whole import (500).</summary>
    [Test]
    public async Task Import_WhenARightIsAlreadyHereUnderAnotherIdOrTwiceInTheFile_ShouldMatchItInsteadOfFailing()
    {
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            db.RoleAssignments.Add(new RoleAssignmentRow
            {
                PrincipalType = PrincipalType.User, PrincipalId = "user:jumeau-025", Profile = Profiles.LectureInfra, ScopeType = ScopeType.All, CreatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Excluded));
        var content = await RewriteAsync(export.ContentBase64, array =>
        {
            if (array.OfType<JsonObject>().FirstOrDefault(r => r["PrincipalId"]?.GetValue<string>() == "user:jumeau-025") is not { } right)
                return;
            var id = right["Id"]!.GetValue<long>();
            right["Id"] = id + 1_000_000;
            var twin = (JsonObject)right.DeepClone();
            twin["Id"] = id + 2_000_000;
            array.Add(twin);
        });

        var report = await ImportVerifiedAsync(new ConfigurationImportRequest
        {
            ContentBase64 = content, Modes = Modes(ConfigurationParts.Rights)
        });

        await using var check = await contexts.CreateDbContextAsync();
        Assert.Multiple(async () =>
        {
            Assert.That(report.Applied, Is.True);
            Assert.That(await check.RoleAssignments.CountAsync(a => a.PrincipalId == "user:jumeau-025"), Is.EqualTo(1));
            Assert.That(report.Parts.Single(p => p.Key == ConfigurationParts.Rights).Warnings,
                Has.Some.StartsWith("Droits du fichier déjà présents ici").And.Some.EndsWith(": 2."));
        });
    }

    /// <summary>Copy of an export where each JSON array goes through <paramref name="edit" />.</summary>
    private static async Task<string> RewriteAsync(string base64, Action<JsonArray> edit)
    {
        var rewritten = new MemoryStream();
        using (var source = new ZipArchive(new MemoryStream(Convert.FromBase64String(base64))))
        using (var target = new ZipArchive(rewritten, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var entry in source.Entries)
            {
                var text = await new StreamReader(entry.Open()).ReadToEndAsync();
                try
                {
                    var node = JsonNode.Parse(text);
                    Visit(node, edit);
                    text = node!.ToJsonString();
                }
                catch (JsonException)
                {
                }

                await using var writer = new StreamWriter(target.CreateEntry(entry.FullName).Open());
                await writer.WriteAsync(text);
            }

        return Convert.ToBase64String(rewritten.ToArray());

        static void Visit(JsonNode? node, Action<JsonArray> edit)
        {
            if (node is JsonArray array)
            {
                edit(array);
                foreach (var item in array.ToList())
                    Visit(item, edit);
            }
            else if (node is JsonObject obj)
                foreach (var (_, value) in obj.ToList())
                    Visit(value, edit);
        }
    }

    // A failing import (unique index on save) erases no secret from the vault.
    [Test]
    public async Task Import_WhenItFailsAfterClearingASecret_ShouldKeepTheSecretInTheVault()
    {
        await using var db = await DbAsync();
        var endpoint = await db.Endpoints.OrderBy(e => e.Id).FirstAsync();
        var coffre = _Factory.Services.GetRequiredService<Wilco.Connecteur.Coffre.ICoffreSecrets>();
        var cle = Wilco.Connecteur.Coffre.CleSecret.DuPointAcces(endpoint.Id);
        var before = coffre.Lire(cle);
        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Excluded));
        var content = await RewriteAsync(export.ContentBase64, array =>
        {
            if (array.OfType<JsonObject>().FirstOrDefault(o => o["Id"]?.ToString() == endpoint.Id && o.ContainsKey("ApiUrl")) is not { } row)
                return;
            row["ApiUrl"] = "https://ailleurs-r29.test:8006";
            var clone = (JsonObject)row.DeepClone();
            clone["Id"] = "clone-r29";
            array.Add(clone);
        });

        var response = await _Client.PostAsJsonAsync("/api/configuration/importer", new ConfigurationImportRequest
        {
            ContentBase64 = content, Modes = Modes(ConfigurationParts.Datacenters)
        }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(before, Is.Not.Null.And.Not.Empty, "jeton au coffre avant l'import");
            Assert.That(response.IsSuccessStatusCode, Is.False, "nom et numéro en double : l'import échoue");
            Assert.That(coffre.Lire(cle), Is.EqualTo(before), "import en échec : le jeton reste au coffre");
        });
    }

    // An older file, without a column added since, does not put it back to its default value.
    [Test]
    public async Task Import_WhenTheFileLacksANewerColumn_ShouldKeepItsCurrentValue()
    {
        await using (var db = await DbAsync())
        {
            var endpoint = await db.Endpoints.OrderBy(e => e.Id).FirstAsync();
            endpoint.RamWarningPercent = 77;
            await db.SaveChangesAsync();
        }

        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Excluded));
        var content = await RewriteAsync(export.ContentBase64, array =>
        {
            foreach (var row in array.OfType<JsonObject>())
                row.Remove("RamWarningPercent");
        });

        var report = await ImportVerifiedAsync(new ConfigurationImportRequest
        {
            ContentBase64 = content, Modes = Modes(ConfigurationParts.Datacenters)
        });
        await using var check = await DbAsync();
        var kept = await check.Endpoints.OrderBy(e => e.Id).Select(e => e.RamWarningPercent).FirstAsync();

        Assert.Multiple(() =>
        {
            Assert.That(report.Applied, Is.True);
            Assert.That(kept, Is.EqualTo(77), "colonne absente du fichier : valeur gardée");
        });
    }

    // --- U14 qualification: all or nothing, unknown key, author, stale check, all errors, threshold pairs ---

    private const string DebianSite = "operations.failles.debian-site";

    private static string Forged(string part, JsonObject tables)
    {
        var manifest = new ConfigurationManifest
        {
            AppVersion = BuildVersion.Of(typeof(ConfigurationTransferService).Assembly), Secrets = ConfigurationSecrets.Excluded,
            Parts = [new ConfigurationPartInfo(part, ConfigurationParts.FileOf(part), 1)]
        };
        return Convert.ToBase64String(ConfigurationPackage.Write(manifest, new Dictionary<string, JsonObject> { [part] = tables }));
    }

    private static JsonObject Settings(params (string Key, string Value)[] rows) =>
        new() { ["AppSettings"] = new JsonArray([.. rows.Select(r => (JsonNode)new JsonObject { ["Key"] = r.Key, ["Value"] = r.Value })]) };

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(string path, ConfigurationImportRequest request)
    {
        var response = await _Client.PostAsJsonAsync(path, request, ApiFactory.Json);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<SettingRow?> SettingAsync(string key)
    {
        await using var db = await DbAsync();
        return await db.AppSettings.AsNoTracking().SingleOrDefaultAsync(r => r.Key == key);
    }

    private async Task ForgetSettingAsync(string key)
    {
        await using var db = await DbAsync();
        db.AppSettings.RemoveRange(db.AppSettings.Where(r => r.Key == key));
        await db.SaveChangesAsync();
    }

    [Test]
    public async Task Verify_WhenASettingKeyIsUnknown_ShouldRefuseTheFileNamingTheKey()
    {
        var (status, body) = await SendAsync("/api/configuration/verifier", new ConfigurationImportRequest
        {
            ContentBase64 = Forged(ConfigurationParts.Settings, Settings(("nope.inconnu", "3"))), Modes = Modes(ConfigurationParts.Settings)
        });

        Assert.Multiple(async () =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
            Assert.That(body, Does.Contain("nope.inconnu"));
            Assert.That(await SettingAsync("nope.inconnu"), Is.Null, "jamais écrite");
        });
    }

    [Test]
    public async Task Import_WhenTheFileNamesAnotherAuthor_ShouldRecordTheImporterAndNow()
    {
        var tables = Settings((DebianSite, "https://tracker.example.test/u14"));
        ((JsonObject)tables["AppSettings"]![0]!)["UpdatedBy"] = "forge@example.com";
        ((JsonObject)tables["AppSettings"]![0]!)["UpdatedAt"] = "2001-01-01T00:00:00+00:00";
        var before = DateTimeOffset.UtcNow.AddMinutes(-1);

        var report = await ImportVerifiedAsync(new ConfigurationImportRequest
        {
            ContentBase64 = Forged(ConfigurationParts.Settings, tables), Modes = Modes(ConfigurationParts.Settings)
        });
        var row = await SettingAsync(DebianSite);
        await ForgetSettingAsync(DebianSite);

        Assert.Multiple(() =>
        {
            Assert.That(report.Applied, Is.True);
            Assert.That(row?.Value, Is.EqualTo("https://tracker.example.test/u14"));
            Assert.That(row?.UpdatedBy, Is.EqualTo("tester@example.com"), "l'auteur est qui importe, pas celui du fichier");
            Assert.That(row?.UpdatedAt, Is.GreaterThan(before), "date de l'import");
        });
    }

    [Test]
    public async Task Import_WhenOnlyASignInHappenedSinceVerification_ShouldStillApply()
    {
        // Sign-in of a person between "Check" and "Import": the sign-in date, ignored in the comparison, does not change the token.
        await PostAsync<TemporaryPasswordDto>("/api/rights/users", new UserUpsertRequest { Login = "jeton.connexion", DisplayName = "Connexion entre-temps" });
        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Excluded));
        var request = new ConfigurationImportRequest { ContentBase64 = export.ContentBase64, Modes = Modes(ConfigurationParts.Rights) };
        var verified = await PostAsync<ConfigurationImportReportDto>("/api/configuration/verifier", request);
        await using (var db = await DbAsync())
            await db.Users.Where(u => u.Login == "jeton.connexion").ExecuteUpdateAsync(s => s.SetProperty(u => u.LastLoginAt, DateTimeOffset.UtcNow));

        var (status, body) = await SendAsync("/api/configuration/importer", request with { VerificationToken = verified.VerificationToken });

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
    }

    [Test]
    public async Task Import_WhenNotVerifiedFirst_ShouldRefuseAndWriteNothing()
    {
        var request = new ConfigurationImportRequest
        {
            ContentBase64 = Forged(ConfigurationParts.Settings, Settings((DebianSite, "https://tracker.example.test/sans-jeton"))), Modes = Modes(ConfigurationParts.Settings)
        };

        var (missing, body) = await SendAsync("/api/configuration/importer", request);
        var (empty, _) = await SendAsync("/api/configuration/importer", request with { VerificationToken = "" });
        var written = await SettingAsync(DebianSite);
        var applied = await ImportVerifiedAsync(request);
        await ForgetSettingAsync(DebianSite);

        Assert.Multiple(() =>
        {
            Assert.That(missing, Is.EqualTo(HttpStatusCode.BadRequest), body);
            Assert.That(body, Does.Contain("CONFIGURATION_NOT_VERIFIED").And.Contain("Vérifiez d'abord le fichier : l'import applique seulement ce qui a été vérifié."));
            Assert.That(empty, Is.EqualTo(HttpStatusCode.BadRequest), "jeton vide refusé aussi");
            Assert.That(written, Is.Null, "rien écrit sans vérification");
            Assert.That(applied.Applied, Is.True, "avec le bon jeton : importé");
        });
    }

    [Test]
    public async Task Import_WhenTheModeChangedSinceVerification_ShouldRefuseAndWriteNothing()
    {
        // Checked in Merge ("0 removed"), imported in Replace (removes the settings absent from the file): the token covers the modes.
        var content = Forged(ConfigurationParts.Settings, Settings((DebianSite, "https://tracker.example.test/mode")));
        var merge = new ConfigurationImportRequest { ContentBase64 = content, Modes = Modes(ConfigurationParts.Settings) };
        var replace = merge with { Modes = Modes(ConfigurationParts.Settings, ConfigurationImportMode.Replace) };
        var verifiedMerge = await PostAsync<ConfigurationImportReportDto>("/api/configuration/verifier", merge);
        var verifiedReplace = await PostAsync<ConfigurationImportReportDto>("/api/configuration/verifier", replace);

        var (refused, body) = await SendAsync("/api/configuration/importer", replace with { VerificationToken = verifiedMerge.VerificationToken });
        var (noPart, _) = await SendAsync("/api/configuration/importer", merge with { Modes = new Dictionary<string, ConfigurationImportMode>(), VerificationToken = verifiedMerge.VerificationToken });
        var written = await SettingAsync(DebianSite);
        var applied = await PostAsync<ConfigurationImportReportDto>("/api/configuration/importer", merge with { VerificationToken = verifiedMerge.VerificationToken });
        await ForgetSettingAsync(DebianSite);

        Assert.Multiple(() =>
        {
            Assert.That(verifiedMerge.VerificationToken, Is.Not.EqualTo(verifiedReplace.VerificationToken), "le jeton dépend du mode");
            Assert.That(refused, Is.EqualTo(HttpStatusCode.Conflict), body);
            Assert.That(body, Does.Contain("CONFIGURATION_STALE"));
            Assert.That(noPart, Is.EqualTo(HttpStatusCode.Conflict), "partie retirée de la demande : jeton périmé aussi");
            Assert.That(written, Is.Null, "rien écrit par l'import refusé");
            Assert.That(applied.Applied, Is.True, "mêmes modes que la vérification : importé");
        });
    }

    [Test]
    public async Task Import_WhenTheConfigurationChangedSinceVerification_ShouldRefuseUntilVerifiedAgain()
    {
        var content = Forged(ConfigurationParts.Settings, Settings((DebianSite, "https://tracker.example.test/verifie")));
        var request = new ConfigurationImportRequest { ContentBase64 = content, Modes = Modes(ConfigurationParts.Settings) };
        var verified = await PostAsync<ConfigurationImportReportDto>("/api/configuration/verifier", request);
        // Another administrator changes the configuration between "Check" and "Import".
        var other = await _Client.PutAsJsonAsync($"/api/settings/{DebianSite}", new { value = "https://tracker.example.test/autre" }, ApiFactory.Json);

        var (stale, body) = await SendAsync("/api/configuration/importer", request with { VerificationToken = verified.VerificationToken });
        var (otherFile, _) = await SendAsync("/api/configuration/importer", request with
        {
            ContentBase64 = Forged(ConfigurationParts.Settings, Settings((DebianSite, "https://tracker.example.test/autre-fichier"))),
            VerificationToken = verified.VerificationToken
        });
        var kept = await SettingAsync(DebianSite);
        var again = await PostAsync<ConfigurationImportReportDto>("/api/configuration/verifier", request);
        var applied = await PostAsync<ConfigurationImportReportDto>("/api/configuration/importer", request with { VerificationToken = again.VerificationToken });
        var after = await SettingAsync(DebianSite);
        await ForgetSettingAsync(DebianSite);

        Assert.Multiple(() =>
        {
            Assert.That(other.IsSuccessStatusCode, Is.True, "réglage changé par l'écran");
            Assert.That(verified.VerificationToken, Is.Not.Null.And.Not.Empty);
            Assert.That(stale, Is.EqualTo(HttpStatusCode.Conflict), body);
            Assert.That(body, Does.Contain("La configuration a changé depuis la vérification : vérifiez de nouveau."));
            Assert.That(otherFile, Is.EqualTo(HttpStatusCode.Conflict), "fichier changé depuis la vérification");
            Assert.That(kept?.Value, Is.EqualTo("https://tracker.example.test/autre"), "rien écrit par l'import refusé");
            Assert.That(applied.Applied, Is.True, "vérifié de nouveau : importé");
            Assert.That(after?.Value, Is.EqualTo("https://tracker.example.test/verifie"));
        });
    }

    [Test]
    public async Task Verify_WhenSeveralRowsAreInvalid_ShouldListEveryError()
    {
        var (status, body) = await SendAsync("/api/configuration/verifier", new ConfigurationImportRequest
        {
            ContentBase64 = Forged(ConfigurationParts.Settings, Settings((DebianSite, "javascript:alert(1)"), ("nope.premier", "1"), ("nope.second", "2"))),
            Modes = Modes(ConfigurationParts.Settings)
        });

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
            Assert.That(body, Does.Contain("3 erreurs"));
            Assert.That(body, Does.Contain("traqueur Debian").And.Contain("nope.premier").And.Contain("nope.second"));
        });
    }

    [Test]
    public async Task Verify_WhenAnOrderedPairIsCrossed_ShouldRefuseLikeTheSettingsScreen()
    {
        var (status, body) = await SendAsync("/api/configuration/verifier", new ConfigurationImportRequest
        {
            ContentBase64 = Forged(ConfigurationParts.Settings, Settings(("operations.nouvelle-vm.ip-debut", "200"), ("operations.nouvelle-vm.ip-fin", "100"))),
            Modes = Modes(ConfigurationParts.Settings)
        });
        var screen = await _Client.PutAsJsonAsync("/api/settings/operations.nouvelle-vm.ip-fin", new { value = "1" }, ApiFactory.Json);

        Assert.Multiple(async () =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
            Assert.That(body, Does.StartWith("{").And.Contain("Fichier refusé"));
            Assert.That(await SettingAsync("operations.nouvelle-vm.ip-debut"), Is.Null, "rien écrit");
            Assert.That(screen.IsSuccessStatusCode, Is.False, "même règle que l'écran");
        });
    }

    /// <summary>The passkey signed a schedule as it was: written or removed by the file, its signature goes; untouched, it stays.</summary>
    [Test]
    public async Task Import_WhenItWritesOrRemovesASignedSchedule_ShouldDropItsSignature()
    {
        ActionScheduleRow Schedule(string name, string datacenter) => new()
        {
            DatacenterId = datacenter, Name = name, VmIdsJson = "[]", StepsJson = "[]", WhenJson = "{}", UserId = "u", UserEmail = "u@example.com", UserRolesJson = "[]", AccessJson = "{}"
        };
        string Reference(ActionScheduleRow row) => PasskeyScheduling.Owner("plan", row.Id);
        await using var db = await DbAsync();
        var datacenter = await db.Endpoints.Where(e => e.Kind == EndpointKind.Pve).Select(e => e.Id).FirstAsync();
        var (changed, same, removed) = (Schedule("changed", datacenter), Schedule("same", datacenter), Schedule("removed", datacenter));
        db.ActionSchedules.AddRange(changed, same);
        await db.SaveChangesAsync();
        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Excluded));
        changed.Name = "changed since";
        db.ActionSchedules.Add(removed);
        await db.SaveChangesAsync();
        db.PasskeyJobScopes.AddRange(new[] { changed, same, removed }.Select(s => new PasskeyJobScopeRow
        {
            Reference = Reference(s), UserId = "u", DatacenterId = datacenter, ProofJson = "{}", CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1)
        }));
        await db.SaveChangesAsync();
        var request = new ConfigurationImportRequest
        {
            ContentBase64 = export.ContentBase64, Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Schedules] = ConfigurationImportMode.Replace }
        };

        await PostAsync<ConfigurationImportReportDto>("/api/configuration/verifier", request);
        var verified = await db.PasskeyJobScopes.CountAsync();
        await ImportVerifiedAsync(request);
        var left = await db.PasskeyJobScopes.Select(s => s.Reference).ToListAsync();
        await db.PasskeyJobScopes.ExecuteDeleteAsync();
        await db.ActionSchedules.ExecuteDeleteAsync();

        Assert.That(verified, Is.EqualTo(3), "a check writes nothing");
        Assert.That(left, Is.EqualTo(new[] { Reference(same) }));
    }

    /// <summary>Schedules ticked without their datacenter: the refusal names them and says what to tick, not a rule of the database.</summary>
    [Test]
    public async Task Verify_WhenTheDatacenterOfAScheduleWouldNotExist_ShouldNameTheSchedule()
    {
        await using var db = await DbAsync();
        var datacenter = await db.Endpoints.Where(e => e.Kind == EndpointKind.Pve).Select(e => e.Id).FirstAsync();
        db.ActionSchedules.Add(new ActionScheduleRow
        {
            DatacenterId = datacenter, Name = "Nuit de Lyon", VmIdsJson = "[]", StepsJson = "[]", WhenJson = "{}", UserId = "u", UserEmail = "u@example.com", UserRolesJson = "[]", AccessJson = "{}"
        });
        await db.SaveChangesAsync();
        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export", Export(ConfigurationSecrets.Excluded));
        await db.ActionSchedules.ExecuteDeleteAsync();
        var content = await RewriteAsync(export.ContentBase64, array =>
        {
            foreach (var row in array.OfType<JsonObject>().Where(r => r["Name"]?.ToString() == "Nuit de Lyon"))
                row["DatacenterId"] = "absent";
        });

        var (status, body) = await SendAsync("/api/configuration/verifier", new ConfigurationImportRequest
        {
            ContentBase64 = content, Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Schedules] = ConfigurationImportMode.Merge }
        });

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain("Nuit de Lyon").And.Contain("Datacenters").And.Not.Contain("FK_"));
    }

    [Test]
    public async Task Verify_WhenARowOfAnotherTableIsUnreadable_ShouldRefuseTheWholeFile()
    {
        var tables = new JsonObject { ["ActionSchedules"] = new JsonArray(new JsonObject { ["Id"] = "pas-un-nombre", ["Name"] = "Forgée" }) };
        var package = ConfigurationPackage.Write(new ConfigurationManifest
        {
            AppVersion = BuildVersion.Of(typeof(ConfigurationTransferService).Assembly), Secrets = ConfigurationSecrets.Excluded,
            Parts = [new ConfigurationPartInfo(ConfigurationParts.Settings, ConfigurationParts.FileOf(ConfigurationParts.Settings), 1),
                new ConfigurationPartInfo(ConfigurationParts.Schedules, ConfigurationParts.FileOf(ConfigurationParts.Schedules), 1)]
        }, new Dictionary<string, JsonObject>
        {
            [ConfigurationParts.Settings] = Settings((DebianSite, "https://tracker.example.test/ligne")), [ConfigurationParts.Schedules] = tables
        });
        var request = new ConfigurationImportRequest
        {
            ContentBase64 = Convert.ToBase64String(package),
            Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Settings] = ConfigurationImportMode.Merge, [ConfigurationParts.Schedules] = ConfigurationImportMode.Merge }
        };

        var (verify, body) = await SendAsync("/api/configuration/verifier", request);
        var (import, _) = await SendAsync("/api/configuration/importer", request);

        Assert.Multiple(async () =>
        {
            Assert.That(verify, Is.EqualTo(HttpStatusCode.BadRequest), body);
            Assert.That(body, Does.Contain("ActionSchedules"));
            Assert.That(import, Is.EqualTo(HttpStatusCode.BadRequest), "ligne illisible : tout le fichier refusé, jamais sautée");
            Assert.That(await SettingAsync(DebianSite), Is.Null, "l'autre partie n'est pas écrite non plus");
        });
    }

    [Test]
    public async Task Import_WhenTheDatabaseRefusesALaterPart_ShouldSayItAtTheCheckAndLeaveTheDatabaseUnchanged()
    {
        await using (var db = await DbAsync())
        {
            if (!await db.Endpoints.AnyAsync(e => e.Name == "Export"))
                Assert.Inconclusive("datacenter Export absent");
        }

        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export",
            new ConfigurationExportRequest { Parts = [ConfigurationParts.Settings, ConfigurationParts.Datacenters], Secrets = ConfigurationSecrets.Excluded });
        // Setting changed (Settings part), then a duplicate datacenter (same name, other Id): the database refuses at write.
        var content = await RewriteAsync(export.ContentBase64, array =>
        {
            if (array.OfType<JsonObject>().Any(o => o.ContainsKey("Key")))
                array.Add(new JsonObject { ["Key"] = DebianSite, ["Value"] = "https://tracker.example.test/moitie" });
            if (array.OfType<JsonObject>().FirstOrDefault(o => o.ContainsKey("ApiUrl") && o["Name"]?.ToString() == "Export") is { } row)
            {
                var clone = (JsonObject)row.DeepClone();
                clone["Id"] = "doublon-u14";
                array.Add(clone);
            }
        });
        await using var before = await DbAsync();
        var endpoints = await before.Endpoints.CountAsync();

        // The check writes everything then undoes it: the refusal comes before the import.
        var (status, body) = await SendAsync("/api/configuration/verifier", new ConfigurationImportRequest
        {
            ContentBase64 = content,
            Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Settings] = ConfigurationImportMode.Merge, [ConfigurationParts.Datacenters] = ConfigurationImportMode.Merge }
        });
        await using var after = await DbAsync();

        Assert.Multiple(async () =>
        {
            Assert.That((int)status, Is.EqualTo(400), body);
            Assert.That(await SettingAsync(DebianSite), Is.Null, "réglage de la première partie remis en arrière");
            Assert.That(await after.Endpoints.CountAsync(), Is.EqualTo(endpoints), "aucun datacenter ajouté");
        });
    }
}
