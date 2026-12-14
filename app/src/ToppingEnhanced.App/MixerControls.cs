using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Models;
using static ToppingEnhanced.Core.Dsp.DecibelDisplay;

namespace ToppingEnhanced.App;

internal static class MixerUi
{
    public static Brush Tone(string key) => (Brush)Application.Current.FindResource(key);
    public static FontFamily Mono => (FontFamily)Application.Current.FindResource("Mono");

    public static TextBlock Text(string text = "", double size = 13, string tone = "TextTone", bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = Tone(tone), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
    };

    public static TextBlock Number(string text = "", double size = 12, string tone = "MutedTone")
    {
        var label = Text(text, size, tone);
        label.FontFamily = Mono;
        return label;
    }

    public static double MeasuredDb(double db) => Math.Abs(db) < .0001 ? 0 : db;

    public static string Bus(int index) => $"Playback {index * 2 + 1}/{index * 2 + 2}";
    public static string Endpoint(int index) => EndpointKey.VirtualPlayback(index).HardwareLabel;
    public static string Mix(int index) => $"Mix {(char)('A' + index)}";

    public static Grid GridWithColumns(params GridLength[] widths)
    {
        var grid = new Grid();
        foreach (var width in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        return grid;
    }

    public static void Put(Grid grid, UIElement element, int col = 0, int row = 0)
    {
        Grid.SetColumn(element, col);
        Grid.SetRow(element, row);
        grid.Children.Add(element);
    }

    public static Grid MixerColumnGrid(params GridLength[] widths)
    {
        var grid = new Grid();
        AddMixerColumns(grid, widths);
        return grid;
    }

    public static void AddMixerColumns(Grid grid, GridLength[] widths)
    {
        foreach (var width in widths)
        {
            if (grid.ColumnDefinitions.Count > 0) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }
    }

    public static void PutMixerColumn(Grid grid, int index, FrameworkElement content)
    {
        const double inset = 18;
        int column = index * 2;
        if (column > 0) Put(grid, Divider(vertical: true), column - 1);
        double left = column == 0 ? 0 : inset;
        double right = column == grid.ColumnDefinitions.Count - 1 ? 0 : inset;
        Put(grid, new Border { Padding = new Thickness(left, 16, right, 20), Child = content }, column);
    }

    public static Border Divider(bool vertical = false) => new()
    {
        Width = vertical ? 1 : double.NaN, Height = vertical ? double.NaN : 1, Background = Tone("HairlineTone"),
        HorizontalAlignment = vertical ? HorizontalAlignment.Left : HorizontalAlignment.Stretch
    };

    public static ContextMenu Menu(FrameworkElement target) => new() { PlacementTarget = target, Placement = PlacementMode.Bottom };

    public static ContextMenu ToggleMenu(Button anchor, Func<ContextMenu> build)
    {
        if (anchor.ContextMenu is { IsOpen: true } open)
        {
            open.IsOpen = false;
            return open;
        }

        var menu = build();
        anchor.ContextMenu = menu;
        var input = InputManager.Current;
        // ContextMenu captures the mouse. Catch a press on its anchor before WPF
        // dismisses the menu and promotes that same press to another button click.
        void CloseOnAnchorPress(object sender, PreProcessInputEventArgs args)
        {
            if (!menu.IsOpen || args.StagingItem.Input is not MouseButtonEventArgs
                { RoutedEvent: var routedEvent, ChangedButton: MouseButton.Left } press ||
                routedEvent != Mouse.PreviewMouseDownEvent || !anchor.IsVisible ||
                !new Rect(anchor.RenderSize).Contains(press.GetPosition(anchor))) return;
            args.Cancel();
            menu.IsOpen = false;
        }
        input.PreProcessInput += CloseOnAnchorPress;
        menu.Closed += (_, _) => input.PreProcessInput -= CloseOnAnchorPress;
        menu.IsOpen = true;
        return menu;
    }
    public static Separator MenuSeparator() => new() { Style = (Style)Application.Current.FindResource("MenuSeparator") };
    public static void Item(ItemsControl menu, string label, Action action, bool enabled = true, bool? isChecked = null)
    {
        var item = new MenuItem { Header = label, IsEnabled = enabled, IsCheckable = isChecked.HasValue, IsChecked = isChecked == true };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    public static void Accessible(DependencyObject control, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(control, name);
}

public sealed class GainSlider : Slider
{
    private static readonly DependencyPropertyKey RailPositionPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(RailPosition), typeof(double), typeof(GainSlider), new PropertyMetadata(0d));
    public static readonly DependencyProperty RailPositionProperty = RailPositionPropertyKey.DependencyProperty;
    public double RailPosition => (double)GetValue(RailPositionProperty);
    public double ThumbWidth => 32;
    public static readonly DependencyProperty IsMutedProperty = DependencyProperty.Register(nameof(IsMuted), typeof(bool),
        typeof(GainSlider), new PropertyMetadata(false, (sender, _) =>
        {
            var slider = (GainSlider)sender;
            slider.RailChanged?.Invoke(slider, EventArgs.Empty);
        }));
    public bool IsMuted { get => (bool)GetValue(IsMutedProperty); set => SetValue(IsMutedProperty, value); }
    private double? unity;
    public double? Unity
    {
        get => unity;
        init { unity = value; UpdateRailPosition(); }
    }

    internal double FractionFor(double value)
    {
        if (Maximum <= Minimum) return 0;
        // Keep the unity tick centered while retaining the device's asymmetric gain range.
        if (Unity is double center && center > Minimum && center < Maximum)
            return value <= center ? .5 * (value - Minimum) / (center - Minimum) :
                .5 + .5 * (value - center) / (Maximum - center);
        return (value - Minimum) / (Maximum - Minimum);
    }

    internal double ValueAt(double fraction)
    {
        fraction = Math.Clamp(fraction, 0, 1);
        if (Unity is double center && center > Minimum && center < Maximum)
            return fraction <= .5 ? Minimum + 2 * fraction * (center - Minimum) :
                center + (2 * fraction - 1) * (Maximum - center);
        return Minimum + fraction * (Maximum - Minimum);
    }

    private void UpdateRailPosition()
    {
        SetValue(RailPositionPropertyKey, FractionFor(Value));
        RailChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMinimumChanged(double oldValue, double newValue)
    {
        base.OnMinimumChanged(oldValue, newValue);
        UpdateRailPosition();
    }

    protected override void OnMaximumChanged(double oldValue, double newValue)
    {
        base.OnMaximumChanged(oldValue, newValue);
        UpdateRailPosition();
    }
    public bool BoostColor { get; init; } = true;
    public bool DimWhenDisabled { get; set; }

    internal event EventHandler? RailChanged;
    internal event EventHandler? StepCompleted;

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Unity is double zero && e.ClickCount == 2)
        {
            e.Handled = true;
            StepTo(zero);
            return;
        }
        base.OnPreviewMouseLeftButtonDown(e);
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        if (IsEnabled && Unity.HasValue && e.Delta != 0)
        {
            e.Handled = true;
            StepTo(Math.Round(Value, 0) + Math.Sign(e.Delta));
            return;
        }
        base.OnPreviewMouseWheel(e);
    }

    private void StepTo(double db)
    {
        double next = Math.Clamp(db, Minimum, Maximum);
        if (Value == next) return;
        SetCurrentValue(ValueProperty, next);
        StepCompleted?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        UpdateRailPosition();
    }
}

public sealed class GainTrack : Track
{
    public override double ValueFromDistance(double horizontal, double vertical)
    {
        double delta = base.ValueFromDistance(horizontal, vertical);
        return TemplatedParent is GainSlider slider
            ? slider.ValueAt(Value + delta) - slider.Value
            : delta;
    }
}


public sealed class GainRail : FrameworkElement
{
    public static readonly DependencyProperty SliderProperty = DependencyProperty.Register(nameof(Slider), typeof(GainSlider),
        typeof(GainRail), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, SliderChanged));

