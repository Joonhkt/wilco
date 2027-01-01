using Wilco.Connecteur.Proxmox;
using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.Channels;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Integrations;
using Wilco.FakePve;
using Npgsql;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Real API (Dev mode, throwaway PostgreSQL database) plugged into an in-memory fake Proxmox:
///     the real HTTP client, the real arming veto and the real task follow-up are exercised.
/// </summary>
/// <remarks>
///     Server designated by <c>WILCO_TEST_POSTGRES</c>, otherwise the local PostgreSQL of the workstation (port 5433, user "wilco"). Each factory has
///     its database, copied at API startup from a template database migrated once per run (which validates the migrations), and dropped at the end.
/// </remarks>
/// <param name="roles">Roles of the Dev mode user.</param>
/// <param name="settings">
///     Added settings (after those of the factory); a key of the settings catalog ("securite.console.reverification") is
///     saved in the database before the first startup, as set in the Settings page.
/// </param>
/// <param name="extraServices">Services replaced for a test (fake sending of the arming code), after those of the application.</param>
internal sealed class ApiFactory(string roles = "DevOps", IReadOnlyDictionary<string, string>? settings = null, Action<IServiceCollection>? extraServices = null)
    : WebApplicationFactory<Program>
{
    public const string FakeToken = "wilco@pve!wilco";
    public const string FakeSecret = "11111111-2222-3333-4444-555555555555";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private const string DefaultServer = "Host=localhost;Port=5433;Username=wilco";

    private readonly string _DataDirectory = Path.Combine(Path.GetTempPath(), "wilco-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _Database = "wilco_t_" + Guid.NewGuid().ToString("N")[..12];

    private static readonly Lazy<string> _PostgresServer = new(() =>
        Environment.GetEnvironmentVariable("WILCO_TEST_POSTGRES") ?? DefaultServer);

    private static string PostgresServer => _PostgresServer.Value;

    /// <summary>
    ///     Template database of the run (specific to the process): migrated once, then copied by each factory when its API starts
    ///     (<c>CREATE DATABASE … TEMPLATE</c>), instead of replaying all migrations for each database. Dropped at the end of the run
    ///     (<see cref="DropTemplate" />).
    /// </summary>
    private static readonly Lazy<string> _Template = new(CreateTemplate, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    ///     Timeout of commands on the databases themselves (creation, drop): they wait their turn behind the checkpoints of
    ///     PostgreSQL, shared by all the suites run at the same time on the workstation.
    /// </summary>
    private const int AdminCommandSeconds = 300;

    private bool _DatabaseCreated;

    private static NpgsqlConnection OpenAdmin()
    {
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(PostgresServer) { Database = "postgres", Pooling = false }.ConnectionString);
        connection.Open();
        return connection;
    }

    private static void Execute(NpgsqlConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = AdminCommandSeconds;
        command.ExecuteNonQuery();
    }

    private static string CreateTemplate()
    {
        var name = "wilco_tpl_" + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using (var admin = OpenAdmin())
        {
            // Name generated above, never from external input; left over from an interrupted run with the same process number.
            Execute(admin, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
            Execute(admin, $"CREATE DATABASE {name}");
        }

        // The migrations, as at API startup (DatabaseInitializer); without pool: no connection stays open on the template.
        var options = new DbContextOptionsBuilder<WilcoDbContext>();
        WilcoDbContextOptions.Configure(options,
            new NpgsqlConnectionStringBuilder(PostgresServer) { Database = name, Pooling = false }.ConnectionString);
        using (var db = new WilcoDbContext(options.Options))
            db.Database.Migrate();
        return name;
    }

    /// <summary>
    ///     Dropping a test database. A DROP DATABASE waits for a PostgreSQL checkpoint, and checkpoints go one
    ///     after the other: with several suites on the same server, the wait exceeded a command's timeout (30 s), made the
    ///     test that had just passed fail, and the cancellation sent by Npgsql left the database "invalid" in the catalog. Done by
    ///     <see cref="DropQueuedAsync" /> (not by the finishing test). Best effort: a leftover database does not prevent the next run (other name).
    /// </summary>
    private static async Task DropDatabaseAsync(string name)
    {
        try
        {
            await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(PostgresServer) { Database = "postgres", Pooling = false }.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            // Name generated by the factory, never from external input.
            command.CommandText = $"DROP DATABASE IF EXISTS {name} WITH (FORCE)";
            command.CommandTimeout = AdminCommandSeconds;
            await command.ExecuteNonQueryAsync();
        }
        catch (NpgsqlException)
        {
            // Server stopped or saturated: the database will stay, without hindering the run.
        }
    }

    /// <summary>Databases of released factories, to be dropped by <see cref="DropQueuedAsync" />.</summary>
    private static readonly Channel<string> _ToDrop = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>Background drop of released databases, started by the first released database.</summary>
    private static readonly Lazy<Task> _Dropper = new(() => Task.Run(DropQueuedAsync), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    ///     Released databases dropped in the background, in simultaneous batches (32 at most): each DROP DATABASE waits for a
    ///     PostgreSQL checkpoint (5 to 20 s with 12 classes in parallel), and drops launched together wait for the same one. The
    ///     test releasing its factory no longer waits for it; the queue drains continuously (few databases remain at once, memory of the server's
    ///     statistics) and the end of the run waits for it to be empty (<see cref="DropTemplate" />).
    /// </summary>
    private static async Task DropQueuedAsync()
    {
        var reader = _ToDrop.Reader;
        while (await reader.WaitToReadAsync())
        {
            var batch = new List<string>();
            while (batch.Count < 32 && reader.TryRead(out var name))
                batch.Add(name);
            await Task.WhenAll(batch.Select(DropDatabaseAsync));
        }
    }

    /// <summary>
    ///     A database that a test is done with, its own or its factory's: dropped in the background, so that a slow checkpoint neither fails
    ///     the test nor hides its real error.
    /// </summary>
    internal static async Task DropLaterAsync(string name)
    {
        if (_ToDrop.Writer.TryWrite(name))
            _ = _Dropper.Value;
        else
            await DropDatabaseAsync(name);
    }

    /// <summary>
    ///     End of run: waits for the drop of the databases still queued (5 min at most), then drops the template database, if it was
    ///     created (best effort: an error is ignored).
    /// </summary>
    public static void DropTemplate()
    {
        _ToDrop.Writer.TryComplete();
        if (_Dropper.IsValueCreated)
            _Dropper.Value.Wait(TimeSpan.FromMinutes(5));
        if (!_Template.IsValueCreated)
            return;
        try
        {
            using var admin = OpenAdmin();
            Execute(admin, $"DROP DATABASE IF EXISTS {_Template.Value} WITH (FORCE)");
        }
        catch (NpgsqlException)
        {
            // Server stopped in the meantime: the template database will stay, without hindering the next run (other name).
        }
    }

    /// <summary>
    ///     Database of this factory, copied from the template database. Nothing if a test setting designates another database (restart on the database of
    ///     another factory); an empty database remains possible: factory never started, the test's migrations create it (RenameCompatibility).
    /// </summary>
    private void CreateDatabaseFromTemplate()
    {
        if (_DatabaseCreated || (settings ?? new Dictionary<string, string>()).Keys.Any(k => k.StartsWith("ConnectionStrings:", StringComparison.Ordinal)))
            return;
        var template = _Template.Value;
        using (var admin = OpenAdmin())
        {
            // Simultaneous copies possible (no session is connected to the template); PostgreSQL only refuses while a session
            // is connected to it: a few attempts, just in case.
            for (var attempt = 1;; attempt++)
            {
                try
                {
                    Execute(admin, $"CREATE DATABASE {_Database} TEMPLATE {template}");
                    break;
                }
                catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.DuplicateDatabase)
                {
                    // Already there (factory derived by WithWebHostBuilder): the startup migrations complete it if needed.
                    break;
                }
                catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ObjectInUse && attempt < 10)
                {
                    Thread.Sleep(100 * attempt);
                }
            }
        }

        // Clients area: the catalog has no default template or environment name; those of the fake Semaphore come from
        // ClientDemoSettings, as for the demo.
        // Then the factory's settings (fast reread, no health at startup) and those of the test (catalog keys of "settings").
        RefuseIgnoredSettings();
        var withClients = Wilco.Api.Services.ClientDemoSettings.Values.ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
        foreach (var (key, value) in _FactorySettings.Concat(CatalogSettings).Concat(SavedSettings ?? new Dictionary<string, string>()))
            withClients[key] = value;
        if (withClients is { Count: > 0 } saved)
        {
            using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(ConnectionString) { Pooling = false }.ConnectionString);
            connection.Open();
            foreach (var (key, value) in saved)
            {
                using var command = connection.CreateCommand();
                command.CommandText = "INSERT INTO app_settings (key, value, updated_at, updated_by) VALUES (@key, @value, now(), 'tests')";
                command.Parameters.AddWithValue("key", key);
                command.Parameters.AddWithValue("value", value);
                command.ExecuteNonQuery();
            }
        }

        _DatabaseCreated = true;
    }

    /// <summary>
    ///     Settings (catalog key → value) already saved in the database before the first API startup, as set in the Settings
    ///     page: read from startup (which a later PUT does not guarantee for background tasks).
    /// </summary>
    public IReadOnlyDictionary<string, string>? SavedSettings { get; init; }

    // Fast reread of tasks and resources, read-ahead off (a test immediately sees what it changes in the fake Proxmox),
    // no health check at startup (a test runs it, POST /api/health/refresh, once its datacenters are created).
    private static readonly Dictionary<string, string> _FactorySettings = new(StringComparer.Ordinal)
    {
        [TasksSettings.PollMilliseconds.Key] = "100", [ProxmoxSettings.ResourcesCacheSeconds.Key] = "1",
        [PerformanceSettings.PrefetchWindowSeconds.Key] = "0", [HealthSettings.RunOnStartup.Key] = "false",
        // Maintenance frictions: retries spaced as short as possible, waiting for a backup bounded to 1 min (a test does not hang 30 min).
        [MaintenanceSettings.ReturnRamRetrySeconds.Key] = "5", [MaintenanceSettings.UpgradeRetrySeconds.Key] = "5",
        [MaintenanceSettings.NooutUnsetRetrySeconds.Key] = "5", [MaintenanceSettings.ScheduleRetryEveryMinutes.Key] = "1",
        [MaintenanceSettings.BackupLockWaitMinutes.Key] = "1",
        // Test rates (never the production ones): "changes" per person and /mcp per address raised, all classes run
        // from the same address and MCP tools also count in the changes rate (429 under load). A rate test lowers it.
        [SecuritySettings.RateLimitStrict.Key] = "5000", [ApiTokenSettings.McpPerIpPerMinute.Key] = "5000"
    };

    /// <summary>
    ///     Integers below the catalog minimum, played by <see cref="Wilco.Api.Tests.Support.TestSettings" /> (never written to the database: they
    ///     would be refused on reading there). Automatic firewall rollback: access check without waiting, the fake Proxmox applies
    ///     immediately.
    /// </summary>
    private static readonly Dictionary<string, long> _UnboundedSettings = new(StringComparer.Ordinal) { [NoeudsSettings.FirewallCheckWaitSeconds.Key] = 0 };

    /// <summary>
    ///     A catalog setting placed by the factory or by a test must be accepted by the catalog: refused, it would not apply
    ///     (default served, silently) and the test would run with another value than the one it believes. Said here, at database creation.
    /// </summary>
    private void RefuseIgnoredSettings()
    {
        foreach (var (key, value) in _FactorySettings.Concat(CatalogSettings))
            if (SettingsCatalog.Find(key) is { } definition && SettingRules.Validate(definition, value) is { } refusal)
                throw new InvalidOperationException(
                    $"Paramètre de test « {key} » = « {value} » refusé par le catalogue ({refusal}) : le défaut « {definition.Default} » s'appliquerait. "
                    + "Valeur dans les bornes, ou TestSettings.");
    }

    private IEnumerable<KeyValuePair<string, string>> CatalogSettings =>
        (settings ?? new Dictionary<string, string>()).Where(s => SettingsCatalog.Find(s.Key) is not null);

    /// <summary>Data folder of this factory (Wilco:DataDirectory).</summary>
    public string DataDirectory => _DataDirectory;

    /// <summary>Name of the throwaway PostgreSQL database of this factory.</summary>
    public string DatabaseName => _Database;

    /// <summary>PostgreSQL database of this factory.</summary>
    public string ConnectionString => new NpgsqlConnectionStringBuilder(PostgresServer) { Database = _Database }.ConnectionString;
    private WebApplication? _FakePve;
    private WebApplication? _FakePve2;
    private WebApplication? _FakePbs;

    /// <summary>Address of the second fake cluster (<see cref="InitializeTwoFakePvesAsync" />, Relocate).</summary>
    public const string FakePve2Url = "http://fake-pve2.test:8006";

    /// <summary>Simulated network in front of the fake Proxmox: dead hosts, certificates presented over https.</summary>
    public FakeNetwork Network { get; } = new();

    /// <summary>Played network of the compose.yaml read at an address ("URL" of the New stack); null: the real network.</summary>
    public Wilco.Api.Services.IComposeNetwork? ComposeNetwork { get; init; }

    /// <summary>Wrapper of the played Docker shell (e.g. a "docker ps" lagging behind a stop); null: the shell played as is.</summary>
    internal Func<Wilco.Api.Services.IDockerShell, Wilco.Api.Services.IDockerShell>? DockerShell { get; init; }

    /// <summary>Identifier of the container that the core believes it runs in; null: the real one, if any.</summary>
    public string? OwnContainer { get; init; }

    /// <summary>
    ///     API clock (a product wait played accelerated: <see cref="Wilco.Api.Tests.Support.ScalableTimeProvider" />); null:
    ///     real time. Set at creation: the same server serves it, without a second host.
    /// </summary>
    public TimeProvider? Clock { get; init; }

    /// <summary>Database seen as a whole (pg_dump / pg_restore); null: the real PostgreSQL client.</summary>
    public Wilco.Api.Services.IDatabaseEngine? DatabaseEngine { get; init; }

    /// <summary>
    ///     In-memory fake services (<c>FakeServicesApp</c> with <c>UseTestServer</c>): the named HTTP clients of the integrations (teams,
    ///     odoo) and connectors (semaphore, guacamole, uptimekuma) are redirected there, whatever the host of the configured URL, through
    ///     <see cref="Network" /> (a "dead…" host refuses the connection). Null: real HTTP clients.
    /// </summary>
    public Func<TestServer>? FakeServices { get; init; }

    /// <summary>
    ///     Refusal of an already declared cluster played (read on the fake Proxmox); false by default: tests often declare the same fake cluster
    ///     under two names (two datacenters, a single fake Proxmox).
    /// </summary>
    public bool RefusesDuplicateClusters { get; init; }

    /// <summary>
    ///     Another wilco looked for on the Proxmox that is added, as in production; false by default: many tests act on the fake Proxmox with its token
    ///     before they declare it.
    /// </summary>
    public bool LooksForOtherWilcos { get; init; }

    /// <summary>An SSH fingerprint waits for a person who compares it, as in production; false by default: compared as soon as it is kept.</summary>
    public bool AsksForHostKeys { get; init; }

    private static readonly string[] _FakeServiceClients =
    [
        TeamsNotifier.HttpClientName, OdooTicketService.HttpClientName, WebhookSender.HttpClientName, WebhookSender.PersonalHttpClientName, ConnectorHttp.SemaphoreClient,
        ConnectorHttp.GuacamoleClient, ConnectorHttp.UptimeKumaClient, ConnectorHttp.GatusClient, ConnectorHttp.TerrakubeClient, Wilco.Api.Services.NetworkApplianceHttp.ClientName,
        Wilco.Api.Services.NetworkApplianceHttp.GuardedClientName, Wilco.Api.Services.NetworkApplianceHttp.GuardedInsecureClientName,
        Wilco.Api.Services.RedfishClient.ClientName, Wilco.Api.Services.VulnerabilityHttp.OsvClient,
        Wilco.Api.Services.VulnerabilityHttp.EndOfLifeClient, Wilco.Api.Services.MsrcClient.ClientName,
        Wilco.Api.Services.KevClient.ClientName, Wilco.Api.Services.EpssClient.ClientName, Wilco.Api.Services.DebianTrackerClient.ClientName
    ];

    /// <summary>
    ///     Never the real network in tests: without fake services, any request of these clients is refused immediately. Vulnerability databases (OSV,
    ///     endoflife.date…) and management cards (Redfish: a card declared at an example address went out on the machine's network and
    ///     waited for the timeout of each attempt, 2 × 20 s).
    /// </summary>
    private static readonly string[] _RefusedWithoutFakes =
        [
            Wilco.Api.Services.VulnerabilityHttp.OsvClient, Wilco.Api.Services.VulnerabilityHttp.EndOfLifeClient, Wilco.Api.Services.MsrcClient.ClientName,
            Wilco.Api.Services.KevClient.ClientName, Wilco.Api.Services.EpssClient.ClientName, Wilco.Api.Services.DebianTrackerClient.ClientName,
            Wilco.Api.Services.RedfishClient.ClientName
        ];

    /// <param name="pve">Variant of the fake Proxmox (2 nodes, QDevice, removed privilege…), otherwise the default 3-node cluster.</param>
    /// <param name="pbs">Variant of the fake PBS (cluster namespaces, privilege removed from the token…).</param>
    /// <param name="seed">
    ///     Seed of the fake Proxmox VM set (1 by default); <see cref="FakePveState.MetzSeed" />: the fake client cluster (see
    ///     <see cref="InitializeFakeMetzAsync" />). Applied before <paramref name="pve" />.
    /// </param>
    public async Task InitializeFakePveAsync(Func<FakePveOptions, FakePveOptions>? pve = null, Func<FakePveOptions, FakePveOptions>? pbs = null,
        int? seed = null)
    {
        // The first call sets the starting state returned by ResetAsync; a later call replaces the fakes (options of a test).
        _RebuildFakes ??= () => InitializeFakePveAsync(pve, pbs, seed);
        await DisposeFakesAsync();
        var options = new FakePveOptions
        {
            ClusterName = "pve-test", TokenId = FakeToken, TokenSecret = FakeSecret, TaskDuration = TimeSpan.FromMilliseconds(300), Seed = seed ?? 1
        };
        _FakePve = FakePveApp.Build(pve?.Invoke(options) ?? options, configure: builder => builder.WebHost.UseTestServer());
        await _FakePve.StartAsync();

        var pbsOptions = new FakePveOptions
        {
            Mode = "pbs", ClusterName = "pbs-test", TokenId = FakePbsToken, TokenSecret = FakeSecret, TaskDuration = TimeSpan.FromMilliseconds(300)
        };
        _FakePbs = FakePveApp.Build(pbs?.Invoke(pbsOptions) ?? pbsOptions, configure: builder => builder.WebHost.UseTestServer());
        await _FakePbs.StartAsync();
    }

    /// <summary>
    ///     Fake "Metz" cluster (seed <see cref="FakePveState.MetzSeed" />): one pool per client (acme, boreal, citadel, delta, eole, fjord,
    ///     comment = company name) with an application server, a MariaDB database and sometimes a web server, plus the empty "labo" pool and the templates of the
    ///     deployment rules (9100, 9101, outside pools); intended gaps (stopped VM, 9-day-old backup, database without backup). Same
    ///     clients as the fake Semaphore, Guacamole and Uptime Kuma.
    /// </summary>
    public Task InitializeFakeMetzAsync(Func<FakePveOptions, FakePveOptions>? pve = null) =>
        InitializeFakePveAsync(o => (pve ?? (x => x)).Invoke(o with { ClusterName = "pve-metz", NodePrefix = "metz-pve" }), seed: FakePveState.MetzSeed);

    /// <summary>
    ///     Two fake clusters that can reach each other (Relocate): the first (fake-pve.test, seed 1) and the second (fake-pve2.test, seed 2,
    ///     lyon-pve-0N nodes), each declared to the other (FAKEPVE_PEERS); same token; the fake PBS like <see cref="InitializeFakePveAsync" />.
    /// </summary>
    public async Task InitializeTwoFakePvesAsync(Func<FakePveOptions, FakePveOptions>? first = null, Func<FakePveOptions, FakePveOptions>? second = null)
    {
        _RebuildFakes ??= () => InitializeTwoFakePvesAsync(first, second);
        await DisposeFakesAsync();
        var one = new FakePveOptions
        {
            ClusterName = "pve-test", TokenId = FakeToken, TokenSecret = FakeSecret, TaskDuration = TimeSpan.FromMilliseconds(300), Seed = 1, Peers = [FakePve2Url]
        };
        var two = one with { ClusterName = "pve-test2", NodePrefix = "lyon-pve", Seed = 2, Peers = ["http://fake-pve.test:8006"] };
        _FakePve = FakePveApp.Build(first?.Invoke(one) ?? one, configure: builder =>
        {
            builder.WebHost.UseTestServer();
            ConnectPeers(builder);
        });
        _FakePve2 = FakePveApp.Build(second?.Invoke(two) ?? two, configure: builder =>
        {
            builder.WebHost.UseTestServer();
            ConnectPeers(builder);
        });
        await _FakePve.StartAsync();
        await _FakePve2.StartAsync();
        var pbsOptions = new FakePveOptions
        {
            Mode = "pbs", ClusterName = "pbs-test", TokenId = FakePbsToken, TokenSecret = FakeSecret, TaskDuration = TimeSpan.FromMilliseconds(300)
        };
        _FakePbs = FakePveApp.Build(pbsOptions, configure: builder => builder.WebHost.UseTestServer());
        await _FakePbs.StartAsync();
    }

    /// <summary>State of the second fake cluster.</summary>
    public FakePveState FakePve2State => _FakePve2!.Services.GetRequiredService<FakePveState>();

    /// <summary>HTTP client of the second fake cluster (token included).</summary>
    public HttpClient CreateFakePve2Client()
    {
        var client = _FakePve2!.GetTestServer().CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"PVEAPIToken={FakeToken}={FakeSecret}");
        return client;
    }

    /// <summary>Datacenter pointing at the second fake cluster.</summary>
    public static DatacenterUpsertRequest FakeDatacenter2(string name = "Lab Lyon", DatacenterProtection protection = DatacenterProtection.Test) =>
        FakeDatacenter(name, protection) with { ApiUrl = FakePve2Url };

    /// <summary>Calls from one fake cluster to the other: to the in-memory server targeted by the address host.</summary>
    private void ConnectPeers(WebApplicationBuilder builder) =>
        builder.Services.AddHttpClient(FakePveApp.PeersHttpClient).ConfigurePrimaryHttpMessageHandler(() => new PeerHandler(this));

    private TestServer PveFor(string? url) =>
        (_FakePve2 is not null && url is not null && url.Contains("fake-pve2.test", StringComparison.OrdinalIgnoreCase) ? _FakePve2 : _FakePve!).GetTestServer();

    private sealed class PeerHandler(ApiFactory factory) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var invoker = new HttpMessageInvoker(factory.PveFor(request.RequestUri?.ToString()).CreateHandler());
            return await invoker.SendAsync(request, cancellationToken);
        }
    }

    public const string FakePbsToken = "wilco@pbs!wilco";

    /// <summary>State of the fake Proxmox: a test makes it evolve while a job runs (Ceph incident that recovers or worsens…).</summary>
    public FakePveState FakePveState => _FakePve!.Services.GetRequiredService<FakePveState>();

    /// <summary>HTTP client of the fake Proxmox (token included, relative "api2/json/…" addresses): prepare or check its state from a test.</summary>
    public HttpClient CreateFakePveClient()
    {
        var client = _FakePve!.GetTestServer().CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"PVEAPIToken={FakeToken}={FakeSecret}");
        return client;
    }

    /// <summary>Address of the fake Proxmox for the fake Semaphore: a host of its own (<see cref="FakeNetwork.Kill" /> cuts it alone), same fake Proxmox.</summary>
    public const string FakeSemaphorePveUrl = "http://semaphore-pve.test:8006";

    /// <summary>
    ///     Options of the fake services whose fake Semaphore really deploys and destroys the clients in this factory's fake Proxmox
    ///     (token included); to be completed by <see cref="ConnectFakeSemaphore" /> at <c>FakeServicesApp.Build</c>.
    /// </summary>
    public static FakeServicesOptions WithFakeSemaphorePve(FakeServicesOptions options) =>
        options with { SemaphorePveUrl = FakeSemaphorePveUrl, SemaphorePveTokenId = FakeToken, SemaphorePveTokenSecret = FakeSecret };

    /// <summary>
    ///     Plugs the fake Semaphore's HTTP client to Proxmox into this factory's in-memory fake Proxmox, through <see cref="Network" />:
    ///     the fake services can be built before <see cref="InitializeFakeMetzAsync" />, the fake Proxmox is only looked for at the first call.
    /// </summary>
    public void ConnectFakeSemaphore(WebApplicationBuilder builder) =>
        builder.Services.AddHttpClient(FakeMetzProvisioner.HttpClientName).ConfigurePrimaryHttpMessageHandler(() =>
            new FakeServicesNetworkHandler(Network) { InnerHandler = _FakePve!.GetTestServer().CreateHandler() });

    /// <summary>PBS server pointing at the fake PBS.</summary>
    public static DatacenterUpsertRequest FakePbsServer(string name = "PBS Paris", DatacenterProtection protection = DatacenterProtection.Test) => new()
    {
        Name = name, ApiUrl = "http://fake-pbs.test:8007", TokenId = FakePbsToken, TokenSecret = FakeSecret, Protection = protection
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Authentication:Mode", "Dev");
        builder.UseSetting("Authentication:DevUser", "tester@example.com");
        builder.UseSetting("Authentication:DevRoles", roles);
        builder.UseSetting("Encryption:MasterKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        builder.UseSetting("Wilco:DataDirectory", _DataDirectory);
        builder.UseSetting("ConnectionStrings:Wilco", ConnectionString);
        // Shipped themes: none by default (theme tests start from a database without wilco); a test sets them through its settings.
        builder.UseSetting("Wilco:ShippedThemesDirectory", Path.Combine(_DataDirectory, "no-shipped-themes"));
        CreateDatabaseFromTemplate();
        // Framework logs (every SQL query, every HTTP request) from warnings up: the output of each test, kept in
        // memory until the end of the run, stays readable; those of the application stay complete.
        builder.UseSetting("Logging:LogLevel:Microsoft", "Warning");
        foreach (var (key, value) in (settings ?? new Dictionary<string, string>()).Where(s => SettingsCatalog.Find(s.Key) is null))
            builder.UseSetting(key, value);

        builder.ConfigureTestServices(collection => extraServices?.Invoke(collection));
        builder.ConfigureTestServices(services =>
        {
            // Services read in the background (every minute, all datacenters by default): a test runs it itself (RefreshAllAsync), without
            // background requests skewing its counts. Helper-Scripts catalog: never read from the Internet during tests (a test
            // rereads it itself on the fake Proxmox). Task archive: a test runs the collection itself (CollectAllAsync).
            foreach (var scheduler in services.Where(d => d.ImplementationType?.Name is "GuestServicesScheduler" or "BackupMailService" or "HelperScriptScheduler"
                         or "VulnerabilityScheduler" or "TaskArchiveScheduler").ToList())
                services.Remove(scheduler);
            // HTTP handlers of the named clients never renewed: the renewal timer (2 min) would keep the API in memory after
            // the end of the test.
            services.PostConfigureAll<HttpClientFactoryOptions>(options => options.HandlerLifetime = Timeout.InfiniteTimeSpan);
            Wilco.Api.Tests.Support.TestSettings.Decorate(services, _UnboundedSettings);
            services.AddSingleton<IProxmoxHttpHandlerFactory>(new FakePveHandlerFactory(url => PveFor(url), () => _FakePbs!.GetTestServer(), Network));
            // Fake Proxmox and fake PBS over http, like the demo: their URL is accepted (elsewhere, https only).
            services.AddSingleton(new Wilco.Api.Services.EndpointUrlRules(true));
            if (ComposeNetwork is { } composeNetwork)
                services.AddSingleton(composeNetwork);
            if (DatabaseEngine is { } databaseEngine)
                services.AddSingleton(databaseEngine);
            if (Clock is { } clock)
                services.AddSingleton(clock);
            if (!AsksForHostKeys)
                services.ConfigureDbContext<WilcoDbContext>(options => options.AddInterceptors(new Wilco.Api.Tests.Support.ComparedHostKeys()));
            if (!LooksForOtherWilcos)
                services.RemoveAll<Wilco.Api.Services.OtherWilco>();
            if (!RefusesDuplicateClusters)
                services.AddSingleton<Wilco.Api.Services.IClusterIdentityGuard>(new Wilco.Api.Tests.Support.NoClusterIdentityGuard());
            if (DockerShell is { } dockerShell)
            {
                var played = services.Last(d => d.ServiceType == typeof(Wilco.Api.Services.IDockerShell));
                services.AddSingleton(sp => dockerShell((Wilco.Api.Services.IDockerShell)played.ImplementationFactory!(sp)));
            }
            if (OwnContainer is { } own)
                services.AddSingleton(new Wilco.Api.Services.OwnContainer(own));
            if (FakeServices is { } fakeServices)
                foreach (var name in _FakeServiceClients)
                    services.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() =>
                        new FakeServicesNetworkHandler(Network) { InnerHandler = fakeServices().CreateHandler() });
            else
                foreach (var name in _RefusedWithoutFakes)
                    services.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() => new RefusingHandler());
        });
    }

    /// <summary>Datacenter pointing at the fake Proxmox.</summary>
    public static DatacenterUpsertRequest FakeDatacenter(string name = "Lab Paris", DatacenterProtection protection = DatacenterProtection.Production,
        string secret = FakeSecret) => new()
    {
        Name = name, ApiUrl = "http://fake-pve.test:8006", TokenId = FakeToken, TokenSecret = secret, Protection = protection
    };

    /// <summary>
    ///     Proxmox timeouts (connection test when creating a datacenter, ordinary call) raised to 2 min: they are measured on the real
    ///     clock and, when the machine saturates (full suite, several classes with one API each), the 15 s of the connection test were
    ///     exceeded without Proxmox being at fault. To be called before <see cref="CreateDatacenterAsync" /> in a test that does not check the value.
    /// </summary>
    public static async Task AllowSlowMachineAsync(HttpClient client)
    {
        foreach (var key in new[] { global::Entities.Settings.ProxmoxSettings.TestTimeoutSeconds.Key, global::Entities.Settings.ProxmoxSettings.CallTimeoutSeconds.Key })
        {
            var saved = await client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = "120" });
            Assert.That(saved.IsSuccessStatusCode, Is.True, key);
        }
    }

    /// <summary>
    ///     Factor for the real-time waits of long scenarios (stopping and restarting a cluster, maintenance, node removal): on a
    ///     saturated machine, their steps take several times their calm duration without the product being at fault.
    /// </summary>
    public const int SlowMachineFactor = 3;

    /// <summary>Maintenance SSH key played by the fake Proxmox (to pass in "settings"): automatic rollback of the firewall, of the network.</summary>
    public static Dictionary<string, string> NodeShell => new() { ["Wilco:SimulatedNodeShell"] = "true" };

    /// <summary>Maintenance key created and each node of the fake Proxmox reached ("Try"): the automatic firewall rollback can be set.</summary>
    /// <summary>
    ///     Old direct right (datacenter, pool, VM): the API no longer grants it, earlier ones remain valid. Written
    ///     to the database as a carried-over right, for the tests that check their effect; the rights caches are emptied.
    /// </summary>
    public async Task<AssignmentDto> SeedLegacyAssignmentAsync(AssignmentRequest request)
    {
        await using var db = await Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var row = new RoleAssignmentRow
        {
            PrincipalType = request.PrincipalType, PrincipalId = request.PrincipalId, Profile = request.Profile, ScopeType = request.ScopeType,
            ScopeId = request.ScopeId?.Trim(), ScopeLabel = request.ScopeId is null ? null : request.ScopeLabel, CreatedAt = DateTimeOffset.UtcNow, CreatedBy = "test"
        };
        db.RoleAssignments.Add(row);
        await db.SaveChangesAsync();
        Services.GetRequiredService<Wilco.Api.Services.IAccessResolver>().Invalidate();
        return Wilco.Api.Services.RightsService.ToDto(row);
    }

    /// <summary>
    ///     Right granted by the API (<paramref name="admin" />); an old direct scope (datacenter, pool, VM), which the API now refuses,
    ///     is written to the database as a carried-over right (<see cref="SeedLegacyAssignmentAsync" />).
    /// </summary>
    public async Task<AssignmentDto> GrantAsync(HttpClient admin, AssignmentRequest request)
    {
        if (global::Entities.Validation.RightsValidator.IsLegacyScope(request.ScopeType))
            return await SeedLegacyAssignmentAsync(request);
        var response = await admin.PostAsJsonAsync("/api/rights/assignments", request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<AssignmentDto>>(Json);
        NUnit.Framework.Assert.That(body?.Success, NUnit.Framework.Is.True, body?.Error?.Message);
        return body!.Data!;
    }

    public async Task JoinNodesAsync(HttpClient client, string datacenterId)
    {
        // One key for every datacenter: already there for a second one.
        Assert.That((await client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(System.Net.HttpStatusCode.OK).Or.EqualTo(System.Net.HttpStatusCode.Conflict));
        foreach (var (name, _) in FakePveState.NodeStates())
        {
            using var tested = await client.PostAsJsonAsync($"/api/node-ssh/test/{datacenterId}/{name}", new { }, Json);
            Assert.That((await tested.Content.ReadFromJsonAsync<ApiResponse<NodeSshTestDto>>(Json))?.Data?.Success, Is.True, name);
        }
    }

    public static async Task<DatacenterDto> CreateDatacenterAsync(HttpClient client, DatacenterProtection protection = DatacenterProtection.Production)
    {
        var response = await client.PostAsJsonAsync("/api/datacenters", FakeDatacenter("DC " + Guid.NewGuid().ToString("N")[..6], protection));
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }

    /// <summary>"Allow the automatic tasks" on a datacenter or a PBS just added.</summary>
    public static Task<DatacenterDto> AllowAutomaticTasksAsync(HttpClient client, string id, EndpointKind kind = EndpointKind.Pve) =>
        client.PostDataAsync<DatacenterDto>($"/api/{(kind == EndpointKind.Pbs ? "pbs" : "datacenters")}/{id}/automatic-tasks");

    /// <summary>Target of a grouped action with the current name of the VM, as shown to the person (the server refuses a target without a name).</summary>
    public static async Task<GuestTarget> TargetAsync(HttpClient client, string datacenterId, int vmId)
    {
        var body = await client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{datacenterId}/guests/{vmId}", Json);
        return new GuestTarget { DatacenterId = datacenterId, VmId = vmId, Name = body!.Data!.Summary.Name };
    }

    /// <summary>Test servers started by this factory (and those derived by WithWebHostBuilder): their rate limiters are released at the end.</summary>
    private readonly ConcurrentBag<IServer> _Servers = [];

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        _Servers.Add(host.Services.GetRequiredService<IServer>());
        return host;
    }

    /// <summary>
    ///     The ASP.NET Core rate limiting middleware never releases its limiters: their timer (every 100 ms) would keep
    ///     each factory's whole API in memory until the end of the run (several GB over the suite). Found in the test host
    ///     pipeline (<c>_next</c> delegates of the middlewares) and released; nothing if the internal structure changes (leak only).
    /// </summary>
    private static void DisposeRateLimiters(IServer server)
    {
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static object? Read(object? owner, string name) => owner?.GetType().GetField(name, Fields)?.GetValue(owner);
        static IEnumerable<Type> Hierarchy(Type? type)
        {
            for (; type is not null && type != typeof(object); type = type.BaseType)
                yield return type;
        }

        // TestServer → ApplicationWrapper → HostingApplication → first middleware; then, step by step, the following delegates
        // (and the instance of the middlewares activated by reflection, or the constants of a compiled delegate).
        var pending = new Stack<object?>([Read(Read(Read(server, "_application"), "_application"), "_application")]);
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        while (pending.TryPop(out var item) && seen.Count < 10_000)
        {
            var target = item is Delegate d ? d.Target : item;
            if (target is null || !seen.Add(target))
                continue;
            if (target is object[] values)
            {
                foreach (var value in values)
                    pending.Push(value);
                continue;
            }

            // Private fields of base classes included (AuthorizationMiddlewareInternal keeps _next in AuthorizationMiddleware).
            var fields = Hierarchy(target.GetType()).SelectMany(t => t.GetFields(Fields | BindingFlags.DeclaredOnly)).ToList();
            if (target.GetType().FullName == "Microsoft.AspNetCore.RateLimiting.RateLimitingMiddleware")
            {
                foreach (var limiter in fields.Select(f => f.GetValue(target)).OfType<System.Threading.RateLimiting.PartitionedRateLimiter<HttpContext>>())
                    limiter.Dispose();
            }

            foreach (var field in fields.Where(f => typeof(Delegate).IsAssignableFrom(f.FieldType) || f.Name is "instance" or "<>4__this" or "Constants"))
                pending.Push(field.GetValue(target));
        }
    }

    /// <summary>
    ///     The API's MCP tools (Microsoft.Extensions.AI) are described in a static cache where each entry keeps the services of
    ///     the host that created them (up to 512 entries): emptied when each factory closes (a cache, nothing else to lose).
    /// </summary>
    private static void ClearAiFunctionCache()
    {
        var descriptor = typeof(Microsoft.Extensions.AI.AIFunctionFactory).GetNestedTypes(BindingFlags.NonPublic)
            .FirstOrDefault(t => t.Name == "ReflectionAIFunctionDescriptor");
        foreach (var field in descriptor?.GetFields(BindingFlags.Static | BindingFlags.NonPublic) ?? [])
        {
            if (field.GetValue(null) is { } table && table.GetType().Name.StartsWith("ConditionalWeakTable", StringComparison.Ordinal))
                table.GetType().GetMethod("Clear", Type.EmptyTypes)?.Invoke(table, null);
        }
    }

    /// <summary>Rebuilds the fake Proxmox and PBS as at the last <c>Initialize…</c> (<see cref="ResetAsync" />).</summary>
    private Func<Task>? _RebuildFakes;

    /// <summary>Non-empty tables right after startup (data placed by migrations, startup or the factory), copied at the first <see cref="ResetAsync" />.</summary>
    private List<string>? _SeededTables;

    private const string SnapshotSchema = "wilco_reset";

    /// <summary>
    ///     Reset between two tests of a class sharing its factory ([OneTimeSetUp]), without restarting the API: the tables go back to
    ///     their post-startup state (tables emptied, then rows placed at startup copied back; counters do not restart at 1, so as
    ///     not to collide with the copied rows), the fake Proxmox/PBS are rebuilt with their starting options (initial state of
    ///     <see cref="FakePveState" />), the fake network is restored and the settings are reread. To call in [SetUp]: the first call, before
    ///     any test, takes the snapshot of the starting state. The API's Proxmox clients are kept per datacenter: each test creates its own
    ///     (new identifier), so it talks to the new fake Proxmox.
    /// </summary>
    /// <param name="host">Derived factory actually served (accelerated clock…), whose settings are reread; otherwise this one, started if needed.</param>
    public async Task ResetAsync(WebApplicationFactory<Program>? host = null)
    {
        var services = (host ?? this).Services;
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(ConnectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        // Audit reset too (append-only): triggers disabled for this connection (test superuser).
        await using (var replica = new NpgsqlCommand("SET session_replication_role = replica", connection))
            await replica.ExecuteNonQueryAsync();

        async Task<List<string>> ListAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync())
                rows.Add(reader.GetString(0));
            return rows;
        }

        async Task RunAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = AdminCommandSeconds };
            await command.ExecuteNonQueryAsync();
        }

        var tables = await ListAsync("SELECT tablename FROM pg_tables WHERE schemaname = 'public' AND tablename <> '__ef_migrations' ORDER BY tablename");
        if (_SeededTables is null)
        {
            var seeded = new List<string>();
            await RunAsync($"DROP SCHEMA IF EXISTS {SnapshotSchema} CASCADE; CREATE SCHEMA {SnapshotSchema}");
            foreach (var table in tables)
            {
                await using var any = new NpgsqlCommand($"SELECT EXISTS (SELECT 1 FROM public.\"{table}\")", connection);
                if ((bool)(await any.ExecuteScalarAsync())!)
                {
                    seeded.Add(table);
                    await RunAsync($"CREATE TABLE {SnapshotSchema}.\"{table}\" AS SELECT * FROM public.\"{table}\"");
                }
            }

            _SeededTables = OrderByForeignKeys(seeded, await ListAsync(
                "SELECT c.conrelid::regclass::text || '>' || c.confrelid::regclass::text FROM pg_constraint c WHERE c.contype = 'f'"));
        }
        else
        {
            var copies = new List<string>();
            foreach (var table in _SeededTables)
            {
                var columns = string.Join(", ", await ListAsync(
                    "SELECT quote_ident(attname) FROM pg_attribute WHERE attrelid = " + $"'public.\"{table}\"'::regclass"
                    + " AND attnum > 0 AND NOT attisdropped AND attgenerated = '' ORDER BY attnum"));
                copies.Add($"INSERT INTO public.\"{table}\" ({columns}) OVERRIDING SYSTEM VALUE SELECT {columns} FROM {SnapshotSchema}.\"{table}\"");
            }

            // Names read from the catalog of this test database, never from external input. In one block (transaction); a background task of the API
            // writing at the same moment can cause a deadlock: we try again.
            var reset = "TRUNCATE " + string.Join(", ", tables.Select(t => $"public.\"{t}\"")) + " CASCADE;\n" + string.Join(";\n", copies);
            for (var attempt = 1;; attempt++)
            {
                await using var transaction = await connection.BeginTransactionAsync();
                try
                {
                    await using (var command = new NpgsqlCommand(reset, connection, transaction) { CommandTimeout = AdminCommandSeconds })
                        await command.ExecuteNonQueryAsync();
                    await transaction.CommitAsync();
                    break;
                }
                catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.LockNotAvailable && attempt < 10)
                {
                    await transaction.RollbackAsync();
                    await Task.Delay(100 * attempt);
                }
            }
        }

        await services.GetRequiredService<Wilco.Api.Services.ISettingsService>().ReloadAsync(CancellationToken.None);
        Network.Reset();
        if (_RebuildFakes is { } rebuild)
        {
            await DisposeFakesAsync();
            await rebuild();
        }
    }

    /// <summary>Tables to copy back, those referenced by another one (foreign key "table>referenced") first.</summary>
    private static List<string> OrderByForeignKeys(List<string> tables, List<string> links)
    {
        static string Bare(string name) => name.Trim('"');
        var pending = new HashSet<string>(tables, StringComparer.Ordinal);
        var needs = links.Select(l => l.Split('>')).Select(p => (From: Bare(p[0]), To: Bare(p[1])))
            .Where(l => l.From != l.To && pending.Contains(l.From) && pending.Contains(l.To)).ToList();
        var ordered = new List<string>();
        while (pending.Count > 0)
        {
            var ready = pending.Where(t => !needs.Any(n => n.From == t && pending.Contains(n.To))).OrderBy(t => t, StringComparer.Ordinal).ToList();
            if (ready.Count == 0)
                ready = [.. pending.OrderBy(t => t, StringComparer.Ordinal)]; // cycle: best effort
            foreach (var table in ready)
            {
                ordered.Add(table);
                pending.Remove(table);
            }
        }

        return ordered;
    }

    private async Task DisposeFakesAsync()
    {
        if (_FakePve is not null)
            await _FakePve.DisposeAsync();
        if (_FakePve2 is not null)
            await _FakePve2.DisposeAsync();
        if (_FakePbs is not null)
            await _FakePbs.DisposeAsync();
        _FakePve = _FakePve2 = _FakePbs = null;
    }

    public override async ValueTask DisposeAsync()
    {
        try
        {
            await base.DisposeAsync();
            foreach (var server in _Servers)
                DisposeRateLimiters(server);
            ClearAiFunctionCache();
            await DisposeFakesAsync();
            Network.Dispose();
            // The pool of this database only: the factories of the other tests, in parallel, keep theirs.
            await using (var own = new NpgsqlConnection(ConnectionString))
                NpgsqlConnection.ClearPool(own);
            await DropLaterAsync(_Database);
        }
        finally
        {
            // Even if a stop above fails: otherwise a "wilco-tests-*" stayed in /tmp.
            try
            {
                Directory.Delete(_DataDirectory, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
                // No file written by this test.
            }
        }
    }

    /// <summary>
    ///     Every URL leads to the fake Proxmox (or fake PBS), through the <see cref="FakeNetwork" />: a dead host refuses the connection, an
    ///     https host with a known certificate goes through the datacenter's real TLS validation (fingerprint, pinned CA).
    /// </summary>
    private sealed class FakePveHandlerFactory(Func<string?, TestServer> pve, Func<TestServer> pbs, FakeNetwork network) : IProxmoxHttpHandlerFactory
    {
        public HttpMessageHandler Create(ProxmoxConnection connection, CertificateCapture? capture = null, Func<System.Net.DnsEndPoint, CancellationToken, ValueTask<Stream>>? connect = null) =>
            new FakeNetworkHandler(network, connection, capture) { InnerHandler = (connection.Kind == EndpointKind.Pbs ? pbs() : pve(connection.ApiUrl)).CreateHandler() };

        public async Task<System.Net.WebSockets.WebSocket> ConnectWebSocketAsync(ProxmoxConnection connection, Uri uri, CancellationToken ct)
        {
            if (network.IsDead(uri.Host))
                throw FakeNetwork.Refused(uri);
            var client = pve(connection.ApiUrl).CreateWebSocketClient();
            client.ConfigureRequest = request => request.Headers.Authorization = connection.AuthorizationHeader;
            client.SubProtocols.Add("binary");
            return await client.ConnectAsync(uri, ct);
        }
    }

    /// <summary>Without fake services: a vulnerability database or a management card is never reached (connection refused), never the real one.</summary>
    private sealed class RefusingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw FakeNetwork.Refused(request.RequestUri!);
    }

    /// <summary>In front of the fake services: a dead host refuses the connection, like <see cref="FakeNetworkHandler" />.</summary>
    private sealed class FakeServicesNetworkHandler(FakeNetwork network) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            network.IsDead(request.RequestUri!.Host) ? throw FakeNetwork.Refused(request.RequestUri) : base.SendAsync(request, cancellationToken);
    }

    private sealed class FakeNetworkHandler(FakeNetwork network, ProxmoxConnection connection, CertificateCapture? capture) : DelegatingHandler
    {
        // Like the real handler: the pinned CA is read once.
        private readonly X509Certificate2Collection? _Pinned = ProxmoxHttpHandlerFactory.PinnedCas(connection);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            network.Count();
            if (network.IsDead(uri.Host))
                throw FakeNetwork.Refused(uri);
            if (network.TamperedBody(uri) is { } tampered)
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(tampered, System.Text.Encoding.UTF8, "application/json"), RequestMessage = request
                };
            }

            // Simulated handshake: the certificate is not recognized by the system (RemoteCertificateChainErrors), only the fingerprint
            // or the pinned CA can accept it. Refusal before sending the request, as for real.
            if (uri.Scheme == Uri.UriSchemeHttps && network.CertificateOf(uri.Host) is { } presented
                && !ProxmoxHttpHandlerFactory.Validate(connection, _Pinned, presented.Certificate, presented.Chain, SslPolicyErrors.RemoteCertificateChainErrors,
                    capture))
            {
                throw new HttpRequestException(HttpRequestError.SecureConnectionError, "The SSL connection could not be established, see inner exception.",
                    new AuthenticationException("The remote certificate was rejected by the provided RemoteCertificateValidationCallback."));
            }

            // Simulated slowness and clock skew (connection badges): the delay before the response, the Date header rewritten after.
            if (network.DelayOf(uri.Host) is { } delay)
                await Task.Delay(delay, cancellationToken);
            var response = await base.SendAsync(request, cancellationToken);
            if (network.ClockSkewOf(uri.Host) is { } skew)
                response.Headers.Date = DateTimeOffset.UtcNow + skew;
            if (request.Method != HttpMethod.Get && network.LosesAnswer(uri))
            {
                response.Dispose();
                throw new HttpRequestException(HttpRequestError.ResponseEnded, "The response ended prematurely.");
            }

            return response;
        }
    }
}

