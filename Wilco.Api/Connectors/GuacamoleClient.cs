using System.Net;
using System.Security.Cryptography;
using System.Text;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Connectors;

/// <summary>
///     Guacamole through its REST API (named HTTP client "guacamole"): the service account obtains a token (<c>POST /api/tokens</c>),
///     reused for <see cref="ConnectorsSettings.GuacamoleTokenMinutes" /> and renewed as soon as Guacamole refuses it, then reads the
///     connections and their groups. The token, passed as a URL parameter as the Guacamole interface does, never leaves the API:
///     the opening links carry none, and the HTTP client logs are cut off (they would write the URL). For writes (lab RDP):
///     RDP connection created, replaced or deleted, read permission given to or removed from an account; the password of a connection only appears
///     in the request body (no message, no log, no ToString).
/// </summary>
internal sealed class GuacamoleClient(
    IIntegrationStore store,
    ConnectorHttp http,
    ISettingsService settings,
    TimeProvider time,
    ILogger<GuacamoleClient> logger) : IGuacamoleClient, IConnectorProbe, IDisposable
{
    private const string Name = "Guacamole";

    // Session of the service account for the saved settings (fingerprint of the settings: a change forces a new connection).
    private volatile Session? _Session;

    // Only one service account token at a time: two calls arriving with an empty session must not open two (the first would never be closed).
    private readonly SemaphoreSlim _SessionGate = new(1, 1);

    public void Dispose() => _SessionGate.Dispose();

    public IntegrationType Type => IntegrationType.Guacamole;

    public async Task<bool> IsConfiguredAsync(CancellationToken ct) => (await store.GetAsync(Type, ct)).IsReady;

    public async Task<IReadOnlyList<GuacamoleConnectionDto>> GetConnectionsAsync(CancellationToken ct)
    {
        var integration = ConnectorHttp.Ready(await store.GetAsync(Type, ct), Name);
        var session = await SessionAsync(integration, ct);
        var read = await ReadAsync(integration, session.Token, ct);
        if (read.Rejected is not null)
        {
            // Expired token (inactivity, Guacamole restart): the old one is returned, then a new connection, only once.
            await DropAsync(session);
            read = await ReadAsync(integration, (await SessionAsync(integration, ct)).Token, ct);
        }

        return read.Rejected is { } failure ? throw failure : read.Connections;
    }

    public async Task<string?> ClientUrlAsync(string connectionIdentifier, CancellationToken ct)
    {
        var integration = await store.GetAsync(Type, ct);
        if (!integration.IsReady || string.IsNullOrWhiteSpace(connectionIdentifier))
            return null;
        // Imposed source: nothing to ask; otherwise the one Guacamole gave to the service account's connection.
        var dataSource = Forced(integration) ?? (await SessionAsync(integration, ct)).Token.DataSource;
        return GuacamoleJson.ClientUrl(BrowserUrl(integration), connectionIdentifier.Trim(), dataSource);
    }

    public async Task<IReadOnlyList<GuacamoleGroupDto>> GetConnectionGroupsAsync(CancellationToken ct) =>
        ConnectorHttp.Parse(Name, await CallAsync(HttpMethod.Get, "connectionGroups", null, null, ct), GuacamoleJson.ReadGroups);

    public async Task<GuacamoleConnectionDto?> GetConnectionAsync(string identifier, CancellationToken ct)
    {
        var id = Required(identifier);
        var reply = await CallAsync(HttpMethod.Get, "connections/" + Uri.EscapeDataString(id), null, Resource(Messages.Connector_Resource_Connection, id), ct,
            notFound: true);
        return reply.Status == HttpStatusCode.NotFound ? null : ConnectorHttp.Parse(Name, reply, GuacamoleJson.ReadConnection);
    }

    public async Task<string> SaveRdpConnectionAsync(GuacamoleRdpConnection connection, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var group = Required(connection.ParentIdentifier);
        var body = GuacamoleJson.ConnectionBody(connection);
        if (connection.Identifier is { } existing)
        {
            var id = Required(existing);
            await CallAsync(HttpMethod.Put, "connections/" + Uri.EscapeDataString(id), body, Resource(Messages.Connector_Resource_Connection, id), ct);
            logger.LogInformation("Connexion Guacamole {Id} « {Name} » mise à jour : groupe {Group}, hôte {Host}", id, connection.Name, group,
                connection.Hostname);
            return id;
        }

        var reply = await CallAsync(HttpMethod.Post, "connections", body, Resource(Messages.Connector_Resource_ConnectionGroup, group), ct);
        var created = ConnectorHttp.Parse(Name, reply, GuacamoleJson.ReadConnection, withBody: false).Identifier;
        logger.LogInformation("Connexion Guacamole {Id} « {Name} » créée : groupe {Group}, hôte {Host}", created, connection.Name, group, connection.Hostname);
        return created;
    }

    public async Task<bool> DeleteConnectionAsync(string identifier, CancellationToken ct)
    {
        var id = Required(identifier);
        var reply = await CallAsync(HttpMethod.Delete, "connections/" + Uri.EscapeDataString(id), null, Resource(Messages.Connector_Resource_Connection, id), ct,
            notFound: true);
        var deleted = reply.Status != HttpStatusCode.NotFound;
        if (deleted)
            logger.LogInformation("Connexion Guacamole {Id} supprimée", id);
        else
            logger.LogInformation("Connexion Guacamole {Id} déjà absente", id);
        return deleted;
    }

    public async Task SetConnectionReadAsync(string username, string connectionIdentifier, bool read, CancellationToken ct)
    {
        var user = Required(username);
        var id = Required(connectionIdentifier);
        await CallAsync(HttpMethod.Patch, $"users/{Uri.EscapeDataString(user)}/permissions", GuacamoleJson.ReadPermissionPatch(id, read),
            Resource(Messages.Connector_Resource_GuacamoleUser, user), ct);
        if (read)
            logger.LogInformation("Lecture de la connexion Guacamole {Id} donnée à {User}", id, user);
        else
            logger.LogInformation("Lecture de la connexion Guacamole {Id} retirée à {User}", id, user);
    }

    public async Task<(IntegrationTestResult Result, ConnectorSnapshot? Read)> ProbeAsync(IntegrationSettings integration, CancellationToken ct)
    {
        var token = await LoginAsync(integration, ct);
        try
        {
            var read = await ReadAsync(integration, token, ct);
            if (read.Rejected is { } failure)
                throw failure;
            return (new IntegrationTestResult
            {
                Success = true,
                Message = read.Connections.Count == 0
                    ? F(Messages.Connector_Test_GuacamoleEmpty, token.DataSource)
                    : F(Messages.Connector_Test_Guacamole, read.Connections.Count, read.Groups, token.DataSource, integration.Username)
            }, new ConnectorSnapshot { Connections = read.Connections, Groups = read.Groups, DataSource = token.DataSource });
        }
        finally
        {
            await LogoutAsync(integration, token);
        }
    }

    // GET /api/languages: interface languages as a JSON object, public (login page).
    public Task<IntegrationTestResult> ReachAsync(IntegrationSettings integration, CancellationToken ct) =>
        http.ReachAsync(ConnectorHttp.GuacamoleClient, Name, integration, "/api/languages", body => ConnectorHttp.IsJsonObject(body), ct);

    /// <summary>Address of the links opened by the browser: the configured public address, otherwise the Guacamole URL.</summary>
    private static string BrowserUrl(IntegrationSettings integration) => ClientAccessLinks.BrowserBase(integration.Url, integration.Options.PublicUrl);

    private static string? Forced(IntegrationSettings integration) =>
        TextRules.NullIfBlank(integration.Options.DataSource);

    private async Task<Session> SessionAsync(IntegrationSettings integration, CancellationToken ct)
    {
        var fingerprint = Fingerprint(integration);
        if (_Session is { } current && current.Fingerprint == fingerprint && current.Expires > time.GetUtcNow())
            return current;
        await _SessionGate.WaitAsync(ct);
        Session? replaced;
        Session session;
        try
        {
            // Read again under the lock: a concurrent call may have opened it during the wait.
            if (_Session is { } opened && opened.Fingerprint == fingerprint && opened.Expires > time.GetUtcNow())
                return opened;
            replaced = _Session;
            var token = await LoginAsync(integration, ct);
            session = new Session(fingerprint, token, time.GetUtcNow().AddMinutes(settings.GetInteger(ConnectorsSettings.GuacamoleTokenMinutes)), integration);
            _Session = session;
            logger.LogInformation("Session Guacamole ouverte pour le compte de service {User} sur {Url} (source {DataSource})", integration.Username,
                integration.Url, token.DataSource);
        }
        finally
        {
            _SessionGate.Release();
        }

        // Session expired or settings changed: the old token is returned, outside the lock (the old address may be slow or unreachable), it does not stay open on the Guacamole side.
        if (replaced is not null)
            await LogoutAsync(replaced.Integration, replaced.Token);
        return session;
    }

    /// <summary>Connection of the service account; the imposed data source must be one of the account's.</summary>
    private async Task<GuacamoleToken> LoginAsync(IntegrationSettings integration, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ConnectorHttp.Endpoint(integration, "/api/tokens"));
        request.Content = new FormUrlEncodedContent([
            KeyValuePair.Create("username", integration.Username), KeyValuePair.Create("password", integration.Secret ?? "")
        ]);
        var reply = await http.SendAsync(ConnectorHttp.GuacamoleClient, Name, integration, request, ct);
        if (reply.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            throw ApiException.ConnectorUnavailable(F(Messages.Error_Connector_GuacamoleLogin, integration.Username),
                GuacamoleJson.ReadError(reply.Body)?.Type);
        if (!reply.IsSuccess)
            throw ConnectorHttp.Failure(Name, reply, null, GuacamoleJson.ReadError(reply.Body)?.Message);

        // The response carries the token: never attached to the details of an error.
        var token = ConnectorHttp.Parse(Name, reply, GuacamoleJson.ReadToken, withBody: false);
        if (Forced(integration) is not { } forced)
            return token;
        if (!token.AvailableDataSources.Contains(forced, StringComparer.Ordinal))
        {
            await LogoutAsync(integration, token);
            throw ApiException.ConnectorUnavailable(F(Messages.Error_Connector_GuacamoleDataSource, forced,
                string.Join(", ", token.AvailableDataSources)));
        }

        return token with { DataSource = forced };
    }

    /// <summary>The session refused by Guacamole is no longer that of the service account: the token is returned (best effort), the next one will open another.</summary>
    private async Task DropAsync(Session rejected)
    {
        await _SessionGate.WaitAsync(CancellationToken.None);
        try
        {
            // A session already replaced by a concurrent call is not touched.
            if (ReferenceEquals(_Session, rejected))
                _Session = null;
        }
        finally
        {
            _SessionGate.Release();
        }

        await LogoutAsync(rejected.Integration, rejected.Token);
    }

    /// <summary>End of a test session: the token is returned (a failure has no consequence, it will expire on its own).</summary>
    private async Task LogoutAsync(IntegrationSettings integration, GuacamoleToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete,
                ConnectorHttp.Endpoint(integration, "/api/tokens/" + Uri.EscapeDataString(token.AuthToken)));
            await http.SendAsync(ConnectorHttp.GuacamoleClient, Name, integration, request, CancellationToken.None);
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Fin de session Guacamole non confirmée : {Message}", ex.Message);
        }
    }

    /// <summary>Connections and number of groups; token refused (401 / 403): <see cref="Listing.Rejected" />, the failure to return if it persists.</summary>
    private async Task<Listing> ReadAsync(IntegrationSettings integration, GuacamoleToken token, CancellationToken ct)
    {
        var connections = await GetAsync(integration, token, "connections", ct);
        if (connections.Rejected is not null)
            return new Listing([], 0, connections.Rejected);
        var groups = await GetAsync(integration, token, "connectionGroups", ct);
        if (groups.Rejected is not null)
            return new Listing([], 0, groups.Rejected);
        return ConnectorHttp.Parse(Name, new ConnectorReply(HttpStatusCode.OK, connections.Body),
            body => new Listing(GuacamoleJson.ReadConnections(body, groups.Body), GuacamoleJson.CountGroups(groups.Body), null));
    }

    private async Task<(string Body, ApiException? Rejected)> GetAsync(IntegrationSettings integration, GuacamoleToken token, string collection,
        CancellationToken ct)
    {
        var reply = await SendAsync(integration, token, HttpMethod.Get, collection, null, ct);
        if (reply.IsSuccess)
            return (reply.Body, null);
        var failure = ConnectorHttp.Failure(Name, reply, F(Messages.Connector_Resource_DataSource, token.DataSource),
            GuacamoleJson.ReadError(reply.Body)?.Message);
        return reply.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized ? ("", failure) : throw failure;
    }

    /// <summary>
    ///     Call to an endpoint of the data source with the service account's session; token refused (401 / 403): a new session,
    ///     only once (a refusal that persists is a lack of rights of the account, translated with the targeted object). Failure: 403
    ///     PERMISSION_DENIED and 404 NOT_FOUND translated (<see cref="ConnectorHttp.Failure" />), except an expected 404 (<paramref name="notFound" />).
    /// </summary>
    /// <param name="method">HTTP method.</param>
    /// <param name="collection">Path under the data source ("connections/12").</param>
    /// <param name="json">JSON body, never logged (it may carry the password of a connection).</param>
    /// <param name="resource">Targeted object, for the messages (null: the data source).</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="notFound">True: a 404 is an expected response (connection absent), returned as is.</param>
    private async Task<ConnectorReply> CallAsync(HttpMethod method, string collection, string? json, string? resource, CancellationToken ct,
        bool notFound = false)
    {
        var integration = ConnectorHttp.Ready(await store.GetAsync(Type, ct), Name);
        var session = await SessionAsync(integration, ct);
        var token = session.Token;
        var reply = await SendAsync(integration, token, method, collection, json, ct);
        if (reply.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            await DropAsync(session);
            token = (await SessionAsync(integration, ct)).Token;
            reply = await SendAsync(integration, token, method, collection, json, ct);
        }

        if (reply.IsSuccess || (notFound && reply.Status == HttpStatusCode.NotFound))
            return reply;
        throw ConnectorHttp.Failure(Name, reply, resource ?? F(Messages.Connector_Resource_DataSource, token.DataSource),
            GuacamoleJson.ReadError(reply.Body)?.Message);
    }

    /// <summary>Request to <c>/api/session/data/{source}/{chemin}</c>, token as an address parameter as the Guacamole interface does.</summary>
    private async Task<ConnectorReply> SendAsync(IntegrationSettings integration, GuacamoleToken token, HttpMethod method, string collection, string? json,
        CancellationToken ct)
    {
        var path = $"/api/session/data/{Uri.EscapeDataString(token.DataSource)}/{collection}?token={Uri.EscapeDataString(token.AuthToken)}";
        using var request = new HttpRequestMessage(method, ConnectorHttp.Endpoint(integration, path));
        if (json is not null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return await http.SendAsync(ConnectorHttp.GuacamoleClient, Name, integration, request, ct);
    }

    private static string Resource(string format, string identifier) => F(format, identifier);

    private static string Required(string? value) =>
        string.IsNullOrWhiteSpace(value) ? throw new ArgumentException("Identifiant Guacamole vide.", nameof(value)) : value.Trim();

    // Fingerprint of the connection settings (never the secret itself): URL, account, secret, imposed source, certificate.
    private static string Fingerprint(IntegrationSettings integration) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{integration.Url}\n{integration.Username}\n{integration.Secret}\n{integration.Options.DataSource}\n{integration.Options.SkipTlsVerification}")));

    // The settings carry the secret: never in a ToString.
    private sealed record Session(string Fingerprint, GuacamoleToken Token, DateTimeOffset Expires, IntegrationSettings Integration)
    {
        public override string ToString() => nameof(Session);
    }

    private sealed record Listing(IReadOnlyList<GuacamoleConnectionDto> Connections, int Groups, ApiException? Rejected);
}
