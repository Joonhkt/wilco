using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web.Virtualization;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Interface: a Razor component only receives parameters it declares. A tag <c>&lt;GuestSummaryTab OnRemoveDisk="…" /&gt;</c>
///     whose component has no <c>[Parameter] OnRemoveDisk</c> compiles, but the page crashes at render ("does not have a property matching
///     the name … "), like the VM page. The test reads the tags of the <c>.razor</c> files of Wilco.Web and compares them, by reflection,
///     with the parameters of the types (Wilco.Web and ASP.NET Core components); child elements (named fragments) are checked the same way.
/// </summary>
[TestFixture]
public sealed class RazorComponentParametersTests
{
    private static readonly string[] _VoidElements =
        ["area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr", "text"];

    private static readonly string[] _CompilerAttributes = ["@ref", "@key", "@attributes", "@rendermode", "@formname", "Context"];

    [Test]
    public void RazorComponentTags_ShouldPassOnlyDeclaredParameters()
    {
        var types = ComponentTypes();
        var failures = new List<string>();
        var checkedTags = 0;

        foreach (var file in RazorFiles())
        {
            var text = File.ReadAllText(file);
            foreach (var tag in Tokenize(text))
            {
                if (tag.IsClosing || !types.TryGetValue(tag.Name, out var type))
                    continue;

                checkedTags++;
                foreach (var attribute in tag.Attributes)
                {
                    if (!Accepts(type, attribute))
                        failures.Add($"{Path.GetRelativePath(RepositoryRoot(), file)}:{LineOf(text, tag.Index)} <{tag.Name} {attribute}> : « {attribute} » n'est pas un paramètre de {type.Name}");
                }
            }

            failures.AddRange(NamedFragmentFailures(file, text, types));
        }

        Assert.That(checkedTags, Is.GreaterThan(500), "Balises de composants analysées : l'analyse ne lit plus les .razor ?");
        Assert.That(failures, Is.Empty, "Paramètre passé à un composant qui ne le déclare pas (plantage au rendu) : ajouter [Parameter] ou retirer l'attribut.\n" + string.Join('\n', failures));
    }

    private static IEnumerable<string> NamedFragmentFailures(string file, string text, Dictionary<string, Type> types)
    {
        // Child elements of a component (<Columns>…</Columns>): they must correspond to a RenderFragment parameter of the parent.
        var stack = new List<Tag>();
        foreach (var tag in Tokenize(text))
        {
            if (tag.IsClosing)
            {
                var at = stack.FindLastIndex(t => string.Equals(t.Name, tag.Name, StringComparison.Ordinal));
                if (at >= 0)
                    stack.RemoveRange(at, stack.Count - at);
                continue;
            }

            if (char.IsUpper(tag.Name[0]) && !types.ContainsKey(tag.Name) && stack.Count > 0
                && types.TryGetValue(stack[^1].Name, out var parent) && !stack[^1].SelfClosing
                && !Accepts(parent, tag.Name))
            {
                yield return $"{Path.GetRelativePath(RepositoryRoot(), file)}:{LineOf(text, tag.Index)} <{stack[^1].Name}><{tag.Name}> : « {tag.Name} » n'est pas un paramètre de {parent.Name}";
            }

            if (!tag.SelfClosing && !_VoidElements.Contains(tag.Name, StringComparer.OrdinalIgnoreCase))
                stack.Add(tag);
        }
    }

    /// <summary>Does the component accept this attribute? (parameter, compiler directive, type parameter, free attributes.)</summary>
    private static bool Accepts(Type type, string attribute)
    {
        if (_CompilerAttributes.Contains(attribute, StringComparer.Ordinal))
            return true;

        var parameters = Parameters(type);
        if (parameters.Values.Any(p => p.GetCustomAttribute<ParameterAttribute>()!.CaptureUnmatchedValues))
            return true;

        var name = attribute.TrimStart('@');
        if (name.StartsWith("bind-", StringComparison.Ordinal))
            name = name["bind-".Length..];
        var colon = name.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0 && attribute.StartsWith('@'))
            name = name[..colon]; // @bind-Value:after, @onclick:preventDefault

        if (type.IsGenericTypeDefinition && type.GetGenericArguments().Any(a => string.Equals(a.Name, name, StringComparison.Ordinal)))
            return true; // TItem="…"

