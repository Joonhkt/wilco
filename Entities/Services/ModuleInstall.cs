using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

public enum ModuleMode
{
    /// <summary>The Docker module creates the stack on one of its hosts.</summary>
    Automatic,

    /// <summary>A person pastes the commands.</summary>
    ByHand,

    /// <summary>The same on another network: the flows come first.</summary>
    Remote
}

public enum ModuleStep
{
    Product,
    Where,
    Flows,
    Command,
    Check,
    Accept,
    Secrets,
    Test
}

public sealed class ModulePlaceEntry
{
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public ModuleProtection Protection { get; set; } = ModuleProtection.Production;

    /// <summary>Settings of the product, a JSON object: its account, its fingerprint; never a secret.</summary>
    public string More { get; set; } = "";
}

/// <summary>What the administrator types to install a module.</summary>
public sealed class ModuleInstallForm
{
    public ModuleMode Mode { get; set; }

    /// <summary>Product picked on the page; null: made by somebody else.</summary>
    public string? Picked { get; set; }

    public string? Replaces { get; set; }
    public string Name { get; set; } = "";

    /// <summary>Image with its digest: for a module made by somebody else, or a product without a released image.</summary>
    public string Image { get; set; } = "";

    public string Server { get; set; } = "";
    public string ServerAddress { get; set; } = "";

    /// <summary>Docker place that writes the file, and that installs it in the automatic mode.</summary>
    public string? DockerPlace { get; set; }

    public List<ModulePlaceEntry> Places { get; } = [new()];
}

/// <summary>Answer of <c>module.file</c>: the exact file, its digest, the flows and the steps.</summary>
public sealed record ModulePlan
{
    public string Stack { get; init; } = "";
    public string Compose { get; init; } = "";
    public string? Settings { get; init; }
    public string Digest { get; init; } = "";
    public IReadOnlyList<ModulePlanFlow> Flows { get; init; } = [];
    public IReadOnlyList<ModulePlanStep> Steps { get; init; } = [];
}

/// <summary>Flow of the plan: its key is <c>core</c>, <c>product</c> or <c>registry</c>.</summary>
public sealed record ModulePlanFlow(string Key, string To);

/// <summary>Step of the plan, with the command to paste on the server of the module when there is one.</summary>
public sealed record ModulePlanStep(string Key, string? Command = null);

public enum ModuleFlowState
{
    Open,
    Blocked,

    /// <summary>Not tried yet by the module.</summary>
    Untried,

    /// <summary>Opens after the acceptance.</summary>
    Later
}

/// <summary>Flow to open: its key is that of the plan, or <c>web</c>; <c>Place</c> is the identifier of the place that it reaches.</summary>
public sealed record ModuleFlow(string Key, string To, string Address, string Port, string Why, string? Place = null);

/// <summary>Installation of a module: what is asked of the Docker module, and how its plan is shown.</summary>
public static partial class ModuleInstall
{
    public const string FileFunction = "module.file";
    public const string InstallFunction = "module.install";
    public const string RestartFunction = "module.restart";

    /// <summary>The Docker module knows no image for this product.</summary>
    public const string NotReleased = "not-released";

    private const string SecretStep = "secrets";
    private const int NameMax = 40;
    private const int ServerMax = 80;
    private static readonly string[] _OwnFields = ["id", "label", "protection", "address"];
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotPlain();

    [GeneratedRegex(@"^[a-z0-9]+(?:[.-][a-z0-9]+)*\z")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._/:-]*@sha256:[0-9a-f]{64}\z")]
    private static partial Regex ImageWithDigest();

    public static IReadOnlyList<ModuleStep> Steps(ModuleMode mode) => mode == ModuleMode.Remote
        ? Enum.GetValues<ModuleStep>()
        : [ModuleStep.Product, ModuleStep.Where, ModuleStep.Accept, ModuleStep.Secrets, ModuleStep.Test];

    public static string Label(ModuleStep step) => step switch
    {
        ModuleStep.Product => T("Produit"),
        ModuleStep.Where => T("Où"),
        ModuleStep.Flows => T("Flux"),
        ModuleStep.Command => T("Commande"),
        ModuleStep.Check => T("Vérifier"),
        ModuleStep.Accept => T("Accepter"),
        ModuleStep.Secrets => T("Secrets"),
        _ => T("Test")
    };

