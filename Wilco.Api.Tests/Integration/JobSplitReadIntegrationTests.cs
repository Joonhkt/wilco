using System.Data.Common;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>The lists of jobs read the steps in a second query: a job that starts between the two must neither fail the list nor empty its steps.</summary>
[TestFixture]
public sealed class JobSplitReadIntegrationTests
{
    private static JobDto Job(string id, DateTimeOffset startedAt) => new()
    {
        Id = id, Tool = ToolIds.Onboot, Title = id, DatacenterId = "dc", DatacenterName = "dc", RequestedBy = "u@example.com", StartedAt = startedAt,
        State = JobState.Running, Steps = [new JobStepDto { Index = 0, Label = "a", State = JobState.Running }, new JobStepDto { Index = 1, Label = "b", State = JobState.Pending }]
    };

    [TestCase("recent")]
    [TestCase("page")]
    [TestCase("unfinished")]
    public async Task Read_WhenAJobStartsBetweenTheTwoQueries_ShouldKeepTheStepsOfTheOthers(string list)
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        await factory.ResetAsync();
        var contexts = factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        var audit = factory.Services.GetRequiredService<IAuditRepository>();
        var jobs = new JobRepository(contexts, audit);
        // The server starts jobs of its own: these are the most recent ones, whatever it does.
        var now = DateTimeOffset.UtcNow.AddHours(1);
        string[] own = ["older", "newer", "between"];
        await jobs.SaveAsync(Job("older", now.AddMinutes(-3)), CancellationToken.None);
        await jobs.SaveAsync(Job("newer", now.AddMinutes(-2)), CancellationToken.None);

        var options = new DbContextOptionsBuilder<WilcoDbContext>();
        await using (var db = await contexts.CreateDbContextAsync())
            WilcoDbContextOptions.Configure(options, db.Database.GetConnectionString()!);
        var between = new Between(() => jobs.SaveAsync(Job("between", now.AddMinutes(-1)), CancellationToken.None));
        options.AddInterceptors(between);
        var read = new JobRepository(new Contexts(options.Options), audit);

        var rows = list switch
        {
            "recent" => (await read.GetRecentAsync(2, CancellationToken.None)).Select(j => (j.Id, Count: j.Steps.Count)).ToList(),
            "page" => (await read.SearchAsync(new JobQuery { Page = 1, PageSize = 2 }, CancellationToken.None)).Items.Select(j => (j.Id, Count: j.StepCount)).ToList(),
            _ => (await read.GetUnfinishedAsync(now, CancellationToken.None)).Where(j => own.Contains(j.Id)).Select(j => (j.Id, Count: j.Steps.Count)).ToList()
        };

        TestContext.Out.WriteLine(string.Join(" ; ", rows.Select(r => $"{r.Id} : {r.Count} step(s)")));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(between.Acted, Is.True, "the job did start between the two queries");
            Assert.That(rows.Select(r => r.Id), Is.EquivalentTo(new[] { "older", "newer" }));
            Assert.That(rows.Select(r => r.Count), Is.All.EqualTo(2), "steps of each job");
        }
    }

    private sealed class Contexts(DbContextOptions<WilcoDbContext> options) : IDbContextFactory<WilcoDbContext>
    {
        public WilcoDbContext CreateDbContext() => new(options);
    }

    private sealed class Between(Func<Task> act) : DbCommandInterceptor
    {
        private int _Done;

        public bool Acted { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("JOIN job_steps", StringComparison.Ordinal) && Interlocked.Exchange(ref _Done, 1) == 0)
            {
                Acted = true;
                await act();
            }
            return result;
        }
    }
}
