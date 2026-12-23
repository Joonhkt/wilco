using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Common calls of the integration tests (formerly copied into each class): read the data of a successful response, follow a job
///     until a condition, wait for a condition without a fixed pause.
/// </summary>
internal static class ApiCalls
{
    /// <summary>Successful GET (HTTP and <see cref="ApiResponse{T}.Success" />): its data.</summary>
    public static async Task<T> GetDataAsync<T>(this HttpClient client, string url)
    {
        var body = await client.GetFromJsonAsync<ApiResponse<T>>(url, ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"GET {url} : {body?.Error?.Message}");
        return body!.Data!;
    }

    /// <summary>Successful POST of a JSON body: its data.</summary>
    public static async Task<T> PostDataAsync<T>(this HttpClient client, string url, object body)
    {
        using var response = await client.PostAsJsonAsync(url, body, ApiFactory.Json);
        return await DataOfAsync<T>(response, "POST", url);
    }

    /// <summary>Successful POST without body: its data.</summary>
    public static async Task<T> PostDataAsync<T>(this HttpClient client, string url)
    {
        using var response = await client.PostAsync(url, null);
        return await DataOfAsync<T>(response, "POST", url);
    }

    /// <summary>
    ///     Rereads the job until <paramref name="done" /> (by default: finished). Past <paramref name="seconds" />, the test fails naming the
    ///     state and the steps of the job.
    /// </summary>
    public static async Task<JobDto> WaitJobAsync(this HttpClient client, string id, int seconds, Func<JobDto, bool>? done = null)
    {
        var job = await PollJobAsync(client, id, seconds, done);
        if (!(done ?? Finished)(job))
            Assert.Fail($"Le job {id} n'est pas fini à temps : {job.State}, {Steps(job)}");
        return job;
    }

    /// <summary>
    ///     Rereads the job until <paramref name="done" /> (by default: finished); past <paramref name="seconds" />, returns the last state read
    ///     (the test then compares it to what it expects).
    /// </summary>
    public static async Task<JobDto> PollJobAsync(this HttpClient client, string id, int seconds, Func<JobDto, bool>? done = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            var job = (await client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{id}", ApiFactory.Json))!.Data!;
            if ((done ?? Finished)(job) || DateTime.UtcNow > deadline)
                return job;
            await Task.Delay(100);
        }
    }

    /// <summary>Waits for a condition reread every 100 ms, instead of a fixed pause; past the delay, the test fails.</summary>
    public static async Task WaitUntilAsync(Func<Task<bool>> condition, int seconds = 15, string because = "Condition non atteinte à temps")
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
                return;
            await Task.Delay(100);
        }

        Assert.Fail(because);
    }

    private static bool Finished(JobDto job) => job.IsFinished;

    private static string Steps(JobDto job) => string.Join(" ; ", job.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}"));

    private static async Task<T> DataOfAsync<T>(HttpResponseMessage response, string method, string url)
    {
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{method} {url} : {(int)response.StatusCode} {body?.Error?.Message}");
        return body!.Data!;
    }
}
