using System.Text;
using System.Text.Json;
using Entities.Resources;
using Entities.Validation;
using Wilco.Api.Data;
using static Entities.Localization.Text;

namespace Wilco.Api.Integrations;

/// <summary>Ticket created in Odoo: number and link in the Odoo UI.</summary>
public sealed record OdooTicket(long Id, string Url);

/// <summary>Ticket to create: subject, HTML description, requester's e-mail (if known).</summary>
public sealed record OdooTicketRequest(string Subject, string DescriptionHtml, string? RequesterEmail);

/// <summary>Connection verified: server version and uid of the technical account.</summary>
public sealed record OdooCheck(string Version, int Uid);

/// <summary>Odoo helpdesk tickets over JSON-RPC.</summary>
public interface IOdooTicketService
{
    /// <summary>Creates a ticket; <see cref="IntegrationException" /> on failure.</summary>
    Task<OdooTicket> CreateTicketAsync(IntegrationSettings odoo, OdooTicketRequest request, CancellationToken ct);

    /// <summary>Checks the connection (version, login and key, model and fields used) without creating anything.</summary>
    Task<OdooCheck> CheckAsync(IntegrationSettings odoo, CancellationToken ct);
}

/// <summary>
///     JSON-RPC over POST {url}/jsonrpc (named HTTP client "odoo", replaceable by the tests): common.login then object.execute_kw.
///     Neither the API key nor the payloads carrying it appear in errors or logs.
/// </summary>
internal sealed class OdooTicketService(IHttpClientFactory http, ILogger<OdooTicketService> logger) : IOdooTicketService
{
    public const string HttpClientName = "odoo";

    public async Task<OdooCheck> CheckAsync(IntegrationSettings odoo, CancellationToken ct)
    {
        var version = OdooJsonRpc.ReadVersion(await CallAsync(odoo, OdooJsonRpc.Version(1), ct));
        var uid = await LoginAsync(odoo, ct);
        var model = Model(odoo);
        var fields = OdooJsonRpc.ReadFieldNames(await CallAsync(odoo, OdooJsonRpc.FieldsGet(3, Database(odoo), uid, odoo.Secret ?? "", model), ct));
        if (OdooJsonRpc.UsedFields(odoo.Options.TeamId, odoo.Options.RequesterEmailField).FirstOrDefault(f => !fields.Contains(f)) is { } missing)
            throw new IntegrationException(F(Messages.Error_Integration_OdooMissingField, missing, model));
        return new OdooCheck(version.ServerVersion, uid);
    }

    public async Task<OdooTicket> CreateTicketAsync(IntegrationSettings odoo, OdooTicketRequest request, CancellationToken ct)
    {
        var uid = await LoginAsync(odoo, ct);
        var model = Model(odoo);
        var values = OdooJsonRpc.TicketValues(request.Subject, request.DescriptionHtml, odoo.Options.TeamId, odoo.Options.RequesterEmailField,
            request.RequesterEmail);
        var id = OdooJsonRpc.ReadCreatedId(await CallAsync(odoo, OdooJsonRpc.Create(2, Database(odoo), uid, odoo.Secret ?? "", model, values), ct));
        logger.LogInformation("Ticket Odoo {Id} créé sur {Url} ({Model})", id, odoo.Url, model);
        return new OdooTicket(id, OdooJsonRpc.RecordUrl(odoo.Url, model, id));
    }

    private async Task<int> LoginAsync(IntegrationSettings odoo, CancellationToken ct) =>
        OdooJsonRpc.ReadUid(await CallAsync(odoo, OdooJsonRpc.Login(1, Database(odoo), odoo.Username, odoo.Secret ?? ""), ct))
        ?? throw new IntegrationException(F(Messages.Error_Integration_OdooLoginFailed, Database(odoo)));

    private async Task<JsonElement> CallAsync(IntegrationSettings odoo, string payload, CancellationToken ct)
    {
        var client = http.CreateClient(HttpClientName);
        var url = odoo.Url.TrimEnd('/') + "/jsonrpc";
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try
        {
            response = await client.PostAsync(url, content, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new IntegrationException(F(Messages.Error_Integration_OdooUnreachable, odoo.Url, ex.Message),
                ex.GetType().Name + " : " + ex.Message);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Odoo {Url} : HTTP {Status} : {Body}", odoo.Url, (int)response.StatusCode, IntegrationException.BodyForLog(body));
                throw new IntegrationException(F(Messages.Error_Integration_OdooHttp, (int)response.StatusCode),
                    IntegrationException.ResponseSummary((int)response.StatusCode, response.ReasonPhrase, body.Length));
            }

            (JsonElement? Result, OdooRpcError? Error) reply;
            try
            {
                reply = OdooJsonRpc.Parse(body);
            }
            catch (Exception ex) when (ex is JsonException or FormatException)
            {
                logger.LogWarning("Odoo {Url} : réponse illisible : {Body}", odoo.Url, IntegrationException.BodyForLog(body));
                throw new IntegrationException(Messages.Error_Integration_OdooInvalidResponse,
                    IntegrationException.ResponseSummary((int)response.StatusCode, response.ReasonPhrase, body.Length));
            }

            if (reply.Error is { } error)
                throw new IntegrationException(F(Messages.Error_Integration_OdooError, error.Readable),
                    $"{error.Name}: {error.DetailMessage}\n{Truncate(error.Debug)}");
            return reply.Result!.Value;
        }
    }

    private static string Database(IntegrationSettings odoo) => odoo.Options.Database ?? "";

    private static string Model(IntegrationSettings odoo) =>
        string.IsNullOrWhiteSpace(odoo.Options.Model) ? IntegrationValidator.DefaultOdooModel : odoo.Options.Model;

    private static string Truncate(string? value) => value is null ? "" : value.Length <= 4000 ? value : value[..4000] + "\n[…]";
}