    /// <summary>Plain identifier made of a name: "Proxy Lyon 01" gives <c>proxy-lyon-01</c>.</summary>
    public static string Slug(string name)
    {
        var bare = string.Concat(name.ToLowerInvariant().Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
        var slug = NotPlain().Replace(bare, "-").Trim('-');
        return slug.Length > NameMax ? slug[..NameMax].TrimEnd('-') : slug;
    }

    /// <summary>Service of a module in its compose file: that of wilco for the three that come with it, its own for the others.</summary>
    public static string ComposeService(ModuleDto module)
    {
        var name = Slug(module.Name);
        // Another one of these products may have been added by hand: it has another name.
        return module is { Picked: "proxmox" or "pbs" or "docker", DockerPlace: null } && module.Picked == name ? $"module-{name}" : "module";
    }

    /// <summary>The whole line to paste on the server of the module. Its container is found by its label: wilco knows neither the folder nor the project.</summary>
    public static string OnServer(ModuleDto module, string command)
    {
        var label = ComposeService(module) is var service && service == "module" ? $"wilco.module={Slug(module.Name)}" : $"com.docker.compose.service={service}";
        var container = $"$(docker ps -qf label={label})";
        // The program of somebody else may have another name.
        var program = module.Picked is null ? $"$(docker inspect -f '{{{{.Path}}}}' {container})" : "wilco-module";
        return $"docker exec -it {container} {program} {command}";
    }

    /// <summary>Docker places able to write the file of a module, and to install it if <paramref name="install" />.</summary>
    public static IReadOnlyList<(ModuleDto Module, ModulePlaceDto Place)> DockerPlaces(IEnumerable<ModuleDto> modules, bool install) =>
    [
        .. modules.Where(m => m.State == ModuleState.Reachable && ModuleRules.Accepted(m).Any(f => f.Name == FileFunction)
                                                              && (!install || ModuleRules.Accepted(m).Any(f => f.Name == InstallFunction)))
            .SelectMany(m => m.Places.Select(p => (m, p)))
    ];

    /// <summary>Faults of the form, by field (<c>name</c>, <c>place-0-address</c>).</summary>
    public static IReadOnlyDictionary<string, string> Faults(ModuleInstallForm form, bool needsImage)
    {
        var faults = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Slug(form.Name).Length == 0)
            faults["name"] = T("Donnez un nom au module.");
        if (needsImage && !ImageWithDigest().IsMatch(form.Image.Trim()))
            faults["image"] = T("Image attendue avec son empreinte : nom@sha256: puis 64 chiffres hexadécimaux.");
        if (form.Mode == ModuleMode.Automatic)
        {
            if (form.DockerPlace is null)
                faults["docker"] = T("Choisissez un hôte Docker.");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(form.Server))
                faults["server"] = T("Donnez le nom du serveur.");
            else if (form.Server.Trim().Length > ServerMax)
                faults["server"] = T("{0} caractères au plus.", ServerMax);
            if (form.Mode == ModuleMode.Remote && string.IsNullOrWhiteSpace(form.ServerAddress))
                faults["server-address"] = T("Donnez l'adresse du serveur.");
        }

        var ids = form.Places.ConvertAll(p => Slug(p.Name));
        for (var i = 0; i < ids.Count; i++)
        {
            if (ids[i].Length == 0)
                faults[$"place-{i}-name"] = T("Donnez un nom.");
            else if (ids.IndexOf(ids[i]) < i)
                faults[$"place-{i}-name"] = T("Ce nom est déjà pris.");
            if (string.IsNullOrWhiteSpace(form.Places[i].Address))
                faults[$"place-{i}-address"] = T("Donnez une adresse.");
            if (Fields(form.Places[i].More) is null)
                faults[$"place-{i}-more"] = T("Un objet JSON est attendu, sans {0}.", string.Join(", ", _OwnFields));
        }

