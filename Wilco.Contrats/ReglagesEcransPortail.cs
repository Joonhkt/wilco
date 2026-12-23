namespace Wilco.Contrats;

/// <summary>
///     Settings of the portal screens, held in the core Settings and pushed with the views (the portal has neither an environment file nor
///     a settings database of its own): alert threshold, age beyond which data is said to be old and support contact.
///     The portal checks the bounds again (<see cref="EstValide" />); if absent from a push or refused, it keeps the ones it has.
/// </summary>
public sealed record ReglagesEcransPortail(int SeuilAlertePourcent, int DonneesAnciennesSecondes, string? ContactSupport)
{
    /// <summary>Maximum length of the support contact.</summary>
    public const int TexteMax = 200;

    /// <summary>Bounds only: threshold from 1 to 100%, age from 1 s to 1 day, bounded contact.</summary>
    public bool EstValide() =>
        SeuilAlertePourcent is >= 1 and <= 100 && DonneesAnciennesSecondes is >= 1 and <= 86400
        && (ContactSupport is null || ContactSupport.Length <= TexteMax);
}
