using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;

namespace Wilco.Services;

/// <summary>
///     Roles required by the page of an address: those of its <c>[Authorize(Roles = …)]</c>, so that the "Access denied" screen names
///     the right to ask for, also after the redirect of Local mode (<c>/no-access?ReturnUrl=…</c>). Invariant: the answer depends only
///     on the address and the page code, never on an object (VM, node, client); an address without a known page or without roles gives null.
/// </summary>
internal static class PageRoles
{
    private static readonly Lazy<IReadOnlyList<(string[] Segments, string Roles)>> _Pages = new(() =>
    [
        .. typeof(PageRoles).Assembly.GetTypes()
            .Where(t => typeof(IComponent).IsAssignableFrom(t))
            .SelectMany(t => t.GetCustomAttributes<RouteAttribute>().Select(r => (Segments: Split(r.Template), Roles: RolesOf(t))))
            .Where(p => p.Roles.Length > 0)
            // The most specific templates first: "/vms/new" before "/vms/{Id}".
            .OrderByDescending(p => p.Segments.Count(s => !s.StartsWith('{')))
    ]);

    /// <summary>Roles of the page of <paramref name="path" /> (relative address, query allowed), null if it requires none.</summary>
    public static string? ForPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal))
            return null;
        var segments = Split(path.Split('?', '#')[0]);
        foreach (var (template, roles) in _Pages.Value)
        {
            if (Matches(template, segments))
                return roles;
        }

        return null;
    }

    private static string RolesOf(Type page) =>
        string.Join(",", page.GetCustomAttributes<AuthorizeAttribute>(true).Select(a => a.Roles).OfType<string>());

    private static string[] Split(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    private static bool Matches(string[] template, string[] path)
    {
        if (template.Length > 0 && template[^1].StartsWith("{*", StringComparison.Ordinal))
            return path.Length >= template.Length - 1 && Same(template[..^1], path[..(template.Length - 1)]);
        return template.Length == path.Length && Same(template, path);
    }

    private static bool Same(string[] template, string[] path) =>
        template.Zip(path).All(p => p.First.StartsWith('{') || string.Equals(p.First, Uri.UnescapeDataString(p.Second), StringComparison.OrdinalIgnoreCase));
}
