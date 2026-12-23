using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Fido2NetLib;
using Fido2NetLib.Objects;
using Microsoft.Extensions.Logging;

namespace Wilco.Connecteur.Zone.Passkeys;

/// <summary>Key created by the browser, verified.</summary>
public sealed record NouvelleCle(string Id, byte[] ClePublique, uint Compteur);

/// <summary>WebAuthn verification: options sent to the browser (with the connector's challenge), then responses from the browser.</summary>
public interface IVerificateurPasskey
{
    /// <summary>True for the simulated passkey (demo, tests): never in production.</summary>
    bool Simule { get; }

    /// <summary>Creation options (JSON) carrying this challenge; the person's passkeys are excluded from them.</summary>
    string OptionsCreation(byte[] userHandle, string upn, byte[] defi, IEnumerable<PasskeyConnue> exclure);

    /// <summary>Key created if the response matches the options (challenge, origin, presence verified), otherwise null.</summary>
    Task<NouvelleCle?> VerifierCreationAsync(string options, string reponse, CancellationToken ct);

    /// <summary>Assertion options (JSON) carrying this challenge, limited to these passkeys.</summary>
    string OptionsAssertion(byte[] defi, IEnumerable<PasskeyConnue> permises);

    /// <summary>New counter if the assertion is valid for this passkey (challenge, origin, signature, counter), otherwise null.</summary>
    Task<uint?> VerifierAssertionAsync(string options, string reponse, PasskeyConnue stockee, CancellationToken ct);
}