        return parameters.ContainsKey(name);
    }

    private static Dictionary<string, PropertyInfo> Parameters(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Where(p => p.GetCustomAttribute<ParameterAttribute>() is not null)
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, Type> ComponentTypes()
    {
        var assemblies = new[]
        {
            Assembly.Load("Wilco.Web"), typeof(ComponentBase).Assembly, typeof(EditForm).Assembly, typeof(AuthorizeView).Assembly,
            typeof(Virtualize<>).Assembly,
        };

        var result = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (var type in assemblies.SelectMany(a => a.GetExportedTypes().Concat(a.GetTypes().Where(t => t.IsNotPublic))).Distinct())
        {
            if (!typeof(IComponent).IsAssignableFrom(type) || type.IsAbstract || type.IsNested)
                continue;
            var name = type.Name.Split('`')[0];
            result.TryAdd(name, type); // Wilco.Web d'abord
        }

        return result;
    }

    private static List<string> RazorFiles()
    {
        var separator = Path.DirectorySeparatorChar;
        return Directory.GetFiles(Path.Combine(RepositoryRoot(), "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{separator}bin{separator}", StringComparison.Ordinal) && !f.Contains($"{separator}obj{separator}", StringComparison.Ordinal))
            .ToList();
    }

    private static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

    private sealed record Tag(string Name, int Index, bool IsClosing, bool SelfClosing, List<string> Attributes);

    /// <summary>Opening and closing tags of a .razor (names with an uppercase or lowercase letter), attributes without their values.</summary>
    private static List<Tag> Tokenize(string text)
    {
        var tags = new List<Tag>();
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '@' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var end = text.IndexOf("*@", i + 2, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 2;
                continue;
            }

            if (string.CompareOrdinal(text, i, "<!--", 0, 4) == 0)
            {
                var end = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 3;
                continue;
            }

            if (text[i] != '<' || i + 1 >= text.Length || (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_' || text[i - 1] == '.')))
            {
                i++;
                continue; // not a tag: "List<Foo>", "a < b"
            }

            var closing = text[i + 1] == '/';
            var start = i + (closing ? 2 : 1);
            var p = start;
            while (p < text.Length && (char.IsLetterOrDigit(text[p]) || text[p] == '_'))
                p++;
            if (p == start || !char.IsLetter(text[start]) || p >= text.Length || !(char.IsWhiteSpace(text[p]) || text[p] == '/' || text[p] == '>'))
            {
                i++;
                continue;
            }

            var name = text[start..p];
            if (closing)
            {
                tags.Add(new Tag(name, i, true, false, []));
                i = p;
                continue;
            }

            var (attributes, selfClosing, next) = ReadAttributes(text, p);
            tags.Add(new Tag(name, i, false, selfClosing, attributes));
            i = next;
        }

        return tags;
    }

    private static (List<string> Attributes, bool SelfClosing, int Next) ReadAttributes(string text, int p)
    {
        var attributes = new List<string>();
        while (p < text.Length)
        {
            while (p < text.Length && char.IsWhiteSpace(text[p]))
                p++;
            if (p >= text.Length)
                break;
            if (text[p] == '>')
                return (attributes, false, p + 1);
            if (text[p] == '/' && p + 1 < text.Length && text[p + 1] == '>')
                return (attributes, true, p + 2);
            if (text[p] == '/')
            {
                p++;
                continue;
            }

            var nameStart = p;
            while (p < text.Length && !char.IsWhiteSpace(text[p]) && text[p] != '=' && text[p] != '>' && !(text[p] == '/' && p + 1 < text.Length && text[p + 1] == '>'))
                p++;
            if (p == nameStart)
            {
                p++;
                continue;
            }

            attributes.Add(text[nameStart..p]);
            while (p < text.Length && char.IsWhiteSpace(text[p]))
                p++;
            if (p < text.Length && text[p] == '=')
            {
                p++;
                while (p < text.Length && char.IsWhiteSpace(text[p]))
                    p++;
                p = SkipValue(text, p);
            }
        }

        return (attributes, false, p);
    }

    private static int SkipValue(string text, int p)
    {
        if (p >= text.Length)
            return p;
        if (text[p] is '"' or '\'')
        {
            var quote = text[p++];
            while (p < text.Length && text[p] != quote)
                p = text[p] == '@' ? SkipCSharp(text, p) : p + 1;
            return p + 1;
        }

        if (text[p] == '@')
            return SkipCSharp(text, p);
        while (p < text.Length && !char.IsWhiteSpace(text[p]) && text[p] != '>' && !(text[p] == '/' && p + 1 < text.Length && text[p + 1] == '>'))
            p++;
        return p;
    }

    /// <summary>Skips a Razor expression: <c>@(…)</c>, <c>@Nom.Autre(…)[…]</c>, <c>@{…}</c>, respecting C# strings.</summary>
    private static int SkipCSharp(string text, int p)
    {
        p++; // @
        if (p < text.Length && text[p] == '@')
            return p + 1; // @@
        while (p < text.Length && (char.IsLetterOrDigit(text[p]) || text[p] is '_' or '.'))
            p++;
        while (p < text.Length && text[p] is '(' or '[' or '{')
        {
            p = SkipBalanced(text, p);
            while (p < text.Length && (char.IsLetterOrDigit(text[p]) || text[p] is '_' or '.'))
                p++;
        }

        return p;
    }

    private static int SkipBalanced(string text, int p)
    {
        var depth = 0;
        while (p < text.Length)
        {
            var c = text[p];
            if (c is '(' or '[' or '{')
                depth++;
            else if (c is ')' or ']' or '}')
            {
                depth--;
                if (depth == 0)
                    return p + 1;
            }
            else if (c == '"')
            {
                var verbatim = p > 0 && text[p - 1] == '@' || p > 1 && text[p - 1] == '$' && text[p - 2] == '@';
                p++;
                while (p < text.Length && text[p] != '"')
                    p += !verbatim && text[p] == '\\' ? 2 : 1;
            }
            else if (c == '\'' && p + 2 < text.Length)
            {
                p += text[p + 1] == '\\' ? 3 : 2; // 'x' or '\n'
            }

            p++;
        }

        return p;
    }
}