        return faults;
    }

    /// <summary>Settings of the product; null: not a JSON object, or a field that the form already has.</summary>
    private static JsonObject? Fields(string more)
    {
        if (string.IsNullOrWhiteSpace(more))
            return [];
        try
        {
            return JsonNode.Parse(more) is JsonObject fields && !fields.Any(f => _OwnFields.Contains(f.Key, StringComparer.OrdinalIgnoreCase)) ? fields : null;
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            // ArgumentException: the same field twice.
            return null;
        }
    }

    /// <summary>Places as the settings of the module write them, without a secret.</summary>
    public static string PlacesJson(ModuleInstallForm form)
    {
        var places = new JsonArray();
        foreach (var entry in form.Places)
        {
            var place = new JsonObject
            {
                ["id"] = Slug(entry.Name), ["label"] = entry.Name.Trim(),
                ["protection"] = entry.Protection == ModuleProtection.Test ? "test" : "production", ["address"] = entry.Address.Trim()
            };
            foreach (var (name, value) in Fields(entry.More) ?? [])
                place[name] = value?.DeepClone();
            places.Add(place);
        }

        return places.ToJsonString();
    }

    /// <summary><c>host:7424</c> of <c>wss://host:7424/tunnel</c>, as a module calls it; null: not set.</summary>
    public static string? Tunnel(string? core) =>
        Uri.TryCreate(core, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? $"{uri.IdnHost.BracketedIfIpv6()}:{uri.Port}" : null;

    private static string BracketedIfIpv6(this string host) => host.Contains(':', StringComparison.Ordinal) && !host.StartsWith('[') ? $"[{host}]" : host;

    /// <summary>Read of the file, the flows and the steps, before anything is created.</summary>
    public static ModuleCallRequest FileCall(ModuleInstallForm form, string place, string core, string authority)
    {
        var arguments = Arguments(form, core, authority);
        arguments["mode"] = Json(form.Mode switch
        {
            ModuleMode.Automatic => "automatic",
            ModuleMode.ByHand => "by-hand",
            _ => "remote"
        });
        return new ModuleCallRequest { Place = place, Function = FileFunction, Arguments = arguments };
    }

    /// <summary>Creation of the stack: exactly the plan that was shown.</summary>
    public static ModuleCallRequest InstallCall(ModuleInstallForm form, string place, string core, string authority, ModulePlan plan, string token)
    {
        var arguments = Arguments(form, core, authority);
        arguments["digest"] = Json(plan.Digest);
        arguments["token"] = Json(token);
        return new ModuleCallRequest { Place = place, Function = InstallFunction, Arguments = arguments };
    }

    /// <summary>Restart of the container that the Docker module created.</summary>
    public static ModuleCallRequest RestartCall(ModuleDto module) => new()
    {
        Place = module.DockerPlace ?? "", Function = RestartFunction,
        Arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["name"] = Json(Slug(module.Name)) }
    };

    private static Dictionary<string, JsonElement> Arguments(ModuleInstallForm form, string core, string authority)
    {
        var arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["name"] = Json(Slug(form.Name)), ["core"] = Json(core),
            ["authority"] = Json(authority.Replace(":", "", StringComparison.Ordinal).ToLowerInvariant()), ["places"] = Json(PlacesJson(form))
        };
        if (form.Image.Trim() is { Length: > 0 } image)
            arguments["image"] = Json(image);
        else
            arguments["product"] = Json(form.Picked ?? "");
        return arguments;
    }

    private static JsonElement Json(string text) => JsonSerializer.SerializeToElement(text);

    public static ModuleAddRequest Invitation(ModuleInstallForm form, string? dockerLabel) => new()
    {
        Name = form.Name.Trim(), Replaces = form.Replaces, Picked = form.Picked,
        Server = form.Mode == ModuleMode.Automatic ? dockerLabel : form.Server.Trim(),
        DockerPlace = form.Mode == ModuleMode.Automatic ? form.DockerPlace : null
    };

    /// <summary>Plan of an answer; null: another shape.</summary>
    public static ModulePlan? ReadPlan(JsonElement data)
    {
        try
        {
            return data.Deserialize<ModulePlan>(_Json) is { Digest.Length: > 0, Compose.Length: > 0 } plan ? plan : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>All that the network must let through, from the server of the module; <paramref name="web" />: during the installation only.</summary>
    public static IReadOnlyList<ModuleFlow> Flows(ModulePlan plan, ModuleInstallForm form, Uri web)
    {
        var flows = new List<ModuleFlow> { new("web", AppIdentity.Name, web.Host, web.Port.ToString(CultureInfo.InvariantCulture), T("l'installation seulement")) };
        // The products come in the order of the places.
        var next = 0;
        foreach (var flow in plan.Flows)
        {
            var cut = flow.To.LastIndexOf(':');
            var (host, port) = cut < 0 ? (flow.To, "") : (flow.To[..cut], flow.To[(cut + 1)..]);
            var place = flow.Key == "product" && next < form.Places.Count ? form.Places[next++] : null;
            flows.Add(flow.Key switch
            {
                "core" => new ModuleFlow(flow.Key, AppIdentity.Name, host, port, T("le lien avec {app}")),
                "product" => new ModuleFlow(flow.Key, place?.Name.Trim() ?? host, host, port, T("gérer {0}", ModuleName(form)), place is null ? null : Slug(place.Name)),
                "registry" => new ModuleFlow(flow.Key, host, host, port, T("télécharger le module")),
                _ => new ModuleFlow(flow.Key, host, host, port, "")
            });
        }

        return flows;
    }

    private static string ModuleName(ModuleInstallForm form) => form.Picked is null ? form.Name.Trim() : ModuleProducts.Of(form.Picked).Name;

    /// <summary>The module called through the web, from its image: these two pass. It says itself which places answer.</summary>
    public static ModuleFlowState State(ModuleFlow flow, ModuleInvitationStateDto? invitation) => flow.Key switch
    {
        "web" or "registry" => ModuleFlowState.Open,
        "core" => ModuleFlowState.Later,
        _ => flow.Place is { } place && invitation?.Reach.TryGetValue(place, out var reach) == true
            ? reach == ModuleReach.Up ? ModuleFlowState.Open : ModuleFlowState.Blocked
            : ModuleFlowState.Untried
    };

    /// <summary>A flow as a rule to give to whoever runs the firewall.</summary>
    public static string Rule(ModuleFlow flow, ModuleInstallForm form) =>
        $"TCP {form.Server.Trim()} ({form.ServerAddress.Trim()}) -> {flow.To} ({flow.Address}):{flow.Port}";

    public static IReadOnlyList<CsvColumn<ModuleFlow>> FlowColumns(ModuleInstallForm form) =>
    [
        new(T("De"), _ => form.Server.Trim()), new(T("Adresse de départ"), _ => form.ServerAddress.Trim()),
        new(T("Vers"), f => f.To), new(T("Adresse d'arrivée"), f => f.Address),
        new(T("Port"), f => $"TCP {f.Port}"), new(T("Pour"), f => f.Why)
    ];

    /// <summary>Commands of the steps before the acceptance, in order.</summary>
    public static IReadOnlyList<ModulePlanStep> Commands(ModulePlan plan) =>
        [.. plan.Steps.Where(s => s.Key != SecretStep && !string.IsNullOrWhiteSpace(s.Command))];

    public static string CommandTitle(string key) => key switch
    {
        "image" => T("Charger l'image"),
        "file" => T("Le fichier"),
        "check" => T("Vérifier les flux"),
        "enrol" => T("Relier le module"),
        "start" => T("Démarrer le module"),
        _ => T("La commande")
    };

    /// <summary>
    ///     Commands that keep the missing secrets of a place on the server of the module, one per secret; with <paramref name="plan" />, the folder
    ///     of the module comes with them. A name out of its form gives no command: it is pasted in a shell.
    /// </summary>
    public static IReadOnlyList<string> SecretCommands(ModulePlaceDto place, ModulePlan? plan)
    {
        if (place.Health is not ModuleHealthDto.NeedsSecret { Missing: { } missing } || !Identifier().IsMatch(place.Id))
            return [];
        var ask = $" secret set {place.Id} ";
        var line = plan?.Steps.FirstOrDefault(s => s.Key == SecretStep)?.Command?.Split('\n').FirstOrDefault(l => l.EndsWith(ask + "NAME", StringComparison.Ordinal));
        var start = line is null ? $"docker compose -f compose.yaml run --rm module{ask}" : line[..^"NAME".Length];
        return [.. missing.Where(name => Identifier().IsMatch(name)).Select(name => start + name)];
    }
}
