using System.Text.Json;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats.Modules;

namespace Wilco.Api.LinkedModules;

/// <summary>
///     Tells every module the passkeys of the core, as soon as it is linked, whatever it takes for a change today: a module only trusts by itself the list
///     of its first hour, and a later passkey waits there until somebody trusts it on its server. Compared with what each module says of its own list in
///     its health, so nothing is kept here.
/// </summary>
internal sealed class PasskeysToModules(ModuleLinks links, IStockPasskeys store, IVerificateurPasskey verifier, TimeProvider time, ILogger<PasskeysToModules> logger)
    : BackgroundService
{
    private static readonly TimeSpan _Every = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_Every, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await PassOnAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                logger.LogWarning(ex, "Passkeys not told to the modules yet");
            }
        }
    }

    internal async Task PassOnAsync(CancellationToken ct)
    {
        foreach (var known in (await links.Hub.AllAsync(ct)).Where(v => v is { ConnectedSince: not null, Module.IsLinked: true }))
        {
            var view = known.Proof is null ? await links.Hub.HealthAsync(known.Module.Id, ct) : known;
            if (view.Passkeys is not { Fixed: false } theirs)
                continue;
            var ours = (await store.ListerAsync(ct)).Where(p => p.Etat == EtatPasskey.Active && p.Simulee == verifier.Simule).ToList();
            if (await PassOnAsync(view.Module.Id, ours, [.. theirs.Trusted, .. theirs.Waiting], ct))
                await links.Hub.HealthAsync(view.Module.Id, ct);
        }
    }

    /// <summary>True: the module changed something.</summary>
    private async Task<bool> PassOnAsync(string module, List<PasskeyConnue> ours, List<ShownPasskey> theirs, CancellationToken ct)
    {
        var hasChanged = false;
        var told = ours.Take(ModuleHub.MostPasskeys).ToList();
        if (told.Any(passkey => theirs.All(known => known.Fingerprint != Digests.OfPasskey(passkey.Id, passkey.ClePublique, passkey.Oid, passkey.Admin))))
            hasChanged = await links.Hub.TellAsync(module, ModuleContract.AnnouncePasskeys, Argument("passkeys", told.Select(Announced)), ct);
        // Without any administrator, the list of the core is lost, not emptied: nothing is taken away for it.
        if (!ours.Any(passkey => passkey.Admin))
            return hasChanged;
        foreach (var gone in theirs.Where(known => ours.All(passkey => passkey.Id != known.Id)))
            hasChanged |= await links.Hub.TellAsync(module, ModuleContract.RemovePasskey, Argument("id", gone.Id), ct);
        return hasChanged;
    }

    private static Dictionary<string, JsonElement> Argument<T>(string name, T value) => new() { [name] = JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web) };

    private static object Announced(PasskeyConnue passkey) => new
    {
        passkey.Id, Person = passkey.Oid, PersonName = Named(passkey.Upn) ?? passkey.Oid, Name = Named(passkey.Nom) ?? "passkey", passkey.Admin,
        PublicKey = passkey.ClePublique, passkey.UserHandle
    };

    // A name that the contract refuses would make the module refuse the whole list.
    private static string? Named(string? name)
    {
        var plain = Registry.Plain(name ?? "", ModuleContract.LongestLabel);
        while (System.Text.Encoding.UTF8.GetByteCount(plain) > ModuleContract.LongestLabel)
            plain = string.Concat(plain.EnumerateRunes().SkipLast(1).Select(r => r.ToString()));
        return string.IsNullOrWhiteSpace(plain) ? null : plain;
    }
}
