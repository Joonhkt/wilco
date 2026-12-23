using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Live: subscription through the hub, rights respected, unsubscribing stops the reading, unreachable datacenter reported and
///     paused, and a single Proxmox read per sample whatever the number of sessions (load measurement).
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class LiveIntegrationTests
{
    private const int Rhythm = 2;
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private readonly List<HubConnection> _Hubs = [];
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _Dc = null!;
    private int _PoolGuest;
    private int _OtherGuest;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local",
            ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key),
            ["Authentication:ReservedLogins"] = "admin",
            // Non-Ceph storage: the maintenance SSH key is played by the fake Proxmox (zpool iostat, iostat).
            ["Wilco:SimulatedNodeShell"] = "true"
        })
        {
            SavedSettings = new Dictionary<string, string>
            {
                [DirectSettings.RhythmSeconds.Key] = Rhythm.ToString(System.Globalization.CultureInfo.InvariantCulture),
                [DashboardSettings.PingSeconds.Key] = "600"
            }
        };
        await _Factory.InitializeFakePveAsync(o => o with { Seed = FakePveState.MetzSeed });
        _Admin = NewClient("local:admin", "admin", [UserRoles.DevOps]);
        _Dc = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("DC direct", DatacenterProtection.Test));
        var running = _Factory.FakePveState.Resources().Where(r => r["type"] is "qemu" && Equals(r["status"], "running") && !Equals(r["template"], 1)).ToList();
        (await _Admin.PostAsync("/api/node-ssh/key", null)).EnsureSuccessStatusCode();
        // The script installs sysstat by itself on "check"; on nodes without it, the installation fails here (apt), and the reason reaches the reading.
        foreach (var node in _Factory.FakePveState.Resources().Where(r => r["type"] is "node").Select(r => (string)r["node"]!).Where(FakePveState.IostatMissingOn))
            _Factory.FakePveState.FailSshDependencies(node, "E: Unable to locate package sysstat");
        foreach (var node in _Factory.FakePveState.Resources().Where(r => r["type"] is "node").Select(r => (string)r["node"]!))
            (await _Admin.PostAsync($"/api/node-ssh/test/{_Dc.Id}/{node}", null)).EnsureSuccessStatusCode();
        _PoolGuest = (int)running.First(r => Equals(r.GetValueOrDefault("pool"), "acme"))["vmid"]!;
        _OtherGuest = (int)running.First(r => !Equals(r.GetValueOrDefault("pool"), "acme"))["vmid"]!;
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        foreach (var hub in _Hubs)
            await hub.DisposeAsync();
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Subscribe_WhenThePersonSeesOnlyAPool_ShouldGetOnlyItsVmWithRatesAndLoseItWhenTheRightGoes()
    {
        const string login = "direct.pool";
        var reader = await ActivateAsync(login, "Direct pool");
        var grant = await _Factory.GrantAsync(_Admin, new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = reader, Profile = Profiles.LectureInfra, ScopeType = ScopeType.Pool,
            ScopeId = $"{_Dc.Id}/acme", ScopeLabel = "pool acme"
        });
        var (hub, samples) = await ConnectAsync("user:" + reader, login, []);

        var result = await hub.InvokeAsync<LiveSubscribeResult>(HubMethods.LiveSubscribe, new[]
        {
            LiveTarget.ForDatacenter(_Dc.Id), LiveTarget.ForNode(_Dc.Id, "metz-pve-01"), LiveTarget.ForGuest(_Dc.Id, _PoolGuest),
            LiveTarget.ForGuest(_Dc.Id, _OtherGuest)
        });
        await UntilAsync(() => samples.Any(s => s.Guests.Any(g => g.Measures.NetIn is not null)), "débit de la VM au 2e relevé");
        var seen = samples.ToList();

        await SendAsync<System.Text.Json.JsonElement>(_Admin, HttpMethod.Delete, $"/api/rights/assignments/{grant.Id}", null);
        await Task.Delay(TimeSpan.FromSeconds(Rhythm));
        samples.Clear();
        await Task.Delay(TimeSpan.FromSeconds(Rhythm * 2 + 1));

        Assert.Multiple(() =>
        {
            Assert.That(result.Accepted, Is.EqualTo(new[] { LiveTarget.ForGuest(_Dc.Id, _PoolGuest) }));
            Assert.That(result.Refused, Has.Count.EqualTo(3), "datacenter, nœud et VM d'un autre pool refusés");
            Assert.That(result.RhythmSeconds, Is.EqualTo(Rhythm));
            Assert.That(seen.SelectMany(s => s.Guests).Select(g => g.VmId).Distinct(), Is.EqualTo(new[] { _PoolGuest }));
            Assert.That(seen.All(s => s.Nodes.Count == 0 && s.Ceph is null), Is.True, "ni nœud ni Ceph");
            Assert.That(seen.SelectMany(s => s.Guests).Any(g => g.Measures is { Cpu: > 0, MemTotal: > 0 }), Is.True);
            Assert.That(samples, Is.Empty, "droit retiré : plus rien");
        });
    }

    [Test]
    public async Task Load_WhenTenSessionsWatchTheSameDatacenter_ShouldReadProxmoxOncePerTickThenStopWhenTheyLeave()
    {
        var feed = _Factory.Services.GetRequiredService<ILiveFeed>();
        var sessions = new List<(HubConnection Hub, ConcurrentQueue<LiveSampleDto> Samples)>();
        for (var i = 0; i < 10; i++)
            sessions.Add(await ConnectAsync("local:admin", "admin", [UserRoles.DevOps]));
        var target = new[] { LiveTarget.ForDatacenter(_Dc.Id) };
        foreach (var (hub, _) in sessions)
            await hub.InvokeAsync<LiveSubscribeResult>(HubMethods.LiveSubscribe, target);

        // First reading (node network, search for Ceph) done: the measurement covers the following ones.
        await UntilAsync(() => sessions.All(s => s.Samples.Count >= 2), "deux relevés pour chaque session");
        var before = feed.Load(_Dc.Id);
        await Task.Delay(TimeSpan.FromSeconds(Rhythm * 3));
        var after = feed.Load(_Dc.Id);
        var ticks = after.Ticks - before.Ticks;
        var calls = after.Calls - before.Calls;
        var nodes = sessions[0].Samples.Last().Nodes.Count;
        TestContext.Out.WriteLine($"Mesure de charge : 10 sessions, {ticks} relevés, {calls} appels à Proxmox ({(double)calls / ticks:0.#} par relevé, {nodes} nœuds)");

        foreach (var (hub, _) in sessions)
            await hub.InvokeAsync(HubMethods.LiveUnsubscribe, target);
        await Task.Delay(TimeSpan.FromSeconds(Rhythm + 1));
        var stopped = feed.Load(_Dc.Id);
        await Task.Delay(TimeSpan.FromSeconds(Rhythm * 2));

        Assert.Multiple(() =>
        {
            Assert.That(ticks, Is.InRange(2, 4), "un relevé par rythme, pas un par session");
            // Per reading: /cluster/resources, the status of each node, and Ceph (status, OSD) if present.
            Assert.That(calls, Is.LessThanOrEqualTo(ticks * (1 + nodes + 2)));
            Assert.That(sessions.All(s => s.Samples.Last().Nodes.Count == nodes && s.Samples.Last().Guests.Count == 0), Is.True);
            Assert.That(sessions[0].Samples.Last().Nodes.All(n => n.Measures.IoWait is not null && n.Measures.DiskRead is not null), Is.True,
                "attente E/S et disque du nœud");
            Assert.That(feed.Load(_Dc.Id).Ticks, Is.EqualTo(stopped.Ticks), "plus personne : plus de lecture");
        });
    }

    [Test]
    public async Task Subscribe_WhenANodeAndAVmDetailAreFollowed_ShouldGiveTopVmsAndPerNicAndDiskRatesOnlyToWhoAskedForThem()
    {
        var running = _Factory.FakePveState.Resources().First(r => r["type"] is "qemu" && Equals(r["status"], "running") && (int)r["vmid"]! == _OtherGuest);
        var node = (string)running["node"]!;
        var (detailed, detailedSamples) = await ConnectAsync("local:admin", "admin", [UserRoles.DevOps]);
        var (light, lightSamples) = await ConnectAsync("local:admin", "admin", [UserRoles.DevOps]);
        var detail = new[] { LiveTarget.ForNode(_Dc.Id, node), LiveTarget.ForGuestDetail(_Dc.Id, _OtherGuest) };
        var plain = new[] { LiveTarget.ForGuest(_Dc.Id, _OtherGuest) };
        await detailed.InvokeAsync<LiveSubscribeResult>(HubMethods.LiveSubscribe, detail);
        await light.InvokeAsync<LiveSubscribeResult>(HubMethods.LiveSubscribe, plain);

        try
        {
            // Throughput needs two readings: we wait for a reading where the interface has a throughput.
            await UntilAsync(() => detailedSamples.Any(s => s.Guests.Any(g => g.Nics is { Count: > 0 } && g.Nics.Any(n => n.InPerSecond is not null))), "débit par interface");
            await UntilAsync(() => lightSamples.Count >= 2, "deux relevés sans détail");
            var guest = detailedSamples.SelectMany(s => s.Guests).Last(g => g.Nics is { Count: > 0 });
            var top = detailedSamples.SelectMany(s => s.Nodes).Last().Top;

            Assert.Multiple(() =>
            {
                Assert.That(guest.Nics!.All(n => n.Key.StartsWith("net", StringComparison.Ordinal)), Is.True);
                Assert.That(guest.Disks, Is.Not.Empty, "un disque au moins, avec ses IOPS");
                Assert.That(top?.Any(t => t.VmId == _OtherGuest), Is.True, "VM du nœud classées");
                Assert.That(lightSamples.SelectMany(s => s.Guests).All(g => g.Nics is null && g.Disks is null), Is.True, "sans détail demandé : rien par interface ni par disque");
                Assert.That(lightSamples.All(s => s.Nodes.Count == 0), Is.True);
            });
        }
        finally
        {
            await detailed.InvokeAsync(HubMethods.LiveUnsubscribe, detail);
            await light.InvokeAsync(HubMethods.LiveUnsubscribe, plain);
        }
    }

    [Test]
    public async Task Subscribe_WhenANodeOrTheDatacenterIsFollowed_ShouldReadItsStorageOverSshOnceAndShareItWithEverySession()
    {
        var nodes = _Factory.FakePveState.Resources().Where(r => r["type"] is "node").Select(r => (string)r["node"]!).Order(StringComparer.Ordinal).ToList();
        var full = nodes.First(n => !FakePveState.ZfsMissingOn(n) && !FakePveState.IostatMissingOn(n));
        var noIostat = nodes.First(FakePveState.IostatMissingOn);
        var (whole, wholeSamples) = await ConnectAsync("local:admin", "admin", [UserRoles.DevOps]);
        var (single, singleSamples) = await ConnectAsync("local:admin", "admin", [UserRoles.DevOps]);
        var dc = new[] { LiveTarget.ForDatacenter(_Dc.Id) };
        var one = new[] { LiveTarget.ForNode(_Dc.Id, full) };
        await whole.InvokeAsync<LiveSubscribeResult>(HubMethods.LiveSubscribe, dc);
        await single.InvokeAsync<LiveSubscribeResult>(HubMethods.LiveSubscribe, one);

        try
        {
            await UntilAsync(() => wholeSamples.Any(s => s.Nodes.Any(n => n.Node == full && n.Storage is not null) && s.Nodes.Any(n => n.Node == noIostat && n.IostatMissing)), "stockage lu par SSH");
            await UntilAsync(() => singleSamples.Any(s => s.Nodes.Any(n => n.Storage is not null)), "stockage du nœud suivi");
            var absent = wholeSamples.SelectMany(s => s.Nodes).Last(n => n.Node == noIostat);
            var fullPoint = singleSamples.SelectMany(s => s.Nodes).Last(n => n.Storage is not null);

            Assert.Multiple(() =>
            {
                Assert.That(fullPoint.Node, Is.EqualTo(full));
                Assert.That(fullPoint.Storage!.Select(m => m.Kind).Distinct(), Is.EquivalentTo(new[] { LiveStorageKind.Pool, LiveStorageKind.Disk }), "pool ZFS et disques");
                Assert.That(fullPoint.Storage!.Single(m => m.Kind == LiveStorageKind.Pool).ReadLatencyMs, Is.GreaterThan(0), "attente du pool, en ms");
                Assert.That(fullPoint.Storage!.Select(m => m.Name), Does.Contain("nvme0n1").And.Contain("pve-data").And.Not.Contain("loop0").And.Not.Contain("pve-vm--100--disk--0"));
                Assert.That(absent.IostatMissing, Is.True, "sans sysstat : dit au lieu d'une case vide");
                Assert.That(absent.IostatError, Is.EqualTo("sysstat: E: Unable to locate package sysstat"), "installation par le script échouée : sa raison, pas « absent »");
                Assert.That(absent.Storage, Is.Null, "ni ZFS ni iostat : rien à montrer");
                Assert.That(singleSamples.SelectMany(s => s.Nodes).All(n => n.Node == full), Is.True, "le nœud suivi seul, avec ses seules mesures");
            });
        }
        finally
        {
            await whole.InvokeAsync(HubMethods.LiveUnsubscribe, dc);
            await single.InvokeAsync(HubMethods.LiveUnsubscribe, one);
        }
    }

    [Test]
    public async Task Hub_WhenLiveAndInventoryArePushed_ShouldBothArriveThroughTheSingleConnection()
    {
        // A single real-time connection per tab; live and inventory (former task hub) both go through it.
        var notifier = _Factory.Services.GetRequiredService<IHubNotifier>();
        var (hub, samples) = await ConnectAsync("local:admin", "admin", [UserRoles.DevOps]);
        var inventory = new ConcurrentQueue<string>();
        hub.On<string>(HubMethods.InventoryChanged, inventory.Enqueue);
        var target = new[] { LiveTarget.ForDatacenter(_Dc.Id) };
        var result = await hub.InvokeAsync<LiveSubscribeResult>(HubMethods.LiveSubscribe, target);
        try
        {
            await notifier.InventoryChangedAsync(_Dc.Id);
            await UntilAsync(() => !samples.IsEmpty && inventory.Contains(_Dc.Id), "un relevé et un signal d'inventaire");

            Assert.Multiple(() =>
            {
                Assert.That(result.Accepted, Is.EqualTo(target));
                Assert.That(samples.First().DatacenterId, Is.EqualTo(_Dc.Id));
            });
        }
        finally
        {
            await hub.InvokeAsync(HubMethods.LiveUnsubscribe, target);
        }
    }

    [Test]
    public async Task Sample_WhenTheDatacenterIsUnreachable_ShouldSayItAndPauseTheReading()
    {
        var feed = _Factory.Services.GetRequiredService<ILiveFeed>();
        var (hub, samples) = await ConnectAsync("local:admin", "admin", [UserRoles.DevOps]);
        var target = new[] { LiveTarget.ForGuest(_Dc.Id, _OtherGuest) };
        await hub.InvokeAsync<LiveSubscribeResult>(HubMethods.LiveSubscribe, target);
        await UntilAsync(() => !samples.IsEmpty, "un premier relevé");
        try
        {
            _Factory.Network.Kill("fake-pve.test");
            await UntilAsync(() => samples.Any(s => !s.Reachable), "relevé « injoignable »");
            var paused = feed.Load(_Dc.Id).Ticks;
            await Task.Delay(TimeSpan.FromSeconds(Rhythm * 2 + 1));

            Assert.That(feed.Load(_Dc.Id).Ticks, Is.EqualTo(paused), "lecture en pause");
        }
        finally
        {
            _Factory.Network.Revive("fake-pve.test");
            await hub.InvokeAsync(HubMethods.LiveUnsubscribe, target);
        }
    }

    [Test]
    public async Task LiveWindow_WhenChosenThenCleared_ShouldFollowThePersonThenTheSetting()
    {
        var chosen = await SendAsync<MyLiveWindowDto>(_Admin, HttpMethod.Put, "/api/me/live-window", new MyLiveWindowRequest { Minutes = 15 });
        var read = await SendAsync<MyLiveWindowDto>(_Admin, HttpMethod.Get, "/api/me/live-window", null);
        var refused = await _Admin.PutAsJsonAsync("/api/me/live-window", new MyLiveWindowRequest { Minutes = 7 });
        var cleared = await SendAsync<MyLiveWindowDto>(_Admin, HttpMethod.Put, "/api/me/live-window", new MyLiveWindowRequest { Minutes = null });

        Assert.Multiple(() =>
        {
            Assert.That(chosen.Effective, Is.EqualTo(15));
            Assert.That(read, Is.EqualTo(chosen));
            Assert.That((int)refused.StatusCode, Is.EqualTo(400));
            Assert.That(cleared, Is.EqualTo(new MyLiveWindowDto { Chosen = null, Default = 5, Effective = 5 }));
        });
    }

    private async Task<(HubConnection Hub, ConcurrentQueue<LiveSampleDto> Samples)> ConnectAsync(string subject, string name, string[] roles)
    {
        var samples = new ConcurrentQueue<LiveSampleDto>();
        var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(_Admin.BaseAddress!, HubMethods.HubPath), options =>
            {
                options.HttpMessageHandlerFactory = _ => _Factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(Token(subject, name, roles));
            })
            .Build();
        hub.On<LiveSampleDto>(HubMethods.LiveSample, samples.Enqueue);
        await hub.StartAsync();
        _Hubs.Add(hub);
        return (hub, samples);
    }

    private static async Task UntilAsync(Func<bool> done, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!done() && DateTime.UtcNow < deadline)
            await Task.Delay(100);
        Assert.That(done(), Is.True, what);
    }

    private async Task<string> ActivateAsync(string login, string name)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = name });
        var client = Client("user:" + created.User.Id, login, []);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = "Direct-2026-Passe!" });
        return created.User.Id;
    }

    private HttpClient Client(string subject, string name, string[] roles)
    {
        var client = NewClient(subject, name, roles);
        _Clients.Add(client);
        return client;
    }

    private HttpClient NewClient(string subject, string name, string[] roles)
    {
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(subject, name, roles));
        return client;
    }

    private static string Token(string subject, string name, string[] roles)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer,
            Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles },
            NotBefore = now,
            IssuedAt = now,
            Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
    }

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url);
        if (payload is not null)
            request.Content = JsonContent.Create(payload, options: ApiFactory.Json);
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{url} : {(int)response.StatusCode} {body?.Error?.Message}");
        return body!.Data!;
    }
}
