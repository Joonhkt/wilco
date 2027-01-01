using System.Diagnostics;
using System.Text;
using Npgsql;

namespace Wilco.Api.Data;

/// <summary>PostgreSQL client tools of the image: the password and the TLS choice of the connection string go through their environment.</summary>
internal static class PostgresTools
{
    /// <summary>Starts a tool on the database of <paramref name="connection" />; null: a tool that only reads a file.</summary>
    public static Process Start(string tool, IEnumerable<string> arguments, NpgsqlConnectionStringBuilder? connection)
    {
        var info = new ProcessStartInfo(tool)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = new UTF8Encoding(false, throwOnInvalidBytes: true)
        };
        if (connection is not null)
        {
            info.ArgumentList.Add($"--host={connection.Host}");
            info.ArgumentList.Add($"--port={connection.Port}");
            info.ArgumentList.Add($"--username={connection.Username}");
            info.ArgumentList.Add($"--dbname={connection.Database}");
            foreach (var (name, value) in Environment(connection))
                info.Environment[name] = value;
        }

        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new InvalidOperationException($"{tool} introuvable");
    }

    /// <summary>Same TLS requirement as the API itself: a connection string that requires a checked server is not weakened by the tools.</summary>
    internal static IReadOnlyDictionary<string, string> Environment(NpgsqlConnectionStringBuilder connection)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PGPASSWORD"] = connection.Password ?? "",
            ["PGSSLMODE"] = connection.SslMode switch
            {
                SslMode.Disable => "disable",
                SslMode.Allow => "allow",
                SslMode.Require => "require",
                SslMode.VerifyCA => "verify-ca",
                SslMode.VerifyFull => "verify-full",
                _ => "prefer"
            }
        };
        if (!string.IsNullOrEmpty(connection.RootCertificate))
            values["PGSSLROOTCERT"] = connection.RootCertificate;
        else if (connection.SslMode == SslMode.VerifyFull)
            values["PGSSLROOTCERT"] = "system";
        if (!string.IsNullOrEmpty(connection.SslCertificate))
            values["PGSSLCERT"] = connection.SslCertificate;
        if (!string.IsNullOrEmpty(connection.SslKey))
            values["PGSSLKEY"] = connection.SslKey;
        return values;
    }

    public static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
    }

    public static string Trim(string text) => text.Length > 2000 ? text[..2000] : text.Trim();
}
