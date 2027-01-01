using Entities.Constants;
using Wilco.Services.Auth;

namespace Wilco.Services;

/// <summary>
///     Relay of the two anonymous calls of the <c>enroler</c> command to the API: <c>POST /api/enrolement/demande</c> and
///     <c>/retrait</c>, and, where the modules are open, of the two of a module, <c>POST /api/modules/enrolment</c> and <c>/certificate</c>: the only API paths reachable from a
///     production site. JSON body limited to 16 KB, 1 MB for the declaration of a module; the API judges the token and the ticket.
/// </summary>
public static class EnrolementRelayEndpoint
{
    public const string HttpClientName = "enrolement-relay";
    private const int TailleMax = 16 * 1024;

    // Declaration of a module (1 MB, judged by the API) and what goes with it.
    private const int ModuleTailleMax = 1024 * 1024 + 64 * 1024;

    public static void MapEnrolementRelay(this WebApplication app)
    {
        Map(app, "/enrolement/demande", TailleMax);
        Map(app, "/enrolement/retrait", TailleMax);
        if (!app.Configuration.GetValue<bool>(Entities.Services.OpenModules.Key))
            return;
        Map(app, "/modules/enrolment", ModuleTailleMax);
        Map(app, "/modules/enrolment/certificate", TailleMax);
    }

    private static void Map(WebApplication app, string chemin, int tailleMax) =>
        app.MapPost("/api" + chemin, (HttpContext http, IHttpClientFactory clients, IConfiguration configuration,
                Microsoft.Extensions.Options.IOptions<UiAuthenticationOptions> options, TimeProvider time) =>
            RelayAsync(http, chemin, tailleMax, clients, configuration, options, time)).AllowAnonymous().DisableAntiforgery();

    private static async Task RelayAsync(HttpContext http, string chemin, int tailleMax, IHttpClientFactory clients, IConfiguration configuration,
        Microsoft.Extensions.Options.IOptions<UiAuthenticationOptions> options, TimeProvider time)
    {
        if (http.Request.ContentLength is { } annonce && annonce > tailleMax)
        {
            http.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        // Body sent in chunks (without Content-Length): read at most up to tailleMax + 1 byte, never entirely.
        var corps = await LireBorneAsync(http.Request.Body, tailleMax, http.RequestAborted);
        if (corps is null)
        {
            http.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        var cible = new Uri(ApiBase.Of(configuration) + chemin);
        using var requete = new HttpRequestMessage(HttpMethod.Post, cible)
        {
            Content = new StringContent(corps, System.Text.Encoding.UTF8, "application/json")
        };
        // Technical token of the interface (Wilco.Web role): the API has no anonymous endpoint.
        if (LocalAuth.DecodeSigningKey(options.Value.LocalSigningKey) is { } cle)
            requete.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",
                LocalApiTokens.ForWeb(cle, time));
        if (http.Connection.RemoteIpAddress is { } ip)
            requete.Headers.TryAddWithoutValidation("X-Forwarded-For", ip.ToString());
        using var reponse = await ApiRelay.OpenAsync(http, () => clients.CreateClient(HttpClientName).SendAsync(requete, http.RequestAborted));
        if (reponse is null)
            return;
        http.Response.StatusCode = (int)reponse.StatusCode;
        http.Response.ContentType = "application/json";
        await reponse.Content.CopyToAsync(http.Response.Body, http.RequestAborted);
    }

    /// <summary>
    ///     Reads a UTF-8 body of at most <paramref name="tailleMax" /> bytes; null as soon as the stream gives one more (the rest is not read).
    /// </summary>
    public static async Task<string?> LireBorneAsync(Stream corps, int tailleMax, CancellationToken cancellationToken)
    {
        var tampon = new byte[tailleMax + 1];
        var lus = 0;
        while (lus < tampon.Length)
        {
            var n = await corps.ReadAsync(tampon.AsMemory(lus), cancellationToken);
            if (n == 0)
                return System.Text.Encoding.UTF8.GetString(tampon, 0, lus);
            lus += n;
        }

        return null;
    }
}
