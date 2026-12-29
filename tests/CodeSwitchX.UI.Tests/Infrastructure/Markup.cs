using System.Windows.Markup;

namespace CodeSwitchX.UI.Tests.Infrastructure;

/// <summary>
/// Markup read by one test at a time. WPF fills its table of a known type's members on first use, and a second thread that asks
/// for one meanwhile gets "The given key 'Path' was not present in the dictionary": one run in four was red over it.
/// </summary>
internal static class Markup
{
    private static readonly Lock OneAtATime = new();

    public static object Parse(string xaml)
    {
        lock (OneAtATime)
        {
            return XamlReader.Parse(xaml);
        }
    }
}
