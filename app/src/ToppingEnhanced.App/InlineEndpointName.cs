using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Models;
using static ToppingEnhanced.App.MixerUi;

namespace ToppingEnhanced.App;

internal sealed class InlineEndpointName : Grid
{
    private const double PreferredEditorMinWidth = 112;
    private readonly Grid titleRow;
    private readonly TextBlock title;
    private readonly Button pencil;
    private readonly TextBox editor;
    private readonly Func<string> currentName;
    private readonly string? physicalBusLabel;
    private readonly Func<bool> canEdit;

    public InlineEndpointName(EndpointKey key, double size, Func<string> currentName, Func<bool> canEdit,
        Func<string, Task> commit, Action<string> notify, bool readOnly)
    {
        this.currentName = currentName;
        physicalBusLabel = key.PlaybackBus.HasValue ? key.HardwareLabel : null;
        this.canEdit = canEdit;
        MinHeight = 24;
        ClipToBounds = true;
        Background = Brushes.Transparent;
        titleRow = GridWithColumns(new(1, GridUnitType.Star), GridLength.Auto);
        titleRow.HorizontalAlignment = HorizontalAlignment.Left;
        titleRow.VerticalAlignment = VerticalAlignment.Center;
        title = Text("", size, bold: true);
        Put(titleRow, title);
        Children.Add(titleRow);

        pencil = new Button
        {
            Style = (Style)Application.Current.FindResource("RenamePencil"), Content = "✎", Tag = this,
            Width = 16, Height = 22, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0),
            FontSize = 13, ToolTip = L10n.Text("RenameEndpoint"), IsEnabled = !readOnly
        };
        Accessible(pencil, L10n.Format("EditEndpointName", key.HardwareLabel));
        pencil.Click += (_, _) => Begin();
        Put(titleRow, pencil, 1);

        editor = new TextBox
        {
            Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Height = 24,
            MaxLength = ChannelName.MaxLength, FontSize = Math.Min(14, size)
        };
        Accessible(editor, L10n.Format("EndpointName", key.HardwareLabel));
        Children.Add(editor);
        SizeChanged += (_, _) => FitEditor();
        title.MouseLeftButtonDown += (_, args) =>
        {
            if (args.ClickCount == 2) { Begin(); args.Handled = true; }
        };
        editor.LostKeyboardFocus += (_, _) => End();
        editor.KeyDown += async (_, args) =>
        {
            if (args.Key == Key.Escape) { End(); args.Handled = true; }
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            string name = editor.Text.Trim();
            if (!ChannelName.IsValid(name) && !(name.Length == 0 && key.VirtualChannel.HasValue))
            {
                notify("InvalidEndpointName");
                return;
            }
            End();
            await commit(name);
        };
        RefreshName();
    }

    public void RevealOnHover(FrameworkElement header)
    {
        if (header is Panel panel) panel.Background ??= Brushes.Transparent;
        pencil.Tag = header;
    }

    public bool ReservesPencilSpace { get; set; }
    public double TitleHeight { set => title.Height = value; }

    public void RefreshName()
    {
        title.Text = currentName();
        title.ToolTip = physicalBusLabel is null || title.Text == physicalBusLabel
            ? title.Text : $"{title.Text} · {physicalBusLabel}";
    }

    public void Begin()
    {
        if (!canEdit() || editor.IsVisible) return;
        editor.Text = currentName();
        FitEditor();
        titleRow.Visibility = Visibility.Collapsed;
        editor.Visibility = Visibility.Visible;
        editor.Focus();
        editor.SelectAll();
    }

    private void End()
    {
        if (editor.Visibility == Visibility.Collapsed) return;
        editor.Visibility = Visibility.Collapsed;
        titleRow.Visibility = Visibility.Visible;
    }

    private void FitEditor()
    {
        editor.MinWidth = Math.Min(PreferredEditorMinWidth, ActualWidth);
        editor.Height = Math.Clamp(ActualHeight, 16, 24);
    }
}
