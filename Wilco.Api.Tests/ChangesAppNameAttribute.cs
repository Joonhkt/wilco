using System.Globalization;
using Entities.Localization;
using NUnit.Framework.Interfaces;

namespace Wilco.Api.Tests;

/// <summary>
///     Test class whose API changes the application name (white label, first launch) or the default language. Both
///     settings are set for the whole process (<see cref="AppIdentity" />, default culture of threads: <c>SettingsService</c>), which
///     all the test APIs share: in parallel, another class would read that name in its messages ("… par Maison Test" instead of
///     "… par wilco" expected), depending on timing. The class therefore runs alone (like <see cref="NonParallelizableAttribute" />), and the
///     default name and previous culture are restored when it ends. Outside such a class, a changed name is refused at the source
///     (<see cref="Guard" />).
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class ChangesAppNameAttribute() : ParallelizableAttribute(ParallelScope.None), ITestAction
{
    private static int _Open;
    private CultureInfo? _Culture;
    private CultureInfo? _UiCulture;

    public ActionTargets Targets => ActionTargets.Suite;

    public void BeforeTest(ITest test)
    {
        (_Culture, _UiCulture) = (CultureInfo.DefaultThreadCurrentCulture, CultureInfo.DefaultThreadCurrentUICulture);
        Interlocked.Increment(ref _Open);
    }

    public void AfterTest(ITest test)
    {
        AppIdentity.Set(null);
        (CultureInfo.DefaultThreadCurrentCulture, CultureInfo.DefaultThreadCurrentUICulture) = (_Culture, _UiCulture);
        Interlocked.Decrement(ref _Open);
    }

    /// <summary>
    ///     Guard for the whole run (<see cref="TestRun" />): a non-default name set outside a
    ///     <see cref="ChangesAppNameAttribute" /> class is undone at once and the test that sets it fails, instead of randomly failing
    ///     another class that compares an API message to its text.
    /// </summary>
    internal static void Guard(string _, string next)
    {
        if (Volatile.Read(ref _Open) > 0 || string.Equals(next, AppIdentity.DefaultName, StringComparison.Ordinal))
            return;
        AppIdentity.Set(null);
        throw new InvalidOperationException(
            $"Nom de l'application changé en « {next} » par un test lancé en parallèle : ce nom vaut pour tout le processus, les autres classes le liraient "
            + "dans leurs messages. Marquer la classe [ChangesAppName] (elle tournera seule, le nom par défaut remis à la fin).");
    }
}
