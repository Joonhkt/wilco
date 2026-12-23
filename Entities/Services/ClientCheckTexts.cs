using System.Collections.Concurrent;
using Entities.Localization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Language of a client's checks (pure core, tested): they are read in the background or by the first person who opens the page, then kept
///     in memory for everyone. Each message is therefore written in French, with its version in every other language kept alongside, then
///     returned on read in the viewer's language (same idea as <see cref="HealthTexts" />).
/// </summary>
public sealed class ClientCheckTexts
{
    private readonly ConcurrentDictionary<(string Language, string French), string> _Texts = new();

    /// <summary>The message written in French (the one kept in the checks), with its versions in the other languages remembered.</summary>
    public string Say(LocalText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var french = LanguageScope.Render(Languages.French, text.ToString);
        foreach (var language in Languages.All.Where(l => l != Languages.French))
            _Texts[(language, french)] = LanguageScope.Render(language, text.ToString);
        return french;
    }

    /// <summary>The message in the given language; a message that was not written here (external source) is left as is.</summary>
    public string? Of(string? french, string language) =>
        french is null || language == Languages.French ? french : _Texts.GetValueOrDefault((language, french), french);

    /// <summary>The checks with each message in the given language.</summary>
    public ClientChecksDto InLanguage(ClientChecksDto checks, string language)
    {
        ArgumentNullException.ThrowIfNull(checks);
        // Network labels ("remote network") written in the language of the reading: returned in the viewer's language.
        checks = checks with { Network = NetworkIn(checks.Network, language) };
        if (language == Languages.French)
            return checks;
        return checks with
        {
            Vpn = checks.Vpn with { Message = Of(checks.Vpn.Message, language) },
            Services = checks.Services with { Message = Of(checks.Services.Message, language) },
            Certificate = checks.Certificate with
            {
                Message = Of(checks.Certificate.Message, language), DnsMessage = Of(checks.Certificate.DnsMessage, language)
            },
            Firewall = checks.Firewall with { Message = Of(checks.Firewall.Message, language) },
            Configuration = checks.Configuration with { Message = Of(checks.Configuration.Message, language) },
            Backups = checks.Backups with { Message = Of(checks.Backups.Message, language) },
            RestoreTest = checks.RestoreTest with { Message = Of(checks.RestoreTest.Message, language) },
            Network = checks.Network with { Message = Of(checks.Network.Message, language) }
        };
    }

    /// <summary>Client network with "remote network" (written in any language) in the given language.</summary>
    private static ClientNetworkDto NetworkIn(ClientNetworkDto network, string language)
    {
        var known = Languages.All.Select(l => LanguageScope.Render(l, () => Resources.Messages.ClientChecks_Network_RemoteNetwork)).ToHashSet(StringComparer.Ordinal);
        var wanted = LanguageScope.Render(language, () => Resources.Messages.ClientChecks_Network_RemoteNetwork);
        IReadOnlyList<ClientNetworkEntryDto> Fix(IReadOnlyList<ClientNetworkEntryDto> entries) =>
            [.. entries.Select(e => e.Label is { } label && known.Contains(label) ? e with { Label = wanted } : e)];
        return network with { PublicIps = Fix(network.PublicIps), Nat = Fix(network.Nat), Whitelist = Fix(network.Whitelist), VpnPeers = Fix(network.VpnPeers) };
    }
}