    public GainSlider? Slider { get => (GainSlider?)GetValue(SliderProperty); set => SetValue(SliderProperty, value); }

    private static void SliderChanged(DependencyObject obj, DependencyPropertyChangedEventArgs args)
    {
        var rail = (GainRail)obj;
        if (args.OldValue is GainSlider old) { old.RailChanged -= rail.Refresh; old.IsEnabledChanged -= rail.RefreshEnabled; }
        if (args.NewValue is GainSlider next) { next.RailChanged += rail.Refresh; next.IsEnabledChanged += rail.RefreshEnabled; }
    }

    private void Refresh(object? sender, EventArgs args) => InvalidateVisual();
    private void RefreshEnabled(object sender, DependencyPropertyChangedEventArgs args) => InvalidateVisual();

    internal static double PositionX(GainSlider slider, double width, double value) =>
        slider.ThumbWidth / 2 + Math.Max(0, width - slider.ThumbWidth) * Math.Clamp(slider.FractionFor(value), 0, 1);

    protected override void OnRender(DrawingContext dc)
    {
        if (Slider is not { } slider || ActualWidth <= slider.ThumbWidth) return;
        double thumbStart = slider.ThumbWidth / 2;
        double y = ActualHeight / 2;
        double end = PositionX(slider, ActualWidth, slider.Value);
        bool dim = slider.IsMuted || slider.DimWhenDisabled && !slider.IsEnabled;
        double center = slider.Unity is double unity ? PositionX(slider, ActualWidth, unity) : ActualWidth / 2;
        bool boosted = !dim && slider.Unity.HasValue && end > center;

        double railStart = slider.Unity.HasValue ? 0 : thumbStart;
        double railEnd = slider.Unity.HasValue ? ActualWidth : ActualWidth - thumbStart;
        DrawFill(railStart, railEnd, dim ? "FaderMutedRailTone" : "FaderRailTone");
        if (slider.Unity.HasValue && slider.RailPosition > 0)
        {
            double fillEnd = slider.RailPosition >= 1 ? railEnd : end;
            DrawFill(railStart, boosted ? center : fillEnd, dim ? "FaderMutedFillTone" : "TextTone");
            if (boosted) DrawFill(center, fillEnd, "AmberTone");
        }
        dc.DrawLine(new Pen(MixerUi.Tone("FaderUnityTone"), 1), new(center, y - 10), new(center, y + 10));
        dc.DrawEllipse(MixerUi.Tone(dim ? "TertiaryTone" : boosted ? "AmberTone" : "TextTone"), null, new(end, y), 8, 8);

        void DrawFill(double from, double to, string tone)
        {
            if (to > from) dc.DrawRoundedRectangle(MixerUi.Tone(tone), null, new Rect(from, y - 2, to - from, 4), 2, 2);
        }
    }
}


