using Entities.Models;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     Sources of the "latest of the channel", the same for a client's page and the Lab: known versions (client registry and
///     Lab environments) and configured version ("Latest application version"). The computation itself is that of
///     <see cref="Entities.Services.AppChannels" />.
/// </summary>
internal static class AppVersions
{
    /// <summary>Known application versions: those of the registry and those of the Lab environments (excluding deletions in progress).</summary>
    public static async Task<IReadOnlyList<string?>> KnownAsync(WilcoDbContext db, CancellationToken ct)
    {
        var clients = await db.Clients.AsNoTracking().Where(c => c.AppVersion != null).Select(c => c.AppVersion).Distinct().ToListAsync(ct);
        var labo = await db.LaboEnvironments.AsNoTracking().Where(e => e.AppVersion != null && e.State != LaboState.Deleting)
            .Select(e => e.AppVersion).Distinct().ToListAsync(ct);
        return [.. clients.Concat(labo).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Version set in Settings › Clients ("Latest application version"); null if empty.</summary>
    public static string? Proposed(ISettingsService settings) =>
        settings.GetText(ClientChecksSettings.LatestVersion) is { } text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
}
