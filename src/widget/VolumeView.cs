// Громкость в самом виджете — у каждого вида своя: в классическом шкала встаёт на место полосы позиции, в мини
// и оверлее обложку заполняет волна, на панели задач — линия снизу, а процент вместо исполнителя.
// Самого виджета не видно (скрыт в трей или под другими окнами) — окошко внизу экрана
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

sealed partial class MiniWindow
{
    VolumeFace loudLine, loudWave, loudBar, loudNow;
    TextBlock loudWord;
    Color accent = Colors.White;

    void ShowLoudness(bool hotkey, double from)
    {
        bool seen = IsVisible && Opacity > 0 && login.Visibility != Visibility.Visible;
        if (hotkey && !(seen && Topmost)) { VolumeOsd.Show(from, volume, accent); return; }
        VolumeFace face = LoudFace();
        if (loudNow != null && loudNow != face) loudNow.Hide();   // вид сменили на ходу
        loudNow = face;
        Color c = accent;
        if (face == loudBar)
        {
            face.NumberColor = barLight ? Color.FromRgb(0x14, 0x16, 0x1C) : Colors.White;
            loudWord.Foreground = barArtist.Foreground;
            loudWord.Visibility = barSecond.ActualWidth < 92 ? Visibility.Collapsed : Visibility.Visible;   // узкая полоса — один процент
            face.Meter.Track = barLight ? Color.FromArgb(0x2C, 0, 0, 0) : Color.FromArgb(0x30, 255, 255, 255);
            if (barLight) c = Ui.Deep(accent, 0.6);
        }
        face.Show(from, volume, c);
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
            loudBar = new VolumeFace(MeterKind.Bar, 11, barArtist, null, 6);
            loudBar.Icon.Visibility = Visibility.Collapsed;
            loudBar.Number.Width = double.NaN;
            loudWord = Ui.Label("Громкость", 11, Ui.Dim, FontWeights.Normal, Ui.Text);
            loudWord.Margin = new Thickness(0, 0, 5, 0);
            loudWord.VerticalAlignment = VerticalAlignment.Center;
            loudBar.Root.HorizontalAlignment = HorizontalAlignment.Left;
            loudBar.Root.Children.Add(loudWord);
            barSecond.Children.Add(loudBar.Root);
            /* сама шкала — тонкая линия по нижнему краю всей полосы, как у значков программ на панели задач */
            loudBar.Root.Children.Remove(loudBar.Meter);
            loudBar.Meter.Height = 2;
            loudBar.Meter.VerticalAlignment = VerticalAlignment.Bottom;
            loudBar.Meter.Margin = new Thickness(6, 0, 6, 1);
            loudBar.Meter.SetBinding(OpacityProperty, new Binding("Opacity") { Source = loudBar.Root });
            bar.Children.Add(loudBar.Meter);
            return loudBar;
        }
        if (mini || overlay)
        {
            if (loudWave == null)
            {
                loudWave = new VolumeFace(MeterKind.Wave, 18, null);
                Panel.SetZIndex(loudWave.Root, 5);   // поверх слоёв обложки
                art.Children.Add(loudWave.Root);
            }
            return loudWave;
        }
        if (loudLine != null) return loudLine;
        loudLine = new VolumeFace(MeterKind.Bar, 12, progressRow);
        loudLine.Root.Height = 16;
        Grid.SetRow(loudLine.Root, 3);
        textBox.Children.Add(loudLine.Root);
        return loudLine;
    }
}
