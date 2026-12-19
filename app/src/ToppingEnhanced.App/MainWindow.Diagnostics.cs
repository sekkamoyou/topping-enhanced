using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using static ToppingEnhanced.App.MixerUi;

namespace ToppingEnhanced.App;

public partial class MainWindow
{
    private LoopbackDiagnostics? loopbackDiagnostics;
    private CancellationTokenSource? diagnosticStop;
    private Task? diagnosticTask;

    private static string DiagnosticFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "topping-enhanced", "diagnostics");

    private void AddLoopbackDiagnostics(ContextMenu menu)
    {
        var group = new MenuItem { Header = L10n.Text("LoopbackDiagnostics") };
        if (diagnosticStop is { } stop)
        {
            Item(group, L10n.Text("MarkDiagnostic"), () =>
            {
                if (loopbackDiagnostics is not { } active) return;
                active.Mark();
                Notify("DiagnosticMarked");
            }, !stop.IsCancellationRequested);
            Item(group, L10n.Text("StopDiagnostics"), () => diagnosticStop?.Cancel(), !stop.IsCancellationRequested);
        }
        else
        {
            Item(group, L10n.Text("StartDiagnostics"), () =>
            {
                if (diagnosticStop is not null || !DarkWindow.ConfirmLoopbackDiagnostics(this) || exiting) return;
                diagnosticTask = RunDiagnosticsAsync();
            }, online && !exiting && !changingPairs);
        }
        Item(group, L10n.Text("OpenDiagnostics"), () =>
        {
            try { Process.Start(new ProcessStartInfo(DiagnosticFolder) { UseShellExecute = true }); }
            catch (Exception error) when (Expected(error) || error is Win32Exception) { Report("DiagnosticFailed", error); }
        }, Directory.Exists(DiagnosticFolder));
        menu.Items.Add(group);
    }

    private async Task RunDiagnosticsAsync()
    {
        using var stop = new CancellationTokenSource();
        diagnosticStop = stop;
        var session = loopbackDiagnostics = new LoopbackDiagnostics();
        try
        {
            string path = Path.Combine(DiagnosticFolder, $"loopback-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.csv");
            await Task.Run(() => session.RunAsync(path, stop.Token, () => Dispatcher.InvokeAsync(() =>
            {
                if (diagnosticStop == stop && !stop.IsCancellationRequested) Notify("DiagnosticStarted");
            })));
            if (!exiting) Notify("DiagnosticStopped");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error)
        {
            // An optional capture or disk error must never tear down the mixer.
            if (exiting) CrashLog.Write("Loopback diagnostics", error);
            else Report("DiagnosticFailed", error);
        }
        finally
        {
            diagnosticStop = null;
            loopbackDiagnostics = null;
            diagnosticTask = null;
        }
    }
}
