using System;
using System.Windows;

sealed partial class MiniWindow
{
    SettingsPanel settingsPanel;
    object settingsReturnContent;
    Point settingsReturnPosition, settingsHome;

    void ShowSettings(string page)
    {
        if (menu != null) menu.IsOpen = false;
        if (settingsPanel != null) { Fill(settingsPanel.Body, page); return; }
        Rect area = WorkArea();
        settingsHome = Home;
        settingsReturnPosition = new Point(Left, Top);
        settingsReturnContent = Content;
        settingsPanel = new SettingsPanel(CloseSettings)
        {
            Width = Math.Min(382, area.Width), Height = Math.Min(420, area.Height)
        };
        Fill(settingsPanel.Body, page);
        Content = settingsPanel;
        double x = double.IsNaN(Left) ? area.Right - settingsPanel.Width : Left;
        double y = double.IsNaN(Top) ? area.Bottom - settingsPanel.Height : Top;
        Left = Clamp(x, area.Left, area.Right - settingsPanel.Width);
        Top = Clamp(y, area.Top, area.Bottom - settingsPanel.Height);
        if (IsActive) settingsPanel.Focus();
        SyncGlass();
    }

    void OpenSettingsPage(string page)
    {
        if (!IsVisible) Show();
        ShowSettings(page);
    }

    void CloseSettings()
    {
        if (settingsPanel == null) return;
        Content = settingsReturnContent;
        Left = settingsReturnPosition.X;
        Top = settingsReturnPosition.Y;
        settingsPanel = null;
        settingsReturnContent = null;
        ShowState(last);
        if (taskbar && barDocked) PlaceBar(true);
        SyncGlass();
    }
}
