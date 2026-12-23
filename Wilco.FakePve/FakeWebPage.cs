using System.Net;
using System.Text;

namespace Wilco.FakePve;

/// <summary>Small HTML page of the fake services (web interfaces of Semaphore and Uptime Kuma opened by the client page links).</summary>
internal static class FakeWebPage
{
    public static string List(string service, string title, IEnumerable<string> items)
    {
        var lines = new StringBuilder();
        foreach (var item in items)
            lines.Append("<li>").Append(WebUtility.HtmlEncode(item)).Append("</li>");
        return $$"""
                <!doctype html>
                <html lang="fr">
                <head><meta charset="utf-8"><title>{{WebUtility.HtmlEncode(service)}}</title>
                <style>body{font-family:system-ui,sans-serif;margin:3rem;color:#1f2937}h1{font-size:1.4rem}</style>
                </head>
                <body>
                <h1>{{WebUtility.HtmlEncode(service)}} (démonstration)</h1>
                <p>{{WebUtility.HtmlEncode(title)}}</p>
                <ul>{{lines}}</ul>
                </body>
                </html>
                """;
    }
}
