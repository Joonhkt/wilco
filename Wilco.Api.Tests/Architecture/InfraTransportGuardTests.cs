using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Architecture;

/// <summary>
///     Architecture guard: in Wilco.Api, only the types in the frozen lists
///     below use SSH (<c>Renci.SshNet</c>), an HTTP client (<see cref="HttpMessageInvoker" />, handlers included) or a
///     <see cref="System.Net.WebSockets.ClientWebSocket" />. Inspection through reflection and reading of the compiled IL (fields, signatures,
///     local variables, caught exceptions, called members), nested types and state machines attached to their enclosing type.
///     The lists can only shrink: a new type fails the test, and so does a type that no longer uses the transport (it must then
///     be removed from the list). Only add an entry with a written architecture decision.
/// </summary>
[TestFixture]
public sealed class InfraTransportGuardTests
{
    // SSH to nodes, firewalls, reverse proxies and Docker hosts: to be moved into the connector.
    private static readonly string[] _SshUsers =
    [
        "Wilco.Api.Hubs.DockerRelay",
        "Wilco.Api.Services.FirewallTunnelService",
        "Wilco.Api.Services.SshDockerShell",
        "Wilco.Api.Services.SshFirewallShell",
        "Wilco.Api.Services.SshReverseProxyShell",
    ];

    // Upstream WebSocket clients: only the push from the core to the portal (one-way, /sync 7424 mTLS); consoles, shells, node
    // updates and Ceph open their socket through a connector channel (IProxmoxClientFactory.OpenSessionSocketAsync).
    private static readonly string[] _WebSocketUsers = ["Wilco.Api.Portail.PortailSyncWebSocket"];

    // Outbound HTTP: named integrations (legitimate in the core) and transports to the infrastructure still in the core.
    private static readonly string[] _HttpUsers =
    [
        // Wiring of named clients and common limits.
        "Wilco.Api.Extensions.DockerServiceCollectionExtensions",
        "Wilco.Api.Extensions.IntegrationServiceCollectionExtensions",
        "Wilco.Api.Extensions.NetworkAccessServiceCollectionExtensions",
        "Wilco.Api.Extensions.NodeHardwareServiceCollectionExtensions",
        "Wilco.Api.Extensions.ServiceCollectionExtensions",
        "Wilco.Api.Modules.Rapports.RapportsModule",
        // Prometheus (read-only, graph history, address from Settings): named client and its wiring.
        "Wilco.Api.Modules.Prometheus.PrometheusModule",
        "Wilco.Api.Modules.Prometheus.PrometheusClient",
        "Wilco.Api.Services.OutboundHttp",
        "Wilco.Api.Services.VulnerabilityHttp",

        // Integrations: tools (Gatus, Guacamole, Semaphore, Uptime Kuma), Odoo, Teams, webhooks, AI, sign-in (OIDC, Graph).
        "Wilco.Api.Connectors.ConnectorHttp",
        "Wilco.Api.Integrations.OdooTicketService",
        "Wilco.Api.Integrations.TeamsNotifier",
        // Test mailbox of the SMTP server (Mailpit, MailHog): two GETs to a private address, never Proxmox.
        "Wilco.Api.Integrations.TestMailboxProbe",
        "Wilco.Api.Integrations.WebhookSender",
        "Wilco.Api.Services.AnthropicAiClient",
        "Wilco.Api.Services.Connexion.GraphClient",
        "Wilco.Api.Services.Connexion.OidcClient",
        // Its named client: handler that checks every connection (EndpointUrlRules, unguarded in demo only).
        "Wilco.Api.Extensions.ConnexionServiceCollectionExtensions",

        // Integrations: vulnerability sources, cloud images, helper scripts.
        "Wilco.Api.Services.DebianTrackerClient",
        "Wilco.Api.Services.EndOfLifeClient",
        "Wilco.Api.Services.EpssClient",
        "Wilco.Api.Services.KevClient",
        "Wilco.Api.Services.MsrcClient",
        "Wilco.Api.Services.OsvClient",
        "Wilco.Api.Services.HttpCloudImageFeed",
        "Wilco.Api.Services.HttpHelperScriptSource",

        // Integrations: web Docker (compose, probe of published applications).
        "Wilco.Api.Services.DockerService",
        "Wilco.Api.Services.DockerWebProbe",

        // Integrations: optional Loki for node logs (named client "loki" of the Logs module, address from Settings, never Proxmox).
        "Wilco.Api.Modules.Journaux.JournauxModule",
        "Wilco.Api.Modules.Journaux.LokiClient",

        // Integrations: optional Grafana (provided dashboards pushed into the "Wilco" folder, named client "grafana", address from Settings, never Proxmox).
        "Wilco.Api.Modules.Grafana.GrafanaModule",
        "Wilco.Api.Modules.Grafana.GrafanaClient",

        // Demo: fake firewall and fake reverse proxy served by the fake Proxmox.
        "Wilco.Api.Services.SimulatedFirewallShell",
        "Wilco.Api.Services.SimulatedReverseProxyShell",

        // Infrastructure still in the core, to be moved into the connector: network appliances (BMC Redfish already moved to the connector).
        "Wilco.Api.Services.NetworkApplianceHttp",
    ];

