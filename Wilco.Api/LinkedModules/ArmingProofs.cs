using System.Security.Cryptography;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Contrats.Modules;

namespace Wilco.Api.LinkedModules;

/// <summary>
///     What the core tells a module that leaves the arming to it: one random identifier for each arming of a person and each place, or for each order that
///     opens root, taken back when the person disarms. In memory, like the arming itself.
/// </summary>
internal sealed class ArmingProofs(ModuleLinks links, IArmingService arming, PlaceClasses classes, TimeProvider time,
    ILogger<ArmingProofs> logger) : IHostedService
{
    /// <summary>Changes that one arming covers on one place, for the module.</summary>
    internal const int MostOrders = 100;

    // A module takes 25 hours at most.
    private static readonly TimeSpan _Longest = TimeSpan.FromHours(24);
    private static readonly TimeSpan _Once = TimeSpan.FromMinutes(5);
    private readonly Lock _Lock = new();
    private readonly List<Given> _Given = [];

    private sealed record Given(string Who, string Module, DateTimeOffset Until, By By, Proof.Armed Proof)
    {
        public int Left { get; set; } = Proof.Count;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (arming is ArmingService service)
            service.Disarmed += Disarmed;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (arming is ArmingService service)
            service.Disarmed -= Disarmed;
        return Task.CompletedTask;
    }

    /// <summary>In the run of a schedule, under its own approval: nobody signs, and a disarm takes nothing back.</summary>
    public bool IsScheduledRun => arming.IsScheduledRun;

    /// <summary>Is this person armed on production?</summary>
    public async Task<bool> IsArmedAsync(AppUser user, CancellationToken ct) => IsArmed(user, [await classes.AnyAsync(ct)]);

    /// <summary>Is this person armed to link this record to a place of this class?</summary>
    public async Task<bool> IsArmedToLinkAsync(AppUser user, string kind, string record, Protection place, CancellationToken ct) =>
        IsArmed(user, await classes.ToLinkAsync(kind, record, place, ct));

    /// <summary>
    ///     For one change under the arming of this person. What opens root, and what an API key asks for, gets an identifier of its own.
    ///     Null: not armed, or armed for <see cref="MostOrders" /> changes already made: they arm again.
    /// </summary>
    public async Task<Proof.Armed?> TakeAsync(AppUser user, By by, Question question, CancellationToken ct)
    {
        var groups = await classes.ToArmAsync(question, ct);
        if (!IsArmed(user, groups))
            return null;
        var (module, place, isRoot) = (question.Target.Module, question.Target.Place, question.Target.Function.Root);
        if (arming.IsScheduledRun)
            return Once(by, place);
        var now = time.GetUtcNow();
        // A test is always armed. The arming that ends first ends the order.
        var ends = groups.Where(g => g.Any(IsProduction)).Select(g => g.Where(IsProduction).Max(d => arming.Status(user.ArmingId, d).ArmedUntil)).ToList();
        // Not the person's own arming (that of a job, or of one approved action): this one change.
        if (ends.Contains(null) || ends.Min() is not { } until || until <= now)
            return Once(by, place);
        lock (_Lock)
        {
            _Given.RemoveAll(g => g.Proof.End <= now.ToUnixTimeSeconds());
            var count = isRoot || by.Key is not null ? 1 : MostOrders;
            var given = count == 1 ? null
                : _Given.Find(g => (g.Who, g.Module, g.Until, g.By, g.Proof.Place, g.Proof.Count) == (user.ArmingId, module, until, by, place, count));
            if (given is null)
                _Given.Add(given = new Given(user.ArmingId, module, until, by, New(by, place, count, until < now + _Longest ? until : now + _Longest)));
            return given.Left-- > 0 ? given.Proof : null;
        }
    }

    private bool IsArmed(AppUser user, IReadOnlyList<IReadOnlyList<DatacenterRecord>> groups) =>
        groups.All(g => ProductionArmingRules.IsArmed(g, d => d.Protection, d => arming.IsArmed(user.ArmingId, d)));

    private static bool IsProduction(DatacenterRecord server) => server.Protection == DatacenterProtection.Production;

    /// <summary>For the one change that the core just let through.</summary>
    public Proof.Armed Once(By by, string place) => New(by, place, 1, time.GetUtcNow() + _Once);

    private static Proof.Armed New(By by, string place, int count, DateTimeOffset end) =>
        new(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), by.Id, by.Job, place, count, end.ToUnixTimeSeconds());

    private void Disarmed(string who, string datacenter)
    {
        List<Given> given;
        lock (_Lock)
        {
            given = _Given.FindAll(g => g.Who == who);
            _Given.RemoveAll(g => g.Who == who);
        }

        foreach (var one in given)
            _ = RevokeAsync(one);
    }

    private async Task RevokeAsync(Given given)
    {
        try
        {
            await links.Hub.RevokeAsync(given.Module, given.Proof, given.By);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Module {Module}: arming not taken back yet", given.Module);
        }
    }
}