internal sealed class FaderControl
{
    public GainSlider Slider { get; }
    public TextBlock Reading { get; }
    public ToggleButton? Mute { get; }
    public Grid Root { get; }

    public FaderControl(string name, bool mute = true, bool displayReading = true,
        int minimum = PlaybackState.SliderFloorDb, int maximum = PlaybackState.SliderCeilingDb,
        bool displayMute = true, int readingGap = 0)
    {
        Slider = new GainSlider
        {
            Minimum = minimum, Maximum = maximum, Unity = 0, TickFrequency = 1, IsSnapToTickEnabled = true,
            IsMoveToPointEnabled = false, SmallChange = 1, LargeChange = 1,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, readingGap, 0),
            ToolTip = L10n.Format("FaderGesture", FormatDb(0))
        };
        MixerUi.Accessible(Slider, name);
        Reading = MixerUi.Number(size: 13, tone: "TextTone");
        Reading.Width = 44;
        Reading.TextAlignment = readingGap > 0 ? TextAlignment.Left : TextAlignment.Right;
        // The mute face is centered in a 32 DIP hit target and starts 2 DIP inside it.
        if (mute) Reading.Margin = new Thickness(0, 0, 9, 0);
        Root = MixerUi.GridWithColumns(new(1, GridUnitType.Star),
            displayReading ? GridLength.Auto : new(0), new(mute && displayMute ? 32 : 0));
        MixerUi.Put(Root, Slider);
        if (displayReading) MixerUi.Put(Root, Reading, 1);
        if (mute)
        {
            Mute = new ToggleButton { Content = "M", Style = (Style)Application.Current.FindResource("MuteSwitch") };
            MixerUi.Accessible(Mute, L10n.Format("ChannelMute", name));
            Mute.ToolTip = L10n.Text("Mute");
            if (displayMute) MixerUi.Put(Root, Mute, 2);
        }
    }

    public void Display(FaderState gain)
    {
        Slider.Value = gain.Off ? Slider.Minimum : MixerUi.MeasuredDb(gain.Db);
        Slider.IsMuted = gain.Muted;
        DisplayReading(Reading, gain.Db, gain.Off, gain.Muted);
        if (Mute is not null) Mute.IsChecked = gain.Muted;
    }

    internal static void DisplayReading(TextBlock reading, double db, bool off, bool muted)
    {
        reading.Text = FormatDb(db, off);
        reading.Foreground = MixerUi.Tone(!muted && !off && db > 0 ? "AmberTone" : "TextTone");
    }
}


