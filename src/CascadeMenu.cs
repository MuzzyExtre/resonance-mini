using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;

static class CascadeMenu
{
    static readonly Lazy<ControlTemplate> Surface = new Lazy<ControlTemplate>(() => (ControlTemplate)XamlReader.Parse(SurfaceXaml));
    static readonly Lazy<ControlTemplate> Row = new Lazy<ControlTemplate>(() => (ControlTemplate)XamlReader.Parse(RowXaml));

    public static ContextMenu Create(StackPanel rows, UIElement anchor, PlacementMode placement)
    {
        var menu = new ContextMenu
        {
            Template = Surface.Value, PlacementTarget = anchor, Placement = placement,
            StaysOpen = false, HasDropShadow = true
        };
        Fill(menu.Items, rows);
        menu.Opened += (s, e) =>
        {
            menu.ApplyTemplate();
            Reveal(menu.Template.FindName("surface", menu) as Border);
        };
        return menu;
    }

    public static MenuItem Branch(string title, string value, Func<StackPanel> rows, double inset = 26)
    {
        var label = new Grid { Margin = new Thickness(inset, 8, 3, 8) };
        label.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        label.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        label.Children.Add(Ui.Label(title, 13.5, Ui.White, FontWeights.Normal, Ui.Text));
        if (value.Length > 0)
        {
            var detail = Ui.Label(value, 12, Ui.Dim, FontWeights.Normal, Ui.Text);
            detail.Margin = new Thickness(12, 0, 0, 0);
            detail.VerticalAlignment = VerticalAlignment.Center;
            detail.MaxWidth = 128;
            Grid.SetColumn(detail, 1);
            label.Children.Add(detail);
        }
        var branch = new MenuItem { Header = label, Template = Row.Value };
        AutomationProperties.SetName(branch, title);
        branch.Items.Add(new MenuItem());
        branch.SubmenuOpened += (s, e) =>
        {
            if (!ReferenceEquals(e.Source, branch)) return;
            Fill(branch.Items, rows());
            branch.ApplyTemplate();
            var popup = branch.Template.FindName("PART_Popup", branch) as Popup;
            if (popup != null) Reveal(popup.Child as Border);
        };
        return branch;
    }

    public static void Fill(ItemCollection items, StackPanel rows)
    {
        int previous = items.Count;
        while (rows.Children.Count > 0)
        {
            UIElement row = rows.Children[0];
            rows.Children.RemoveAt(0);
            var branch = row as MenuItem;
            if (branch != null) { items.Add(branch); continue; }
            var header = row as FrameworkElement;
            var action = header == null ? null : header.Tag as Action;
            var item = new MenuItem { Header = row, Template = Row.Value, StaysOpenOnClick = true, Focusable = action != null };
            var panel = row as StackPanel;
            if (panel != null)
                foreach (UIElement child in panel.Children)
                {
                    var slider = child as SeekBar;
                    if (slider == null) continue;
                    item.Focusable = true;
                    item.PreviewMouseWheel += slider.OnWheelInput;
                    item.PreviewKeyDown += slider.OnArrowInput;
                    break;
                }
            string name = AutomationProperties.GetName(row);
            if (!string.IsNullOrEmpty(name)) AutomationProperties.SetName(item, name);
            if (action != null) item.Click += (s, e) => action();
            items.Add(item);
        }
        for (int i = 0; i < previous; i++) items.RemoveAt(0);
    }