    // Slots reserved by an architecture decision, not coded yet: push from the core to the portal in the DMZ (dedicated API).
    private static readonly string[] _ReservedHttpNamespaces = ["Wilco.Api.Portail"];

    private static readonly Assembly _Core = typeof(ProxmoxClient).Assembly;
    private static readonly Dictionary<short, OpCode> _OpCodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => o.Value);

    [Test]
    public void SshUsers_WhenCoreInspected_ShouldMatchTheFrozenList() =>
        AssertFrozen(Users(IsSsh), _SshUsers, [], "SSH (Renci.SshNet)");

    [Test]
    public void WebSocketUsers_WhenCoreInspected_ShouldMatchTheFrozenList() =>
        AssertFrozen(Users(IsClientWebSocket), _WebSocketUsers, [], "ClientWebSocket");

    [Test]
    public void HttpUsers_WhenCoreInspected_ShouldMatchTheFrozenList() =>
        AssertFrozen(Users(IsHttp), _HttpUsers, _ReservedHttpNamespaces, "HTTP (HttpClient, HttpMessageHandler)");

    // The connector's handler factory (upstream socket included) is only held by the core's client factory (and its wiring), which hands it to the
    // local connector: relays, runners and services can no longer open a socket to Proxmox.
    [Test]
    public void ConnectorHandlerFactoryUsers_WhenCoreInspected_ShouldBeOnlyTheClientFactoryAndItsRegistration()
    {
        var users = Users(t => t == typeof(Wilco.Connecteur.Proxmox.IProxmoxHttpHandlerFactory));

        Assert.That(users, Is.EquivalentTo(new[] { "Wilco.Api.Proxmox.ProxmoxClientFactory", "Wilco.Api.Extensions.ServiceCollectionExtensions" }));
    }

    [Test]
    public void FrozenLists_WhenRead_ShouldHoldNoDuplicate()
    {
        foreach (var list in new[] { _SshUsers, _WebSocketUsers, _HttpUsers })
        {
            Assert.That(list, Is.Unique);
        }
    }

    // Control check: the inspection does see a transport used only in a method body (local variable, call).
    [Test]
    public void Users_WhenTransportOnlyInAMethodBody_ShouldStillBeFound()
    {
        var found = UsedTypes(typeof(BodyOnlyProbe)).Any(IsHttp);

        Assert.That(found, Is.True);
    }

    private static void AssertFrozen(IReadOnlyCollection<string> actual, string[] allowed, string[] reservedNamespaces, string transport)
    {
        var added = actual.Where(t => !allowed.Contains(t) && !reservedNamespaces.Any(n => t.StartsWith(n + ".", StringComparison.Ordinal)))
            .Order(StringComparer.Ordinal)
            .ToList();
        var stale = allowed.Where(t => !actual.Contains(t)).Order(StringComparer.Ordinal).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(added, Is.Empty,
                $"{transport} employé hors de la liste figée : passer par le connecteur ou par une intégration existante, pas de nouvelle entrée : " + string.Join(", ", added));
            Assert.That(stale, Is.Empty, $"{transport} n'est plus employé par ces types : les retirer de la liste figée (elle ne fait que rétrécir) : " + string.Join(", ", stale));
        });
    }

    private static HashSet<string> Users(Func<Type, bool> forbidden) =>
        LoadableTypes()
            .Where(t => UsedTypes(t).Any(forbidden))
            .Select(t => Owner(t).FullName ?? Owner(t).Name)
            .ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<Type> LoadableTypes()
    {
        try
        {
            return _Core.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.OfType<Type>();
        }
    }

    private static Type Owner(Type type)
    {
        while (type.DeclaringType is not null)
        {
            type = type.DeclaringType;
        }

        return type;
    }

    private static bool IsSsh(Type type) => type.Namespace?.StartsWith("Renci.SshNet", StringComparison.Ordinal) == true;

    private static bool IsClientWebSocket(Type type) => typeof(System.Net.WebSockets.ClientWebSocket).IsAssignableFrom(type);

    private static bool IsHttp(Type type) =>
        typeof(HttpMessageInvoker).IsAssignableFrom(type) || typeof(HttpMessageHandler).IsAssignableFrom(type);

    // All types referenced by a type: inheritance, fields, properties, signatures, local variables and members referenced in the IL.
    private static IEnumerable<Type> UsedTypes(Type type)
    {
        var found = new HashSet<Type>();
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        Add(found, type.BaseType);
        foreach (var i in type.GetInterfaces())
        {
            Add(found, i);
        }

        foreach (var field in type.GetFields(all))
        {
            Add(found, field.FieldType);
        }

        foreach (var property in type.GetProperties(all))
        {
            Add(found, property.PropertyType);
        }

        foreach (var method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
        {
            AddMethod(found, method);
            AddBody(found, type, method);
        }

        return found;
    }

    private static void AddBody(HashSet<Type> found, Type type, MethodBase method)
    {
        MethodBody? body;
        try
        {
            body = method.GetMethodBody();
        }
        catch (InvalidOperationException)
        {
            return;
        }

        if (body is null)
        {
            return;
        }

        foreach (var local in body.LocalVariables)
        {
            Add(found, local.LocalType);
        }

        foreach (var clause in body.ExceptionHandlingClauses.Where(c => c.Flags == ExceptionHandlingClauseOptions.Clause))
        {
            Add(found, clause.CatchType);
        }

        var il = body.GetILAsByteArray() ?? [];
        var typeArgs = type.IsGenericType ? type.GetGenericArguments() : null;
        var methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;
        var position = 0;
        while (position < il.Length)
        {
            short value = il[position++];
            if (value == 0xFE && position < il.Length)
            {
                value = unchecked((short)(0xFE00 | il[position++]));
            }

            if (!_OpCodes.TryGetValue(value, out var op))
            {
                return;
            }

            switch (op.OperandType)
            {
                case OperandType.InlineField or OperandType.InlineMethod or OperandType.InlineType or OperandType.InlineTok:
                    AddMember(found, method.Module, BitConverter.ToInt32(il, position), typeArgs, methodArgs);
                    position += 4;
                    break;
                case OperandType.InlineSwitch:
                    position += 4 + (4 * BitConverter.ToInt32(il, position));
                    break;
                default:
                    position += OperandSize(op.OperandType);
                    break;
            }
        }
    }

    private static int OperandSize(OperandType operand) => operand switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        _ => 4,
    };

    private static void AddMember(HashSet<Type> found, Module module, int token, Type[]? typeArgs, Type[]? methodArgs)
    {
        MemberInfo member;
        try
        {
            member = module.ResolveMember(token, typeArgs, methodArgs)!;
        }
        catch (Exception e) when (e is ArgumentException or BadImageFormatException or TypeLoadException or MissingMemberException)
        {
            return;
        }

        switch (member)
        {
            case Type t:
                Add(found, t);
                break;
            case FieldInfo f:
                Add(found, f.DeclaringType);
                Add(found, f.FieldType);
                break;
            case MethodBase m:
                Add(found, m.DeclaringType);
                AddMethod(found, m);
                break;
        }
    }

    private static void AddMethod(HashSet<Type> found, MethodBase method)
    {
        if (method is MethodInfo info)
        {
            Add(found, info.ReturnType);
        }

        if (method.IsGenericMethod)
        {
            foreach (var argument in method.GetGenericArguments())
            {
                Add(found, argument);
            }
        }

        foreach (var parameter in method.GetParameters())
        {
            Add(found, parameter.ParameterType);
        }
    }

    // Unwraps arrays, references, pointers and generic arguments (Task<HttpClient>, Func<SshClient>…).
    private static void Add(HashSet<Type> found, Type? type)
    {
        if (type is null || type.IsGenericParameter)
        {
            return;
        }

        if (type.HasElementType)
        {
            Add(found, type.GetElementType());
            return;
        }

        if (!found.Add(type) || !type.IsGenericType)
        {
            return;
        }

        foreach (var argument in type.GetGenericArguments())
        {
            Add(found, argument);
        }
    }

    // HTTP transport used only in a method body, with no field or parameter.
    private static class BodyOnlyProbe
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Probe()
        {
            using var client = new HttpClient();
            return client.DefaultRequestHeaders.Count();
        }
    }
}
