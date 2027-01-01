using Entities.Models;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Support;

/// <summary>Click of the window right after its opening: what the diagnosis showed goes back with the action.</summary>
internal static class HealthFixShownExtensions
{
    public static async Task<OperationResult> ApplyShownAsync(this IHealthFix fix, HealthFixContext context) =>
        await fix.ApplyAsync(context with { Shown = (await fix.DiagnoseAsync(context, CancellationToken.None)).Shown }, CancellationToken.None);
}
