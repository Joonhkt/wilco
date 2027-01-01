using System.Buffers.Text;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats.Modules;

namespace Wilco.Api.LinkedModules;

/// <summary>One order to a module, signed on screen. The module checks the signature again, so the challenge is made by the rule of its contract.</summary>
internal sealed class ModulePasskeys(IStockPasskeys store, IVerificateurPasskey verifier, DefisPasskey challenges, TimeProvider time, ILogger<ModulePasskeys> logger)
{
    // The order leaves as soon as it is signed.
    private static readonly TimeSpan _Lasts = TimeSpan.FromMinutes(5);

    /// <summary>Order for <see cref="Module" />, without its nonce nor its signature.</summary>
    private sealed record Unsigned(string Module, Change Change, Proof.Signed Proof);

    public bool AreSimulated => verifier.Simule;

    /// <summary>Challenge for this person to run <paramref name="change" /> once. Null: no passkey of theirs can sign.</summary>
    public async Task<DefiEmis?> ChallengeAsync(string module, Change change, string person, CancellationToken ct)
    {
        var signers = (await store.ListerAsync(ct)).Where(p => IsOf(p, person)).ToList();
        var proof = new Proof.Signed(person, null, [change], 1, (time.GetUtcNow() + _Lasts).ToUnixTimeSeconds(), "", "");
        if (signers.Count == 0 || challenges.Emettre(new Unsigned(module, change, proof), person, "") is not { } sent)
            return null;
        try
        {
            var options = verifier.OptionsAssertion((proof with { Nonce = Base64Url.EncodeToString(sent.D) }).Challenge(module)!, signers);
            return challenges.Options(sent.Id, options) ? new DefiEmis(sent.Id, options) : null;
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning("Passkeys not available: {Why}", ex.Message);
            return null;
        }
    }

    /// <summary>The proof, if this person signed exactly <paramref name="change" /> for <paramref name="module" />; null: refused. The challenge is used up.</summary>
    public async Task<Proof.Signed?> SignAsync(string? challengeId, string? response, string module, Change change, string person, CancellationToken ct)
    {
        if (challenges.Prendre<Unsigned>(challengeId, person) is not { Sujet: Unsigned unsigned } challenge || unsigned.Module != module || unsigned.Change != change)
            return null;
        var id = ReponsePasskey.Id(response);
        if ((await store.ListerAsync(ct)).FirstOrDefault(p => p.Id == id && IsOf(p, person)) is not { } passkey
            || await verifier.VerifierAssertionAsync(challenge.Options, response!, passkey, ct) is not { } counter)
            return null;
        // Read again when it is written: a passkey removed meanwhile signs nothing.
        var now = time.GetUtcNow();
        if (await store.ChangerAsync(all => all.FirstOrDefault(p => p.Id == id && IsOf(p, person)) is { } current
                ? current with { Compteur = Math.Max(current.Compteur, counter), Utilisee = now }
                : null, ct) is null)
            return null;
        logger.LogInformation("Order to the module {Module} signed by {Person}: {Function} on {Place}", module, person, change.Function, change.Place);
        return unsigned.Proof with { Nonce = Base64Url.EncodeToString(challenge.D), Response = response! };
    }

    private bool IsOf(PasskeyConnue passkey, string person) => passkey.Oid == person && passkey.Etat == EtatPasskey.Active && passkey.Simulee == verifier.Simule;
}