/// <summary>
///     Simulated network of the integration tests: a "dead" host refuses the connection (name in "dead…", or <see cref="Kill" />), like a node
///     being rebooted; an https host presents the certificate given by <see cref="Present" />. Presented certificates belong to
///     it (any later check, Health page included, can reread them): released with the factory. For the connection
///     badges: a slow host (<see cref="Slow" />), with a skewed clock (<see cref="SkewClock" />), that loses responses
///     (<see cref="Kill" /> then <see cref="Revive" /> between two checks).
/// </summary>
internal sealed class FakeNetwork : IDisposable
{
    private readonly ConcurrentDictionary<string, bool> _Dead = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, TimeSpan> _Delays = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, TimeSpan> _Skews = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (X509Certificate2 Certificate, X509Certificate2[] Chain)> _Certificates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentBag<X509Certificate2> _Owned = [];
    private readonly ConcurrentDictionary<string, Func<Uri, string?>> _Tampered = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _LostAnswers = new(StringComparer.Ordinal);
    private int _Requests;

    /// <summary>Requests sent by the API to the fake Proxmox / PBS (dead hosts included): "the reading does not call Proxmox again".</summary>
    public int Requests => Volatile.Read(ref _Requests);

    public void Count() => Interlocked.Increment(ref _Requests);

