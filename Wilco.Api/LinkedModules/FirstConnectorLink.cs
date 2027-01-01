using System.Text.Json;
using System.Text.Json.Serialization;
using Entities.Models;
using Microsoft.Extensions.Options;
using Wilco.Api.Configuration;
using Wilco.Api.Tunnel;

namespace Wilco.Api.LinkedModules;

/// <summary>
///     First link of the Proxmox module, by the enrolment of the connectors: it speaks contract 2 and has no declaration. Without a datacenter, they are added
///     from the screen.
/// </summary>
internal sealed class FirstConnectorLink(
    ServiceEnrolement connectors,
    RegistreConnecteurs tunnels,
    ClesCoeur keys,
    OptionsTunnel tunnel,
    IOptions<WilcoOptions> options)
{
    internal const string Name = "proxmox";

    private static readonly JsonSerializerOptions _Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>The answer of the enrolment route of the connectors.</summary>
    private sealed record Answer(string Etat, string? Certificat = null, string? Ac = null, string? Tunnel = null, string? KidCoeur = null, string? CleCoeur = null);

    public bool IsLinked => connectors.Tous.Any(e => e.Etat == EtatEnrolement.Lie);

    public bool IsConnected => tunnels.Tous.Any(c => c.Connecte);

    /// <summary>Only where there is no connector yet: the Proxmox of an older installation are served already.</summary>
    public Task LinkAsync(string shown, FirstLinks.Asked asked, string by, Action<byte[]> write)
    {
        if (asked.Declaration is not null)
            throw new ModuleRefusedException(ModuleErrorCodes.BadDeclaration, "a connector has none");
        if (IsLinked)
            throw NotWaiting();
        var (enrolment, token) = connectors.Invite(shown, by);
        var id = enrolment.Id;
        try
        {
            var requested = connectors.Demander(token, asked.Request) ?? throw NotWaiting();
            id = (connectors.Lier(id, by) ?? throw NotWaiting()).Id;
            var given = connectors.Retirer(requested.Retrait);
            write(JsonSerializer.SerializeToUtf8Bytes(
                new Answer(given.Etat, given.Certificat, given.Ac, options.Value.FirstLinksTunnel ?? tunnel.Adresse, keys.Kid, Convert.ToBase64String(keys.ClePublique)), _Json));
        }
        catch
        {
            // Its certificate never left: nobody would ever call with it.
            connectors.Revoquer(id);
            throw;
        }

        return Task.CompletedTask;
    }

    internal static byte[] Refused() => JsonSerializer.SerializeToUtf8Bytes(new Answer(ReponseRetrait.Refuse), _Json);

    private static ModuleRefusedException NotWaiting() => new(ModuleErrorCodes.NotWaiting);
}
