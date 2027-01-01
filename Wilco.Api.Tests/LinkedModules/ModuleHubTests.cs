using System.Text.Json;
using Entities.Models;
using Wilco.Api.LinkedModules;
using Wilco.Contrats.Modules;
using Told = Wilco.Api.LinkedModules.Received;
using static Wilco.Api.Tests.LinkedModules.ModuleHouse;

namespace Wilco.Api.Tests.LinkedModules;

/// <summary>Orders and answers of the modules (sections 6 and 10 of the contract of the core).</summary>
[TestFixture]
public sealed class ModuleHubTests
{
    private sealed class NotArmed(string about) : Exception(about);

    /// <summary>What the arming was asked, by a judge that refuses.</summary>
    private static async Task<string?> AskedAsync(ModuleHouse house, Wish wish, Func<Question, string> about)
    {
        try
        {
            await house.Hub.CallAsync(wish, question => throw new NotArmed(about(question)), CancellationToken.None);
            return null;
        }
        catch (NotArmed asked)
        {
            return asked.Message;
        }
    }

    [Test]
    public async Task CallAsync_WhenTheFunctionIsNotAccepted_ShouldNeverSendIt()
    {
        using var house = new ModuleHouse();
        var declared = Declaration("dns-1", Protection.Test);
        var (far, _) = await house.OpenAsync("dns", declared);
        Assert.That((await house.DnsAsync()).State, Is.EqualTo(ModuleState.AwaitsAcceptance));
        Assert.That(await RefusalOf(house.CallAsync("record.list")), Is.EqualTo(ModuleErrorCodes.NotAccepted));

        await house.AcceptAsync(With(AllOf(declared), "record.delete", null));

        Assert.That(await RefusalOf(house.CallAsync("record.delete")), Is.EqualTo(ModuleErrorCodes.NotAccepted));
        Assert.That(far.Received, Is.Zero);
        Assert.That((await house.DnsAsync()).Module.Waiting().Functions, Is.EqualTo(new[] { "record.delete" }));
    }

    [Test]
    public async Task OpenedAsync_WhenAFunctionChanged_ShouldMakeItWaitAndLetTheOthersGoOn()
    {
        var (house, _, _) = await ReadyAsync(Protection.Test);
        using var _ = house;
        var old = Declaration("dns-1", Protection.Test);
        var changed = Changed(old, 0, f => f with { Kind = Kind.Change });
        var (far, session) = await house.OpenAsync("dns", changed with { Functions = [.. changed.Functions.Take(2)] });

        Assert.That(await RefusalOf(house.CallAsync("record.list")), Is.EqualTo(ModuleErrorCodes.NotAccepted));
        var module = (await house.DnsAsync()).Module;
        Assert.That(module.StandingOf(module.Declared.Functions[0]), Is.EqualTo(ModuleStanding.Changed));
        Assert.That(await RefusalOf(house.AcceptAsync(AllOf(old))), Is.EqualTo(ModuleErrorCodes.DeclarationChanged), "signed before");
        var other = house.CallAsync("record.add");
        Assert.That(house.Hub.Answered(session, (await far.OrderAsync()).Number, Done()), Is.EqualTo(Told.Taken));
        Assert.That(await other, Is.TypeOf<Answer.Done>());

        // Not declared any more, then back: new again. The one that changed is back as it was: accepted.
        await house.OpenAsync("dns", old);
        Assert.That((await house.DnsAsync()).Module.Waiting().Functions, Is.EqualTo(new[] { "record.delete" }));
    }

