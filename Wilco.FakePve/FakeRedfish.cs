using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Account expected by the fake management boards and duration of their tasks (FAKEPVE_REDFISH_USER, FAKEPVE_REDFISH_PASSWORD,
///     FAKEPVE_REDFISH_TASK_MS variables).
/// </summary>
public sealed record FakeRedfishOptions
{
    public string User { get; init; } = "wilco";
    public string Password { get; init; } = "demo-redfish";

    /// <summary>Duration of a task (download and installation of a firmware, application at reboot): short in the tests.</summary>
    public TimeSpan TaskDuration { get; init; } = TimeSpan.FromSeconds(8);

    public static FakeRedfishOptions FromEnvironment() => new()
    {
        User = Env("FAKEPVE_REDFISH_USER") ?? "wilco",
        Password = Env("FAKEPVE_REDFISH_PASSWORD") ?? "demo-redfish",
        TaskDuration = TimeSpan.FromMilliseconds(int.TryParse(Env("FAKEPVE_REDFISH_TASK_MS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms)
            ? Math.Clamp(ms, 10, 600_000)
            : 8000)
    };

    private static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
}

/// <summary>
///     A fake management board: flavour (Dell iDRAC, HPE iLO), power, firmware inventory, tasks. Everything is read and
///     written under its lock.
/// </summary>
public sealed class FakeBmc
{
    internal FakeBmc(string key, bool hpe)
    {
        Key = key;
        Hpe = hpe;
        Firmwares = hpe
            ?
            [
                new FakeFirmware("1", "iLO 5", "2.78 Apr 28 2023"),
                new FakeFirmware("2", "System ROM", "U46 v2.80 (10/27/2023)"),
                new FakeFirmware("3", "HPE Smart Array P408i-a SR Gen10", "5.61"),
                new FakeFirmware("4", "HPE Ethernet 10/25Gb 2-port 640SFP28 Adapter", "1.2932.0"),
                new FakeFirmware("5", "800GB 12G SAS SSD", "HPD8"),
                new FakeFirmware("6", "Server Platform Services (SPS) Firmware", "4.1.4.804") { Updateable = false }
            ]
            :
            [
                new FakeFirmware("Installed-159-2.19.1", "BIOS", "2.19.1"),
                new FakeFirmware("Previous-159-2.15.0", "BIOS", "2.15.0"),
                new FakeFirmware("Installed-25227-7.10.30.00", "Integrated Dell Remote Access Controller", "7.10.30.00"),
                new FakeFirmware("Installed-101548-52.26.0-5179", "PERC H755 Front", "52.26.0-5179"),
                new FakeFirmware("Installed-108255-22.5.7", "Broadcom Adv. Dual 25Gb Ethernet", "22.5.7"),
                new FakeFirmware("Installed-104390-J004__Disk.Bay.0", "Disk 0 in Backplane 1 of RAID Controller in Slot 1", "J004"),
                new FakeFirmware("Installed-104390-J004__Disk.Bay.1", "Disk 1 in Backplane 1 of RAID Controller in Slot 1", "J004")
            ];
    }

    public string Key { get; }

    /// <summary>HPE iLO (Systems/1); otherwise Dell iDRAC (Systems/System.Embedded.1).</summary>
    public bool Hpe { get; }

    public string SystemId => Hpe ? "1" : "System.Embedded.1";
    public string PowerState { get; set; } = "On";

    /// <summary>Tests: number of Reset actions that the board refuses for a moment (503), without doing anything.</summary>
    public int RefusedResets { get; set; }

    public List<FakeFirmware> Firmwares { get; }
    public List<FakeRedfishTask> Tasks { get; } = [];

    /// <summary>Actions received ("Reset On", "SimpleUpdate http://…"), for the tests.</summary>
    public List<string> Actions { get; } = [];

    internal Lock Lock { get; } = new();
}

/// <summary>A firmware of the inventory of a fake board.</summary>
public sealed class FakeFirmware(string id, string name, string version)
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Version { get; set; } = version;
    public bool Updateable { get; init; } = true;
}

/// <summary>Task of a fake board (SimpleUpdate): targeted firmwares, image version, waiting for a reboot, failure.</summary>
public sealed class FakeRedfishTask(string id, IReadOnlyList<FakeFirmware> targets, string version, bool needsReset, string? failure, DateTimeOffset started)
{
    public string Id { get; } = id;
    public IReadOnlyList<FakeFirmware> Targets { get; } = targets;
    public string Version { get; } = version;
    public bool NeedsReset { get; } = needsReset;
    public string? Failure { get; } = failure;
    public DateTimeOffset Started { get; } = started;

    /// <summary>Reboot received while waiting: the application begins.</summary>
    public DateTimeOffset? ResetAt { get; set; }

    public bool Applied { get; set; }
}

/// <summary>Fake management boards, created on the first request: one per host ("idrac-1.example.com") or per address prefix ("/pve-node-01").</summary>
public sealed class FakeRedfishState
{
    private readonly Dictionary<string, FakeBmc> _Bmcs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _Lock = new();
    private int _NextTask = 1000;

    /// <summary>Board of a key; a name starting with "ilo" or "lyon" plays an iLO (HPE), the others an iDRAC (Dell).</summary>
    public FakeBmc Get(string key)
    {
        lock (_Lock)
        {
            if (!_Bmcs.TryGetValue(key, out var bmc))
            {
                bmc = new FakeBmc(key, key.StartsWith("ilo", StringComparison.OrdinalIgnoreCase) || key.StartsWith("lyon", StringComparison.OrdinalIgnoreCase));
                _Bmcs[key] = bmc;
            }

            return bmc;
        }
    }

    internal string NextTaskId(bool hpe)
    {
        lock (_Lock)
        {
            var n = _NextTask++;
            return hpe ? n.ToString(CultureInfo.InvariantCulture) : $"JID_{n:000000000000}";
        }
    }
}

/// <summary>
///     Fake Redfish (DMTF) of the management boards, in the real format: root, Systems/{id} (PowerState, ComputerSystem.Reset action), Managers,
///     UpdateService (FirmwareInventory, SimpleUpdate action → 202 and Location of a task), TaskService/Tasks/{id} (TaskState, PercentComplete,
///     Messages; BIOS, controllers, disks and network "Pending" with ResetRequired until the reboot), errors { error,
///     @Message.ExtendedInfo }, Basic authentication. One board per host (/redfish/v1/…) or per prefix (/{carte}/redfish/v1/…). An image
///     whose name contains "absent" fails (Exception).
/// </summary>
public static partial class FakeRedfishApi
{
    private const string Root = "/redfish/v1";

    [GeneratedRegex(@"\d+(?:\.\d+)+")]
    private static partial Regex Version();

    public static void Map(WebApplication app, FakeRedfishState state, FakeRedfishOptions options)
    {
        app.Map("/redfish/v1/{**path}", (HttpContext http, string? path) => HandleAsync(http, state.Get(http.Request.Host.Host), path, options, state));
        app.Map("/{bmc}/redfish/v1/{**path}", (HttpContext http, string bmc, string? path) => HandleAsync(http, state.Get(bmc), path, options, state));
    }

    private static async Task<IResult> HandleAsync(HttpContext http, FakeBmc bmc, string? path, FakeRedfishOptions options, FakeRedfishState state)
    {
        if (!Authorized(http.Request, options))
        {
            http.Response.Headers.WWWAuthenticate = "Basic realm=\"RedfishService\"";
            return Error(401, "Base.1.12.InsufficientPrivilege", "There are insufficient privileges for the account or credentials associated with the current session to perform the requested operation.");
        }

        var segments = (path ?? "").Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var method = http.Request.Method;
        JsonObject? body = null;
        if (HttpMethods.IsPost(method))
        {
            try
            {
                body = JsonNode.Parse(await new StreamReader(http.Request.Body, Encoding.UTF8).ReadToEndAsync()) as JsonObject;
            }
            catch (System.Text.Json.JsonException)
            {
                return Error(400, "Base.1.12.MalformedJSON", "The request body submitted was malformed JSON and could not be parsed by the receiving service.");
            }
        }

        lock (bmc.Lock)
        {
            Progress(bmc, options);
            return (method, segments) switch
            {
                ("GET", []) => Json(ServiceRoot(bmc)),
                ("GET", ["Systems"]) => Json(Collection("/Systems", "Computer System Collection", [bmc.SystemId])),
                ("GET", ["Systems", var id]) when id == bmc.SystemId => Json(SystemResource(bmc)),
                ("POST", ["Systems", var id, "Actions", "ComputerSystem.Reset"]) when id == bmc.SystemId => Reset(bmc, body),
                ("GET", ["Chassis"]) => Json(Collection("/Chassis", "Chassis Collection", [bmc.SystemId])),
                ("GET", ["Chassis", var id]) when id == bmc.SystemId => Json(ChassisResource(bmc)),
                ("GET", ["Chassis", var id, "Power"]) when id == bmc.SystemId => Json(PowerResource(bmc)),
                ("GET", ["Systems", var id, "Memory"]) when id == bmc.SystemId => Json(Collection($"/Systems/{id}/Memory", "Memory Module Collection",
                    [.. Dimms(bmc).Select(d => d.Id)])),
                ("GET", ["Systems", var id, "Memory", var dimm]) when id == bmc.SystemId && Dimms(bmc).FirstOrDefault(d => d.Id == dimm) is { } module =>
                    Json(MemoryResource(bmc, module)),
                ("GET", ["Systems", var id, "Storage"]) when id == bmc.SystemId => Json(Collection($"/Systems/{id}/Storage", "Storage Collection", [StorageId(bmc)])),
                ("GET", ["Systems", var id, "Storage", var storage]) when id == bmc.SystemId && storage == StorageId(bmc) => Json(StorageResource(bmc)),
                ("GET", ["Systems", var id, "Storage", "Drives", var drive]) when id == bmc.SystemId && Drives(bmc).FirstOrDefault(d => d.Id == drive) is { } found =>
                    Json(DriveResource(bmc, found)),
                ("GET", ["Managers"]) => Json(Collection("/Managers", "Manager Collection", [Manager(bmc)])),
                ("GET", ["Managers", var id]) when id == Manager(bmc) => Json(new JsonObject
                {
                    ["@odata.id"] = $"{Root}/Managers/{id}", ["Id"] = id, ["Name"] = "Manager", ["ManagerType"] = "BMC",
                    ["FirmwareVersion"] = bmc.Firmwares[bmc.Hpe ? 0 : 2].Version, ["LogServices"] = Link($"/Managers/{id}/LogServices")
                }),
                ("GET", ["Managers", var id, "LogServices"]) when id == Manager(bmc) => Json(Collection($"/Managers/{id}/LogServices", "Log Service Collection",
                    [bmc.Hpe ? "IEL" : "Sel"])),
                ("GET", ["Managers", var id, "LogServices", var log]) when id == Manager(bmc) && log == (bmc.Hpe ? "IEL" : "Sel") => Json(new JsonObject
                {
                    ["@odata.id"] = $"{Root}/Managers/{id}/LogServices/{log}", ["Id"] = log, ["Name"] = "Event Log", ["Entries"] = Link($"/Managers/{id}/LogServices/{log}/Entries")
                }),
                ("GET", ["Managers", var id, "LogServices", var log, "Entries"]) when id == Manager(bmc) && log == (bmc.Hpe ? "IEL" : "Sel") =>
                    Json(LogEntries($"/Managers/{id}/LogServices/{log}/Entries")),
                ("GET", ["UpdateService"]) => Json(UpdateService()),
                ("GET", ["UpdateService", "FirmwareInventory"]) => Json(Collection("/UpdateService/FirmwareInventory", "Firmware Inventory Collection",
                    [.. bmc.Firmwares.Select(f => f.Id)])),
                ("GET", ["UpdateService", "FirmwareInventory", var id]) when bmc.Firmwares.FirstOrDefault(f => f.Id == id) is { } firmware => Json(Firmware(firmware)),
                ("POST", ["UpdateService", "Actions", "UpdateService.SimpleUpdate"]) => SimpleUpdate(bmc, body, state),
                ("POST", ["Dell", "Managers", "iDRAC.Embedded.1", "DellLCService", "Actions", "DellLCService.ExportServerScreenShot"]) when !bmc.Hpe => ScreenShot(bmc, body),
                ("GET", ["TaskService"]) => Json(new JsonObject
                {
                    ["@odata.id"] = $"{Root}/TaskService", ["Id"] = "TaskService", ["Name"] = "Task Service", ["ServiceEnabled"] = true,
                    ["Tasks"] = Link("/TaskService/Tasks")
                }),
                ("GET", ["TaskService", "Tasks"]) => Json(Collection("/TaskService/Tasks", "Task Collection", [.. bmc.Tasks.Select(t => t.Id)])),
                ("GET", ["TaskService", "Tasks", var id]) when bmc.Tasks.FirstOrDefault(t => t.Id == id) is { } task => Json(TaskResource(task, options)),
                ("GET", _) => Error(404, "Base.1.12.ResourceNotFound", $"The requested resource of type at URI '{http.Request.Path}' was not found."),
                _ => Error(405, "Base.1.12.OperationNotAllowed", "The HTTP method is not allowed on this resource.")
            };
        }
    }

    private static bool Authorized(HttpRequest request, FakeRedfishOptions options)
    {
        var header = request.Headers.Authorization.ToString();
        if (!header.StartsWith("Basic ", StringComparison.Ordinal))
            return false;
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(header[6..])) == $"{options.User}:{options.Password}";
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string Manager(FakeBmc bmc) => bmc.Hpe ? "1" : "iDRAC.Embedded.1";

    private static JsonObject Link(string path) => new() { ["@odata.id"] = Root + path };

    private static JsonObject ServiceRoot(FakeBmc bmc) => new()
    {
        ["@odata.id"] = Root, ["@odata.type"] = "#ServiceRoot.v1_15_0.ServiceRoot", ["Id"] = "RootService", ["Name"] = "Root Service",
        ["RedfishVersion"] = "1.17.0", ["Vendor"] = bmc.Hpe ? "HPE" : "Dell", ["Product"] = bmc.Hpe ? "ProLiant DL380 Gen10" : "Integrated Dell Remote Access Controller",
        ["Systems"] = Link("/Systems"), ["Chassis"] = Link("/Chassis"), ["Managers"] = Link("/Managers"), ["UpdateService"] = Link("/UpdateService"), ["TaskService"] = Link("/TaskService")
    };

    /// <summary>Sample log (LogEntry, most recent first like an iDRAC): power cut, reboot, temperature, memory.</summary>
    private static JsonObject LogEntries(string path)
    {
        (int Minutes, string Severity, string Message)[] sample =
        [
            (120, "Warning", "A correctable memory error has occurred in DIMM A2."),
            (24 * 60, "Warning", "The system inlet temperature is greater than the upper warning threshold."),
            (3 * 24 * 60 - 2, "OK", "The system was powered on."),
            (3 * 24 * 60, "Critical", "The power input for power supply 1 is lost.")
        ];
        var members = new JsonArray();
        for (var i = 0; i < sample.Length; i++)
            members.Add(new JsonObject
            {
                ["@odata.id"] = $"{Root}{path}/{sample.Length - i}", ["Id"] = $"{sample.Length - i}", ["EntryType"] = "SEL", ["Severity"] = sample[i].Severity,
                ["Message"] = sample[i].Message, ["Created"] = DateTimeOffset.UtcNow.AddMinutes(-sample[i].Minutes).ToString("yyyy-MM-dd'T'HH:mm:ssK", System.Globalization.CultureInfo.InvariantCulture)
            });
        return new JsonObject { ["@odata.id"] = Root + path, ["Name"] = "Log Entry Collection", ["Members"] = members, ["Members@odata.count"] = sample.Length };
    }

    private static JsonObject Collection(string path, string name, IReadOnlyList<string> ids)
    {
        var members = new JsonArray();
        foreach (var id in ids)
            members.Add(Link($"{path}/{id}"));
        return new JsonObject { ["@odata.id"] = Root + path, ["Name"] = name, ["Members"] = members, ["Members@odata.count"] = ids.Count };
    }

    private static JsonObject ChassisResource(FakeBmc bmc) => new()
    {
        ["@odata.id"] = $"{Root}/Chassis/{bmc.SystemId}", ["@odata.type"] = "#Chassis.v1_21_0.Chassis", ["Id"] = bmc.SystemId, ["Name"] = "Computer System Chassis",
        ["ChassisType"] = "RackMount", ["Power"] = Link($"/Chassis/{bmc.SystemId}/Power")
    };

    /// <summary>Power consumption in the real format (Power.v1_5): two 800 W (Dell) or 500 W (HPE) units, 310 W instantaneous, average and peak over the board's 60-minute window.</summary>
    private static JsonObject PowerResource(FakeBmc bmc)
    {
        var supplyWatts = bmc.Hpe ? 500 : 800;
        var supplies = new JsonArray();
        foreach (var n in new[] { 1, 2 })
            supplies.Add(new JsonObject { ["MemberId"] = $"{n - 1}", ["Name"] = $"PS{n} Status", ["PowerCapacityWatts"] = supplyWatts, ["Status"] = new JsonObject { ["State"] = "Enabled", ["Health"] = "OK" } });
        return new JsonObject
        {
            ["@odata.id"] = $"{Root}/Chassis/{bmc.SystemId}/Power", ["@odata.type"] = "#Power.v1_5_0.Power", ["Id"] = "Power", ["Name"] = "Power",
            ["PowerControl"] = new JsonArray(new JsonObject
            {
                ["MemberId"] = "0", ["Name"] = "System Power Control", ["PowerConsumedWatts"] = 310, ["PowerCapacityWatts"] = supplyWatts,
                ["PowerMetrics"] = new JsonObject { ["IntervalInMin"] = 60, ["MinConsumedWatts"] = 240, ["AverageConsumedWatts"] = 285, ["MaxConsumedWatts"] = 395 }
            }),
            ["PowerSupplies"] = supplies
        };
    }

    private static JsonObject SystemResource(FakeBmc bmc) => new()
    {
        ["@odata.id"] = $"{Root}/Systems/{bmc.SystemId}", ["@odata.type"] = "#ComputerSystem.v1_20_0.ComputerSystem", ["Id"] = bmc.SystemId,
        ["Name"] = "System", ["Manufacturer"] = bmc.Hpe ? "HPE" : "Dell Inc.", ["Model"] = bmc.Hpe ? "ProLiant DL380 Gen10" : "PowerEdge R650",
        ["SerialNumber"] = bmc.Hpe ? "CZ2D1F0ABC" : "7XK2QH3", ["PowerState"] = bmc.PowerState,
        ["Memory"] = Link($"/Systems/{bmc.SystemId}/Memory"), ["Storage"] = Link($"/Systems/{bmc.SystemId}/Storage"),
        ["BiosVersion"] = bmc.Firmwares[bmc.Hpe ? 1 : 0].Version,
        ["Actions"] = new JsonObject
        {
            ["#ComputerSystem.Reset"] = new JsonObject
            {
                ["target"] = $"{Root}/Systems/{bmc.SystemId}/Actions/ComputerSystem.Reset",
                ["ResetType@Redfish.AllowableValues"] = new JsonArray("On", "ForceOff", "ForceRestart", "GracefulRestart", "GracefulShutdown", "PushPowerButton", "Nmi", "PowerCycle")
            }
        }
    };

    /// <summary>A memory module: slot, capacity (MiB), type, speed (MT/s); an empty slot is "Absent".</summary>
    private sealed record FakeDimm(string Id, long? CapacityMiB, bool Present);

    /// <summary>Eight 32 GiB modules (Dell: DDR4 at 3200 MT/s) or 16 GiB ones (HPE: DDR4 at 2933 MT/s), two empty slots.</summary>
    private static IReadOnlyList<FakeDimm> Dimms(FakeBmc bmc) =>
    [
        .. Enumerable.Range(1, 8).Select(n => new FakeDimm(bmc.Hpe ? $"proc1dimm{n}" : $"DIMM.Socket.A{n}", bmc.Hpe ? 16384 : 32768, true)),
        .. Enumerable.Range(9, 2).Select(n => new FakeDimm(bmc.Hpe ? $"proc1dimm{n}" : $"DIMM.Socket.A{n}", null, false))
    ];

    private static JsonObject MemoryResource(FakeBmc bmc, FakeDimm dimm)
    {
        var resource = new JsonObject
        {
            ["@odata.id"] = $"{Root}/Systems/{bmc.SystemId}/Memory/{dimm.Id}", ["@odata.type"] = "#Memory.v1_7_1.Memory", ["Id"] = dimm.Id, ["Name"] = dimm.Id,
            ["Status"] = new JsonObject { ["State"] = dimm.Present ? "Enabled" : "Absent", ["Health"] = dimm.Present ? "OK" : null }
        };
        if (dimm.Present)
        {
            resource["CapacityMiB"] = dimm.CapacityMiB;
            resource["MemoryDeviceType"] = "DDR4";
            resource["OperatingSpeedMhz"] = bmc.Hpe ? 2933 : 3200;
            resource["Manufacturer"] = bmc.Hpe ? "HPE" : "Samsung";
        }

        return resource;
    }

    private static string StorageId(FakeBmc bmc) => bmc.Hpe ? "DE00A000" : "RAID.Slot.1-1";

    /// <summary>Disk of the fake board: identifier, model, protocol (SATA, SAS, NVMe), media, capacity (bytes).</summary>
    private sealed record FakeDrive(string Id, string Model, string Protocol, string Media, long Bytes);

    /// <summary>The models of the Proxmox fake disks: two SSDs (SATA on Dell, SAS on HPE) and one NVMe.</summary>
    private static IReadOnlyList<FakeDrive> Drives(FakeBmc bmc) =>
    [
        new("Disk.Bay.0", "SAMSUNG MZ7LH480HAHQ-00005", bmc.Hpe ? "SAS" : "SATA", "SSD", 480_103_981_056),
        new("Disk.Bay.1", "SAMSUNG MZ7LH480HAHQ-00005", bmc.Hpe ? "SAS" : "SATA", "SSD", 480_103_981_056),
        new("Disk.Bay.2", "Micron_7450_MTFDKBA960TFR", "NVMe", "SSD", 960_197_124_096)
    ];

    private static JsonObject StorageResource(FakeBmc bmc)
    {
        var drives = new JsonArray();
        foreach (var drive in Drives(bmc))
            drives.Add(Link($"/Systems/{bmc.SystemId}/Storage/Drives/{drive.Id}"));
        return new JsonObject
        {
            ["@odata.id"] = $"{Root}/Systems/{bmc.SystemId}/Storage/{StorageId(bmc)}", ["@odata.type"] = "#Storage.v1_13_0.Storage", ["Id"] = StorageId(bmc),
            ["Name"] = bmc.Hpe ? "HPE Smart Array P408i-a SR Gen10" : "PERC H755 Front", ["Drives"] = drives, ["Drives@odata.count"] = drives.Count
        };
    }

    private static JsonObject DriveResource(FakeBmc bmc, FakeDrive drive) => new()
    {
        ["@odata.id"] = $"{Root}/Systems/{bmc.SystemId}/Storage/Drives/{drive.Id}", ["@odata.type"] = "#Drive.v1_14_0.Drive", ["Id"] = drive.Id, ["Name"] = drive.Id,
        ["Model"] = drive.Model, ["Protocol"] = drive.Protocol, ["MediaType"] = drive.Media, ["CapacityBytes"] = drive.Bytes,
        ["Status"] = new JsonObject { ["State"] = "Enabled", ["Health"] = "OK" }
    };

    private static JsonObject UpdateService() => new()
    {
        ["@odata.id"] = $"{Root}/UpdateService", ["@odata.type"] = "#UpdateService.v1_11_0.UpdateService", ["Id"] = "UpdateService", ["Name"] = "Update Service",
        ["ServiceEnabled"] = true, ["FirmwareInventory"] = Link("/UpdateService/FirmwareInventory"),
        ["Actions"] = new JsonObject
        {
            ["#UpdateService.SimpleUpdate"] = new JsonObject
            {
                ["target"] = $"{Root}/UpdateService/Actions/UpdateService.SimpleUpdate",
                ["TransferProtocol@Redfish.AllowableValues"] = new JsonArray("HTTP", "HTTPS")
            }
        }
    };

    private static JsonObject Firmware(FakeFirmware firmware) => new()
    {
        ["@odata.id"] = $"{Root}/UpdateService/FirmwareInventory/{firmware.Id}", ["@odata.type"] = "#SoftwareInventory.v1_9_0.SoftwareInventory",
        ["Id"] = firmware.Id, ["Name"] = firmware.Name, ["Version"] = firmware.Version, ["Updateable"] = firmware.Updateable,
        ["Status"] = new JsonObject { ["State"] = firmware.Id.StartsWith("Previous", StringComparison.Ordinal) ? "StandbyOffline" : "Enabled", ["Health"] = "OK" }
    };

    /// <summary>Server screen (Dell OEM action, iDRAC 9): a small fixed boot console, as base64 PNG (ServerScreenShotFile).</summary>
    private static IResult ScreenShot(FakeBmc bmc, JsonObject? body)
    {
        var type = body?["FileType"]?.GetValue<string>();
        bmc.Actions.Add($"ExportServerScreenShot {type}");
        if (type != "ServerScreenShot")
            return Error(400, "Base.1.12.PropertyValueNotInList", $"The value '{type}' for the property FileType is not in the list of acceptable values.");
        return Json(new JsonObject
        {
            ["@Message.ExtendedInfo"] = new JsonArray(new JsonObject { ["Message"] = "Successfully completed the operation.", ["MessageId"] = "IDRAC.2.9.SYS413" }),
            ["ServerScreenShotFile"] = ScreenPng
        });
    }

    /// <summary>Dummy boot console (320 × 180, PNG).</summary>
    private const string ScreenPng =
        "iVBORw0KGgoAAAANSUhEUgAAAUAAAAC0CAIAAABqhmJGAAADMUlEQVR42u3dwXHjMBBFQQXmSByiI3EQDsYBSBcWCWD+THft0QZBSO8yWyi/XgAAAAAAAAA09/PJ1+/3/X/vy17awyUr1nzqWat//tR7VTu33PcSsIAFLGABC1jAAhawgAUsYAELWMAAAAAA0IEpdIWp6c5nTTjPrGm8gAUsYAELWMACFrCABSxgAQtYwAIGAAAAgA56TKET7wmnT3ET1995hvefJWABC1jAAhawgAUsYAELWMACFrCAAQAAACDJ2Wnhiv1MmNym7LPr/xrc/14JWMACFrCABSxgAQtYwAIWsIAFLGAAAAAA6Cb3PvDVdZ56buIEtdq7V/4sVuxNwAIWsIAFLGABC1jAAhawgAUsYAEDAAAAQH+5U+j0CfNTa1ZYZ/X5p+9ZwAIWsIAFLGABC1jAAhawgAUsYAEDAAAAQH89ptDTJsbO4ez95P37F7CABSxgAQtYwAIWsIAFLGBfXOcwPmAAAAAAKC9rCn3ndyuvuWIPiXurPKkuOkkWsIAFLGABC1jAAhawgAUsYAELeErAAAAAAFDenHutq/e8Yv3EPZv8b51OC1jAAhawgAUsYAELWMACFrCABTwlYAAAAAAoL/c+584JpHObcz5n30XAAhawgAUsYAELWMACFrCABSxgAQMAAABAqo/DsbJ/mSFlyrriHU+9S+UJcIVzfvY8BSxgAQtYwAIWsIAFLGABC1jAAhYwAAAAAKTqMYVOWTPlXe7swee7dcIsYAELWMACFrCABSxgAQtYwAIW8JSAAQAAAKC83MlqtbuynSark89h5+8K2BfXOQhYwL64zkHAAhawgAXsi+scBAwAAAAAfdS/D3z156fd9a12j/fUOhXe/cCEWcACFrCABSxgAQtYwAIWsIAFLOApAQMAAABAefWn0J3uqXa6Oz3tMzr7LAELWMACFrCARSVgAQvYswQsYAGPDxgAAAAAysuaQqffGb66Zsp7dT3Ds88SsIAFLGABC1jAAhawgAUsYAELWMAAAAAAkKTHFHrn5HD1z++c9KZ/Fl3fS8ACFrCABSxgAQtYwAIWsIAFLGABv/l7Y7AHMQQMAgYEDAgYAAAe8g8VST+1Pc9FtwAAAABJRU5ErkJggg==";

    /// <summary>Host powered on, off, rebooted: a reboot (or a power on) starts the application of the pending updates.</summary>
    private static IResult Reset(FakeBmc bmc, JsonObject? body)
    {
        var type = body?["ResetType"]?.GetValue<string>();
        if (bmc.RefusedResets > 0)
        {
            bmc.RefusedResets--;
            return Error(503, "Base.1.12.ServiceTemporarilyUnavailable", "The service is temporarily unavailable. Retry in 30 seconds.");
        }

        bmc.Actions.Add($"Reset {type}");
        switch (type)
        {
            case "On" when bmc.PowerState == "On":
                return Error(409, "Base.1.12.ActionNotSupported", "Server is already powered ON.");
            case "On" or "PushPowerButton" when bmc.PowerState == "Off":
                bmc.PowerState = "On";
                StartApplying(bmc);
                return Results.NoContent();
            case "ForceOff" or "GracefulShutdown" or "PushPowerButton":
                bmc.PowerState = "Off";
                return Results.NoContent();
            case "ForceRestart" or "GracefulRestart" or "PowerCycle" or "Nmi":
                if (bmc.PowerState == "Off")
                    return Error(409, "Base.1.12.ActionNotSupported", "Server is already powered OFF.");
                StartApplying(bmc);
                return Results.NoContent();
            default:
                return Error(400, "Base.1.12.ActionParameterValueNotInList", $"The value '{type}' for the parameter ResetType in the action ComputerSystem.Reset is not in the list of acceptable values.");
        }
    }

    private static void StartApplying(FakeBmc bmc)
    {
        foreach (var task in bmc.Tasks.Where(t => t.NeedsReset && t.ResetAt is null && t.Failure is null))
            task.ResetAt = DateTimeOffset.UtcNow;
    }

    private static IResult SimpleUpdate(FakeBmc bmc, JsonObject? body, FakeRedfishState state)
    {
        var image = body?["ImageURI"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(image) || !Uri.TryCreate(image, UriKind.Absolute, out var uri))
            return Error(400, "Base.1.12.PropertyMissing", "The property ImageURI is a required property and must be included in the request.");
        var file = uri.Segments.LastOrDefault() ?? "";
        var version = Version().Matches(file).LastOrDefault()?.Value;
        if (version is null)
            return Error(400, "Base.1.12.PropertyValueFormatError", $"The value '{image}' for the property ImageURI is not a firmware image.");
        var ids = body?["Targets"] is JsonArray targets ? targets.Select(t => t?.GetValue<string>()).OfType<string>().Select(t => t.TrimEnd('/').Split('/')[^1]).ToList() : [];
        var aimed = bmc.Firmwares.Where(f => ids.Contains(f.Id, StringComparer.Ordinal)).ToList();
        if (aimed.Count == 0)
            return Error(400, "Base.1.12.PropertyMissing", "The property Targets is a required property and must be included in the request.");
        if (aimed.Any(f => !f.Updateable))
            return Error(400, "Base.1.12.ActionNotSupported", $"The component {aimed.First(f => !f.Updateable).Name} cannot be updated.");
        // The board firmware applies on its own; BIOS, controllers, disks and network wait for the host reboot.
        var needsReset = aimed.Any(f => !(f.Name.Contains("Remote Access", StringComparison.OrdinalIgnoreCase) || f.Name.StartsWith("iLO", StringComparison.Ordinal)));
        var failure = file.Contains("absent", StringComparison.OrdinalIgnoreCase) ? $"Unable to transfer image {file}: file not found (HTTP 404)." : null;
        var task = new FakeRedfishTask(state.NextTaskId(bmc.Hpe), aimed, version, needsReset, failure, DateTimeOffset.UtcNow);
        bmc.Tasks.Add(task);
        bmc.Actions.Add($"SimpleUpdate {image}");
        return new LocationResult($"{Root}/TaskService/Tasks/{task.Id}");
    }

    /// <summary>Applies the versions of the tasks that have completed (installed, or applied after the reboot).</summary>
    private static void Progress(FakeBmc bmc, FakeRedfishOptions options)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var task in bmc.Tasks.Where(t => !t.Applied && t.Failure is null))
        {
            var done = task.NeedsReset ? task.ResetAt is { } reset && now - reset >= options.TaskDuration : now - task.Started >= options.TaskDuration;
            if (!done)
                continue;
            foreach (var firmware in task.Targets)
                firmware.Version = task.Version;
            task.Applied = true;
        }
    }

    private static JsonObject TaskResource(FakeRedfishTask task, FakeRedfishOptions options)
    {
        var elapsed = DateTimeOffset.UtcNow - task.Started;
        var downloaded = elapsed >= options.TaskDuration;
        var (state, percent, id, message) = task switch
        {
            { Failure: { } failure } when downloaded => ("Exception", 100, "Base.1.12.GeneralError", failure),
            { Applied: true } => ("Completed", 100, "Base.1.12.Success", "The update completed successfully."),
            { NeedsReset: true, ResetAt: not null } => ("Running", 90, "Update.1.1.ApplyingUpdate", "Applying the update at system restart."),
            { NeedsReset: true } when downloaded => ("Pending", 100, "Base.1.12.ResetRequired",
                "In order to complete the operation, a component reset is required with the Reset action URI and ResetType."),
            _ => ("Running", (int)Math.Min(99, elapsed / options.TaskDuration * 100), "Update.1.1.TransferringToComponent", "Downloading and verifying the image.")
        };
        return new JsonObject
        {
            ["@odata.id"] = $"{Root}/TaskService/Tasks/{task.Id}", ["@odata.type"] = "#Task.v1_7_0.Task", ["Id"] = task.Id, ["Name"] = "Firmware Update",
            ["TaskState"] = state, ["TaskStatus"] = state == "Exception" ? "Critical" : "OK", ["PercentComplete"] = percent,
            ["StartTime"] = task.Started.ToString("o", CultureInfo.InvariantCulture),
            ["Messages"] = new JsonArray(new JsonObject { ["MessageId"] = id, ["Message"] = message })
        };
    }

    private static IResult Json(JsonObject body) => Results.Text(body.ToJsonString(), "application/json; charset=utf-8");

    /// <summary>Redfish error in the real format: { "error": { code, message, @Message.ExtendedInfo } }.</summary>
    private static IResult Error(int status, string messageId, string message) => Results.Text(new JsonObject
    {
        ["error"] = new JsonObject
        {
            ["code"] = messageId, ["message"] = message,
            ["@Message.ExtendedInfo"] = new JsonArray(new JsonObject { ["MessageId"] = messageId, ["Message"] = message, ["Severity"] = "Warning" })
        }
    }.ToJsonString(), "application/json; charset=utf-8", statusCode: status);

    /// <summary>202 Accepted, Location of the task monitor, empty body (like an iDRAC).</summary>
    private sealed class LocationResult(string location) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = StatusCodes.Status202Accepted;
            httpContext.Response.Headers.Location = location;
            return Task.CompletedTask;
        }
    }
}
