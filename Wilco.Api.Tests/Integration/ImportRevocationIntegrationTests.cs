using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Permissions taken away by an imported file: the same revocations as from the Permissions page (API tokens of a disabled or deleted account,
///     passkey scopes of whoever loses a permission), each traced; whoever the file leaves as they were keeps everything.
/// </summary>
[TestFixture]
public sealed class ImportRevocationIntegrationTests
{
    private readonly List<string> _Dropped = [];

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        _Client = _Factory.CreateClient();
        _Factory.Services.GetRequiredService<RegistrePortees>().PersonneRetiree += Drop;
    }

    [SetUp]
    public async Task SetUp()
    {
        await _Factory.ResetAsync();
        lock (_Dropped)
            _Dropped.Clear();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Factory.Services.GetRequiredService<RegistrePortees>().PersonneRetiree -= Drop;
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private void Drop(string person)
    {
        lock (_Dropped)
            _Dropped.Add(person);
    }

    private bool ScopesDropped(string id)
    {
        lock (_Dropped)
            return _Dropped.Contains("user:" + id);
    }

    [Test]
    public async Task ImportAsync_WhenTheFileDisablesAPerson_ShouldRevokeTheirTokensAndTheirPasskeyScopes()
    {
        var (person, other) = (await PersonAsync(), await PersonAsync());

        await ImportAsync(ConfigurationImportMode.Merge, "Users", row =>
        {
            if (Has(row, "Id", person))
                row["Enabled"] = false;
            return true;
        });

        var entry = await EntryAsync(AuditActions.UserUpdate, person);
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await RevokedAsync(person), Is.True);
            Assert.That(ScopesDropped(person), Is.True);
            Assert.That(entry, Is.Not.Null);
            // Someone the file does not change keeps everything.
            Assert.That(await RevokedAsync(other), Is.False);
            Assert.That(ScopesDropped(other), Is.False);
        });
    }

    [Test]
    public async Task ImportAsync_WhenTheFileRemovesAPerson_ShouldRevokeTheirTokensAndTheirPasskeyScopes()
    {
        var (person, other) = (await PersonAsync(), await PersonAsync());

        await ImportAsync(ConfigurationImportMode.Replace, "Users", row => !Has(row, "Id", person));

        var entry = await EntryAsync(AuditActions.UserDelete, person);
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await RevokedAsync(person), Is.True);
            Assert.That(ScopesDropped(person), Is.True);
            Assert.That(entry, Is.Not.Null);
            Assert.That(await RevokedAsync(other), Is.False);
            Assert.That(ScopesDropped(other), Is.False);
        });
    }

    [Test]
    public async Task ImportAsync_WhenTheFileRemovesAPermission_ShouldDropThePasskeyScopesAndKeepTheTokens()
    {
        var (person, other) = (await PersonAsync(), await PersonAsync());

        await ImportAsync(ConfigurationImportMode.Replace, "RoleAssignments", row => !Has(row, "PrincipalId", person));

        var entry = await EntryAsync(AuditActions.RightRevoke, person);
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(ScopesDropped(person), Is.True);
            Assert.That(entry, Is.Not.Null);
            // As from the Permissions page: a token never exceeds the permissions its person still has.
            Assert.That(await RevokedAsync(person), Is.False);
            Assert.That(ScopesDropped(other), Is.False);
        });
    }

    [Test]
    public async Task ImportAsync_WhenTheFileTakesAPersonOutOfAGroup_ShouldDropTheirPasskeyScopes()
    {
        var (person, other) = (await PersonAsync(), await PersonAsync());
        await using (var db = await DbAsync())
        {
            db.Groups.Add(new GroupRow { Id = "ops", Name = "Ops", CreatedAt = DateTimeOffset.UtcNow });
            db.GroupMembers.AddRange(new GroupMemberRow { GroupId = "ops", UserId = person }, new GroupMemberRow { GroupId = "ops", UserId = other });
            db.RoleAssignments.Add(new RoleAssignmentRow { PrincipalType = PrincipalType.Group, PrincipalId = "ops", Profile = Profiles.OperateurInfra, ScopeType = ScopeType.All, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        await ImportAsync(ConfigurationImportMode.Replace, "GroupMembers", row => !Has(row, "UserId", person));

        Assert.Multiple(() =>
        {
            Assert.That(ScopesDropped(person), Is.True);
            Assert.That(ScopesDropped(other), Is.False);
        });
    }

    [Test]
    public async Task ImportAsync_WhenTheFileChangesNobody_ShouldRevokeNothing()
    {
        var person = await PersonAsync();

        await ImportAsync(ConfigurationImportMode.Replace, "Users", _ => true);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await RevokedAsync(person), Is.False);
            Assert.That(ScopesDropped(person), Is.False);
            Assert.That(await EntryAsync(AuditActions.UserUpdate, person), Is.Null);
        });
    }

    // An imported file must not be the way round the second admin: neither the password, nor the address a reset goes to.
    [Test]
    public async Task ImportAsync_WhenTheFileHasAnotherPasswordForAnAdmin_ShouldKeepTheirsAndReplaceTheOthers()
    {
        var (admin, other) = (await PersonAsync(Profiles.AdminInfra), await PersonAsync());
        async Task SetAsync(string hash, string mail)
        {
            await using var write = await DbAsync();
            await write.Users.Where(u => u.Id == admin || u.Id == other).ExecuteUpdateAsync(u => u.SetProperty(x => x.PasswordHash, hash).SetProperty(x => x.Email, x => x.Login + mail));
        }

        await SetAsync("from-file", "@file.example");
        var file = await PostAsync<ConfigurationExportDto>("/api/configuration/export",
            new ConfigurationExportRequest { Parts = [ConfigurationParts.Rights], Secrets = ConfigurationSecrets.Encrypted, Password = "mot-de-passe-export" });
        await SetAsync("from-here", "@here.example");
        var request = new ConfigurationImportRequest
        {
            ContentBase64 = file.ContentBase64, Password = "mot-de-passe-export",
            Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Rights] = ConfigurationImportMode.Merge }
        };
        var check = await PostAsync<ConfigurationImportReportDto>("/api/configuration/verifier", request);
        await PostAsync<ConfigurationImportReportDto>("/api/configuration/importer", request with { VerificationToken = check.VerificationToken });

        await using var db = await DbAsync();
        var rows = await db.Users.AsNoTracking().Where(u => u.Id == admin || u.Id == other).ToDictionaryAsync(u => u.Id);
        Assert.Multiple(() =>
        {
            Assert.That((rows[admin].PasswordHash, rows[admin].Email), Is.EqualTo(("from-here", rows[admin].Login + "@here.example")));
            Assert.That((rows[other].PasswordHash, rows[other].Email), Is.EqualTo(("from-file", rows[other].Login + "@file.example")));
            Assert.That(string.Join('\n', check.Parts.Single().Warnings), Does.Contain(rows[admin].Login), "dit dès la vérification");
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ImportAsync_WhenTheFileGivesTheAdmin_ShouldRefuseOnlyIfAnotherAdminCanConfirm(bool otherAdmin)
    {
        if (otherAdmin)
            await PersonAsync(Profiles.AdminInfra);
        var person = await PersonAsync();

        var (status, body) = await SendAsync(row =>
        {
            if (Has(row, "PrincipalId", person))
                row["Profile"] = Profiles.AdminInfra;
        });

        await using var db = await DbAsync();
        var profile = await db.RoleAssignments.Where(a => a.PrincipalId == person).Select(a => a.Profile).SingleAsync();
        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(otherAdmin ? HttpStatusCode.BadRequest : HttpStatusCode.OK), body);
            Assert.That(profile, Is.EqualTo(Profiles.LectureInfra), "la vérification n'écrit rien");
            if (otherAdmin)
                Assert.That(body, Does.Contain("Person " + person[..8]));
        });
    }

    /// <summary>Check of an export whose permissions are changed first.</summary>
    private async Task<(HttpStatusCode Status, string Body)> SendAsync(Action<JsonObject> change)
    {
        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export",
            new ConfigurationExportRequest { Parts = [ConfigurationParts.Rights], Secrets = ConfigurationSecrets.Excluded });
        var package = ConfigurationPackage.Read(Convert.FromBase64String(export.ContentBase64), 1 << 26);
        foreach (var row in ((JsonArray)package.Parts[ConfigurationParts.Rights]["RoleAssignments"]!).OfType<JsonObject>())
            change(row);
        var response = await _Client.PostAsJsonAsync("/api/configuration/verifier", new ConfigurationImportRequest
        {
            ContentBase64 = Convert.ToBase64String(ConfigurationPackage.Write(package.Manifest, package.Parts)),
            Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Rights] = ConfigurationImportMode.Merge }
        }, ApiFactory.Json);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private Task<WilcoDbContext> DbAsync() => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    /// <summary>Active account with one permission and one API token.</summary>
    private async Task<string> PersonAsync(string profile = Profiles.LectureInfra)
    {
        var id = Guid.NewGuid().ToString("N");
        await using var db = await DbAsync();
        db.Users.Add(new UserRow { Id = id, Login = "p" + id[..8], DisplayName = "Person " + id[..8], CreatedAt = DateTimeOffset.UtcNow });
        db.RoleAssignments.Add(new RoleAssignmentRow { PrincipalType = PrincipalType.User, PrincipalId = id, Profile = profile, ScopeType = ScopeType.All, CreatedAt = DateTimeOffset.UtcNow });
        var token = ApiTokenRules.Generate();
        db.ApiTokens.Add(new ApiTokenRow
        {
            OwnerId = "user:" + id, OwnerLogin = "p" + id[..8], Name = "script", Hash = ApiTokenRules.Hash(token), Hint = ApiTokenRules.Hint(token),
            CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(30)
        });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<bool> RevokedAsync(string id)
    {
        await using var db = await DbAsync();
        return await db.ApiTokens.Where(t => t.OwnerId == "user:" + id).Select(t => t.RevokedAt != null).SingleAsync();
    }

    private async Task<AuditEntryRow?> EntryAsync(string action, string id)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        return await db.AuditLog.AsNoTracking().FirstOrDefaultAsync(a => a.Action == action && a.EntityId == id);
    }

    private static bool Has(JsonObject row, string column, string value) => row[column]?.GetValue<string>() == value;

    /// <summary>Export of the permissions, rows of <paramref name="table" /> kept or not (and changed) by <paramref name="keep" />, checked then imported.</summary>
    private async Task ImportAsync(ConfigurationImportMode mode, string table, Func<JsonObject, bool> keep)
    {
        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export",
            new ConfigurationExportRequest { Parts = [ConfigurationParts.Rights], Secrets = ConfigurationSecrets.Excluded });
        var package = ConfigurationPackage.Read(Convert.FromBase64String(export.ContentBase64), 1 << 26);
        var rows = (JsonArray)package.Parts[ConfigurationParts.Rights][table]!;
        foreach (var row in rows.OfType<JsonObject>().Where(r => !keep(r)).ToList())
            rows.Remove(row);
        var request = new ConfigurationImportRequest
        {
            ContentBase64 = Convert.ToBase64String(ConfigurationPackage.Write(package.Manifest, package.Parts)),
            Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Rights] = mode }
        };
        var check = await PostAsync<ConfigurationImportReportDto>("/api/configuration/verifier", request);
        await PostAsync<ConfigurationImportReportDto>("/api/configuration/importer", request with { VerificationToken = check.VerificationToken });
    }

    private async Task<T> PostAsync<T>(string path, object body)
    {
        var response = await _Client.PostAsJsonAsync(path, body, ApiFactory.Json);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json))!.Data!;
    }
}
