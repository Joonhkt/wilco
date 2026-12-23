using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Wilco.Connecteur.MiseAJour;

/// <summary>
///     Manifest of a connector image, signed outside the core (publication key, never in the core or the repository): the version and
///     the exact digest of the image (content addressed: pulling <c>image@empreinte</c> gives those bytes, or nothing).
/// </summary>
/// <param name="Produit">Always <see cref="ReglesMiseAJour.Produit" />.</param>
/// <param name="Version">Image version ("1.0.0").</param>
/// <param name="Image">Image repository ("registre:5000/wilco-connecteur"), without tag.</param>
/// <param name="Empreinte">"sha256:" and 64 hexadecimal digits: registry digest, or image identifier for an archive.</param>
/// <param name="Mode"><see cref="ReglesMiseAJour.ModeRegistre" /> or <see cref="ReglesMiseAJour.ModeArchive" /> (docker load).</param>
/// <param name="Emis">Time of signature.</param>
/// <param name="Archive">
///     Archive mode only (required): "sha256:" of the <c>docker save</c> archive itself, verified before any <c>docker load</c> (an unsigned
///     archive could carry other images or tags that overwrite others); absent in registry mode.
/// </param>
/// <param name="RetourDepuis">
///     Return to an older version: only allowed from this exact version (order signed by hand with the publication key),
///     null for an ordinary image (never a rollback).
/// </param>
public sealed record ManifesteImage(
    string Produit,
    string Version,
    string Image,
    string Empreinte,
    string Mode,
    DateTimeOffset Emis,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RetourDepuis = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Archive = null);

/// <summary>Request put by the core (or the operator): the wanted version, applied in the next window.</summary>
public sealed record DemandeMiseAJour(string Version, DateTimeOffset Le, string? Par, string? Ordre);

/// <summary>The running connector, written at each opening of the tunnel: the update tool's health check reads it.</summary>
public sealed record SigneVivant(string Version, DateTimeOffset Le);

/// <summary>Last run of the update tool (written by it, read by the connector for the core).</summary>
/// <param name="Issue"><c>ok</c>, <c>refus</c>, <c>retour-arriere</c>, <c>attente</c>.</param>
/// <param name="Code">Short reason (<see cref="CodesMiseAJour" />).</param>
/// <param name="Version">Target version.</param>
/// <param name="Depuis">Previous version.</param>
/// <param name="Le">Time of the run.</param>
public sealed record ResultatMiseAJour(string Issue, string? Code, string? Version, string? Depuis, DateTimeOffset Le);

/// <summary>Outcome of a decision of the update tool.</summary>
public enum IssueDecision
{
    /// <summary>No request: nothing to do.</summary>
    Rien,

    /// <summary>Everything is valid, but the window is closed: the request stays.</summary>
    Attendre,

    /// <summary>Final refusal: the request is removed, the result written.</summary>
    Refuser,

    /// <summary>Basculer vers <see cref="DecisionMiseAJour.Reference" />.</summary>
    Appliquer
}

/// <summary>
///     Decision: the outcome, its code, the image to pull ("repository@sha256:…") when it applies, and in archive mode the signed digest of
///     the archive.
/// </summary>
public sealed record DecisionMiseAJour(IssueDecision Issue, string Code, string? Reference = null, string? Mode = null, string? Archive = null);

/// <summary>Outcome of the health check after a switch.</summary>
public enum IssueSante
{
    Ok,
    Attendre,
    RetourArriere
}

/// <summary>Short codes of the refusals and waits (log, result, core panel).</summary>
public static class CodesMiseAJour
{
    public const string AucuneDemande = "aucune-demande";
    public const string CleAbsente = "cle-absente";
    public const string SignatureInvalide = "signature-invalide";
    public const string ManifesteInvalide = "manifeste-invalide";
    public const string VersionDifferente = "version-differente";
    public const string DejaAJour = "deja-a-jour";
    public const string RetourInterdit = "retour-interdit";
    public const string HorsFenetre = "hors-fenetre";
    public const string FenetreAbsente = "fenetre-absente";
    public const string Prete = "prete";
    public const string Sain = "sain";
    public const string SansNouvelles = "sans-nouvelles";
    public const string DossierIllisible = "dossier-illisible";
}

