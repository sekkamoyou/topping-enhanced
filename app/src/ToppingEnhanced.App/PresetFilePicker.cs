using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static ToppingEnhanced.App.MixerUi;

namespace ToppingEnhanced.App;

internal static class PresetFilePicker
{
    private sealed record Entry(string Name, string Path, bool Directory);

    public static string? Select(Window owner, bool save = false)
    {
        string start = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var dialog = Create(owner, save, Directory.Exists(start) ? start : Environment.CurrentDirectory, out var selection);
        return dialog.ShowDialog() == true ? selection() : null;
    }

    internal static Window Create(Window owner, bool save, string start, out Func<string?> selection)
    {
        string? result = null;
        selection = () => result;
        string folder = start;
        var body = new Grid { Margin = new Thickness(18, 14, 18, 16) };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition());
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var navigation = GridWithColumns(GridLength.Auto, new(1, GridUnitType.Star));
        var up = new Button { Content = L10n.Text("ParentFolder"), Margin = new Thickness(0, 0, 10, 0) };
        var location = Text("", 12, "MutedTone");
        Put(navigation, up);
        Put(navigation, location, 1);
        Put(body, navigation);

        var files = new ListBox { DisplayMemberPath = nameof(Entry.Name), Margin = new Thickness(0, 8, 0, 8) };
        Accessible(files, L10n.Text("PresetFiles"));
        Put(body, files, row: 1);
        var error = Text("", 11, "AlertTextTone");
        error.Margin = new Thickness(0, 0, 0, 6);
        error.TextWrapping = TextWrapping.Wrap;
        error.Visibility = Visibility.Collapsed;
        Put(body, error, row: 2);

        var actions = GridWithColumns(new(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto);
        var path = new TextBox { Height = 30, VerticalContentAlignment = VerticalAlignment.Center,
            Text = save ? "ToppingEnhanced-preset.json" : "", ToolTip = L10n.Text("JsonPath") };
        Accessible(path, L10n.Text("JsonPath"));
        var cancel = new Button { Content = L10n.Text("Cancel"), IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        var accept = new Button { Content = save ? L10n.Text("Save") : L10n.Text("Open"), Margin = new Thickness(8, 0, 0, 0) };
        Put(actions, path);
        Put(actions, cancel, 1);
        Put(actions, accept, 2);
        Put(body, actions, row: 3);

        var window = DarkWindow.Create(owner, save ? L10n.Text("ExportPreset") : L10n.Text("ImportPreset"), body, 620, 465);
        window.Loaded += (_, _) => path.Focus();
        up.Click += (_, _) => Run(() =>
        {
            var parent = Directory.GetParent(folder);
            if (parent is not null) Navigate(parent.FullName);
            else
            {
                files.ItemsSource = DriveInfo.GetDrives().Select(drive => new Entry(drive.Name, drive.RootDirectory.FullName, true)).ToArray();
                location.Text = L10n.Text("Drives");
                up.IsEnabled = false;
            }
        });
        files.SelectionChanged += (_, _) =>
        {
            if (files.SelectedItem is Entry { Directory: false } entry) path.Text = entry.Name;
        };
        files.MouseDoubleClick += (_, _) => OpenSelected();
        files.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            OpenSelected();
        };
        path.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            Run(AcceptPath);
        };
        accept.Click += (_, _) => Run(AcceptPath);
        Run(() => Navigate(start));
        return window;

        void OpenSelected()
        {
            if (files.SelectedItem is not Entry entry) return;
            if (entry.Directory) Run(() => Navigate(entry.Path));
            else
            {
                path.Text = entry.Name;
                Run(AcceptPath);
            }
        }

        void Navigate(string directory)
        {
            var entries = Directory.EnumerateDirectories(directory)
                .OrderBy(item => item, StringComparer.CurrentCultureIgnoreCase)
                .Select(item => new Entry(Path.GetFileName(item) + "\\", item, true))
                .Concat(Directory.EnumerateFiles(directory, "*.json")
                    .OrderBy(item => item, StringComparer.CurrentCultureIgnoreCase)
                    .Select(item => new Entry(Path.GetFileName(item), item, false))).ToArray();
            folder = directory;
            location.Text = directory;
            location.ToolTip = directory;
            files.ItemsSource = entries;
            up.IsEnabled = true;
            if (!save) path.Clear();
        }

        void AcceptPath()
        {
            if (string.IsNullOrWhiteSpace(path.Text)) { ShowError("EnterJsonPath"); return; }
            string requested = Path.GetFullPath(path.Text.Trim().Trim('"'), folder);
            if (Directory.Exists(requested)) { Navigate(requested); return; }
            if (save && !Path.HasExtension(requested)) requested += ".json";
            if (!string.Equals(Path.GetExtension(requested), ".json", StringComparison.OrdinalIgnoreCase))
            {
                ShowError("SelectJsonPreset");
                return;
            }
            if (!save && !File.Exists(requested)) { ShowError("PresetNotFound"); return; }
            if (save && !Directory.Exists(Path.GetDirectoryName(requested))) { ShowError("PresetFolderNotFound"); return; }
            if (save && File.Exists(requested) && !DarkWindow.ConfirmPresetOverwrite(window, Path.GetFileName(requested))) return;
            result = requested;
            window.DialogResult = true;
        }

        void Run(Action action)
        {
            error.Visibility = Visibility.Collapsed;
            try { action(); }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException or System.Security.SecurityException)
            {
                CrashLog.Write("Preset file picker", problem);
                ShowError("PresetPathUnavailable");
            }
        }

        void ShowError(string key)
        {
            error.Text = L10n.Text(key);
            error.Visibility = Visibility.Visible;
        }
    }
}