    /// <summary>Any request whose path contains <paramref name="pathFragment" /> receives this body (200): unexpected Proxmox response.</summary>
    public void Tamper(string pathFragment, string body) => _Tampered[pathFragment] = _ => body;

    /// <summary>Same, decided at each request (null: the real response): what changes between two readings.</summary>
    public void Tamper(string pathFragment, Func<Uri, string?> body) => _Tampered[pathFragment] = body;

    /// <summary>Returns the real response again (factory shared by several tests).</summary>
    public void Untamper(string pathFragment) => _Tampered.TryRemove(pathFragment, out _);

    /// <summary>The next write whose path ends with <paramref name="pathEnd" /> is carried out by Proxmox, but its answer never arrives.</summary>
    public void LoseAnswer(string pathEnd) => _LostAnswers[pathEnd] = true;

    public bool LosesAnswer(Uri uri) => _LostAnswers.Keys.Any(end => uri.AbsolutePath.EndsWith(end, StringComparison.Ordinal) && _LostAnswers.TryRemove(end, out _));

    public string? TamperedBody(Uri uri) =>
        _Tampered.Where(t => uri.AbsolutePath.Contains(t.Key, StringComparison.Ordinal)).Select(t => t.Value(uri)).FirstOrDefault(b => b is not null);

