namespace Wilco.Services.Auth;

/// <summary>API access token for the circuit's user (HTTP and SignalR).</summary>
public interface IApiTokenProvider
{
    /// <summary>Bearer token, or null in Dev mode (the API does not expect one).</summary>
    Task<string?> GetTokenAsync();

    /// <summary>False in Dev mode only: elsewhere, a missing token means "no session anymore" and the API is not called.</summary>
    bool RequiresToken => true;
}

/// <summary>Dev mode: no token.</summary>
internal sealed class NoApiTokenProvider : IApiTokenProvider
{
    public Task<string?> GetTokenAsync() => Task.FromResult<string?>(null);

    public bool RequiresToken => false;
}
