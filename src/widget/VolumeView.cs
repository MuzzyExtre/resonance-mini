// Громкость в самом виджете — у каждого вида своя: в классическом шкала встаёт на место полосы позиции, в мини
// обложку заполняет волна, в оверлее на обложке кольцо, на панели задач шкала сменяет название.
// Самого виджета не видно (скрыт в трей или под другими окнами) — окошко внизу экрана
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

sealed partial class MiniWindow
{
    VolumeFace loudLine, loudWave, loudRing, loudBar, loudNow;
    Color accent = Colors.White;

    void ShowLoudness(bool hotkey)
    {
        bool seen = IsVisible && Opacity > 0 && login.Visibility != Visibility.Visible;
        if (hotkey && !(seen && Topmost)) { VolumeOsd.Show(volume, accent); return; }
        VolumeFace face = LoudFace();
        if (loudNow != null && loudNow != face) loudNow.Hide();   // вид сменили на ходу
        loudNow = face;
        Color c = accent;
        if (face == loudBar)
        {
            Brush ink = barLight ? Ui.Brush(255, 0x14, 0x16, 0x1C) : Ui.White;
            face.Icon.Foreground = face.Number.Foreground = ink;
            face.Meter.Track = barLight ? Color.FromArgb(0x30, 0, 0, 0) : Color.FromArgb(0x38, 255, 255, 255);
            if (barLight) c = Ui.Deep(accent, 0.6);
            /* узкая полоса: сначала уходит значок, потом шкала, процент остаётся */
            double room = barWords.ActualWidth;
            face.Icon.Visibility = room < 100 ? Visibility.Collapsed : Visibility.Visible;
            bool tight = room < 64;
            face.Meter.Visibility = tight ? Visibility.Collapsed : Visibility.Visible;
            face.Number.Width = tight ? double.NaN : 37;
            face.Root.HorizontalAlignment = tight ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            face.Root.Margin = tight ? new Thickness(2, 0, 0, 0) : new Thickness(10, 0, 8, 0);
        }
        face.Show(volume, c);
        volHide.Stop(); volHide.Start();
    }

    void HideLoudness()
    {
        volHide.Stop();
        if (loudNow != null) loudNow.Hide();
        loudNow = null;
    }

    VolumeFace LoudFace()
    {
        if (taskbar && bar != null)
        {
            if (loudBar != null) return loudBar;
            loudBar = new VolumeFace(MeterKind.Bar, 12, barWords);
            loudBar.Root.Margin = new Thickness(10, 0, 8, 0);
            Grid.SetColumn(loudBar.Root, 1);
            ((Grid)barWords.Parent).Children.Add(loudBar.Root);
            return loudBar;
        }
        if (overlay) return loudRing ?? (loudRing = OnCover(MeterKind.Ring, 14));
        if (mini) return loudWave ?? (loudWave = OnCover(MeterKind.Wave, 18));
        if (loudLine != null) return loudLine;
        loudLine = new VolumeFace(MeterKind.Bar, 12, progressRow);
        loudLine.Root.Height = 16;
        Grid.SetRow(loudLine.Root, 3);
        textBox.Children.Add(loudLine.Root);
        return loudLine;
    }

    VolumeFace OnCover(MeterKind kind, double size)
    {
        VolumeFace f = new VolumeFace(kind, size, null);
        Panel.SetZIndex(f.Root, 5);   // слои обложки меняются местами — громкость всегда над ними
        art.Children.Add(f.Root);
        return f;
    }
}
