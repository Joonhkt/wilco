namespace Entities.Constants;

/// <summary>
///     Technical name of the tool, in lowercase: User-Agent, fallback host of Message-IDs, routes, names suggested by default. The displayed
///     name is set in Settings (<see cref="Entities.Localization.AppIdentity" />, "wilco" by default).
/// </summary>
public static class Product
{
    public const string Id = "wilco";

    /// <summary>Demo edition (<c>Ui:Edition</c>, <c>-demo</c> image): fake Proxmox and fake services, read by the API and the web interface.</summary>
    public const string DemoEdition = "Démo";
}
