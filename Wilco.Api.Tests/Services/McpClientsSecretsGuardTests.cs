using System.Reflection;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Entities.Services;
using Microsoft.AspNetCore.Mvc;
using ModelContextProtocol.Server;
using Wilco.Api.Mcp;
using Wilco.Api.Mcp.Tools;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     The read tools of the Clients area return the fields of the response of the action they reuse: no
///     field that carries a secret, a token, an invitation or a password must be able to get out. A field of this kind added later
///     to one of these responses makes this test fail as long as the rendering does not hide it.
/// </summary>
[TestFixture]
public sealed partial class McpClientsSecretsGuardTests
{
    [GeneratedRegex("password|passwd|passphrase|secret|token|invit|credential|api.?key|private.?key|rulesjson|connection.?string|cookie|bearer", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Dangerous();

    private static readonly Type[] _ClientTools = [typeof(LectClients1McpTools), typeof(LectClients2McpTools)];

    private static IEnumerable<(string Tool, Type Response)> Responses() =>
        _ClientTools.SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null)
            .Select(m => (Tool: m.GetCustomAttribute<McpServerToolAttribute>()!.Name!, Mirror: m.GetCustomAttribute<McpMirrorAttribute>()!))
            .Select(x => (x.Tool, Response: x.Mirror.Method.GetCustomAttributes<ProducesResponseTypeAttribute>().First(a => a.StatusCode == 200).Type.GetGenericArguments()[0]));

    private static void Walk(Type type, HashSet<Type> seen, List<(Type Owner, string Name)> found)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (!seen.Add(type))
            return;
        if (type.IsArray || type.IsGenericType)
        {
            foreach (var inner in type.IsArray ? [type.GetElementType()!] : type.GetGenericArguments())
                Walk(inner, seen, found);
            return;
        }

        if (type.Namespace?.StartsWith("Entities", StringComparison.Ordinal) != true)
            return;

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
        {
            if (property.GetCustomAttribute<JsonIgnoreAttribute>() is null && Dangerous().IsMatch(property.Name))
                found.Add((type, property.Name));
            Walk(property.PropertyType, seen, found);
        }
    }

    [Test]
    public void ClientReadTools_WhenTheirResponseCarriesAFieldNamedLikeASecret_ShouldHideItInTheText()
    {
        var found = new List<(Type Owner, string Name)>();
        var seen = new HashSet<Type>();
        var responses = Responses().ToList();
        foreach (var (_, response) in responses)
            Walk(response, seen, found);

        var shown = found.Where(f => !InfraMcpRules.IsHiddenClientField(f.Name)).Select(f => $"{f.Owner.Name}.{f.Name}").Distinct().ToList();

        Assert.That(responses, Has.Count.EqualTo(28), "21 outils de LectClients1McpTools et 7 de LectClients2McpTools");
        Assert.That(shown, Is.Empty, "champ qui dit un secret, un jeton ou une invitation et que le rendu écrirait");
    }
}
