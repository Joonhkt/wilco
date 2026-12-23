using System.Globalization;

namespace Wilco.Api.Tests;

/// <summary>Thread culture (and UI culture) for the duration of a test, restored to their previous value at the end.</summary>
internal sealed class CultureScope : IDisposable
{
    private readonly CultureInfo _Culture = CultureInfo.CurrentCulture;
    private readonly CultureInfo _UiCulture = CultureInfo.CurrentUICulture;

    public CultureScope(CultureInfo culture) => CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = culture;

    public CultureScope(string name) : this(new CultureInfo(name))
    {
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _Culture;
        CultureInfo.CurrentUICulture = _UiCulture;
    }
}
