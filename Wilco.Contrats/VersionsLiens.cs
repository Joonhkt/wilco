namespace Wilco.Contrats;

/// <summary>
///     One whole number for each link between the core and a part that may be of the other version (C# or Rust), the same on both sides. A number
///     goes up only when an older other side would refuse or would lose a protection, and never on one side alone; an optional field, a new
///     refusal code or a new action change nothing.
/// </summary>
public static class VersionsLiens
{
    /// <summary>Core and portal, carried by their messages.</summary>
    public const int PortailCoeur = RegleSync.Version;

    /// <summary>Core and connector once linked, signed in each order.</summary>
    public const int ConnecteurCoeur = VersionsContrat.Courante;

    /// <summary>
    ///     Linking a connector. 1: six digits; 2: a code too long to be guessed; 3: the number of the connector carries the mark of its key. Carried
    ///     by nothing: the codes differ, or the link is refused.
    /// </summary>
    public const int Enrolement = 3;
}
