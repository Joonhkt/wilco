namespace Entities.Models;

/// <summary>Connector outside the stack, enrolled or in progress ("Add a production"). Never the token, the request or a key.</summary>
public sealed record ConnecteurDto
{
    public string Id { get; init; } = "";
    public string Nom { get; init; } = "";
    public IReadOnlyList<string> Datacenters { get; init; } = [];

    /// <summary><c>AttenteDemande</c>, <c>AttenteLiaison</c>, <c>Lie</c>, <c>Annule</c> or <c>Revoque</c>.</summary>
    public string Etat { get; init; } = "";

    /// <summary>Pairing code (XXXX-XXXX-XXXX), only when pairing is expected.</summary>
    public string? Code { get; init; }

    public DateTimeOffset Expire { get; init; }
    public DateTimeOffset? FinCertificat { get; init; }
    public bool Connecte { get; init; }
    public DateTimeOffset? DernierContact { get; init; }
}

/// <summary>Connectors and pairing mode (passkey required by the setting, otherwise arming by the admin).</summary>
public sealed record ConnecteursDto
{
    public IReadOnlyList<ConnecteurDto> Items { get; init; } = [];
    public bool PasskeyRequise { get; init; }

    /// <summary>Identifier of the current core key (derived from its public key, never the key).</summary>
    public string CleKid { get; init; } = "";

    /// <summary>Birth of the current key (its rotation); null for the original key.</summary>
    public DateTimeOffset? CleDepuis { get; init; }

    /// <summary>Configured overlap (h): the old key stays accepted for this long after a rotation.</summary>
    public int RecouvrementHeures { get; init; }
}

/// <summary>Core key renewed: new key, old one accepted until the end of the overlap, connectors notified right away.</summary>
public sealed record CleCoeurDto
{
    public string Kid { get; init; } = "";
    public string Precedente { get; init; } = "";
    public DateTimeOffset FinPrecedente { get; init; }
    public int Prevenus { get; init; }
}

/// <summary>"Add a production" request: name and datacenters served by this connector.</summary>
public sealed record AjouterProdRequest
{
    public string? Nom { get; init; }
    public IReadOnlyList<string>? Datacenters { get; init; }
}

/// <summary>Command to copy on the VM (token included, returned ONCE) and expiry of the token.</summary>
public sealed record AjouterProdDto
{
    public string Id { get; init; } = "";
    public string Commande { get; init; } = "";

    /// <summary>Same enrolment in an LXC container (installation script on a node, or <c>pct exec</c>).</summary>
    public string CommandeLxc { get; init; } = "";

    public DateTimeOffset Expire { get; init; }

    public override string ToString() => $"{nameof(AjouterProdDto)} {{ Id = {Id}, Commande = ***, CommandeLxc = *** }}";
}

/// <summary>Request sent by the VM (<c>enroler</c> command): token and PEM CSR.</summary>
public sealed record EnrolementDemandeRequest
{
    public string? Jeton { get; init; }
    public string? Demande { get; init; }

    public override string ToString() => $"{nameof(EnrolementDemandeRequest)} {{ Jeton = *** }}";
}

/// <summary>Response to the VM: pickup ticket and internal CA (PEM).</summary>
public sealed record EnrolementDemandeDto
{
    public string Retrait { get; init; } = "";
    public string Ac { get; init; } = "";

    public override string ToString() => $"{nameof(EnrolementDemandeDto)} {{ Retrait = *** }}";
}

/// <summary>Pickup of the certificate by the VM.</summary>
public sealed record EnrolementRetraitRequest
{
    public string? Retrait { get; init; }

    public override string ToString() => $"{nameof(EnrolementRetraitRequest)} {{ Retrait = *** }}";
}

/// <summary>State of the pickup: <c>attente</c>, <c>pret</c> (certificate, CA, tunnel address, core public key) or <c>refuse</c>.</summary>
public sealed record EnrolementRetraitDto
{
    public string Etat { get; init; } = "";
    public string? Certificat { get; init; }
    public string? Ac { get; init; }
    public string? Tunnel { get; init; }
    public string? KidCoeur { get; init; }
    public string? CleCoeur { get; init; }
}
