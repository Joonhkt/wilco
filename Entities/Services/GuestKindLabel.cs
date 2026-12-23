using Entities.Models;

namespace Entities.Services;

/// <summary>Short label of the guest type: "LXC" for a container, "VM" otherwise (API, interface, MCP).</summary>
public static class GuestKindLabel
{
    public static string Of(GuestType type) => Of(type == GuestType.Lxc);

    public static string Of(bool isContainer) => isContainer ? "LXC" : "VM";
}
