using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Infrastructure;

/// <summary>
/// The one notification of Windows for what waits (#540), at the tray icon. Nothing here throws: Explorer may be restarting, and what Raven does besides must not hang on that.
/// </summary>
/// <param name="show">Shows one, by its title and text.</param>
/// <param name="clear">Takes it away. The library takes the whole icon out of the tray for it and puts it back, and once that fails each further call does.</param>
/// <param name="create">Puts the icon back into the tray.</param>
internal sealed class TraySign(Action<string, string> show, Action clear, Action create, ILogger logger)
{
    /// <summary>Windows takes no more, and the library cuts there in the middle of a word.</summary>
    internal const int Longest = 255;

    private bool _isShown;

    /// <summary>The last one shown: a click on it opens its chat.</summary>
    public ScreenSign? Last { get; private set; }

    /// <param name="sign">Null takes the last one away.</param>
    public void Show(ScreenSign? sign)
    {
        Last = sign;
        try
        {
            Put(sign);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The notification at the tray icon failed: the icon is put back");
            try
            {
                create();
                _isShown = false; // the new icon has none
                Put(sign);
            }
            catch (Exception again)
            {
                logger.LogWarning(again, "The notification at the tray icon failed again: it is left out");
            }
        }
    }

    private void Put(ScreenSign? sign)
    {
        if (_isShown)
        {
            clear();
            _isShown = false;
        }

        if (sign is not null)
        {
            show(sign.Title, Shortened(sign.Text));
            _isShown = true;
        }
    }

    private static string Shortened(string text) => text.Length <= Longest ? text : text[..(text.LastIndexOf(' ', Longest - 2) is var end and > 0 ? end : Longest - 2)] + " …";
}
