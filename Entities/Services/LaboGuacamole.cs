using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;

namespace Entities.Services;

/// <summary>Write to be made in Guacamole to open a lab VM.</summary>
public enum LaboGuacamoleWrite
{
    /// <summary>No connection of ours: create one (the previous one is gone, or its identifier designates another connection).</summary>
    Create,

    /// <summary>Our connection exists, but the address of the VM (or the lab group) has changed: update it.</summary>
    Update,

    /// <summary>Our connection exists, in the lab group, to the current address of the VM: nothing to write.</summary>
    Keep
}

/// <summary>
///     RDP in the browser (pure core, shared by the interface and the API): can a lab VM be opened in Guacamole and if not
///     why, Guacamole account of the person, connection to write (name, parameters) and decision to create it, update it or
///     keep it. The application only writes RDP connections of the lab group, named by it, and only takes over a kept connection if
///     it is still its own.
/// </summary>
public static class LaboGuacamole
{
    /// <summary>Protocol of the lab connections.</summary>
    public const string Protocol = "rdp";

    /// <summary>RDP port of the lab VMs.</summary>
    public const int RdpPort = 3389;

    /// <summary>
    ///     What prevents opening the VM, null if nothing. Checked in this order: owner (only them, not even an admin: the connection carries
    ///     the password of the VM), "view as" (read only), Guacamole connector configured, lab option active with a group, VM
    ///     powered on, usable address (neither APIPA, nor loopback, nor link-local: same filter as the .rdp file).
    /// </summary>
    /// <param name="owner">The person is the owner of the environment.</param>
    /// <param name="viewAs">Request in "view as".</param>
    /// <param name="guacamoleConfigured">Guacamole connector configured and enabled.</param>
    /// <param name="settings">Lab settings (option and group).</param>
    /// <param name="vmStatus">Proxmox state of the VM ("running"…).</param>
    /// <param name="address">Address read by the QEMU agent, if known.</param>
    public static LaboRdpBlock? Block(bool owner, bool viewAs, bool guacamoleConfigured, LaboSettingsDto settings, string? vmStatus, string? address) =>
        Access(owner, viewAs, guacamoleConfigured, settings) ?? Vm(vmStatus, address);

