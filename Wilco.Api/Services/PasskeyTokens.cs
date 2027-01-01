using System.Globalization;
using Wilco.Api.Data;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;

namespace Wilco.Api.Services;

/// <summary>
///     API tokens under "Production arming by passkey": at its creation, a token that writes has the person's passkey
///     sign its scope on each production (action families of its rights, until its expiry); the proof is kept with the token and
///     the connector checks it again at each write of the token (<see cref="ServicePasskeys.VerifierJetonAsync" />). Without a proof for this
///     datacenter, or outside what it covers, the write is refused.
/// </summary>
public interface IPasskeyTokenScopes
{
    /// <summary>
    ///     Null if the signed scope of token <paramref name="tokenId" /> on <paramref name="datacenterId" /> covers the order, otherwise the
    ///     refusal code.
    /// </summary>
    Task<string?> VerifyAsync(long tokenId, string datacenterId, Ordre ordre, ProxmoxWrite? write, CancellationToken ct);

    /// <summary>
    ///     Signed proof of the token on this datacenter, to carry to a remote connector (which checks it again and counts); null without a proof.
    /// </summary>
    Task<PreuvePasskey?> ProofAsync(long tokenId, string datacenterId, CancellationToken ct) => Task.FromResult<PreuvePasskey?>(null);

    /// <summary>Actions signed for the token that this order, still without a number, can be a call of.</summary>
    Task<IReadOnlyList<string>> GesturesAsync(long tokenId, Ordre ordre, ProxmoxWrite? write, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);
}

internal sealed class PasskeyTokenScopes(ServicePasskeys passkeys, IPasskeyJobScopeStore store, TimeProvider time) : IPasskeyTokenScopes
{
    /// <summary>Nature of the token scopes (<see cref="IPasskeyService.JobChallengeAsync" />).</summary>
    public const string Kind = "jeton";

    /// <summary>Key of the proof of a token on a datacenter in the kept scopes ("jeton:7:dc-prod").</summary>
    public static string Owner(long tokenId, string datacenterId) => Prefix(tokenId) + datacenterId;

    /// <summary>Start of the keys of a token's proofs (revocation).</summary>
    public static string Prefix(long tokenId) => Kind + ":" + tokenId.ToString(CultureInfo.InvariantCulture) + ":";

    public async Task<string?> VerifyAsync(long tokenId, string datacenterId, Ordre ordre, ProxmoxWrite? write, CancellationToken ct)
    {
        if (await store.GetAsync(Owner(tokenId, datacenterId), ct) is not { Preuve.Portee.Job: { } reference } garde
            || !reference.StartsWith(Kind + ":", StringComparison.Ordinal))
            return CodesVeto.NonArme;
        return await passkeys.VerifierJetonAsync(garde.Preuve, reference, ordre, write, ct);
    }

    public async Task<PreuvePasskey?> ProofAsync(long tokenId, string datacenterId, CancellationToken ct) =>
        await store.GetAsync(Owner(tokenId, datacenterId), ct) is { Preuve.Portee.Job: { } reference } garde
        && reference.StartsWith(Kind + ":", StringComparison.Ordinal)
            ? garde.Preuve.Contrat()
            : null;

    // The reference of the token is not a job, as in ServicePasskeys.VerifierJetonAsync.
    public async Task<IReadOnlyList<string>> GesturesAsync(long tokenId, Ordre ordre, ProxmoxWrite? write, CancellationToken ct) =>
        await store.GetAsync(Owner(tokenId, ordre.Datacenter ?? ""), ct) is { } garde
            ? [.. (garde.Preuve.Portee with { Job = null }).GestesDe(ordre, write, time.GetUtcNow())]
            : [];
}