internal sealed class LedMeter : FrameworkElement
{
    private const int Segments = 14;
    private readonly double segmentHeight;
    private const double CornerRadius = 1.5;
    private const double StereoGap = 8;
    private readonly bool stereo;
    private (int First, int Second) rows;

    public LedMeter(bool stereo = false, double segmentHeight = 4)
    {
        this.stereo = stereo;
        this.segmentHeight = segmentHeight;
        Height = stereo ? 2 * segmentHeight + StereoGap : segmentHeight;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Center;
        UseLayoutRounding = false;
        IsHitTestVisible = false;
    }

    public void Push(StereoLevel next) => Push(next.Left, next.Right);

    public void Push(double left, double right)
    {
        var next = LitRows(left, right, stereo);
        if (rows == next) return;
        rows = next;
        InvalidateVisual();
    }

    internal static (int First, int Second) LitRows(double left, double right, bool stereo)
    {
        static int Lit(double db) => (int)Math.Ceiling(Math.Clamp((db + 56) / 56, 0, 1) * Segments);
        return stereo ? (Lit(left), Lit(right)) : (Lit(Math.Max(left, right)), 0);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < Segments * 3) return;
        DrawRow(rows.First, 0);
        if (stereo) DrawRow(rows.Second, segmentHeight + StereoGap);

        void DrawRow(int active, double y)
        {
            double width = (ActualWidth - (Segments - 1) * 3) / Segments;
            for (int i = 0; i < Segments; i++)
            {
                Brush fill = i < active ? MixerUi.Tone(i >= 13 ? "RedTone" : i >= 10 ? "AmberTone" : "GreenTone") : MixerUi.Tone("MeterOffTone");
                dc.DrawRoundedRectangle(fill, null, new Rect(i * (width + 3), y, width, segmentHeight), CornerRadius, CornerRadius);
            }
        }
    }

}

internal sealed class MonitorDial : FrameworkElement
{
    private int? percent;

    public MonitorDial()
    {
        Width = 114;
        Height = 76;
        HorizontalAlignment = HorizontalAlignment.Center;
    }

    public void Push(int? next)
    {
        if (percent == next) return;
        percent = next;
        System.Windows.Automation.AutomationProperties.SetItemStatus(this, next is int value ? $"{value}%" : "—");
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        const int dots = 36;
        for (int i = 0; i <= dots; i++)
            dc.DrawEllipse(MixerUi.Tone("DimTone"), null, PointAt(i / (double)dots), i % 6 == 0 ? 2 : 1.35, i % 6 == 0 ? 2 : 1.35);
        if (percent is int value)
            dc.DrawEllipse(MixerUi.Tone("RedTone"), null, PointAt(value / 100.0), 3.5, 3.5);
        Draw(percent is int known ? $"{known}%" : "—", 19, 57, 25, "TextTone");
        Draw(percent switch { 0 => "IN", 100 => "PB", null => L10n.Text("Waiting"), _ => "MIX" }, 9, 57, 47, "MutedTone");
        Draw("IN", 10, 16, 63, "MutedTone");
        Draw("PB", 10, 98, 63, "MutedTone");

        Point PointAt(double fraction)
        {
            double angle = (135 + 270 * fraction) * Math.PI / 180;
            return new(57 + 38 * Math.Cos(angle), 40 + 38 * Math.Sin(angle));
        }

        void Draw(string text, double size, double x, double y, string tone)
        {
            var glyphs = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(MixerUi.Mono, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal),
                size, MixerUi.Tone(tone), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(glyphs, new Point(x - glyphs.Width / 2, y));
        }
    }
}
