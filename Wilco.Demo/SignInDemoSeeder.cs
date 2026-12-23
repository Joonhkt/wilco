using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Services.Connexion;

using Wilco.Api.Services;

namespace Wilco.Demo;

/// <summary>
///     Demo "with sign-in page" (docker-compose.yml, demo-connexion profile): as long as Settings › Security has neither provider nor directory,
///     configures the fake OpenID provider and the fake directory there, then links their groups DevOps (Infra admin), Opérateurs Proxmox (Infra
///     read-only) and Prestataires (Blocked); Support remains to be linked (its person is waiting for their rights). Inactive if the section is empty.
/// </summary>
internal sealed class SignInDemoSeeder(
    IOptions<SignInDemoOptions> options,
    ISignInMethodStore methods,
    ILinkedGroupsService linkedGroups,
    ILogger<SignInDemoSeeder> logger) : IHostedService
{
    /// <summary>Groups linked by the demo, on both sides: name, given role.</summary>
    internal static readonly IReadOnlyList<(string Name, string Profile)> Links =
        [("DevOps", Profiles.AdminInfra), ("Opérateurs Proxmox", Profiles.LectureInfra), ("Prestataires", Profiles.Bloque)];

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var demo = options.Value;
        if (string.IsNullOrWhiteSpace(demo.OpenIdIssuer) && string.IsNullOrWhiteSpace(demo.DirectoryServer))
            return;
        var current = await methods.GetAsync(cancellationToken);
        if (current.Providers.Any(p => !p.FromConfiguration) || current.Directory.Configured)
            return;

        var keys = new List<(string Key, string Name, string Source, string Profile)>();
        if (!string.IsNullOrWhiteSpace(demo.OpenIdIssuer))
        {
            var provider = await methods.AddProviderAsync(new SignInProviderRequest
            {
                Kind = SignInProviderKind.Other, ButtonName = demo.OpenIdButton, Issuer = demo.OpenIdIssuer, ClientId = demo.OpenIdClientId,
                Secret = demo.OpenIdSecret, Scopes = "openid profile email", GroupsClaim = "groups"
            }, AppUser.System, cancellationToken);
            keys.AddRange(Links.Select(l => (SignInRules.GroupKey(SignInProviderKind.Other, provider.Id, l.Name), l.Name, provider.Id, l.Profile)));
            logger.LogWarning("Démo : fournisseur OpenID « {Button} » réglé ({Issuer})", demo.OpenIdButton, demo.OpenIdIssuer);
        }

        if (!string.IsNullOrWhiteSpace(demo.DirectoryServer))
        {
            await methods.SetDirectoryAsync(new DirectorySettingsRequest
            {
                Server = demo.DirectoryServer, BindUser = demo.DirectoryBindUser, Password = demo.DirectoryPassword, BaseDn = demo.DirectoryBaseDn,
                LoginWith = DirectoryLoginField.Username
            }, AppUser.System, cancellationToken);
            keys.AddRange(Links.Select(l => (DirectoryGroupKey(l.Name, demo.DirectoryBaseDn), l.Name, SignInRules.DirectorySource, l.Profile)));
            logger.LogWarning("Démo : annuaire réglé ({Server}, base {BaseDn})", demo.DirectoryServer, demo.DirectoryBaseDn);
        }

        // A group already linked by the default demo (Opérateurs Proxmox of the directory) keeps its right.
        var linked = (await linkedGroups.ListAsync(cancellationToken)).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, name, source, profile) in keys.Where(k => !linked.Contains(k.Key)))
        {
            await linkedGroups.LinkAsync(new LinkGroupRequest { Key = key, Name = name, Source = source, Profile = profile, ScopeType = ScopeType.All },
                AppUser.System, cancellationToken);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Key of a group of the fake directory ("cn=&lt;nom&gt;,ou=groupes,&lt;base&gt;"), as the sign-in reads it.</summary>
    internal static string DirectoryGroupKey(string name, string baseDn) =>
        SignInRules.GroupKey(null, SignInRules.DirectorySource, $"cn={name},ou=groupes,{baseDn.Trim()}");
}
