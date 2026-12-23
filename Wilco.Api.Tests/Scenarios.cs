using System.Runtime.ExceptionServices;
using NUnit.Framework.Internal;

namespace Wilco.Api.Tests;

/// <summary>
///     One test per rule: each case of a rule is a named scenario. All
///     scenarios run, each in an isolated NUnit context (a failed assertion does not mark the whole test on its own); at the
///     end, the test fails naming each faulty scenario and its message. RunEach replays the class's [SetUp] and [TearDown]
///     between two scenarios (NUnit runs them around the first and the last).
/// </summary>
public static class Scenarios
{
    public static void Run(params (string Nom, Action Verif)[] scenarios) => RunEach(null, null, scenarios);

    /// <summary>
    ///     True for a real test failure (AssertionException, MultipleAssertException). Assert.Ignore, Assert.Inconclusive and Assert.Pass
    ///     (IgnoreException, InconclusiveException, SuccessException, also derived from ResultStateException) are NOT failures: to be
    ///     used in every <c>catch (Exception e) when (Scenarios.EstUneFaute(e))</c> of a scenario loop.
    /// </summary>
    public static bool EstUneFaute(Exception e) => e is AssertionException or MultipleAssertException;

    public static void RunEach(Action? setUp, Action? tearDown, params (string Nom, Action Verif)[] scenarios)
    {
        var fautes = new List<string>();
        var ignore = new List<ResultStateException>();
        for (var i = 0; i < scenarios.Length; i++)
        {
            var (nom, verif) = scenarios[i];
            if (i == 0 || Capture(fautes, ignore, nom + " (SetUp)", setUp))
                Capture(fautes, ignore, nom, verif);
            if (i < scenarios.Length - 1)
                Capture(fautes, ignore, nom + " (TearDown)", tearDown);
        }

        Conclure(fautes, ignore);
    }

    /// <summary>A real failure fails the test; otherwise, an ignored / inconclusive scenario makes the test end Ignored / Inconclusive.</summary>
    private static void Conclure(List<string> fautes, List<ResultStateException> ignore)
    {
        Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        if (ignore.Count > 0)
            ExceptionDispatchInfo.Capture(ignore[0]).Throw();
    }

    public static Task RunAsync(params (string Nom, Func<Task> Verif)[] scenarios) => RunEachAsync(null, null, scenarios);

    public static async Task RunEachAsync(Action? setUp, Action? tearDown, params (string Nom, Func<Task> Verif)[] scenarios)
    {
        var fautes = new List<string>();
        var ignore = new List<ResultStateException>();
        for (var i = 0; i < scenarios.Length; i++)
        {
            var (nom, verif) = scenarios[i];
            if (i == 0 || Capture(fautes, ignore, nom + " (SetUp)", setUp))
            {
                try
                {
                    using (new TestExecutionContext.IsolatedContext())
                        await verif().ConfigureAwait(false);
                }
#pragma warning disable CA1031 // a failed scenario, whatever the exception, is reported under its name
                catch (Exception e)
#pragma warning restore CA1031
                {
                    Noter(fautes, ignore, nom, e);
                }
            }

            if (i < scenarios.Length - 1)
                Capture(fautes, ignore, nom + " (TearDown)", tearDown);
        }

        Conclure(fautes, ignore);
    }

    /// <summary>Runs the action in an isolated context; returns false (and records the failure) if it fails.</summary>
    private static bool Capture(List<string> fautes, List<ResultStateException> ignore, string nom, Action? action)
    {
        if (action is null)
            return true;
        try
        {
            using (new TestExecutionContext.IsolatedContext())
                action();
            return true;
        }
#pragma warning disable CA1031 // same: any exception becomes a named failure
        catch (Exception e)
#pragma warning restore CA1031
        {
            Noter(fautes, ignore, nom, e);
            return false;
        }
    }

    private static void Noter(List<string> fautes, List<ResultStateException> ignore, string nom, Exception e)
    {
        if (e is ResultStateException and not (AssertionException or MultipleAssertException))
            ignore.Add((ResultStateException)e); // Ignore / Inconclusive / Success: not a failure
        else
            fautes.Add(Faute(nom, e));
    }

    private static string Faute(string nom, Exception e) =>
        nom + " : " + (e is ResultStateException ? e.Message.Trim() : e.GetType().Name + " : " + e.Message);
}
