using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     File of another installation: a number (permission, schedule) that means something else here takes nothing away from what is here, and an
///     import after which nobody could administer any more is refused.
/// </summary>
[TestFixture]
public sealed class ConfigurationImportIdentityIntegrationTests
{
    private const string Password = "mot-de-passe-export";

    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory(settings: new Dictionary<string, string>
    {
        ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
    });

    [SetUp]
    public async Task SetUp()
    {
        _Client = _Factory.CreateClient();
        await _Factory.ResetAsync();
    }

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    [Test]
    public async Task Merge_WhenTheFirstPermissionIsSomeoneElsesHere_ShouldKeepItAndAddTheOne()
    {
        var file = await FileOfAnotherAdminAsync(ConfigurationSecrets.Excluded);

        await ImportAsync(file, ConfigurationParts.Rights, ConfigurationImportMode.Merge);
        var first = await RightsAsync();
        var again = await ImportAsync(file, ConfigurationParts.Rights, ConfigurationImportMode.Merge);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(first.Select(r => (r.PrincipalId, r.Profile)), Is.EquivalentTo(new[] { ("admin-a", Profiles.AdminInfra), ("admin-b", Profiles.AdminInfra) }));
            Assert.That((again.Diff.Added, again.Diff.Replaced, again.Diff.Removed), Is.EqualTo((0, 0, 0)), "le même fichier ne change plus rien");
            Assert.That((await RightsAsync()).Select(r => (r.Id, r.PrincipalId)), Is.EquivalentTo(first.Select(r => (r.Id, r.PrincipalId))));
        });
    }

    /// <summary>Replace: the admin of the file arrives without a password when the secrets are left out; nobody could sign in any more.</summary>
    [TestCase(ConfigurationSecrets.Excluded, false)]
    [TestCase(ConfigurationSecrets.Encrypted, true)]
    public async Task Replace_WhenOnlyTheAdminOfTheFileWouldBeLeft_ShouldNeedTheirPassword(ConfigurationSecrets secrets, bool accepted)
    {
        var request = Request(await FileOfAnotherAdminAsync(secrets), ConfigurationParts.Rights, ConfigurationImportMode.Replace);

        var response = await _Client.PostAsJsonAsync("/api/configuration/verifier", request, ApiFactory.Json);
        var body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(accepted ? HttpStatusCode.OK : HttpStatusCode.BadRequest), body);
        Assert.That((await RightsAsync()).Select(r => r.PrincipalId), Is.EqualTo(new[] { "admin-b" }), "la vérification n'écrit rien");
        if (!accepted)
        {
            Assert.That(JsonNode.Parse(body)!["error"]!["message"]!.GetValue<string>(), Is.EqualTo(Messages.Configuration_Error_NoAdminLeft));
            return;
        }

        await ImportAsync(request);
        Assert.That((await RightsAsync()).Select(r => r.PrincipalId), Is.EqualTo(new[] { "admin-a" }));
    }

    /// <summary>A local account has no address and is "user:…" when signed in: the same file removes someone else, never the person importing.</summary>
    [Test]
    public async Task Replace_WhenThePersonImportingIsNotInTheFile_ShouldKeepTheirAccountAndTheirTokens()
    {
        var file = await FileOfAnotherAdminAsync(ConfigurationSecrets.Encrypted);
        await AccountAsync("autre", Profiles.LectureInfra);
        await using (var db = await DbAsync())
        {
            db.ApiTokens.AddRange(Token("admin-b"), Token("autre"));
            await db.SaveChangesAsync();
        }

        var report = await ImportAsync(file, ConfigurationParts.Rights, ConfigurationImportMode.Replace);

        await using var check = await DbAsync();
        var accounts = await check.Users.AsNoTracking().Select(u => u.Id).ToListAsync();
        var revoked = await check.ApiTokens.AsNoTracking().Where(t => t.RevokedAt != null).Select(t => t.OwnerId).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(accounts, Is.EquivalentTo(new[] { "admin-a", "admin-b" }));
            Assert.That(report.Warnings.Count(w => w == Messages.Configuration_Warning_OwnAccountKept), Is.EqualTo(1), "dit dès la vérification");
            Assert.That(revoked, Is.EqualTo(new[] { AccountRules.LocalPrefix + "autre" }), "seul le compte retiré perd ses jetons");
        });
    }

    [Test]
    public async Task Merge_WhenTheRoleChangedSinceTheExport_ShouldUpdateThePermissionInPlace()
    {
        await AccountAsync("admin-b", Profiles.AdminInfra);
        await AccountAsync("lecteur", Profiles.LectureInfra);
        SignIn("admin-b");
        var file = await ExportAsync(ConfigurationParts.Rights, ConfigurationSecrets.Excluded);
        var before = await RightsAsync();
        await using (var db = await DbAsync())
            await db.RoleAssignments.Where(r => r.PrincipalId == "lecteur").ExecuteUpdateAsync(r => r.SetProperty(x => x.Profile, Profiles.OperateurInfra));

        await ImportAsync(file, ConfigurationParts.Rights, ConfigurationImportMode.Merge);

        Assert.That((await RightsAsync()).Select(r => (r.Id, r.PrincipalId, r.Profile)), Is.EquivalentTo(before.Select(r => (r.Id, r.PrincipalId, r.Profile))));
    }

    [Test]
    public async Task Merge_WhenTheNumberIsAnotherScheduleHere_ShouldKeepBoth()
    {
        await AccountAsync("admin-b", Profiles.AdminInfra);
        SignIn("admin-b");
        var theirs = Schedule("Du fichier", DateTimeOffset.UtcNow.AddDays(-3));
        await using (var db = await DbAsync())
        {
            db.Endpoints.Add(new EndpointRow { Id = "dc1", Name = "Labo", ApiUrl = "https://pve.test:8006", TokenId = "wilco@pve!t", TokenSecret = _Factory.Services.GetRequiredService<IEncryptionService>().Encrypt("x")!, Number = 1 });
            db.ActionSchedules.Add(theirs);
            await db.SaveChangesAsync();
        }

        var file = await ExportAsync(ConfigurationParts.Schedules, ConfigurationSecrets.Excluded);
        var here = Schedule("D'ici", DateTimeOffset.UtcNow.AddDays(-1));
        (here.Id, here.Active, here.NextRunAt, here.Arming) = (theirs.Id, true, DateTimeOffset.UtcNow.AddDays(30), "armement-d-ici");
        await using (var db = await DbAsync())
        {
            await db.ActionSchedules.ExecuteDeleteAsync();
            db.ActionSchedules.Add(here);
            db.PasskeyJobScopes.Add(new PasskeyJobScopeRow
            {
                Reference = PasskeyScheduling.Owner("plan", here.Id), UserId = "u", DatacenterId = "dc1", ProofJson = "{}", CreatedAt = DateTimeOffset.UtcNow,
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(1)
            });
            await db.SaveChangesAsync();
        }

        await ImportAsync(file, ConfigurationParts.Schedules, ConfigurationImportMode.Merge);
        var first = await SchedulesAsync();
        var again = await ImportAsync(file, ConfigurationParts.Schedules, ConfigurationImportMode.Merge);
        var second = await SchedulesAsync();
        await using var check = await DbAsync();
        var signed = await check.PasskeyJobScopes.CountAsync();

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(new[] { (here.Id, "D'ici", true, (string?)"armement-d-ici"), (here.Id + 1, "Du fichier", false, null) }));
            Assert.That(signed, Is.EqualTo(1), "la signature de celle d'ici reste");
            Assert.That((again.Diff.Added, again.Diff.Replaced, again.Diff.Removed), Is.EqualTo((0, 0, 0)), "le même fichier ne change plus rien");
            Assert.That(second, Is.EqualTo(first));
        });
    }

    private static ApiTokenRow Token(string account) => new()
    {
        OwnerId = AccountRules.LocalPrefix + account, OwnerLogin = account, Name = "script", Hash = ApiTokenRules.Hash("jeton-" + account), Hint = "…", CreatedAt = DateTimeOffset.UtcNow,
        ExpiresAt = DateTimeOffset.UtcNow.AddDays(30)
    };

    private static ActionScheduleRow Schedule(string name, DateTimeOffset created) => new()
    {
        DatacenterId = "dc1", Name = name, VmIdsJson = "[]", StepsJson = "[]", WhenJson = "{}", UserId = "u", UserEmail = "u@example.com", UserRolesJson = "[]", AccessJson = "{}",
        CreatedAt = created
    };

    /// <summary>
    ///     Export of an installation whose only permission is that of "admin-a", then this one, where "admin-b" is the only admin, signed in, with the same number
    ///     for their permission (the first of each installation).
    /// </summary>
    private async Task<string> FileOfAnotherAdminAsync(ConfigurationSecrets secrets)
    {
        await AccountAsync("admin-a", Profiles.AdminInfra);
        SignIn("admin-a");
        var file = await ExportAsync(ConfigurationParts.Rights, secrets);
        await using (var db = await DbAsync())
        {
            await db.RoleAssignments.ExecuteDeleteAsync();
            await db.Users.ExecuteDeleteAsync();
        }

        await AccountAsync("admin-b", Profiles.AdminInfra);
        SignIn("admin-b");
        var number = (await RightsAsync()).Single().Id;
        var package = ConfigurationPackage.Read(Convert.FromBase64String(file), 1 << 26);
        ((JsonArray)package.Parts[ConfigurationParts.Rights]["RoleAssignments"]!).OfType<JsonObject>().Single()["Id"] = number;
        return Convert.ToBase64String(ConfigurationPackage.Write(package.Manifest, package.Parts));
    }

    private async Task AccountAsync(string id, string profile)
    {
        await using var db = await DbAsync();
        db.Users.Add(new UserRow { Id = id, Login = id, DisplayName = id, PasswordHash = "hash-" + id, CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        await RightsSeed.GrantAsync(_Factory.Services, PrincipalType.User, id, profile);
    }

    private void SignIn(string id)
    {
        var now = DateTime.UtcNow;
        _Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer, Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = AccountRules.LocalPrefix + id, ["preferred_username"] = id, ["roles"] = Array.Empty<string>() },
            NotBefore = now, IssuedAt = now, Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        }));
    }

    private Task<WilcoDbContext> DbAsync() => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    private async Task<List<RoleAssignmentRow>> RightsAsync()
    {
        await using var db = await DbAsync();
        return await db.RoleAssignments.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
    }

    private async Task<List<(int Id, string Name, bool Active, string? Arming)>> SchedulesAsync()
    {
        await using var db = await DbAsync();
        return [.. (await db.ActionSchedules.AsNoTracking().OrderBy(s => s.Id).ToListAsync()).Select(s => (s.Id, s.Name, s.Active, s.Arming))];
    }

    private async Task<string> ExportAsync(string part, ConfigurationSecrets secrets) =>
        (await PostAsync<ConfigurationExportDto>("/api/configuration/export", new ConfigurationExportRequest
        {
            Parts = [part], Secrets = secrets, Password = secrets == ConfigurationSecrets.Encrypted ? Password : null
        })).ContentBase64;

    private static ConfigurationImportRequest Request(string file, string part, ConfigurationImportMode mode) => new()
    {
        ContentBase64 = file, Password = Password, Modes = new Dictionary<string, ConfigurationImportMode> { [part] = mode }
    };

    private Task<ConfigurationPartReportDto> ImportAsync(string file, string part, ConfigurationImportMode mode) => ImportAsync(Request(file, part, mode));

    /// <summary>Checked, then applied: the part as the check announced it.</summary>
    private async Task<ConfigurationPartReportDto> ImportAsync(ConfigurationImportRequest request)
    {
        var check = await PostAsync<ConfigurationImportReportDto>("/api/configuration/verifier", request);
        await PostAsync<ConfigurationImportReportDto>("/api/configuration/importer", request with { VerificationToken = check.VerificationToken });
        return check.Parts.Single();
    }

    private async Task<T> PostAsync<T>(string path, object body)
    {
        var response = await _Client.PostAsJsonAsync(path, body, ApiFactory.Json);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), path + " : " + await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json))!.Data!;
    }
}
