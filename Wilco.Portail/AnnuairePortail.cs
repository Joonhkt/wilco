using Microsoft.Extensions.Options;
using Wilco.Contrats;

namespace Wilco.Portail;

/// <summary>How a person logs in to the portal, at this moment.</summary>
public enum ModeConnexion
{
    /// <summary>Neither a directory pushed by the core nor a demo allowed: login is closed.</summary>
    Indisponible,
    Demo,

    /// <summary>Client directory (Entra External ID), pushed by the core.</summary>
    Annuaire,
}

/// <summary>
///     Client directory received from the core (one way), kept in memory only: the application secret never touches the portal's disk.
///     On restart, login stays closed until the first push (a few seconds).
/// </summary>
public sealed class AnnuairePortail
{
    private ConfigAnnuaire? _Config;

    /// <summary>Raised when the configuration changes (the OpenID handler then reloads its options).</summary>
    public event Action? Change;

    public ConfigAnnuaire? Config => Volatile.Read(ref _Config);

    public void Remplacer(ConfigAnnuaire? config)
    {
        var avant = Interlocked.Exchange(ref _Config, config);
        if (!Equals(avant?.Autorite, config?.Autorite) || !Equals(avant?.ClientId, config?.ClientId) || !Equals(avant?.Secret, config?.Secret))
            Change?.Invoke();
    }

    /// <summary>
    ///     Mode in force (pure core): the directory as soon as the core has pushed it, otherwise the demo if it is allowed (and "externalid"
    ///     not imposed), otherwise closed.
    /// </summary>
    public static ModeConnexion Mode(ConfigAnnuaire? config, ReglagesPortail reglages) =>
        config is not null ? ModeConnexion.Annuaire
        : reglages.ModeIdentite == ReglagesPortail.ModeDemo && reglages.DemoAutorisee ? ModeConnexion.Demo
        : ModeConnexion.Indisponible;
}

/// <summary>
///     Options of the OpenID handler reloaded on every change of the pushed directory: authority, application and secret. Without a
///     directory: an empty configuration that calls nobody (login through the directory is then never offered).
/// </summary>
internal sealed class OptionsAnnuaire(AnnuairePortail annuaire) : IConfigureNamedOptions<Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions>
{
    public void Configure(Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions options) => Configure(Options.DefaultName, options);

    public void Configure(string? name, Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions options)
    {
        if (name != EcransPortail.SchemaAnnuaire)
            return;
        if (annuaire.Config is { } config)
        {
            options.Authority = config.Autorite;
            options.ClientId = config.ClientId;
            options.ClientSecret = config.Secret;
            return;
        }

        options.ClientId = "annuaire-absent";
        options.Configuration = new Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectConfiguration();
    }
}
