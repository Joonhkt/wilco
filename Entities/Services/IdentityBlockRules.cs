using Entities.Models;

namespace Entities.Services;

/// <summary>Rules of the "Proxmox identities" block of a datacenter sheet (pure core, tested): count, lines shown, preparation to copy.</summary>
public static class IdentityBlockRules
{
    /// <summary>Lines shown before "See the N others".</summary>
    public const int Visible = 5;

    /// <summary>Days before its end when a person's token is renewed (a sixth of its duration, at least one day: same rule as provisioning).</summary>
    public static int RenewalDays(int rotationDays) => Math.Max(1, rotationDays / 6);

    /// <summary>Figures of the block: people with an account, accepted accounts, accounts to create or renew.</summary>
    public static (int People, int Assumed, int Pending) Counts(IEnumerable<IdentityAccountDto> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        var live = accounts.Where(a => a.State != "removed").ToList();
        return (live.Count(a => !a.Assumed && a.State is "ready" or "renew"), live.Count(a => a.Assumed), live.Count(a => a.State is "create" or "renew"));
    }

    /// <summary>First pass: accounts already created out of the wanted total ("7 accounts created out of 14").</summary>
    public static (int Done, int Total) Progress(IEnumerable<IdentityAccountDto> accounts)
    {
        var people = accounts.Where(a => !a.Assumed && a.State != "removed").ToList();
        return (people.Count(a => a.State is "ready" or "renew"), people.Count);
    }

    /// <summary>Accounts still there after "Stop only": those the stop did not remove (a "removed" account is already deleted).</summary>
    public static IReadOnlyList<IdentityAccountDto> Kept(IEnumerable<IdentityAccountDto> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        return [.. accounts.Where(a => a.State != "removed")];
    }

    /// <summary>Latest token end among the kept accounts (after it, nothing valid is left); null if none has a token.</summary>
    public static DateTimeOffset? LastTokenEnd(IEnumerable<IdentityAccountDto> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        return accounts.Where(a => a.TokenEnd is not null).Max(a => a.TokenEnd);
    }

    /// <summary>Accounts shown: those asking for an action first (to create, to renew), then the ready ones; accepted accounts last.</summary>
    public static IReadOnlyList<IdentityAccountDto> Ordered(IEnumerable<IdentityAccountDto> accounts) =>
        [.. accounts.OrderBy(a => a.Assumed).ThenBy(a => a.State switch { "removed" => 3, "create" => 1, "renew" => 0, _ => 2 })
            .ThenBy(a => a.Person, StringComparer.OrdinalIgnoreCase)];

    /// <summary>Command that puts the token on the VM of a remote connector (secret read from standard input, never as an argument).</summary>
    public static string RemoteTokenCommand(string datacenterId) => $"wilco-connecteur jeton-provisionnement {datacenterId}";
}
