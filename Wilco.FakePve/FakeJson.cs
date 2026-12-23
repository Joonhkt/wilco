using System.Text.Encodings.Web;
using System.Text.Json;

namespace Wilco.FakePve;

/// <summary>JSON of the fake Semaphore, Guacamole and Uptime Kuma: compact, accents as is (like Go and Node, which do not escape them).</summary>
internal static class FakeJson
{
    public static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
