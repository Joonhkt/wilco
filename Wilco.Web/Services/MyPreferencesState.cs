using Entities.Interfaces;
using Entities.Models;

namespace Wilco.Services;

/// <summary>
///     Theme, language and display size of the person, read once per circuit (and not three reads per page):
///     ThemeSync, LanguageSync and DisplayScaleSync of the shell share the same read of <c>me/preferences</c>.
/// </summary>
public sealed class MyPreferencesState(IProxmoxApiClient api)
{
    private Task<MyPreferencesDto?>? _Read;

    /// <summary>The person's preferences; null if the API did not answer (each component then keeps the page's display).</summary>
    public Task<MyPreferencesDto?> GetAsync() => _Read ??= ReadAsync();

    private async Task<MyPreferencesDto?> ReadAsync() => (await api.GetMyPreferencesAsync()).Data;
}
