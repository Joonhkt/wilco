using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Proxmox;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>Another wilco on the Proxmox that a person adds: said by the test of the connection, confirmed at the addition when it is active.</summary>
[TestFixture]
public sealed class OtherWilcoIntegrationTests
{
    private const string Active = "Un autre wilco semble actif sur ce Proxmox (compte " + ApiFactory.FakeToken + ").";
    private const string Unread = "Impossible de vérifier si un autre wilco gère déjà ce Proxmox";
    private readonly ScalableTimeProvider _Clock = new();
    private ApiFactory _Api = null!;
    private HttpClient _Client = null!;

    [SetUp]
    public async Task SetUp()
    {
        _Api = new ApiFactory { Clock = _Clock, LooksForOtherWilcos = true };
        await _Api.InitializeFakePveAsync();
        _Client = _Api.CreateClient();
    }

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
    }

    [Test]
    public async Task Test_WhenNoOtherWilcoActed_ShouldSayNothingAndAdd()
    {
        // An account that a wilco has just made did nothing yet: it may be the one of this addition.
        Account("wilco@pve", "wilco jeton-auto");
        Acted("root@pam", TimeSpan.FromMinutes(1));

        Assert.That(await WarningsAsync(), Is.Empty);
        Assert.That((await AddAsync()).Status, Is.EqualTo(HttpStatusCode.Created));
    }

    [TestCase("robot@pve", "Ops jeton-auto")]
    [TestCase("wilco-2@pve", null)]
    [TestCase("local~ana@wilco", "7")]
    public async Task Test_WhenAnotherWilcoActedLongAgo_ShouldSayWhenAndAdd(string account, string? comment)
    {
        Account(account, comment);
        Acted(account + "!auto", TimeSpan.FromDays(9));
        var last = Acted(account + "!auto", TimeSpan.FromDays(3));

        var said = await WarningsAsync();

        var date = last.ToLocalTime().ToString("g", CultureInfo.GetCultureInfo("fr-FR"));
        Assert.That(said, Is.EqualTo(new[] { $"Un wilco a déjà géré ce Proxmox, dernière action le {date}." }));
        Assert.That((await AddAsync()).Status, Is.EqualTo(HttpStatusCode.Created));
    }

    [Test]
    public async Task Test_WhenTheDatacenterIsAlreadySaved_ShouldNotLookForAnother()
    {
        var saved = await ApiFactory.CreateDatacenterAsync(_Client);
        Acted(ApiFactory.FakeToken, TimeSpan.FromHours(2));

        Assert.That(await WarningsAsync(saved.Id), Is.Empty);
    }

    [Test]
    public async Task Create_WhenAnotherWilcoIsActiveWithoutProduction_ShouldAskForTheCodeOfTheRefusalOnce()
    {
        await _Api.InitializeTwoFakePvesAsync();
        // The token just typed: this wilco has never used it.
        Acted(ApiFactory.FakeToken, TimeSpan.FromHours(2));
        _Api.FakePve2State.History(Node(_Api.FakePve2State), "qmstart", 101, ApiFactory.FakeToken, DateTimeOffset.UtcNow.AddHours(-2), TimeSpan.Zero, "OK");
        Assert.That(await WarningsAsync(), Is.EqualTo(new[] { Active + " L'ajouter demande une confirmation." }));
        await SetAsync(ProxmoxSettings.OtherWilcoHours, "1");
        Assert.That((await WarningsAsync()).Single(), Does.StartWith("Un wilco a déjà géré ce Proxmox"), "the delay is a setting");
        await SetAsync(ProxmoxSettings.OtherWilcoHours, "24");

        var code = await CodeAsync(null);
        var wrong = code == "0000" ? "0001" : "0000";
        var second = await CodeAsync(wrong);
        // A test datacenter, always armed, proves nobody.
        Assert.That((await _Client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter2() with { ConfirmName = second })).StatusCode,
            Is.EqualTo(HttpStatusCode.BadRequest), "copied for another address");
        var third = await CodeAsync(second);
        _Clock.Advance(TimeSpan.FromMinutes(20));
        var last = await CodeAsync(third);
        Assert.That(async () => await _Api.Services.GetRequiredService<OtherWilco>().EnsureConfirmedAsync(Connection(), last, Person("other"), CancellationToken.None),
            Throws.TypeOf<ApiException>(), "copied by another person");

        Assert.That((await AddAsync(last)).Status, Is.EqualTo(HttpStatusCode.Created));
        Assert.That((await AddAsync(last)).Status, Is.Not.EqualTo(HttpStatusCode.Created), "one use");
    }

    [Test]
    public async Task Create_WhenAnotherWilcoIsActiveWithAProduction_ShouldAskToArmIt()
    {
        var production = await ApiFactory.CreateDatacenterAsync(_Client);
        // One that still runs.
        _Api.FakePveState.NewTask(Node(_Api.FakePveState), "qmstart", "101", () => { }, "start", TimeSpan.FromHours(1));

        var refused = await AddAsync();
        Assert.That((refused.Status, refused.Error?.Code, refused.Error?.Message), Is.EqualTo((HttpStatusCode.Forbidden, ApiErrorCodes.DatacenterLocked,
            Active + " Pour l'ajouter, armez d'abord un datacenter de production.")));
        var url = $"/api/datacenters/{production.Id}/arming";
        var challenge = (await (await _Client.PostAsync(url + "/challenge", null)).Content.ReadFromJsonAsync<ApiResponse<ArmingChallengeDto>>(ApiFactory.Json))!.Data!;
        (await _Client.PostAsJsonAsync(url, new ArmRequest { ChallengeId = challenge.ChallengeId, Code = challenge.Code })).EnsureSuccessStatusCode();

        Assert.That((await AddAsync()).Status, Is.EqualTo(HttpStatusCode.Created));
    }

    /// <summary>With a production or not, where the passkey arms it.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Create_WhenThePasskeyArmsProduction_ShouldAskToSignThisAddress(bool hasProduction)
    {
        if (hasProduction)
            await ApiFactory.CreateDatacenterAsync(_Client);
        Acted(ApiFactory.FakeToken, TimeSpan.FromMinutes(1));
        await ProductionPasskeyTestSetup.SetForTesterAsync(_Api.Services);

        var refused = await AddAsync();
        Assert.That((refused.Status, refused.Error?.Code, refused.Error?.Message), Is.EqualTo((HttpStatusCode.Forbidden, ApiErrorCodes.PasskeySignatureRequired,
            Active + " L'ajouter demande une confirmation.")));
        Assert.That(refused.Error!.Context, Is.EqualTo("add " + ApiFactory.FakeDatacenter().ApiUrl));
        await SignAsync(refused.Error.Context + "0");
        Assert.That((await AddAsync()).Status, Is.EqualTo(HttpStatusCode.Forbidden), "signed for another address");
        await SignAsync(refused.Error.Context!);

        Assert.That((await AddAsync()).Status, Is.EqualTo(HttpStatusCode.Created));
    }

    /// <summary>Nor with what its person copied or signed.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Create_WhenAnApiKeyAdds_ShouldRefuseBesideAnActiveWilco(bool passkey)
    {
        Acted(ApiFactory.FakeToken, TimeSpan.FromMinutes(1));
        if (passkey)
            await ProductionPasskeyTestSetup.SetForTesterAsync(_Api.Services);
        var asked = (await AddAsync()).Error!.Context!;
        if (passkey)
            await SignAsync(asked);
        var created = await ReadAsync<ApiTokenCreatedDto>(await _Client.PostAsJsonAsync("/api/me/tokens",
            new ApiTokenCreateRequest { Name = "key", Days = 7, Scope = ApiTokenScopes.WriteAll }));
        using var key = _Api.CreateClient();
        key.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created.Data!.Token);

        var refused = await AddAsync(passkey ? null : asked, key);

        Assert.That((refused.Status, refused.Error?.Code, refused.Error?.Message), Is.EqualTo((HttpStatusCode.Forbidden, ApiErrorCodes.Forbidden,
            Active + " Ajoutez-le dans l'interface : une clé d'API ne le peut pas.")));
        Assert.That((await _Client.GetFromJsonAsync<ApiResponse<List<DatacenterDto>>>("/api/datacenters", ApiFactory.Json))!.Data, Is.Empty);
    }

    /// <summary>Without the right to see the others, Proxmox shows the token its own account and tasks alone, without an error.</summary>
    [TestCase("right")]
    [TestCase("node right")]
    [TestCase("node cut")]
    [TestCase("node off")]
    public async Task Test_WhenAccountsOrTasksAreUnreadable_ShouldSayItAndAdd(string missing)
    {
        var node = _Api.FakePveState.NodeStates()[^1].Name;
        if (missing == "right")
            await _Api.InitializeFakePveAsync(o => o with { DeniedPrivileges = ["Sys.Audit", "User.Modify"] });
        if (missing == "node right")
            await _Api.InitializeFakePveAsync(o => o with { MaskedNodes = [node] });
        if (missing == "node cut")
            _Api.FakePveState.CutNetwork(node);
        if (missing == "node off")
            _Api.FakePveState.PowerOff(node);

        Assert.That((await WarningsAsync()).Single(), Does.StartWith(Unread));
        Assert.That((await AddAsync()).Status, Is.EqualTo(HttpStatusCode.Created));
    }

    /// <summary>A datacenter removed, then added again.</summary>
    [Test]
    public async Task Test_WhenTheTasksAreThoseOfThisWilco_ShouldNotTakeThemForAnother()
    {
        var upid = _Api.FakePveState.NewTask(Node(_Api.FakePveState), "qmstart", "101", () => { }, "start");
        Assert.That(await WarningsAsync(), Has.Count.EqualTo(1));

        await _Api.Services.GetRequiredService<IAuditService>().LogAsync(Person("tester"), AuditActions.Start, AuditEntityTypes.VirtualMachine, "101", new AuditContext { Upid = upid });

        Assert.That(await WarningsAsync(), Is.Empty);
        Assert.That((await AddAsync()).Status, Is.EqualTo(HttpStatusCode.Created));
    }

    private void Account(string id, string? comment) => _Api.FakePveState.OtherUsers.Add(new() { ["userid"] = id, ["enable"] = 1, ["comment"] = comment });

    /// <summary>A task of this account that ended this long ago.</summary>
    private DateTimeOffset Acted(string by, TimeSpan ago)
    {
        var end = DateTimeOffset.FromUnixTimeSeconds((DateTimeOffset.UtcNow - ago).ToUnixTimeSeconds());
        _Api.FakePveState.History(Node(_Api.FakePveState), "qmstart", 101, by, end.AddSeconds(-5), TimeSpan.FromSeconds(5), "OK");
        return end;
    }

    private static string Node(FakePveState fake) => fake.NodeStates()[0].Name;

    private static AppUser Person(string id) => new(id, id + "@wilco.test", [UserRoles.DevOps], null, null);

    private static ProxmoxConnection Connection() => ProxmoxConnection.From(ApiFactory.FakeDatacenter(), ApiFactory.FakeSecret, null);

    private async Task<IReadOnlyList<string>> WarningsAsync(string? datacenterId = null)
    {
        var tested = await ReadAsync<ConnectionTestResult>(await _Client.PostAsJsonAsync("/api/datacenters/test",
            new ConnectionTestRequest { DatacenterId = datacenterId, Settings = ApiFactory.FakeDatacenter() }));
        Assert.That(tested.Data?.Success, Is.True, tested.Error?.Message ?? tested.Data?.ErrorMessage);
        return tested.Data!.Warnings;
    }

    private async Task<(HttpStatusCode Status, ErrorDetail? Error)> AddAsync(string? code = null, HttpClient? client = null)
    {
        var response = await (client ?? _Client).PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter("Beta", DatacenterProtection.Test) with { ConfirmName = code });
        return (response.StatusCode, (await ReadAsync<DatacenterDto>(response)).Error);
    }

    /// <summary>Refused, with a new code to copy.</summary>
    private async Task<string> CodeAsync(string? typed)
    {
        var refused = await AddAsync(typed);
        Assert.That((refused.Status, refused.Error?.Code, refused.Error?.Message),
            Is.EqualTo((HttpStatusCode.BadRequest, ApiErrorCodes.ArmingCodeRequired, Active + " Pour l'ajouter, recopiez le code.")));
        Assert.That(refused.Error!.Context, Does.Match("^[0-9]{4}$"));
        return refused.Error.Context!;
    }

    private async Task SetAsync(SettingDefinition setting, string value) =>
        (await _Client.PutAsJsonAsync($"/api/settings/{setting.Key}", new SettingUpdateRequest { Value = value })).EnsureSuccessStatusCode();

    private async Task SignAsync(string change)
    {
        var challenge = await ReadAsync<PasskeyChallengeDto>(await _Client.PostAsJsonAsync("/api/me/passkeys/settings/challenge", new PasskeySettingRequest { Change = change }));
        Assert.That(challenge.Data, Is.Not.Null, challenge.Error?.Message);
        (await _Client.PostAsJsonAsync("/api/me/passkeys/settings", ProductionPasskeyTestSetup.Answer(challenge.Data!))).EnsureSuccessStatusCode();
    }

    private static async Task<ApiResponse<T>> ReadAsync<T>(HttpResponseMessage response) => (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json))!;
}
