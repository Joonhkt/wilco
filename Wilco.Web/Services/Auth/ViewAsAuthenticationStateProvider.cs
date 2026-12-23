using Entities.Services;
using Microsoft.AspNetCore.Components.Authorization;

namespace Wilco.Services.Auth;

/// <summary>
///     Authentication provider specific to "view as", placed in front of the mode's one (Local, Entra ID, Dev): outside the mode, the
///     session as is; during it, the same person with only the roles of the viewed person (<see cref="ViewAsPrincipal" />). Every
///     AuthorizeView, every IsInRole and every role-restricted page of the interface therefore reads the viewed person. Viewed rights not read
///     yet (start of the
///     mode): no role. Leaving the mode, or a new circuit (F5, typed address: "view as" stops, the interface says so): the real
///     roles right away. The API, for its part, validates each call again with the limited rights and refuses any write during the mode
///     (ViewAsGuard).
///     Session revalidation (account disabled, password changed) remains that of the mode's provider.
/// </summary>
internal sealed class ViewAsAuthenticationStateProvider : AuthenticationStateProvider, IHostEnvironmentAuthenticationStateProvider, IDisposable
{
    private readonly AuthenticationStateProvider _Inner;
    private readonly ViewAsState _ViewAs;
    private readonly AccessState _Access;

    public ViewAsAuthenticationStateProvider(AuthenticationStateProvider inner, ViewAsState viewAs, AccessState access)
    {
        _Inner = inner;
        _ViewAs = viewAs;
        _Access = access;
        _Inner.AuthenticationStateChanged += OnInnerChanged;
        _ViewAs.Changed += OnModeChanged;
        _Access.Changed += OnAccessChanged;
    }

    public override async Task<AuthenticationState> GetAuthenticationStateAsync() => Seen(await _Inner.GetAuthenticationStateAsync());

    /// <summary>State the interface reads: the session, or in "view as" the session with the roles of the viewed person.</summary>
    internal AuthenticationState Seen(AuthenticationState session) =>
        _ViewAs.Target is null
            ? session
            : new AuthenticationState(ViewAsPrincipal.Of(session.User, _Access.Current is { ViewAs: true } seen ? seen.Roles : null));

    /// <summary>Person of the request or of the circuit, set by the framework: passed to the mode's provider.</summary>
    public void SetAuthenticationState(Task<AuthenticationState> authenticationStateTask)
    {
        if (_Inner is IHostEnvironmentAuthenticationStateProvider host)
            host.SetAuthenticationState(authenticationStateTask);
    }

    private void OnInnerChanged(Task<AuthenticationState> task) => NotifyAuthenticationStateChanged(SeenAsync(task));

    private void OnModeChanged() => NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());

    /// <summary>Rights read again: only those of the viewed person change the roles read by the interface.</summary>
    private void OnAccessChanged()
    {
        if (_ViewAs.Target is not null)
            NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());
    }

    private async Task<AuthenticationState> SeenAsync(Task<AuthenticationState> task) => Seen(await task);

    public void Dispose()
    {
        _Inner.AuthenticationStateChanged -= OnInnerChanged;
        _ViewAs.Changed -= OnModeChanged;
        _Access.Changed -= OnAccessChanged;
    }

    /// <summary>
    ///     Places this provider in front of the mode's one, already registered (or the framework's one in Dev mode): to be called after
    ///     AddRazorComponents and authentication.
    /// </summary>
    internal static void Register(IServiceCollection services)
    {
        var current = services.LastOrDefault(d => d.ServiceType == typeof(AuthenticationStateProvider))
                      ?? throw new InvalidOperationException("Aucun fournisseur d'authentification à décorer pour « voir comme ».");
        var inner = current.ImplementationType
                    ?? throw new InvalidOperationException("Fournisseur d'authentification enregistré sans type : « voir comme » ne peut pas le décorer.");
        services.Remove(current);
        services.AddScoped(inner);
        services.AddScoped<AuthenticationStateProvider>(sp => new ViewAsAuthenticationStateProvider(
            (AuthenticationStateProvider)sp.GetRequiredService(inner), sp.GetRequiredService<ViewAsState>(), sp.GetRequiredService<AccessState>()));
    }
}
