using System.Windows.Controls;
using CodeSwitchX.Hosting.Win32;

namespace CodeSwitchX.UI.Cab;

public partial class CabView : UserControl
{
    private readonly HostAreaWatcher _hostArea;

    public CabView()
    {
        InitializeComponent();
        _hostArea = new HostAreaWatcher(this, HostArea);
        _hostArea.RectChanged += rect => HostRectChanged?.Invoke(rect);
    }

    /// <summary>Screen rectangle (physical pixels) of the host area, raised whenever it changes.</summary>
    public event Action<ScreenRect>? HostRectChanged;
}
