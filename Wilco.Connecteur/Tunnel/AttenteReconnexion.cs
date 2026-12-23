namespace Wilco.Connecteur.Tunnel;

/// <summary>
///     Wait before reopening the tunnel ("Cut"): 1 s, then doubled at each failure, capped at 60 s; reset to
///     zero as soon as a connection has held. Pure core.
/// </summary>
public static class AttenteReconnexion
{
    /// <summary>Minimum wait (first retry).</summary>
    public static readonly TimeSpan Minimum = TimeSpan.FromSeconds(1);

    /// <summary>Attente maximale.</summary>
    public static readonly TimeSpan Maximum = TimeSpan.FromSeconds(60);

    /// <summary>Wait after <paramref name="echecs" /> consecutive failures (0 = first retry), between the minimum and the maximum.</summary>
    public static TimeSpan Apres(int echecs, TimeSpan? minimum = null, TimeSpan? maximum = null)
    {
        var min = minimum ?? Minimum;
        var max = maximum ?? Maximum;
        if (max < min)
            max = min;
        var exposant = Math.Clamp(echecs, 0, 30);
        var secondes = min.TotalSeconds * Math.Pow(2, exposant);
        return secondes >= max.TotalSeconds ? max : TimeSpan.FromSeconds(secondes);
    }
}
