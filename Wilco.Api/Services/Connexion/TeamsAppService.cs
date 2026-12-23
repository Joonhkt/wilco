using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;
using Wilco.Api.Services.PublicAddress;
using static Entities.Localization.AppIdentity;

namespace Wilco.Api.Services.Connexion;

/// <summary>Teams app for personal notifications: package ready to upload in the Teams admin center.</summary>
public interface ITeamsAppService
{
    /// <summary>The package; clear error if Entra ID is not connected or if the public address is missing.</summary>
    Task<TeamsAppPackageDto> BuildAsync(CancellationToken ct);
}

internal sealed class TeamsAppService(ISignInSecrets secrets, IPublicAddress address) : ITeamsAppService
{
    public async Task<TeamsAppPackageDto> BuildAsync(CancellationToken ct)
    {
        var provider = (await secrets.ProvidersAsync(ct)).FirstOrDefault(p => p.Kind == Entities.Models.SignInProviderKind.Entra)
            ?? throw ApiException.Validation(Messages.Error_TeamsApp_NoEntra);
        if (address.Url is not { Length: > 0 } url || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw ApiException.Validation(Messages.Error_TeamsApp_NoPublicAddress);
        var input = new TeamsAppManifestInput(provider.ClientId, Name, url, Messages.TeamsApp_Description);
        return new TeamsAppPackageDto(TeamsAppManifestRules.FileName(Name), TeamsAppManifestRules.Package(input));
    }
}