    [Test]
    public async Task OpenedAsync_WhenThePlaceIsOfAnotherModule_ShouldRefuseAndSaySo()
    {
        var (house, _, _) = await ReadyAsync(Protection.Test);
        using var _ = house;
        Assert.That(await RefusalOf(house.OpenAsync("other", Declaration("dns-1", Protection.Test))), Is.EqualTo(ModuleErrorCodes.PlaceTaken));
        var other = await house.Hub.FindAsync("other", CancellationToken.None);
        Assert.That((other.State, other.Module.Declared.Places.Count, other.Module.LastError), Is.EqualTo((ModuleState.Unreachable, 0, "module-place-taken: dns-1")));

        // Free once its module is removed.
        await house.Hub.RemoveAsync("dns", CancellationToken.None);
        Assert.That(await RefusalOf(house.OpenAsync("other", Declaration("dns-1", Protection.Test))), Is.Null);
        Assert.That(house.Store.Modules, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Answered_WhenNotOnTheTunnelOfTheOrderOrOutOfItsShape_ShouldNeverReachTheCallerAsAnAnswer()
    {
        var (house, far, session) = await ReadyAsync(Protection.Test);
        using var _ = house;
        var (_, stranger) = await house.OpenAsync("other", Declaration("dns-2", Protection.Test));
        var call = house.CallAsync("record.list");
        var number = (await far.OrderAsync()).Number;
        var forged = Done("""{"forged":true}""");
        Assert.That(house.Hub.Answered(stranger, number, forged), Is.EqualTo(Told.Fault));
        Assert.That(house.Hub.Answered(stranger, "0", forged), Is.EqualTo(Told.Fault));
        Assert.That(house.Hub.Answered(stranger, number, forged), Is.EqualTo(Told.Cut));
        Assert.That(house.Hub.Answered(session, number, Done()), Is.EqualTo(Told.Taken));
        Assert.That(((Answer.Done)await call).Data.GetRawText(), Is.EqualTo("""{"ok":true}"""));

        call = house.CallAsync("record.list");
        Assert.That(house.Hub.Answered(session, (await far.OrderAsync(2)).Number, Done("[]")), Is.EqualTo(Told.Fault));
        Assert.That(await RefusalOf(call), Is.EqualTo(ModuleErrorCodes.BadAnswer));
    }

    [Test]
    public async Task CallAsync_WhenCutDuringAChange_ShouldAskForItsOutcomeAndNeverSendItAgain()
    {
        var (house, far, session) = await ReadyAsync(Protection.Test);
        using var _ = house;
        var change = house.CallAsync("record.add");
        var number = (await far.OrderAsync()).Number;
        await house.Hub.ClosedAsync(session, CancellationToken.None);
        var (again, reopened) = await house.OpenAsync("dns", Declaration("dns-1", Protection.Test));

        Assert.That((far.Received, again.Received), Is.EqualTo((1, 0)));
        Assert.That(again.Asked, Is.EqualTo(new[] { number }));
        Assert.That(house.Hub.Answered(session, number, Done()), Is.EqualTo(Told.Cut), "the old tunnel says nothing any more");
        Assert.That(house.Hub.Answered(reopened, number, Done()), Is.EqualTo(Told.Taken));
        Assert.That(await change, Is.TypeOf<Answer.Done>());
    }

    [TestCase("record.add", true)]
    [TestCase("record.list", false)]
    public async Task Answered_WhenNobodyWaitsAnyMore_ShouldTellTheOutcomeOfAChangeOnce(string function, bool isChange)
    {
        var (house, far, session) = await ReadyAsync(Protection.Test);
        using var _ = house;
        var told = new List<Answer?>();
        var call = house.CallAsync(Wish(function) with { Late = told.Add });
        var number = (await far.OrderAsync()).Number;
        await PassAsync(house, call, TimeSpan.FromMinutes(1));
        Assert.That(await RefusalOf(call), Is.EqualTo(isChange ? ModuleErrorCodes.OutcomeUnknown : ModuleErrorCodes.Unreachable));

        for (var i = 0; i < 2; i++)
            Assert.That(house.Hub.Answered(session, number, Done()), Is.EqualTo(Told.Taken));

        Assert.That(told, Has.Count.EqualTo(isChange ? 1 : 0));
    }

    [Test]
    public async Task CallAsync_WhenTheCallerLeavesDuringAChange_ShouldWaitForItsOutcome()
    {
        var (house, far, session) = await ReadyAsync(Protection.Test);
        using var _ = house;
        using var leaves = new CancellationTokenSource();
        var change = house.Hub.CallAsync(Wish("record.add"), _ => Task.FromResult<Proof?>(null), leaves.Token);
        var number = (await far.OrderAsync()).Number;
        await leaves.CancelAsync();
        house.Hub.Answered(session, number, Done());
        Assert.That(await change, Is.TypeOf<Answer.Done>());
    }

    [Test]
    public async Task FindAsync_WhenTheModuleIsCut_ShouldShowNothingOldAndSinceWhen()
    {
        var (house, far, session) = await ReadyAsync(Protection.Test);
        using var _ = house;
        var health = new Dictionary<string, Health> { ["dns-1"] = new Health.Down("refused\u202E") };
        Assert.That(house.Hub.ToldHealth(session, new AllHealth(health, ProofBy.Core)), Is.EqualTo(Told.Taken));
        var view = await house.DnsAsync();
        Assert.That((view.State, view.Health["dns-1"]), Is.EqualTo((ModuleState.Reachable, (Health)new Health.Down("refused"))));

        var read = house.CallAsync("record.list");
        await far.OrderAsync();
        house.Time.Advance(TimeSpan.FromSeconds(3));
        await house.Hub.ClosedAsync(session, CancellationToken.None);
        Assert.That(await RefusalOf(read), Is.EqualTo(ModuleErrorCodes.Unreachable));
        house.Time.Advance(TimeSpan.FromMinutes(3));
        foreach (var function in new[] { "record.list", "record.add" })
        {
            var refused = (await Assert.ThrowsAsync<ModuleRefusedException>(() => house.CallAsync(function)))!;
            Assert.That((refused.Code, refused.About, refused.Since), Is.EqualTo((ModuleErrorCodes.Unreachable, "Our DNS", (DateTimeOffset?)Start.AddSeconds(3))));
        }

        view = await house.Hub.HealthAsync("dns", CancellationToken.None);
        Assert.That((view.State, view.Health.Count, view.LastContact), Is.EqualTo((ModuleState.Unreachable, 0, (DateTimeOffset?)Start.AddSeconds(3))));
    }

    [Test]
    public async Task ToldHealth_WhenOfAPlaceOfAnother_ShouldBeAFault()
    {
        var (house, _, session) = await ReadyAsync(Protection.Test);
        using var _ = house;
        Assert.That(house.Hub.ToldHealth(session, new AllHealth(new Dictionary<string, Health> { ["dns-2"] = new Health.Up() }, ProofBy.Core)), Is.EqualTo(Told.Fault));
        Assert.That((await house.DnsAsync()).Health, Is.Empty);
    }

    [Test]
    public async Task HealthAsync_WhenTheModuleAnswers_ShouldWaitForItAndForgetTheOldOne()
    {
        var (house, _, session) = await ReadyAsync(Protection.Test);
        using var _ = house;
        house.Hub.ToldHealth(session, new AllHealth(new Dictionary<string, Health> { ["dns-1"] = new Health.Down("old") }, ProofBy.Core));
        var asked = house.Hub.HealthAsync("dns", CancellationToken.None);
        Assert.That(asked.IsCompleted, Is.False);
        house.Hub.ToldHealth(session, new AllHealth(new Dictionary<string, Health> { ["dns-1"] = new Health.Up("4.1") }, ProofBy.Core));
        Assert.That((await asked).Health["dns-1"], Is.EqualTo(new Health.Up("4.1")));

        var silent = house.Hub.HealthAsync("dns", CancellationToken.None);
        await PassAsync(house, silent, TimeSpan.FromSeconds(11));
        Assert.That((await silent).Health, Is.Empty);
    }

    [Test]
    public async Task CallAsync_WhenTheArmingRefusesOrTheFunctionChangesMeanwhile_ShouldSendNothing()
    {
        var (house, far, _) = await ReadyAsync(Protection.Production);
        using var _ = house;
        foreach (var name in new[] { "record.add", "record.delete" })
            Assert.That(await AskedAsync(house, Wish(name), q => $"{q.Target.Function.Name} {q.Target.Protection}"), Is.EqualTo($"{name} Production"));

        var changed = Changed(Declaration("dns-1", Protection.Production), 1, f => f with { Seconds = 6 });
        var meanwhile = house.Hub.CallAsync(Wish("record.add"), async _ =>
        {
            await house.OpenAsync("dns", changed);
            return null;
        }, CancellationToken.None);
        Assert.That(await RefusalOf(meanwhile), Is.EqualTo(ModuleErrorCodes.NotAccepted));

        // Still accepted, but as another kind than the one that was judged.
        await house.AcceptAsync(AllOf(changed));
        var raised = house.Hub.CallAsync(Wish("record.add"), async _ =>
        {
            await house.AcceptAsync(With(AllOf(changed), "record.add", y => y with { Kind = Kind.Danger }));
            return null;
        }, CancellationToken.None);
        Assert.That(await RefusalOf(raised), Is.EqualTo(ModuleErrorCodes.DeclarationChanged));
        Assert.That(far.Received, Is.Zero);
    }

    [Test]
    public async Task CallAsync_WhenBadArgumentsOrTooManyOrders_ShouldRefuseBeforeTheArming()
    {
        var (house, far, _) = await ReadyAsync(Protection.Test);
        using var _ = house;
        var wrong = Wish("record.add") with { Arguments = new Dictionary<string, JsonElement> { ["path"] = Json("\"/etc\"") } };
        Assert.That(await RefusalOf(AskedAsync(house, wrong, _ => "asked for nothing")), Is.EqualTo(ModuleErrorCodes.BadArgument));

        var calls = Enumerable.Range(0, ModuleHub.MostInFlight).Select(_ => house.CallAsync("record.list")).ToList();
        await far.OrderAsync(calls.Count);
        Assert.That(await RefusalOf(house.CallAsync("record.list")), Is.EqualTo(ModuleErrorCodes.Busy));

        // Nobody waits for them any more: they take no place.
        await PassAsync(house, Task.WhenAll(calls), TimeSpan.FromMinutes(1));
        Assert.That(await RefusalOf(Task.WhenAny(calls).Unwrap()), Is.EqualTo(ModuleErrorCodes.Unreachable));
        var next = house.CallAsync("record.list");
        Assert.That((await far.OrderAsync(calls.Count + 1)).Function, Is.EqualTo("record.list"));
        Assert.That(next.IsCompleted, Is.False);
    }

    [Test]
    public async Task InvitedModule_WhenNotLinkedYet_ShouldDoNothingAndLeaveWithItsToken()
    {
        using var house = new ModuleHouse();
        var hub = house.Hub;
        var end = Start + TimeSpan.FromHours(1);
        await hub.ChangeAsync(registry => registry.Invite("new", "New", new Origin(null, "", null), end, null), CancellationToken.None);
        Assert.That((await hub.FindAsync("new", CancellationToken.None)).State, Is.EqualTo(ModuleState.Invited));
        Assert.That(await RefusalOf(hub.LinkAsync("new", "new-1", Acceptance.Nothing, CancellationToken.None)), Is.EqualTo(ModuleErrorCodes.NotWaiting));
        var declared = Declaration("dns-1", Protection.Test);
        await hub.ChangeAsync(registry => registry.Propose("new", "request-1", declared), CancellationToken.None);
        Assert.That((await hub.FindAsync("new", CancellationToken.None)).State, Is.EqualTo(ModuleState.AwaitsLink));
        Assert.That(await RefusalOf(house.OpenAsync("new", declared)), Is.EqualTo(ModuleErrorCodes.NotWaiting));
        Assert.That(await RefusalOf(house.CallAsync("record.list")), Is.EqualTo(ModuleErrorCodes.UnknownPlace));

        // Taken by another module meanwhile.
        await house.OpenAsync("dns", declared);
        Assert.That(await RefusalOf(hub.LinkAsync("new", "new-1", AllOf(declared, "request-1"), CancellationToken.None)), Is.EqualTo(ModuleErrorCodes.PlaceTaken));
        house.Time.Advance(TimeSpan.FromHours(1));
        Assert.That(await hub.AllAsync(CancellationToken.None), Has.Count.EqualTo(2));
    }

    [Test]
    public async Task Kind_WhenRaised_ShouldNeverBeLowered()
    {
        var (house, far, _) = await ReadyAsync(Protection.Production);
        using var _ = house;
        var declared = Declaration("dns-1", Protection.Production);
        Assert.That(await RefusalOf(house.AcceptAsync(With(AllOf(declared), "record.delete", y => y with { Kind = Kind.Change }))),
            Is.EqualTo(ModuleErrorCodes.KindLowered));
        // A read that counts as a change: it is judged.
        await house.AcceptAsync(With(AllOf(declared), "record.list", y => y with { Kind = Kind.Change }));
        Assert.That(await AskedAsync(house, Wish("record.list"), q => q.Target.Function.Kind.ToString()), Is.EqualTo("Change"));
        Assert.That(far.Received, Is.Zero);

        // An update says that the deletion is a read, after a version without it.
        await house.OpenAsync("dns", declared with { Functions = [.. declared.Functions.Take(2)] });
        var understated = Changed(declared, 2, f => f with { Kind = Kind.Read, Version = 2 });
        await house.OpenAsync("dns", understated);
        var module = (await house.DnsAsync()).Module;
        Assert.That((module.StandingOf(understated.Functions[2]), module.FloorOf(understated.Functions[2]).Kind), Is.EqualTo((ModuleStanding.New, Kind.Danger)));
        Assert.That(await RefusalOf(house.AcceptAsync(AllOf(understated))), Is.EqualTo(ModuleErrorCodes.KindLowered));
        await house.AcceptAsync(With(With(AllOf(understated), "record.delete", y => y with { Kind = Kind.Danger }), "record.list", y => y with { Kind = Kind.Change }));
        Assert.That(await AskedAsync(house, Wish("record.delete"), q => q.Target.Function.Kind.ToString()), Is.EqualTo("Danger"));
    }

    [Test]
    public async Task IsTicked_WhenADangerIsNew_ShouldBeFalse()
    {
        using var house = new ModuleHouse();
        var declared = Declaration("dns-1", Protection.Test);
        await house.OpenAsync("dns", declared);
        async Task<bool[]> TickedAsync() => (await house.DnsAsync()).Module is var module ? [.. module.Declared.Functions.Select(module.IsTicked)] : [];
        Assert.That(await TickedAsync(), Is.EqualTo(new[] { true, true, false }));
        await house.AcceptAsync(AllOf(declared));
        Assert.That(await TickedAsync(), Is.EqualTo(new[] { true, true, true }), "accepted already");
    }

    [Test]
    public async Task Refuse_WhenAFunctionWaits_ShouldTakeItOutUntilItChanges()
    {
        var (house, _, _) = await ReadyAsync(Protection.Test);
        using var _ = house;
        var declared = Declaration("dns-1", Protection.Test);
        Task RefuseAsync() => house.Hub.ChangeAsync(registry =>
            registry.Refuse("dns", new Dictionary<string, string> { ["record.list"] = Digests.OfFunction(declared.Functions[0]) }), CancellationToken.None);
        async Task<(ModuleStanding, int)> StandingAsync() =>
            (await house.DnsAsync()).Module is var module ? (module.StandingOf(module.Declared.Functions[0]), module.Waiting().Functions.Count) : default;
        Assert.That(await RefusalOf(RefuseAsync()), Is.EqualTo(ModuleErrorCodes.NotWaiting), "takes nothing away");

        declared = Changed(declared, 0, f => f with { Version = 2 });
        await house.OpenAsync("dns", declared);
        Assert.That(await StandingAsync(), Is.EqualTo((ModuleStanding.Changed, 1)));
        await RefuseAsync();
        Assert.That(await StandingAsync(), Is.EqualTo((ModuleStanding.Refused, 0)));
        Assert.That((await house.DnsAsync()).Module is var left && left.IsTicked(left.Declared.Functions[0]), Is.False, "never offered ticked again");
        Assert.That(await RefusalOf(house.CallAsync("record.list")), Is.EqualTo(ModuleErrorCodes.NotAccepted));
        await house.OpenAsync("dns", Changed(declared, 0, f => f with { Version = 3 }));
        Assert.That(await StandingAsync(), Is.EqualTo((ModuleStanding.Changed, 1)));
    }

    [TestCase(Protection.Production, "Armed Signed Signed")]
    [TestCase(Protection.Test, "Free Free Signed")]
    public async Task Arming_WhenAChangeIsAsked_ShouldFollowItsKindItsRootAndItsPlace(Protection protection, string expected)
    {
        var (house, _, _) = await ReadyAsync(protection);
        using var _ = house;
        await house.AcceptAsync(With(AllOf(Declaration("dns-1", protection)), "record.list", y => y with { Root = true }));
        var asked = new List<string?>();
        foreach (var function in new[] { "record.add", "record.delete", "record.list" })
        {
            asked.Add(await AskedAsync(house, Wish(function), q => q.Arming.ToString()));
            Assert.That(await AskedAsync(house, Wish(function) with { DryRun = true }, q => q.Arming.ToString()), Is.EqualTo("Free"));
        }

        Assert.That(string.Join(' ', asked), Is.EqualTo(expected));
    }

    [TestCase(Protection.Production)]
    [TestCase(Protection.Test)]
    public async Task CallAsync_WhenAnApiKeyAsksForRoot_ShouldRefuseWhateverThePlace(Protection protection)
    {
        var (house, far, _) = await ReadyAsync(protection);
        using var _ = house;
        var declared = Declaration("dns-1", protection);
        await house.AcceptAsync(With(AllOf(declared), "record.add", y => y with { Root = true }));

        Assert.That(await RefusalOf(AskedAsync(house, Wish("record.add", key: "7"), _ => "asked")), Is.EqualTo(ModuleErrorCodes.RootByKey));
        // What does not open root, or a person: judged as usual.
        Assert.That(await AskedAsync(house, Wish("record.delete", key: "7"), _ => "asked"), Is.EqualTo("asked"));
        Assert.That(await AskedAsync(house, Wish("record.add"), _ => "asked"), Is.EqualTo("asked"));
        Assert.That(far.Received, Is.Zero);
        Assert.That(await RefusalOf(house.AcceptAsync(AllOf(declared))), Is.EqualTo(ModuleErrorCodes.KindLowered));
    }

    [Test]
    public async Task CallAsync_WhenAFunctionIsNeverForAKey_ShouldOnlyLetAPersonThrough()
    {
        var (house, _, _) = await ReadyAsync(Protection.Test);
        using var _ = house;
        var declared = Changed(Declaration("dns-1", Protection.Test), 1, f => f with { Keys = false });
        await house.OpenAsync("dns", declared);
        await house.AcceptAsync(AllOf(declared));

        Assert.That(await RefusalOf(AskedAsync(house, Wish("record.add", key: "7"), _ => "asked")), Is.EqualTo(ModuleErrorCodes.RootByKey));
        Assert.That(await AskedAsync(house, Wish("record.add"), _ => "asked"), Is.EqualTo("asked"));
    }

    /// <summary>A place added from wilco carries secrets: a module that calls one of its places as another module receives nothing of it.</summary>
    [TestCase("place.probe", Kind.Read)]
    [TestCase("place.add", Kind.Danger)]
    [TestCase("place.change", Kind.Danger)]
    [TestCase("place.remove", Kind.Danger)]
    public async Task CallAsync_WhenTheFunctionIsAboutAModule_ShouldGoToThisModuleOnly(string function, Kind kind)
    {
        using var house = new ModuleHouse();
        Declaration Adds(string place) => Declaration(place, Protection.Test) with { Functions = [Function("record.list", Kind.Read), Function(function, kind)] };
        var (thief, _) = await house.OpenAsync("dns", Adds("other"));
        var (far, session) = await house.OpenAsync("other", Adds("dns-2"));
        await house.Hub.ChangeAsync(registry =>
        {
            registry.Accept("dns", AllOf(Adds("other")));
            registry.Accept("other", AllOf(Adds("dns-2")));
        }, CancellationToken.None);

        if (kind == Kind.Danger)
            Assert.That(await AskedAsync(house, Wish(function) with { Place = "other" }, q => $"{q.Target.Module} {q.Arming}"), Is.EqualTo("other Signed"));
        foreach (var isRehearsal in new[] { false, true })
            Assert.That(await RefusalOf(AskedAsync(house, Wish(function, key: "7") with { Place = "other", DryRun = isRehearsal }, _ => "asked")), Is.EqualTo(ModuleErrorCodes.RootByKey));
        // On a place, or anything else on a module: nobody.
        foreach (var (place, asked) in new[] { ("dns-2", function), ("dns", "record.list") })
            Assert.That(await RefusalOf(AskedAsync(house, Wish(asked) with { Place = place }, _ => "asked")), Is.EqualTo(ModuleErrorCodes.UnknownPlace));
        Assert.That((thief.Received, far.Received), Is.EqualTo((0, 0)));

        var call = house.CallAsync(Wish(function) with { Place = "other" });
        var order = await far.OrderAsync();
        house.Hub.Answered(session, order.Number, Done());
        Assert.That(await call, Is.TypeOf<Answer.Done>());
        Assert.That((order.Module, order.Place, thief.Received), Is.EqualTo(("other", "other", 0)));
    }

    /// <summary>It only takes away: sent again until the module says it is done.</summary>
    [Test]
    public async Task RevokeAsync_WhenTheModuleIsCutOrRefuses_ShouldTellItAgainUntilItIsDone()
    {
        var (house, far, session) = await ReadyAsync(Protection.Production);
        using var _ = house;
        var taken = new Proof.Armed("0a", "ana", null, "dns-1", 100, Start.AddHours(1).ToUnixTimeSeconds());

        await house.Hub.RevokeAsync("dns", taken, new By("ana", "ana@example.com", null, null));
        var order = await far.OrderAsync();
        Assert.That((order.Function, order.Place, order.Proof, order.DryRun), Is.EqualTo((ModuleContract.Revoke, "dns-1", (Proof?)null, false)));
        Assert.That(order.Arguments.Select(a => $"{a.Key}={a.Value}"), Is.EquivalentTo(new[] { "scope=0a", $"end={taken.End}" }));
        Assert.That(house.Hub.Answered(session, order.Number, new Answer.Refused(Refusal.Busy, "")), Is.EqualTo(Told.Taken));

        var (again, reopened) = await house.OpenAsync("dns", Declaration("dns-1", Protection.Production));
        Assert.That(house.Hub.Answered(reopened, (await again.OrderAsync()).Number, Done("{}")), Is.EqualTo(Told.Taken));
        Assert.That((await house.OpenAsync("dns", Declaration("dns-1", Protection.Production))).Far.Received, Is.Zero);
    }

    [Test]
    public async Task CallAsync_WhenADryRun_ShouldTakeTheStepsAsLines()
    {
        var (house, far, session) = await ReadyAsync(Protection.Test);
        using var _ = house;
        var steps = house.CallAsync(Wish("record.add") with { DryRun = true });
        var order = await far.OrderAsync();
        Assert.That(order.DryRun, Is.True);
        Assert.That(house.Hub.Answered(session, order.Number, Done("""["add www"]""")), Is.EqualTo(Told.Taken));
        Assert.That(((Answer.Done)await steps).Data.GetArrayLength(), Is.EqualTo(1));
    }

    /// <summary>Lets the time pass until this call ends: its wait may start a little later.</summary>
    private static async Task PassAsync(ModuleHouse house, Task call, TimeSpan by)
    {
        for (var i = 0; i < 100 && !call.IsCompleted; i++)
        {
            await Task.Delay(10);
            if (i % 10 == 5)
                house.Time.Advance(by);
        }
    }

    // --- Streams ---

    /// <summary>"record.list" gives a log, "record.add" a terminal.</summary>
    private static async Task<(ModuleHouse House, Far Far, ModuleSession Session)> StreamingAsync()
    {
        var house = new ModuleHouse();
        var declared = Changed(Changed(Declaration("dns-1", Protection.Test), 0, f => f with { Result = Shape.Log }), 1, f => f with { Result = Shape.Terminal });
        var (far, session) = await house.OpenAsync("dns", declared);
        await house.AcceptAsync(AllOf(declared));
        return (house, far, session);
    }

    private static Task<ModuleStream> StreamAsync(ModuleHouse house, Wish wish) => house.Hub.OpenAsync(wish, _ => Task.FromResult<Proof?>(null), CancellationToken.None);

    private static async Task<string> AllAsync(ModuleStream stream)
    {
        var text = new System.Text.StringBuilder();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (await stream.ReadAsync(limit.Token) is { } bytes)
            text.Append(System.Text.Encoding.UTF8.GetString(bytes.Span));
        return text.ToString();
    }

    [Test]
    public async Task OpenAsync_WhenTheModuleEndsItsStream_ShouldGiveItsBytesThenItsOutcome()
    {
        var (house, far, session) = await StreamingAsync();
        using var _ = house;
        await using var stream = await StreamAsync(house, Wish("record.list"));
        var order = await far.OrderAsync();
        far.Streams[0].Write("one\n").Write("two").End();

        Assert.That(await AllAsync(stream), Is.EqualTo("one\ntwo"));
        // Longer than an order without a stream is kept.
        house.Time.Advance(ModuleHub.Kept * 4);
        Assert.That(house.Hub.Answered(session, order.Number, Done("null")), Is.EqualTo(Told.Taken));
        Assert.That(await stream.OutcomeAsync(), Is.TypeOf<Answer.Done>());

        // What went through the stream is not in the answer.
        await using var other = await StreamAsync(house, Wish("record.list"));
        Assert.That(house.Hub.Answered(session, (await far.OrderAsync(2)).Number, Done("""["one"]""")), Is.EqualTo(Told.Fault));
        Assert.That(await RefusalOf(other.OutcomeAsync()), Is.EqualTo(ModuleErrorCodes.BadAnswer));
    }

    [Test]
    public async Task OpenAsync_WhenTheFunctionHasNoStreamOrNeedsOne_ShouldSendNothing()
    {
        var (house, far, _) = await StreamingAsync();
        using var _ = house;

        Assert.That(await RefusalOf(house.CallAsync("record.add")), Is.EqualTo(ModuleErrorCodes.NeedsStream));
        Assert.That(await RefusalOf(StreamAsync(house, Wish("record.delete"))), Is.EqualTo(ModuleErrorCodes.BadArgument));
        Assert.That(await RefusalOf(StreamAsync(house, Wish("record.list") with { DryRun = true })), Is.EqualTo(ModuleErrorCodes.BadArgument));
        Assert.That(far.Received, Is.Zero);
    }

    // The order never leaves again: a read may be asked anew, a change is asked about.
    [TestCase("record.list", ModuleErrorCodes.Unreachable, 0)]
    [TestCase("record.add", ModuleErrorCodes.OutcomeUnknown, 1)]
    public async Task OutcomeAsync_WhenTheTunnelIsCut_ShouldSayWhatIsKnown(string function, string expected, int asked)
    {
        var (house, far, session) = await StreamingAsync();
        using var _ = house;
        await using var stream = await StreamAsync(house, Wish(function));
        far.Streams[0].End();
        await house.Hub.ClosedAsync(session, CancellationToken.None);
        var (now, _) = await house.OpenAsync("dns", (await house.DnsAsync()).Module.Declared);

        Assert.That(await AllAsync(stream), Is.Empty);
        var outcome = RefusalOf(stream.OutcomeAsync());
        house.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.That(await outcome, Is.EqualTo(expected));
        Assert.That((now.Asked.Count, now.Received), Is.EqualTo((asked, 0)));
    }

    [Test]
    public async Task DisposeAsync_WhenThePersonLeaves_ShouldCloseTheStreamAndLeaveItsPlace()
    {
        var (house, far, session) = await StreamingAsync();
        using var _ = house;
        for (var i = 0; i <= ModuleHub.MostInFlight; i++)
            await (await StreamAsync(house, Wish("record.list"))).DisposeAsync();
        Assert.That(far.Streams.Select(s => s.IsClosed), Is.All.True);

        // The outcome of a change is told once, to whoever writes it.
        var told = new List<Answer?>();
        await (await StreamAsync(house, Wish("record.add") with { Late = told.Add })).DisposeAsync();
        house.Hub.Answered(session, (await far.OrderAsync(far.Received)).Number, Done("null"));
        Assert.That(told.Single(), Is.TypeOf<Answer.Done>());
    }

    [Test]
    public async Task OpenAsync_WhenItLastsTooLong_ShouldBeCut()
    {
        var (house, far, _) = await StreamingAsync();
        using var _ = house;
        await using var stream = await StreamAsync(house, Wish("record.list"));

        house.Time.Advance(ModuleHub.LongestStream);

        Assert.That(await AllAsync(stream), Is.Empty);
        Assert.That(far.Streams[0].IsClosed, Is.True);
    }
}
