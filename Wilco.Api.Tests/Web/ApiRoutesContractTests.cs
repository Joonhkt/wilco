extern alias WilcoWeb;

using System.Collections;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Interfaces;
using Entities.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Configuration;
using ProxmoxApiClient = WilcoWeb::Wilco.Services.ProxmoxApiClient;
using ViewAsState = WilcoWeb::Wilco.Services.ViewAsState;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Front → API contract: each method of <see cref="IProxmoxApiClient" /> is called with a recording transport (nothing
///     goes out), then the requested address must match an action of an API controller (verb, path, query names).
///     Safeguard against the address renaming (pages in English) that had also renamed API calls ("/lab" instead of
///     "/labo": Lab space in 404; "?link" instead of "?lien": link of the arming email ignored).
/// </summary>
[TestFixture]
public sealed partial class ApiRoutesContractTests
{
    private sealed record ApiAction(string Verb, Regex Path, HashSet<string> Query, string Name);

    private sealed record Call(string Method, string Verb, string Path, string[] QueryNames);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<(string Verb, Uri Uri)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method.Method, request.RequestUri!));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"success\":true,\"data\":null}", Encoding.UTF8, "application/json")
            });
        }
    }

    // Download: the browser request is forwarded as is (no name written by the client).
    private static readonly HashSet<string> _RawQueryMethods = ["OpenBackupFilesDownloadAsync"];

    private static readonly Lazy<IReadOnlyList<ApiAction>> _Actions = new(CollectActions);

    private static readonly Lazy<IReadOnlyList<Call>> _Calls = new(CollectCalls);

    [Test]
    public void ApiClient_WhenEveryMethodIsCalled_ShouldReachAnApiAction()
    {
        // The collection must really cover the client (otherwise the test no longer guards anything).
        Assert.That(_Calls.Value.Count, Is.GreaterThan(200), "Too few client calls recorded: argument building probably broke.");
        Assert.That(_Calls.Value.Any(c => c.Path.StartsWith("/labo/", StringComparison.Ordinal)), Is.True, "No Labo call recorded.");

        var misses = new List<string>();
        foreach (var call in _Calls.Value)
        {
            var candidates = _Actions.Value.Where(a => a.Verb == call.Verb && a.Path.IsMatch(call.Path)).ToList();
            if (candidates.Count == 0)
                misses.Add($"{call.Method}: {call.Verb} {call.Path} matches no API action");
            else if (call.QueryNames.Length > 0 && !_RawQueryMethods.Contains(call.Method) && !candidates.Any(a => call.QueryNames.All(q => a.Query.Contains(q))))
                misses.Add($"{call.Method}: {call.Verb} {call.Path}?{string.Join('&', call.QueryNames)} : no action reads these query names "
                           + $"(known: {string.Join(',', candidates.SelectMany(a => a.Query).Distinct())})");
        }

        Assert.That(misses, Is.Empty, string.Join(Environment.NewLine, misses));
    }

    [Test]
    public void ApiClient_WhenLaboCallsAreMade_ShouldAllStayUnderApiLabo()
    {
        var labo = _Calls.Value.Where(c => c.Method.Contains("Labo", StringComparison.Ordinal)).ToList();
        Assert.That(labo, Is.Not.Empty);
        Assert.That(labo.Where(c => !c.Path.StartsWith("/labo/", StringComparison.Ordinal)).Select(c => $"{c.Method}: {c.Path}"), Is.Empty);
    }

    [Test]
    public void ApiClient_WhenArmingRequestIsDecided_ShouldSendTheLinkAsLien()
    {
        var decide = _Calls.Value.Where(c => c.Method == "DecideTokenArmingRequestByLinkAsync").ToList();
        Assert.That(decide, Is.Not.Empty, "No arming-request decision by link recorded.");
        Assert.That(decide.Select(c => string.Join('&', c.QueryNames)), Has.All.EqualTo("lien"));
    }

    // One method for three forms: the record is only in the address of a Docker host.
    [Test]
    public async Task ApiClient_WhenThePlaceOfEachFormIsAsked_ShouldReachItsAction([Values] PlaceFormKind kind)
    {
        var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        var client = new ProxmoxApiClient(http, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ApiBaseUrl"] = "http://api.test/api" }).Build(),
            new ViewAsState());
        var form = new PlaceForm(kind, "dc1", 101);

        await client.GetPlaceAsync(form, "r1");
        await client.ProbePlaceAsync(form, new PlaceProbeRequest());
        await client.AskPlaceKeyAsync(form, new PlaceKeyRequest(PlaceKeyStep.Read));

        Assert.That(handler.Requests, Has.Count.EqualTo(3));
        foreach (var (verb, uri) in handler.Requests)
            Assert.That(_Actions.Value.Any(a => a.Verb == verb && a.Path.IsMatch(uri.AbsolutePath[4..]) && (uri.Query.Length == 0 || a.Query.Contains("record"))), Is.True, uri.ToString());
        Assert.That(handler.Requests[0].Uri.Query, Is.EqualTo(kind == PlaceFormKind.Docker ? "" : "?record=r1"));
    }

    private static IReadOnlyList<ApiAction> CollectActions()
    {
        List<ApiAction> actions = [];
        foreach (var type in typeof(Program).Assembly.GetTypes().Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract))
        {
            var prefixes = type.GetCustomAttributes<RouteAttribute>(true).Select(r => r.Template).DefaultIfEmpty("").ToList();
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                foreach (var attribute in method.GetCustomAttributes().OfType<HttpMethodAttribute>())
                {
                    foreach (var verb in attribute.HttpMethods)
                    {
                        foreach (var prefix in prefixes)
                        {
                            var template = attribute.Template ?? "";
                            var full = template.StartsWith("~/", StringComparison.Ordinal) ? template[2..] : (prefix.TrimEnd('/') + "/" + template).Trim('/');
                            full = full.Replace("[controller]", type.Name.Replace("Controller", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
                            if (full.StartsWith("api/", StringComparison.OrdinalIgnoreCase))
                                full = full[4..];
                            actions.Add(new ApiAction(verb.ToUpperInvariant(), ToRegex(full), QueryNamesOf(method), $"{type.Name}.{method.Name}"));
                        }
                    }
                }
            }
        }

        return actions;
    }

    private static Regex ToRegex(string template)
    {
        var segments = template.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Contains('{', StringComparison.Ordinal) ? "[^/]+" : Regex.Escape(s));
        return new Regex("^/" + string.Join('/', segments) + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static HashSet<string> QueryNamesOf(MethodInfo method)
    {
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in method.GetParameters())
        {
            if (parameter.ParameterType == typeof(CancellationToken))
                continue;
            var from = parameter.GetCustomAttributes().OfType<IModelNameProvider>().FirstOrDefault();
            var element = parameter.ParameterType.IsArray ? parameter.ParameterType.GetElementType()! : parameter.ParameterType;
            if (IsSimple(element))
            {
                names.Add(from?.Name ?? parameter.Name!);
            }
            else if (parameter.GetCustomAttributes().OfType<FromQueryAttribute>().Any())
            {
                foreach (var property in parameter.ParameterType.GetProperties())
                    names.Add(property.GetCustomAttributes().OfType<FromQueryAttribute>().FirstOrDefault()?.Name ?? property.Name);
            }
        }

        return names;
    }

    private static bool IsSimple(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(DateTime)
               || type == typeof(DateTimeOffset) || type == typeof(Guid) || type == typeof(TimeSpan);
    }

    private static IReadOnlyList<Call> CollectCalls()
    {
        List<Call> calls = [];
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ApiBaseUrl"] = "http://api.test/api" }).Build();
        foreach (var method in typeof(IProxmoxApiClient).GetMethods().Where(m => !m.IsGenericMethodDefinition && typeof(Task).IsAssignableFrom(m.ReturnType)))
        {
            var handler = new RecordingHandler();
            using var http = new HttpClient(handler);
            var client = new ProxmoxApiClient(http, configuration, new ViewAsState());
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var args = method.GetParameters().Select(p => p.ParameterType == typeof(CancellationToken) ? cts.Token : Build(p.ParameterType, 0)).ToArray();
                ((Task)method.Invoke(client, args)!).Wait(TimeSpan.FromSeconds(5));
            }
            catch (Exception)
            {
                // A method that fails before or after its call (made-up argument, empty response) counts for what it sent.
            }

            foreach (var (verb, uri) in handler.Requests)
            {
                var path = uri.AbsolutePath;
                if (path.StartsWith("/api/", StringComparison.Ordinal))
                    path = path[4..];
                var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(q => Uri.UnescapeDataString(q.Split('=')[0])).ToArray();
                calls.Add(new Call(method.Name, verb, path, query));
            }
        }

        return calls;
    }

    private static object? Build(Type type, int depth)
    {
        if (Nullable.GetUnderlyingType(type) is not null)
            return null;
        if (type == typeof(string))
            return "a";
        if (type == typeof(bool))
            return false;
        if (type.IsEnum)
            return Enum.GetValues(type).GetValue(0);
        if (type == typeof(Guid))
            return Guid.NewGuid();
        if (type == typeof(DateTime))
            return new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        if (type == typeof(DateTimeOffset))
            return new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        if (type == typeof(TimeSpan))
            return TimeSpan.FromMinutes(1);
        if (type.IsPrimitive)
            return Convert.ChangeType(1, type, System.Globalization.CultureInfo.InvariantCulture);
        if (type.IsValueType)
            return Activator.CreateInstance(type);
        if (type.IsArray)
            return Array.CreateInstance(type.GetElementType()!, 0);
        if (type.IsInterface && type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            var arguments = type.GetGenericArguments();
            if (definition == typeof(IReadOnlyDictionary<,>) || definition == typeof(IDictionary<,>))
                return Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(arguments));
            if (typeof(IEnumerable).IsAssignableFrom(type))
                return Array.CreateInstance(arguments[0], 0);
        }

        if (type.IsInterface || typeof(Delegate).IsAssignableFrom(type) || depth > 2)
            return null;
        try
        {
            return Activator.CreateInstance(type);
        }
        catch (Exception)
        {
            return RuntimeHelpers.GetUninitializedObject(type);
        }
    }
}
