namespace Wilco.Api.Mcp;

/// <summary>Shared wait of the MCP tools (wait_task, creation of a lab): re-reads the state at a configured interval until the end or the limit.</summary>
internal static class McpWait
{
    /// <summary>Re-reads while <paramref name="running" /> says "running", up to <paramref name="limit" />; true if it is over, false if the limit is reached.</summary>
    public static async Task<bool> UntilDoneAsync(Func<Task<bool>> running, TimeProvider time, TimeSpan limit, TimeSpan poll, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(running);
        ArgumentNullException.ThrowIfNull(time);
        var deadline = time.GetUtcNow() + limit;
        while (await running())
        {
            if (time.GetUtcNow() >= deadline)
                return false;
            await Task.Delay(poll, time, ct);
        }

        return true;
    }
}