    /// <summary>
    ///     First part of <see cref="Block" />, without reading the VM (the API refuses before any reading of Proxmox): owner, "view
    ///     as", connector configured, option active with a group.
    /// </summary>
    public static LaboRdpBlock? Access(bool owner, bool viewAs, bool guacamoleConfigured, LaboSettingsDto settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!owner)
            return LaboRdpBlock.NotOwner;
        if (viewAs)
            return LaboRdpBlock.ViewAs;
        if (!guacamoleConfigured)
            return LaboRdpBlock.NotConfigured;
        return settings.GuacamoleEnabled && !string.IsNullOrWhiteSpace(settings.GuacamoleGroup) ? null : LaboRdpBlock.Disabled;
    }

    /// <summary>Second part of <see cref="Block" />: VM powered on, with a usable address.</summary>
    public static LaboRdpBlock? Vm(string? vmStatus, string? address)
    {
        if (!string.Equals(vmStatus, GuestStatuses.Running, StringComparison.Ordinal))
            return LaboRdpBlock.VmOff;
        return LaboNetwork.Usable(address) ? null : LaboRdpBlock.NoAddress;
    }

    /// <summary>Readable reason for a refusal (tooltip of the grayed button, API message).</summary>
    /// <param name="block">What prevents opening the VM.</param>
    /// <param name="owner">Name of the owner (<see cref="LaboRdpBlock.NotOwner" /> refusal).</param>
    public static string Reason(LaboRdpBlock block, string? owner = null) => block switch
    {
        LaboRdpBlock.NotOwner => string.Format(CultureInfo.CurrentCulture, Messages.Labo_Rdp_NotOwner, string.IsNullOrWhiteSpace(owner) ? "?" : owner),
        LaboRdpBlock.ViewAs => Messages.Labo_Rdp_ViewAs,
        LaboRdpBlock.NotConfigured => Messages.Labo_Rdp_NotConfigured,
        LaboRdpBlock.Disabled => Messages.Labo_Rdp_Disabled,
        LaboRdpBlock.VmOff => Messages.Labo_Rdp_VmOff,
        _ => Messages.Labo_Rdp_NoAddress
    };

    /// <summary>
    ///     Guacamole account of a person according to the configured rule (<see cref="LaboSettings.GuacamoleAccount" />): their email address, or their
    ///     identifier (local account), failing that the part of their address before "@". Null if their identity does not give one.
    /// </summary>
    /// <param name="rule"><see cref="LaboSettings.GuacamoleAccountEmail" /> or <see cref="LaboSettings.GuacamoleAccountLogin" />.</param>
    /// <param name="email">Address of the person (local account, or identity).</param>
    /// <param name="login">Identifier of a local account, null for an Entra ID identity.</param>
    public static string? Account(string? rule, string? email, string? login)
    {
        var address = TextRules.NullIfBlank(email);
        if (!string.Equals(rule, LaboSettings.GuacamoleAccountLogin, StringComparison.Ordinal))
            return address;
        return TextRules.NullIfBlank(login) ?? (address is null ? null : LocalPart(address));
    }

    /// <summary>
    ///     Name of the connection of a VM: its name, that of the environment and the start of its identifier ("ab-testsso-1 (test-sso,
    ///     3f2a9c)"), unique in the group even if a VM name comes back after a deletion, and mark of a lab connection.
    /// </summary>
    public static string ConnectionName(string vmName, string environmentName, string environmentId)
    {
        ArgumentNullException.ThrowIfNull(environmentId);
        return $"{vmName} ({environmentName}, {environmentId[..Math.Min(6, environmentId.Length)]})";
    }

    /// <summary>
    ///     RDP connection of a VM: its address, port 3389, the local account of the VM (".\Administrateur") and its password, NLA, the
    ///     self-signed certificate of the VM accepted.
    /// </summary>
    /// <param name="identifier">Connection to update, null to create one.</param>
    /// <param name="name">Name (<see cref="ConnectionName" />).</param>
    /// <param name="group">Lab connection group.</param>
    /// <param name="address">Address of the VM.</param>
    /// <param name="adminUser">Administrator account set by cloudbase-init.</param>
    /// <param name="password">Password of the VM (decrypted, never sent back).</param>
    public static GuacamoleRdpConnection Connection(string? identifier, string name, string group, string address, string adminUser, string password)
    {
        ArgumentNullException.ThrowIfNull(address);
        return new GuacamoleRdpConnection
        {
            Identifier = identifier, Name = name, ParentIdentifier = group, Hostname = address.Trim(), Port = RdpPort,
            Username = LaboNetwork.LocalAccount(adminUser), Password = password, Security = "nla", IgnoreCert = true
        };
    }

    /// <summary>
    ///     A connection read in Guacamole is ours: RDP connection that carries the name the application gave it. A connection
    ///     deleted by hand, or a kept identifier that now designates another connection (Guacamole database rebuilt), is not:
    ///     it is never modified nor deleted.
    /// </summary>
    public static bool IsOurs(GuacamoleConnectionDto? connection, string name) =>
        connection is not null && string.Equals(connection.Name, name, StringComparison.Ordinal)
                               && string.Equals(connection.Protocol, Protocol, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     Write to be made: create if the kept connection is no longer ours (or if there is none), update it if the address of the VM
    ///     or the lab group has changed, otherwise keep it as is.
    /// </summary>
    /// <param name="existing">Connection read under the kept identifier, null if no identifier or connection not found.</param>
    /// <param name="name">Expected name.</param>
    /// <param name="group">Lab group.</param>
    /// <param name="storedHost">Address written last time.</param>
    /// <param name="address">Current address of the VM.</param>
    public static LaboGuacamoleWrite Plan(GuacamoleConnectionDto? existing, string name, string group, string? storedHost, string address)
    {
        if (!IsOurs(existing, name))
            return LaboGuacamoleWrite.Create;
        return string.Equals(existing!.ParentIdentifier, group, StringComparison.Ordinal)
               && string.Equals(storedHost?.Trim(), address.Trim(), StringComparison.OrdinalIgnoreCase)
            ? LaboGuacamoleWrite.Keep
            : LaboGuacamoleWrite.Update;
    }

    private static string LocalPart(string address)
    {
        var at = address.IndexOf('@', StringComparison.Ordinal);
        return at > 0 ? address[..at] : address;
    }
}
