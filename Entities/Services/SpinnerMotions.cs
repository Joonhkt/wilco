namespace Entities.Services;

/// <summary>
///     Motion of the loading indicator: "Rock" (the dial swings by 30° at most, less and less, then settles;
///     default), "Full turn" (the indicator spins on itself) or "Still". Set by the theme (<c>spinnerMotion</c> of theme.json),
///     replaceable by the "Loading: motion" setting (<see cref="Entities.Settings.InterfaceSettings.SpinnerMotion" />).
/// </summary>
public static class SpinnerMotions
{
    public const string Roll = "roll";
    public const string Spin = "spin";
    public const string Still = "still";

    /// <summary>"Follow the theme" value of the setting: the theme decides.</summary>
    public const string Skin = "skin";

    /// <summary>Known code (spaces and case ignored), null otherwise.</summary>
    public static string? Normalize(string? motion) => motion?.Trim().ToLowerInvariant() switch
    {
        Roll => Roll,
        Spin => Spin,
        Still => Still,
        _ => null
    };
}
