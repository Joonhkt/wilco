namespace Wilco.Api.Auth;

/// <summary>User of the current HTTP request.</summary>
public interface ICurrentUserAccessor
{
    AppUser Current { get; }
}

internal sealed class CurrentUserAccessor(IHttpContextAccessor httpContextAccessor) : ICurrentUserAccessor
{
    public AppUser Current =>
        httpContextAccessor.HttpContext is { } context ? AppUser.FromHttpContext(context) : AppUser.System;
}
