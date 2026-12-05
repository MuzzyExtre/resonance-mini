using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;

sealed partial class MiniWindow
{
    ContextMenu settingsMenu;
    bool SettingsOpen { get { return settingsMenu != null && settingsMenu.IsOpen; } }

    void ShowSettings(UIElement anchor, string page = "", bool fromTray = false)
    {
        CloseSettings();
        if (menu != null) menu.IsOpen = false;
        var opened = CascadeMenu.Create(MenuPage(page), anchor, anchor == null ? PlacementMode.MousePoint : PlacementMode.Top);
        if (fromTray) opened.Opened += (s, e) =>
        {
            var source = PresentationSource.FromVisual(opened) as HwndSource;
            if (source != null) SetForegroundWindow(source.Handle);
        };
        settingsMenu = opened;
        opened.IsOpen = true;
    }

    void CloseSettings()
    {
        if (settingsMenu != null) settingsMenu.IsOpen = false;
        settingsMenu = null;
    }
}