    public bool IsDead(string host) => host.StartsWith("dead", StringComparison.OrdinalIgnoreCase) || _Dead.ContainsKey(host);

    public void Kill(string host) => _Dead[host] = true;

    public void Revive(string host) => _Dead.TryRemove(host, out _);

    /// <summary>The host answers after this delay (slowness); null: no delay.</summary>
    public void Slow(string host, TimeSpan? delay)
    {
        if (delay is { } value)
            _Delays[host] = value;
        else
            _Delays.TryRemove(host, out _);
    }

    public TimeSpan? DelayOf(string host) => _Delays.TryGetValue(host, out var delay) ? delay : null;

    /// <summary>The host's clock is ahead (positive) or behind by this offset (Date header of its responses); null: original header.</summary>
    public void SkewClock(string host, TimeSpan? skew)
    {
        if (skew is { } value)
            _Skews[host] = value;
        else
            _Skews.TryRemove(host, out _);
    }

    public TimeSpan? ClockSkewOf(string host) => _Skews.TryGetValue(host, out var skew) ? skew : null;

    /// <summary>Certificate (and intermediates) the host presents over https; the network becomes their owner.</summary>
    public void Present(string host, X509Certificate2 certificate, params X509Certificate2[] chain)
    {
        foreach (var owned in chain.Prepend(certificate))
            _Owned.Add(owned);
        _Certificates[host] = (certificate, chain);
    }

    public (X509Certificate2 Certificate, X509Certificate2[] Chain)? CertificateOf(string host) =>
        _Certificates.TryGetValue(host, out var presented) ? presented : null;

    /// <summary>Network restored as at the start (<see cref="ApiFactory.ResetAsync" />): hosts back, slowness, offsets, certificates and altered responses removed.</summary>
    public void Reset()
    {
        _Dead.Clear();
        _Delays.Clear();
        _Skews.Clear();
        _Certificates.Clear();
        _Tampered.Clear();
        _LostAnswers.Clear();
        Interlocked.Exchange(ref _Requests, 0);
    }

    public void Dispose()
    {
        foreach (var certificate in _Owned)
            certificate.Dispose();
    }

    /// <summary>Connection refused, as SocketsHttpHandler reports it.</summary>
    public static HttpRequestException Refused(Uri uri) =>
        new(HttpRequestError.ConnectionError, $"Connection refused ({uri.Host}:{uri.Port})", new SocketException((int)SocketError.ConnectionRefused));
}
