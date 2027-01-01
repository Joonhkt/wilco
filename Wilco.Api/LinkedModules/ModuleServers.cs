using System.Collections.Immutable;
using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Contrats.Modules;

namespace Wilco.Api.LinkedModules;

/// <summary>Who serves a record, and what a form may do about it.</summary>
internal abstract record Served
{
    /// <summary>No module: wilco reaches it itself, as before.</summary>
    public sealed record Here : Served;

    /// <summary>A module, which changes it from its form.</summary>
    public sealed record Added(ModuleView Module, string Place) : Served;

    /// <summary>
    ///     This module, which does not: why. SECURITY. A connection or a secret typed for it is refused, never used nor kept by the core.
    /// </summary>
    public sealed record There(ModuleView Module, string Place, ApiException Why) : Served;
}

/// <summary>What a removal did in the module.</summary>
/// <param name="IsDone">The module has just forgotten the server.</param>
/// <param name="Stays">The place and its secret stay there, in words.</param>
internal sealed record Removal(bool IsDone, AuditDetail? Stays)
{
    /// <summary>The line of the audit, with what stays in the module.</summary>
    public AuditDetail Told(AuditDetail line) => Stays is null ? line : line + " · " + Stays;
}

/// <summary>
///     A server added, changed or removed from its present form, when a module keeps it: the module tries it and keeps its secrets, wilco keeps its record
///     without them. The caller checked the right of its form; <see cref="ModuleOrders" /> judges the arming.
/// </summary>
internal sealed class ModuleServers(
    ModuleLinks links, ModulePlaces places, ModuleOrders orders, ModuleService modules, EndpointUrlRules urls, TimeProvider time,
    ILogger<ModuleServers> logger)
{
    // Products whose forms add a server through their module; also the kinds of their records.
    public const string Docker = "docker";
    public const string Pbs = "pbs";
    public const string HaProxy = "haproxy";

    /// <summary>Its form adds none.</summary>
    public const string Traefik = "traefik";

    // Functions about the key of one place.
    private const string _Key = "place.key";
    private const string _NewKey = "place.key-new";
    private const string _UseKey = "place.key-use";

    /// <summary>Refusal of a module for a place of its settings.</summary>
    private const string _Fixed = "fixed-place";

    /// <summary>The module declares the place that it has just added on the same tunnel, a little before or after its answer.</summary>
    private static readonly TimeSpan _DeclaredWithin = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan _Between = TimeSpan.FromMilliseconds(100);

    // Of the answers, in the shapes of the module.
    private sealed record NewPlace
    {
        public required string Place { get; init; }
    }

    private sealed record Shown(string? HostKey = null, string? Certificate = null, string Issuer = "", long? NotAfter = null, bool Trusted = false);

    private sealed record KeyRow(
        IReadOnlyList<PlaceLineDto>? Accounts = null, IReadOnlyList<PlaceLineDto>? Next = null, IReadOnlyList<PlaceLineDto>? Removable = null, bool? Works = null,
        string? Code = null, string? Text = null);

    // --- Who keeps it ---

    /// <summary>
    ///     The module that keeps a new server; null: none may, wilco keeps it. SECURITY. A secret never goes to one of several modules that nobody chose.
    /// </summary>
    public async Task<string?> KeeperAsync(string product, string? chosen, CancellationToken ct)
    {
        var all = await OfProductAsync(product, ct);
        var offered = Choices(all);
        if (!string.IsNullOrWhiteSpace(chosen))
            return offered.FirstOrDefault(m => m.Id == chosen.Trim())?.Id ?? throw ApiException.Validation(Messages.Module_Place_NotOffered);
        return offered.Count == 0 ? null : all.Count == 1 ? all[0].Module.Id : throw ApiException.Validation(Messages.Module_Place_Choose);
    }

    /// <summary>What a form shows of its server (null: a new one): who keeps it, or who may.</summary>
    public async Task<PlaceOfferDto> OfferAsync(AppUser user, string product, string? record, CancellationToken ct)
    {
        var all = await OfProductAsync(product, ct);
        if (record is null)
        {
            var offered = Choices(all);
            return new PlaceOfferDto { Modules = offered, MustChoose = offered.Count > 0 && all.Count > 1 };
        }

        Served served;
        try
        {
            served = await ServedAsync(user, product, record, ct);
        }
        catch (ApiException gone) when (gone.Code == ModuleErrorCodes.UnknownPlace)
        {
            // Only its removal is possible, and says what that module may still have.
            return new PlaceOfferDto { Served = new PlaceServedDto { Stays = Messages.Module_Place_StaysGone, Trouble = gone.Message } };
        }

        if (KeptBy(served) is not var (module, place))
            return new PlaceOfferDto();
        return new PlaceOfferDto
        {
            Served = new PlaceServedDto
            {
                Module = Named(module), IsNamed = all.Count > 1, IsAdded = served is Served.Added,
                Stays = StaysIn(served) is { } name ? string.Format(CultureInfo.CurrentCulture, Messages.Module_Place_Stays, name) : null,
                HasKey = Accepts(module, _Key) && (await ReadKeyAsync(user, place, false, ct)).Lines.Count > 0,
                Trouble = await TroubleAsync(served, ct)
            }
        };
    }

    /// <summary>True even if its module is no longer there.</summary>
    public Task<bool> IsGivenAsync(string product, string record, CancellationToken ct) => places.IsGivenAsync(product, record, ct);

    /// <summary>The module that serves a record. Its administrator may not have accepted the change of a place, or have written it in its settings.</summary>
    public async Task<Served> ServedAsync(AppUser user, string product, string record, CancellationToken ct)
    {
        if (await places.OfAsync(product, record, ct) is not { } place)
            return new Served.Here();
        var module = (await OfProductAsync(product, ct)).FirstOrDefault(m => m.Protections.ContainsKey(place))
                     ?? throw ModuleErrors.Of(new ModuleRefusedException(ModuleErrorCodes.UnknownPlace));
        // It has no place but those of its settings.
        if (module.Module.Declared.Functions.All(f => f.Name != ModuleContract.ChangePlace))
            return new Served.There(module, place, SetThere());
        if (!Accepts(module, ModuleContract.ChangePlace))
            return new Served.There(module, place, ModuleErrors.Of(new ModuleRefusedException(ModuleErrorCodes.NotAccepted)));
        try
        {
            // The module alone knows: a rehearsal, which needs no arming and changes nothing.
            await orders.PreviewAsync(user, ModuleOrders.Of(module.Module.Id, ModuleContract.ChangePlace, new { target = place }), ct);
            return new Served.Added(module, place);
        }
        catch (ApiException refused) when (refused.ModuleCode == _Fixed)
        {
            return new Served.There(module, place, SetThere());
        }
    }

    /// <summary>Why the module does not reach its server; null: it does.</summary>
    public async Task<string?> TroubleAsync(Served served, CancellationToken ct)
    {
        if (KeptBy(served) is not var (module, place))
            return null;
        var view = await ModuleErrors.OfAsync(() => links.Hub.HealthAsync(module.Module.Id, ct));
        return view.Health.GetValueOrDefault(place) switch
        {
            Health.Up => null,
            Health.Down { Why: var why } => why,
            Health.NeedsSecret { Missing: var missing } => string.Format(CultureInfo.CurrentCulture, Messages.Module_NeedsSecret, ObjectList.Values(missing)),
            _ => Messages.Error_Module_Unreachable
        };
    }

    /// <summary>This place is in the settings of its module.</summary>
    public static ApiException SetThere() => new(ModuleErrorCodes.FixedPlace, Messages.Module_Reason_FixedPlace, StatusCodes.Status409Conflict);

    // --- What the forms do ---

    /// <summary>
    ///     Adds a server to its module, then its record here, linked to its place. One never stays without the other: a record that was not saved takes its
    ///     place away, a link that was not saved takes both. It goes to the end even if the caller leaves.
    /// </summary>
    /// <param name="user">Who adds it.</param>
    /// <param name="product">What the module declares, and the kind of the record.</param>
    /// <param name="keeper">Of <see cref="KeeperAsync" />.</param>
    /// <param name="settings">Arguments of the product, <c>label</c> and the secrets included.</param>
    /// <param name="write">Saves the record, without its secrets, and gives its identifier.</param>
    /// <param name="erase">Deletes this record.</param>
    public async Task<T> AddAsync<T>(AppUser user, string product, string keeper, IReadOnlyDictionary<string, object?> settings,
        Func<Task<(string Record, T Saved)>> write, Func<string, Task> erase)
    {
        var place = ModuleService.Done<NewPlace>(await orders.SendAsync(user, ModuleOrders.Of(keeper, ModuleContract.AddPlace, settings), CancellationToken.None)).Place;
        T saved;
        try
        {
            (var record, saved) = await write();
            try
            {
                await places.GiveAsync(product, record, keeper, place, CancellationToken.None);
            }
            catch
            {
                await erase(record);
                throw;
            }
        }
        catch (Exception error)
        {
            await UndoAsync(user, keeper, place, settings["label"], error);
            throw;
        }

        // Linked: what stops the wait takes nothing back.
        for (var end = time.GetUtcNow() + _DeclaredWithin; time.GetUtcNow() < end && !await IsDeclaredAsync(keeper, place);)
            await Task.Delay(_Between, time);
        return saved;
    }

    /// <summary>
    ///     Changes the settings of a server, which its module tries first: those of <see cref="AddAsync{T}" />. A secret without a value stays, unless something
    ///     else changes.
    /// </summary>
    public Task ChangeAsync(AppUser user, Served.Added server, IReadOnlyDictionary<string, object?> settings) => orders.SendAsync(user,
        ModuleOrders.Of(server.Module.Module.Id, ModuleContract.ChangePlace, settings.ToImmutableDictionary().SetItem("target", server.Place)), CancellationToken.None);

    /// <summary>
    ///     Before a record is deleted: its module forgets the server first, with its secrets and its key, and a refusal deletes nothing. A module that cannot, or
    ///     that is no longer there, keeps them: the caller writes it in the audit, and the form said it before (<see cref="PlaceServedDto.Stays" />).
    /// </summary>
    public async Task<Removal> RemoveAsync(AppUser user, string product, string record, CancellationToken ct)
    {
        Served served;
        try
        {
            served = await ServedAsync(user, product, record, ct);
        }
        catch (ApiException gone) when (gone.Code == ModuleErrorCodes.UnknownPlace)
        {
            return new Removal(false, AuditDetail.Of(nameof(Messages.Module_Place_StaysGone)));
        }

        if (StaysIn(served) is { } name)
            return new Removal(false, AuditDetail.Of(nameof(Messages.Module_Place_Stays), name));
        if (served is not Served.Added(var module, var place))
            return new Removal(false, null);
        await orders.SendAsync(user, ModuleOrders.Of(module.Module.Id, ModuleContract.RemovePlace, new { target = place }), CancellationToken.None);
        return new Removal(true, null);
    }

    /// <summary>After the deletion of a record.</summary>
    public Task ForgetAsync(string product, string record) => places.ForgetAsync(product, record, CancellationToken.None);

    /// <summary>What answers at this address, for the person who compares it. No secret goes there.</summary>
    public async Task<PlacePrintDto> ProbeAsync(AppUser user, string product, PlaceProbeRequest request, CancellationToken ct)
    {
        var keeper = request.Record is { } record
            ? await ServedAsync(user, product, record, ct) switch
            {
                Served.Added added => added.Module.Module.Id,
                Served.There there => throw there.Why,
                _ => null
            }
            : await KeeperAsync(product, request.Module, ct);
        if (keeper is null)
            throw ApiException.Validation(Messages.Module_Place_NotOffered);
        var address = request.Address.Trim();
        await urls.EnsureHostAllowedAsync(
            address.Contains("://", StringComparison.Ordinal) && Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.Host : HostAndPort(address).Host, ct);
        var shown = await modules.ReadAsync<Shown>(user, keeper, ModuleContract.ProbePlace, ModuleOrders.Given(new { address }), ct);
        return new PlacePrintDto
        {
            HostKey = shown.HostKey, Certificate = ProxmoxValidator.NormalizeFingerprint(shown.Certificate) ?? shown.Certificate, Issuer = shown.Issuer,
            NotAfter = shown.NotAfter is { } end ? DateTimeOffset.UnixEpoch.AddSeconds(end) : null, Trusted = shown.Trusted
        };
    }

    /// <summary>The key with which its module opens the server of a record.</summary>
    public async Task<PlaceKeyDto> KeyAsync(AppUser user, string product, string record, PlaceKeyStep step, CancellationToken ct)
    {
        var place = await places.OfAsync(product, record, ct) ?? throw ApiException.Validation(Messages.Module_Place_NotOffered);
        IReadOnlyList<PlaceLineDto>? removable = null;
        if (step is PlaceKeyStep.New or PlaceKeyStep.Use)
        {
            var order = ModuleOrders.Of(place, step == PlaceKeyStep.New ? _NewKey : _UseKey, new { });
            removable = ModuleService.Done<KeyRow>(await orders.SendAsync(user, order, CancellationToken.None)).Removable;
        }

        var key = await ReadKeyAsync(user, place, step == PlaceKeyStep.Try, ct) with { Removable = removable ?? [] };
        // The line alone is not enough: the account, its folder and, for reading, its script.
        return product == Docker ? key with { Command = await modules.ReadAsync<string>(user, place, "host.access", null, ct) } : key;
    }

    /// <summary>Of an SSH address: <c>host</c>, <c>host:port</c>, <c>[address]:port</c>, or an IPv6 address alone.</summary>
    internal static (string Host, int Port) HostAndPort(string address)
    {
        const int ssh = 22;
        address = address.Trim();
        var end = address.StartsWith('[') ? address.IndexOf(']', StringComparison.Ordinal) : address.IndexOf(':', StringComparison.Ordinal);
        if (end < 0 || (address[0] != '[' && address.LastIndexOf(':') != end))
            return (address.TrimStart('['), ssh);
        var port = address[end..].TrimStart(']');
        return (address[..end].TrimStart('['),
            port.StartsWith(':') && ushort.TryParse(port[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var typed) ? typed : ssh);
    }

    // The linked modules of this product, by name, reachable or not.
    private async Task<IReadOnlyList<ModuleView>> OfProductAsync(string product, CancellationToken ct) =>
    [
        .. (await links.Hub.AllAsync(ct)).Where(v => v.Module.IsLinked && v.Module.Declared.Product == product)
            .OrderBy(v => v.Module.Name, StringComparer.OrdinalIgnoreCase).ThenBy(v => v.Module.Id, StringComparer.Ordinal)
    ];

    // The others of the product count too: one that cannot add yet may be the one that was meant.
    private static List<PlaceModuleDto> Choices(IReadOnlyList<ModuleView> all) => [.. all.Where(m => Accepts(m, ModuleContract.AddPlace)).Select(Named)];

    private static PlaceModuleDto Named(ModuleView view) => new(view.Module.Id, view.Module.Name);

    private static bool Accepts(ModuleView view, string function) =>
        view.Module.Declared.Functions.Any(f => f.Name == function && view.Module.StandingOf(f) == ModuleStanding.Yes);

    private static (ModuleView Module, string Place)? KeptBy(Served served) => served switch
    {
        Served.Added(var module, var place) => (module, place),
        Served.There(var module, var place, _) => (module, place),
        _ => null
    };

    // The module that would keep this server and its secret after the removal of its record, by name.
    private static string? StaysIn(Served served) => served switch
    {
        Served.There there => there.Module.Module.Name,
        Served.Added added when !Accepts(added.Module, ModuleContract.RemovePlace) => added.Module.Module.Name,
        _ => null
    };

    private async Task<bool> IsDeclaredAsync(string module, string place) =>
        (await links.Hub.AllAsync(CancellationToken.None)).All(v => v.Module.Id != module || v.Protections.ContainsKey(place));

    // The place goes at once, with its secret. If it cannot, whoever added it is told, the audit keeps it, and the page of the module shows a place that
    // nothing uses.
    private async Task UndoAsync(AppUser user, string keeper, string place, object? label, Exception error)
    {
        try
        {
            await orders.SendAsync(user, ModuleOrders.Of(keeper, ModuleContract.RemovePlace, new { target = place }), CancellationToken.None);
        }
        catch (Exception left)
        {
            logger.LogError(error, "Place {Place} of the module {Module} has no record and stays there: {Left}", place, keeper, left.Message);
            var module = (await links.Hub.AllAsync(CancellationToken.None)).FirstOrDefault(v => v.Module.Id == keeper)?.Module.Name ?? keeper;
            await modules.LogAsync(user, AuditActions.Create, keeper, module, AuditDetail.Of(nameof(Messages.Module_Place_Left), label, module), success: false);
            throw new ApiException(ModuleErrorCodes.PlaceLeft, string.Format(CultureInfo.CurrentCulture, Messages.Module_Place_Left, label, module),
                StatusCodes.Status502BadGateway);
        }
    }

    private async Task<PlaceKeyDto> ReadKeyAsync(AppUser user, string place, bool tries, CancellationToken ct)
    {
        var row = await modules.ReadAsync<KeyRow>(user, place, _Key, tries ? ModuleOrders.Given(new { @try = true }) : null, ct);
        return new PlaceKeyDto
        {
            Lines = row.Accounts ?? [], Next = row.Next ?? [], Works = row.Works,
            Refusal = row.Code is { } code ? ModuleReasons.Sentence(code) ?? row.Text ?? code : null
        };
    }
}
