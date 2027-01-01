namespace Wilco.Api.Auth;

/// <summary>User of the current HTTP request.</summary>
public interface ICurrentUserAccessor
{
    AppUser Current { get; }
}

internal sealed class CurrentUserAccessor(IHttpContextAccessor httpContextAccessor) : ICurrentUserAccessor
{
    // A job reads it while the request that started it ends.
    public AppUser Current => httpContextAccessor.ReadLive(AppUser.FromHttpContext) ?? AppUser.System;
}