/// <summary>
///     Pure rules of a connector update: signature of the manifest against the key pinned at installation, version
///     never older (except signed return manifest), maintenance window of the connector, health check and rollback.
///     The core only asks; everything is judged here, on the VM.
/// </summary>
public static partial class ReglesMiseAJour
{
    public const string Produit = "wilco-connecteur";
    public const string ModeRegistre = "registre";
    public const string ModeArchive = "archive";

    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    [GeneratedRegex(@"^[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}(\.[0-9]{1,4})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"^sha256:[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex EmpreinteRegex();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9._\-/:]{0,199}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ImageRegex();

    /// <summary>True for a readable version ("1.0.0" or "1.0.0.2").</summary>
    public static bool VersionValide(string? version) => version is not null && VersionRegex().IsMatch(version);

    /// <summary>Compares two versions on 4 numbers ("1.0.0" = "1.0.0.0").</summary>
    public static int Comparer(string a, string b) => Normaliser(a).CompareTo(Normaliser(b));

    private static Version Normaliser(string version)
    {
        var parties = version.Split('.').Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToList();
        while (parties.Count < 4)
            parties.Add(0);
        return new Version(parties[0], parties[1], parties[2], parties[3]);
    }

    /// <summary>
    ///     ECDSA P-256 / SHA-256 signature (DER, in base64: output of <c>cosign sign-blob</c> or of <c>openssl dgst -sha256 -sign … | base64</c>)
    ///     of the exact bytes of the manifest, against the pinned PEM public key. False on any error.
    /// </summary>
    public static bool SignatureValide(ReadOnlySpan<byte> manifeste, string? signatureBase64, string? clePubliquePem)
    {
        if (string.IsNullOrWhiteSpace(signatureBase64) || string.IsNullOrWhiteSpace(clePubliquePem))
            return false;
        try
        {
            using var cle = ECDsa.Create();
            cle.ImportFromPem(clePubliquePem);
            if (cle.KeySize != 256)
                return false;
            var signature = Convert.FromBase64String(signatureBase64.Trim());
            return cle.VerifyData(manifeste, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Manifest read strictly (unknown field, malformed value: null).</summary>
    public static ManifesteImage? LireManifeste(ReadOnlySpan<byte> json)
    {
        try
        {
            var m = JsonSerializer.Deserialize<ManifesteImage>(json, _Json);
            return m is not null && m.Produit == Produit && VersionValide(m.Version) && ImageRegex().IsMatch(m.Image)
                   && EmpreinteRegex().IsMatch(m.Empreinte) && m.Mode is ModeRegistre or ModeArchive
                   && (m.RetourDepuis is null || VersionValide(m.RetourDepuis))
                   && (m.Mode == ModeArchive ? m.Archive is not null && EmpreinteRegex().IsMatch(m.Archive) : m.Archive is null)
                ? m
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Decides one run of the tool: signature first (an unsigned image is never looked at), then the requested version, the refusal
    ///     of an unsigned rollback, finally the window (the only reason to wait).
    /// </summary>
    /// <param name="demande">Current request, null without request.</param>
    /// <param name="manifeste">Exact bytes of the downloaded manifest, null if it could not be downloaded.</param>
    /// <param name="signature">Manifest signature (base64).</param>
    /// <param name="clePubliquePem">Key pinned at installation (null: no update possible).</param>
    /// <param name="versionCourante">Version of the running connector.</param>
    /// <param name="fenetre">Maintenance window of the connector (setting).</param>
    /// <param name="maintenant">Local time of the VM.</param>
    public static DecisionMiseAJour Decider(DemandeMiseAJour? demande, byte[]? manifeste, string? signature, string? clePubliquePem, string versionCourante,
        FenetreMaintenance? fenetre, DateTimeOffset maintenant)
    {
        if (demande is null)
            return new DecisionMiseAJour(IssueDecision.Rien, CodesMiseAJour.AucuneDemande);
        if (string.IsNullOrWhiteSpace(clePubliquePem))
            return new DecisionMiseAJour(IssueDecision.Refuser, CodesMiseAJour.CleAbsente);
        if (manifeste is null || !SignatureValide(manifeste, signature, clePubliquePem))
            return new DecisionMiseAJour(IssueDecision.Refuser, CodesMiseAJour.SignatureInvalide);
        if (LireManifeste(manifeste) is not { } m)
            return new DecisionMiseAJour(IssueDecision.Refuser, CodesMiseAJour.ManifesteInvalide);
        if (!VersionValide(demande.Version) || Comparer(m.Version, demande.Version) != 0)
            return new DecisionMiseAJour(IssueDecision.Refuser, CodesMiseAJour.VersionDifferente);
        var ecart = VersionValide(versionCourante) ? Comparer(m.Version, versionCourante) : 1;
        if (ecart == 0)
            return new DecisionMiseAJour(IssueDecision.Refuser, CodesMiseAJour.DejaAJour);
        if (ecart < 0 && (m.RetourDepuis is null || Comparer(m.RetourDepuis, versionCourante) != 0))
            return new DecisionMiseAJour(IssueDecision.Refuser, CodesMiseAJour.RetourInterdit);
        if (fenetre is null)
            return new DecisionMiseAJour(IssueDecision.Attendre, CodesMiseAJour.FenetreAbsente);
        if (!fenetre.EstOuverte(maintenant))
            return new DecisionMiseAJour(IssueDecision.Attendre, CodesMiseAJour.HorsFenetre);
        return new DecisionMiseAJour(IssueDecision.Appliquer, CodesMiseAJour.Prete, m.Image + "@" + m.Empreinte, m.Mode, m.Archive);
    }

    /// <summary>
    ///     Health check after the switch: healthy as soon as the new version has reported in (tunnel open) after the switch; rollback
    ///     if nothing came within the delay (connector setting).
    /// </summary>
    public static IssueSante Sante(SigneVivant? vivant, string versionAttendue, DateTimeOffset bascule, DateTimeOffset maintenant, TimeSpan delai)
    {
        if (vivant is not null && VersionValide(vivant.Version) && VersionValide(versionAttendue) && Comparer(vivant.Version, versionAttendue) == 0
            && vivant.Le >= bascule)
            return IssueSante.Ok;
        return maintenant - bascule >= delai ? IssueSante.RetourArriere : IssueSante.Attendre;
    }

    /// <summary>Delay of the health check: the setting, bounded from 2 to 60 minutes (10 without a readable setting).</summary>
    public static TimeSpan DelaiSante(int? minutes) => TimeSpan.FromMinutes(minutes is >= 2 and <= 60 ? minutes.Value : 10);
}

/// <summary>
///     Maintenance window of a connector (<c>MiseAJour:Fenetre</c> setting): ranges separated by ";", each "days HH:MM-HH:MM",
///     days "lun,mar,…" or "*"; a range that crosses midnight belongs to the day it starts ("sam 23:00-02:00").
/// </summary>
public sealed partial class FenetreMaintenance
{
    private static readonly string[] _Jours = ["dim", "lun", "mar", "mer", "jeu", "ven", "sam"];
    private readonly List<(HashSet<DayOfWeek> Jours, TimeSpan Debut, TimeSpan Fin)> _Plages;

    private FenetreMaintenance(List<(HashSet<DayOfWeek>, TimeSpan, TimeSpan)> plages) => _Plages = plages;

    [GeneratedRegex(@"^\s*(\*|[a-z]{3}(?:,[a-z]{3})*)\s+([0-9]{2}):([0-9]{2})-([0-9]{2}):([0-9]{2})\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PlageRegex();

    /// <summary>Window read, null if the text is empty or malformed (no update without a valid window).</summary>
    public static FenetreMaintenance? Lire(string? texte)
    {
        if (string.IsNullOrWhiteSpace(texte))
            return null;
        var plages = new List<(HashSet<DayOfWeek>, TimeSpan, TimeSpan)>();
        foreach (var morceau in texte.ToLowerInvariant().Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var m = PlageRegex().Match(morceau);
            if (!m.Success)
                return null;
            var jours = new HashSet<DayOfWeek>();
            foreach (var jour in m.Groups[1].Value == "*" ? _Jours : m.Groups[1].Value.Split(','))
            {
                var i = Array.IndexOf(_Jours, jour);
                if (i < 0)
                    return null;
                jours.Add((DayOfWeek)i);
            }

            if (Heure(m.Groups[2].Value, m.Groups[3].Value) is not { } debut || Heure(m.Groups[4].Value, m.Groups[5].Value) is not { } fin || debut == fin)
                return null;
            plages.Add((jours, debut, fin));
        }

        return plages.Count > 0 ? new FenetreMaintenance(plages) : null;
    }

    private static TimeSpan? Heure(string h, string m) =>
        int.Parse(h, CultureInfo.InvariantCulture) is var heures and <= 23 && int.Parse(m, CultureInfo.InvariantCulture) is var minutes and <= 59
            ? new TimeSpan(heures, minutes, 0)
            : null;

    /// <summary>True if <paramref name="maintenant" /> (local time of the VM) falls within a range.</summary>
    public bool EstOuverte(DateTimeOffset maintenant)
    {
        var heure = maintenant.TimeOfDay;
        foreach (var (jours, debut, fin) in _Plages)
        {
            if (debut < fin && jours.Contains(maintenant.DayOfWeek) && heure >= debut && heure < fin)
                return true;
            // Range that crosses midnight: the evening of the start day, or the morning of the next day.
            if (debut > fin && ((jours.Contains(maintenant.DayOfWeek) && heure >= debut)
                                || (jours.Contains(maintenant.AddDays(-1).DayOfWeek) && heure < fin)))
                return true;
        }

        return false;
    }
}