/// <summary>Common reading of a response: the identifier of the passkey that answered.</summary>
public static class ReponsePasskey
{
    public static string? Id(string? reponse)
    {
        try
        {
            return reponse is null ? null : JsonNode.Parse(reponse)?["id"]?.GetValue<string>();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    public static string B64(ReadOnlySpan<byte> octets) => Base64Url.EncodeToString(octets);
}

/// <summary>
///     Real verifier (<c>Fido2</c> library): rpId = domain of the wilco address (setting), exact origin, user presence and
///     verification required, counter checked. Refuses any simulated passkey.
/// </summary>
public sealed class VerificateurFido2(Func<string?> origine, ILogger logger) : IVerificateurPasskey
{
    public bool Simule => false;

    public string OptionsCreation(byte[] userHandle, string upn, byte[] defi, IEnumerable<PasskeyConnue> exclure)
    {
        var options = Fido2().RequestNewCredential(new RequestNewCredentialParams
        {
            User = new Fido2User { Id = userHandle, Name = upn, DisplayName = upn },
            ExcludeCredentials = [.. exclure.Select(Descripteur)],
            AuthenticatorSelection = new AuthenticatorSelection
            {
                ResidentKey = ResidentKeyRequirement.Discouraged, UserVerification = UserVerificationRequirement.Required
            },
            AttestationPreference = AttestationConveyancePreference.None
        });
        options.Challenge = defi;
        return options.ToJson();
    }

    public async Task<NouvelleCle?> VerifierCreationAsync(string options, string reponse, CancellationToken ct)
    {
        try
        {
            var brute = JsonSerializer.Deserialize<AuthenticatorAttestationRawResponse>(reponse);
            if (brute is null)
                return null;
            var cle = await Fido2().MakeNewCredentialAsync(new MakeNewCredentialParams
            {
                AttestationResponse = brute, OriginalOptions = CredentialCreateOptions.FromJson(options),
                IsCredentialIdUniqueToUserCallback = (_, _) => Task.FromResult(true)
            }, ct);
            return new NouvelleCle(ReponsePasskey.B64(cle.Id), cle.PublicKey, cle.SignCount);
        }
        catch (Exception e) when (e is Fido2VerificationException or JsonException or ArgumentException or InvalidOperationException or FormatException)
        {
            logger.LogWarning("Création de passkey refusée : {Raison}", e.GetType().Name);
            return null;
        }
    }

    public string OptionsAssertion(byte[] defi, IEnumerable<PasskeyConnue> permises)
    {
        var options = Fido2().GetAssertionOptions(new GetAssertionOptionsParams
        {
            AllowedCredentials = [.. permises.Select(Descripteur)], UserVerification = UserVerificationRequirement.Required
        });
        options.Challenge = defi;
        return options.ToJson();
    }

    public async Task<uint?> VerifierAssertionAsync(string options, string reponse, PasskeyConnue stockee, CancellationToken ct)
    {
        if (stockee.Simulee)
            return null;
        try
        {
            var brute = JsonSerializer.Deserialize<AuthenticatorAssertionRawResponse>(reponse);
            if (brute is null)
                return null;
            var resultat = await Fido2().MakeAssertionAsync(new MakeAssertionParams
            {
                AssertionResponse = brute, OriginalOptions = AssertionOptions.FromJson(options), StoredPublicKey = stockee.ClePublique,
                StoredSignatureCounter = stockee.Compteur,
                IsUserHandleOwnerOfCredentialIdCallback = (args, _) =>
                    Task.FromResult(args.UserHandle is null || args.UserHandle.AsSpan().SequenceEqual(stockee.UserHandle))
            }, ct);
            return resultat.SignCount;
        }
        catch (Exception e) when (e is Fido2VerificationException or JsonException or ArgumentException or InvalidOperationException or FormatException)
        {
            logger.LogWarning("Assertion de passkey refusée pour {Id} : {Raison}", stockee.Id, e.GetType().Name);
            return null;
        }
    }

    private Fido2 Fido2()
    {
        if (!Uri.TryCreate(origine(), UriKind.Absolute, out var adresse) || adresse.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Adresse de Wilco pour les passkeys absente ou pas en HTTPS.");
        return new Fido2(new Fido2Configuration
        {
            RPID = adresse.Host, RPName = "Wilco", Origins = new HashSet<string>(StringComparer.Ordinal) { adresse.GetLeftPart(UriPartial.Authority) }
        });
    }

    private static PublicKeyCredentialDescriptor Descripteur(PasskeyConnue passkey) => new(Base64Url.DecodeFromChars(passkey.Id));
}

/// <summary>
///     Simulated passkey of the demo and tests (no hardware key): the browser sends back the challenge as is. Proves nothing; it is only
///     registered on the demo (development authentication), never in production, and the real verifier refuses its passkeys.
/// </summary>
public sealed class VerificateurSimule : IVerificateurPasskey
{
    public bool Simule => true;

    public string OptionsCreation(byte[] userHandle, string upn, byte[] defi, IEnumerable<PasskeyConnue> exclure) =>
        new JsonObject { ["simule"] = true, ["challenge"] = ReponsePasskey.B64(defi) }.ToJsonString();

    public Task<NouvelleCle?> VerifierCreationAsync(string options, string reponse, CancellationToken ct) =>
        Task.FromResult(MemeDefi(options, reponse) ? new NouvelleCle(ReponsePasskey.B64(RandomNumberGenerator.GetBytes(16)), [], 0) : null);

    public string OptionsAssertion(byte[] defi, IEnumerable<PasskeyConnue> permises) =>
        new JsonObject
        {
            ["simule"] = true, ["challenge"] = ReponsePasskey.B64(defi),
            ["allow"] = new JsonArray([.. permises.Select(p => (JsonNode)JsonValue.Create(p.Id))])
        }.ToJsonString();

    public Task<uint?> VerifierAssertionAsync(string options, string reponse, PasskeyConnue stockee, CancellationToken ct) =>
        Task.FromResult<uint?>(stockee.Simulee && MemeDefi(options, reponse) && ReponsePasskey.Id(reponse) == stockee.Id ? stockee.Compteur + 1 : null);

    private static bool MemeDefi(string options, string reponse)
    {
        try
        {
            var attendu = JsonNode.Parse(options)?["challenge"]?.GetValue<string>();
            var recu = JsonNode.Parse(reponse);
            return attendu is not null && recu?["simule"]?.GetValue<bool>() == true && recu["challenge"]?.GetValue<string>() == attendu;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }
}
