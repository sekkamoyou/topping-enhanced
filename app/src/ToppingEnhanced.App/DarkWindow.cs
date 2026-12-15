using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using static ToppingEnhanced.App.MixerUi;

namespace ToppingEnhanced.App;

internal static class DarkWindow
{
    public static Window Create(Window owner, string title, FrameworkElement body, double width, double height = 0)
    {
        var window = new Window
        {
            Owner = owner, Title = title, Width = width, Background = Tone("CardTone"),
            FontFamily = owner.FontFamily, Foreground = Tone("TextTone"), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.None, ResizeMode = height > 0 ? ResizeMode.CanResize : ResizeMode.NoResize,
            ShowInTaskbar = false, UseLayoutRounding = true
        };
        if (height > 0) window.Height = height;
        else window.SizeToContent = SizeToContent.Height;
        WindowChrome.SetWindowChrome(window, new WindowChrome { CaptionHeight = 0, GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(height > 0 ? 5 : 0), CornerRadius = new CornerRadius(0) });

        var shell = new Grid();
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        shell.RowDefinitions.Add(new RowDefinition());
        var header = GridWithColumns(new(1, GridUnitType.Star), GridLength.Auto);
        header.Margin = new Thickness(16, 0, 6, 0);
        header.Background = Brushes.Transparent;
        header.MouseLeftButtonDown += (_, args) => { if (args.ButtonState == MouseButtonState.Pressed) window.DragMove(); };
        Put(header, Text(title, 14, bold: true));
        var close = new Button { Style = (Style)owner.FindResource("CaptionButton"), Tag = Tone("RedTone"),
            VerticalAlignment = VerticalAlignment.Center, ToolTip = L10n.Text("Close"), Content = new System.Windows.Shapes.Path
            {
                Style = (Style)owner.FindResource("CaptionIcon"), Data = (Geometry)owner.FindResource("CloseIcon")
            }
        };
        Accessible(close, L10n.Text("Close"));
        close.Click += (_, _) => window.Close();
        Put(header, close, 1);
        Put(shell, new Border { BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = Tone("HairlineTone"), Child = header });
        Put(shell, body, row: 1);
        window.Content = new Border { Background = Tone("CardTone"), BorderBrush = Tone("TrayBorderTone"),
            BorderThickness = new Thickness(1), Child = shell };
        window.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            window.Close();
            args.Handled = true;
        };
        return window;
    }

    public static bool ConfirmLoopbackDiagnostics(Window owner) =>
        Confirm(owner, L10n.Text("LoopbackDiagnostics"), L10n.Text("LoopbackDiagnosticInfo"), L10n.Text("StartDiagnostics"), false);

    public static bool ConfirmPresetNames(Window owner, int count) => Confirm(owner, L10n.Text("PresetImportConfirmation"),
        L10n.Format("ConfirmPresetNames", count), L10n.Text("ApplyToWindows"), false);

    public static bool ConfirmPresetOverwrite(Window owner, string name) =>
        Confirm(owner, L10n.Text("OverwritePreset"), L10n.Format("ConfirmPresetOverwrite", name), L10n.Text("Overwrite"), true);

    public static bool ConfirmPhantom(Window owner, string prompt) =>
        Confirm(owner, L10n.Text("PhantomPower"), prompt, L10n.Text("ChangePhantom"), true);

    public static bool ConfirmVirtualPairs(Window owner, bool streamMix = false) =>
        Confirm(owner, L10n.Text(streamMix ? "StreamMixUpgrade" : "ExpandDriverPool"),
            L10n.Text(streamMix ? "ConfirmStreamMixUpgrade" : "ConfirmVirtualPairs"), L10n.Text("ChangeVirtualPairs"), false);

    public static bool ConfirmStreamMixRestart(Window owner, string? blocker) =>
        Confirm(owner, L10n.Text("StreamMixRetryRestart"), blocker is null ? L10n.Text("ConfirmStreamMixRestart") :
            L10n.Format("ConfirmStreamMixRestartBlocked", blocker), L10n.Text("StreamMixRetryRestart"), false);

    private static bool Confirm(Window owner, string title, string prompt, string action, bool danger)
    {
        var panel = new StackPanel { Margin = new Thickness(20, 16, 20, 19) };
        var text = Text(prompt, 14);
        text.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(text);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 20, 0, 0) };
        panel.Children.Add(actions);
        var cancel = new Button { Content = L10n.Text("Cancel"), MinWidth = 66, IsCancel = true, IsDefault = true };
        var confirm = new Button { Content = action, MinWidth = 86, Margin = new Thickness(8, 0, 0, 0) };
        if (danger) confirm.Background = Tone("RedTone");
        actions.Children.Add(cancel);
        actions.Children.Add(confirm);
        var dialog = Create(owner, title, panel, 408);
        confirm.Click += (_, _) => dialog.DialogResult = true;
        return dialog.ShowDialog() == true;
    }
}
