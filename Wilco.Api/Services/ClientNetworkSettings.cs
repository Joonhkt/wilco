using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>Client addressing plan read from the settings (Settings › Clients: zones, VLAN base, range prefix).</summary>
internal static class ClientNetworkSettings
{
    public static ClientNetworkPlan ClientNetwork(this ISettingsService settings) =>
        ClientNetworkPlan.From(settings.GetText(ClientsSettings.NetworkZones), settings.GetInteger(ClientsSettings.NetworkVlanBase),
            settings.GetText(ClientsSettings.NetworkPrefix));
}
