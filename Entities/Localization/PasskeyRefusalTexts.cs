using Entities.Resources;

namespace Entities.Localization;

/// <summary>
///     Refusal codes of the connector (<c>CodesVeto</c>, <c>CodesPasskey</c>) said in words: the audit log keeps the code, the person reads the reason.
///     An unknown code (newer connector) is kept as is.
/// </summary>
public static class PasskeyRefusalTexts
{
    public static string Of(string code) => Key(code) is { } key ? Messages.ResourceManager.GetString(key, Messages.Culture) ?? code : code;

    /// <summary>Messages key of a code, null if it is not one of them.</summary>
    internal static string? Key(string? code) => code switch
    {
        "non-arme" => nameof(Messages.PasskeyRefusal_NotCovered),
        "commande-non-signee" => nameof(Messages.PasskeyRefusal_CommandUnsigned),
        "portee-invalide" => nameof(Messages.PasskeyRefusal_Mismatch),
        "portee-refusee" => nameof(Messages.PasskeyRefusal_NoLongerMatches),
        "portee-depassee" => nameof(Messages.PasskeyRefusal_Exceeded),
        "portee-revoquee" => nameof(Messages.PasskeyRefusal_Revoked),
        "signature-refusee" => nameof(Messages.PasskeyRefusal_BadSignature),
        "personne-inactive" => nameof(Messages.PasskeyRefusal_PersonGone),
        "aucune-passkey" => nameof(Messages.PasskeyRefusal_NoPasskey),
        _ => null
    };
}
