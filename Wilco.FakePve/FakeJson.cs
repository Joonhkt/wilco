using System.Text.Encodings.Web;
using System.Text.Json;

namespace Wilco.FakePve;

/// <summary>JSON of the fake Semaphore, Guacamole and Uptime Kuma: compact, accents as is (like Go and Node, which do not escape them).</summary>
internal static class FakeJson
{
    public static readonly JsonSerializerOptions Options = Frozen(new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    /// <summary>JSON of the fake Proxmox: names as written.</summary>
    public static readonly JsonSerializerOptions Proxmox = Frozen(new() { PropertyNamingPolicy = null });

    /// <summary>Options complete before their first use: ASP.NET otherwise completes them at the first answer, and two answers at once make one fail.</summary>
    private static JsonSerializerOptions Frozen(JsonSerializerOptions options)
    {
        options.MakeReadOnly(true);
        return options;
    }
}