    static void Reveal(Border panel)
    {
        if (panel == null || !SystemParameters.MenuAnimation) return;
        var duration = TimeSpan.FromMilliseconds(185);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        panel.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, duration)
        {
            EasingFunction = ease, FillBehavior = FillBehavior.Stop
        });
        // Панель остаётся на месте, пока её содержимое слегка сдвигается вверх.
        var offset = new TranslateTransform();
        panel.Child.RenderTransform = offset;
        offset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(4, 0, duration)
        {
            EasingFunction = ease, FillBehavior = FillBehavior.Stop
        });
    }

    const string ScrollResources = @"
  <ScrollViewer.Resources>
    <Style x:Key='PageButton' TargetType='RepeatButton'>
      <Setter Property='Focusable' Value='False'/>
      <Setter Property='Template'>
        <Setter.Value><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></Setter.Value>
      </Setter>
    </Style>
    <Style TargetType='ScrollBar'>
      <Setter Property='Width' Value='12'/>
      <Setter Property='MinWidth' Value='12'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ScrollBar'>
            <Grid Background='Transparent' Margin='0,4,0,4'>
              <Border Width='4' CornerRadius='2' Background='#363945' IsHitTestVisible='False'/>
              <Track x:Name='PART_Track' IsDirectionReversed='True'>
                <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource PageButton}' Command='ScrollBar.PageUpCommand'/></Track.DecreaseRepeatButton>
                <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource PageButton}' Command='ScrollBar.PageDownCommand'/></Track.IncreaseRepeatButton>
                <Track.Thumb>
                  <Thumb>
                    <Thumb.Template>
                      <ControlTemplate TargetType='Thumb'>
                        <Grid Background='Transparent'>
                          <Border x:Name='thumb' Width='5' CornerRadius='2.5' Background='#808594' IsHitTestVisible='False'/>
                        </Grid>
                        <ControlTemplate.Triggers>
                          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='thumb' Property='Background' Value='#A0A5B4'/></Trigger>
                          <Trigger Property='IsDragging' Value='True'><Setter TargetName='thumb' Property='Background' Value='#C6C9D4'/></Trigger>
                        </ControlTemplate.Triggers>
                      </ControlTemplate>
                    </Thumb.Template>
                  </Thumb>
                </Track.Thumb>
              </Track>
            </Grid>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
  </ScrollViewer.Resources>";

    const string SurfaceXaml = @"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ContextMenu'>
  <Border x:Name='surface' Background='#22242C' BorderBrush='#5A5D6A' BorderThickness='1' CornerRadius='11' Padding='4' MinWidth='230' ClipToBounds='True'>
    <ScrollViewer MaxHeight='440' HorizontalScrollBarVisibility='Disabled' VerticalScrollBarVisibility='Auto' Focusable='False'>" + ScrollResources + @"
      <ItemsPresenter KeyboardNavigation.DirectionalNavigation='Cycle'/>
    </ScrollViewer>
  </Border>
</ControlTemplate>";

    const string RowXaml = @"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='MenuItem'>
  <Border x:Name='row' Background='Transparent' CornerRadius='7'>
    <Grid>
      <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
      <ContentPresenter ContentSource='Header' HorizontalAlignment='Stretch' RecognizesAccessKey='True'/>
      <Path x:Name='arrow' Grid.Column='1' Data='M 0,0 L 3.5,3.5 L 0,7' Stroke='#C6C9D4' StrokeThickness='1.25'
            StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round' VerticalAlignment='Center' Margin='5,0,9,0' Visibility='Collapsed'/>
      <Popup x:Name='PART_Popup' Placement='Right' HorizontalOffset='-1' Focusable='False' AllowsTransparency='True'
             IsOpen='{Binding IsSubmenuOpen, RelativeSource={RelativeSource TemplatedParent}}'>
        <Border Background='#22242C' BorderBrush='#5A5D6A' BorderThickness='1' CornerRadius='11' Padding='4' MinWidth='250' ClipToBounds='True'>
          <ScrollViewer MaxHeight='440' HorizontalScrollBarVisibility='Disabled' VerticalScrollBarVisibility='Auto' Focusable='False'>" + ScrollResources + @"
            <ItemsPresenter x:Name='SubmenuScrollViewer' KeyboardNavigation.DirectionalNavigation='Cycle'/>
          </ScrollViewer>
        </Border>
      </Popup>
    </Grid>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property='HasItems' Value='True'><Setter TargetName='arrow' Property='Visibility' Value='Visible'/></Trigger>
    <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='row' Property='Background' Value='#24FFFFFF'/></Trigger>
    <Trigger Property='IsSubmenuOpen' Value='True'><Setter TargetName='row' Property='Background' Value='#30FFFFFF'/></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
}
