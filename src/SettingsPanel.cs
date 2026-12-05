using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

sealed class SettingsPanel : Border
{
    readonly ScrollViewer scroll;
    readonly TextBlock heading;
    readonly IconButton back;
    Action goBack;

    public Border Body { get; private set; }

    public SettingsPanel(Action close)
    {
        Background = Ui.Brush(255, 0x20, 0x22, 0x2A);
        BorderBrush = Ui.Brush(0x36, 255, 255, 255);
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(16);
        Focusable = true;

        var layout = new DockPanel();
        var header = new DockPanel { Margin = new Thickness(12, 9, 10, 7) };
        var closeButton = new IconButton("\uE8BB", 36, 13, false);
        Ui.Tip(closeButton, "Закрыть настройки");
        closeButton.Click += close;
        DockPanel.SetDock(closeButton, Dock.Right);
        header.Children.Add(closeButton);

        back = new IconButton("\uE72B", 34, 13, false);
        Ui.Tip(back, "Назад");
        back.Click += () => { if (goBack != null) goBack(); };
        header.Children.Add(back);
        heading = Ui.Label("", 19, Ui.White, FontWeights.Bold, Ui.Display);
        heading.Margin = new Thickness(6, 0, 6, 0);
        heading.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(heading);
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);

        var line = new Border { Height = 1, Margin = new Thickness(15, 0, 15, 0), Background = Ui.Brush(0x22, 255, 255, 255) };
        DockPanel.SetDock(line, Dock.Top);
        layout.Children.Add(line);
        Body = new Border { Padding = new Thickness(10, 7, 10, 9) };
        scroll = new ScrollViewer
        {
            Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
        };
        layout.Children.Add(scroll);
        Child = layout;
    }

    public void ShowPage(string title, Action previous = null)
    {
        if (heading.Text != title) scroll.ScrollToTop();
        heading.Text = title;
        goBack = previous;
        back.Visibility = previous == null ? Visibility.Collapsed : Visibility.Visible;
    }
}
