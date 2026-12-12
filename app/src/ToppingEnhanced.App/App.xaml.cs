using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Models;
using ToppingEnhanced.Core.Storage;

namespace ToppingEnhanced.App;

public partial class DesktopApp : Application
{
    private Mutex? instance;
    private EventWaitHandle? activate;
    private RegisteredWaitHandle? activationWait;

    static DesktopApp() =>
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);

    public DesktopApp()
    {
        DispatcherUnhandledException += (_, args) => CrashLog.Write("WPF dispatcher unhandled exception", args.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            CrashLog.Write($"AppDomain unhandled exception (terminating: {args.IsTerminating})", args.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            CrashLog.Write("Unobserved task exception", args.Exception);
            args.SetObserved();
        };
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.FirstOrDefault() == VirtualPairDeployment.Argument)
        {
            try
            {
                if (!VirtualPairDeployment.TryParse(e.Args, out var request) || request is null) { Shutdown(2); return; }
                L10n.Apply(Resources, request.Language, System.Globalization.CultureInfo.CurrentUICulture);
                Shutdown(await VirtualPairDeployment.RunAsync(request));
            }
            catch (Exception error) { CrashLog.Write("Virtual channel deployment helper", error); Shutdown(1); }
            return;
        }
        if (e.Args.FirstOrDefault() == EndpointNameBatch.Argument)
        {
            Shutdown(e.Args.Length == 2 ? EndpointNameBatch.Run(e.Args[1]) : -1);
            return;
        }
        if (e.Args.SequenceEqual(new[] { "--package-smoke" }))
        {
            try
            {
                var previewWindow = new MainWindow(preview: true, readOnly: true, previewLanguage: L10n.English);
                previewWindow.QaEnableDaw();
                var bitmap = RenderPreviewBitmap(previewWindow, 1080, 640);
                if (previewWindow.Icon is null || !previewWindow.QaHasWordmark ||
                    previewWindow.QaProtectionButton.IsChecked == true || previewWindow.QaProtectionButton.IsEnabled)
                    throw new InvalidOperationException("The packaged app branding or locked preview mode is unavailable.");
                previewWindow.ChangeLanguage(L10n.Korean);
                RenderPreviewBitmap(previewWindow, bitmap.PixelWidth, bitmap.PixelHeight);
                if (L10n.Language != L10n.Korean || previewWindow.QaProtectionButton.IsChecked == true || previewWindow.QaProtectionButton.IsEnabled)
                    throw new InvalidOperationException("The packaged app could not switch languages while locked.");
                Shutdown();
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                Shutdown(1);
            }
            return;
        }
        if (e.Args.FirstOrDefault() == "--render-qa")
        {
            int width = 1560, height = 920;
            int pairs = VirtualChannels.DefaultVirtualPairs;
            if (e.Args.Length is not (3 or 5 or 6 or 7) ||
                e.Args.Length >= 6 && e.Args[5] is not ("en" or "ko") ||
                e.Args.Length == 7 && (!int.TryParse(e.Args[6], out pairs) || !VirtualChannels.ValidCount(pairs)) ||
                e.Args.Length >= 5 && (!int.TryParse(e.Args[3], out width) || !int.TryParse(e.Args[4], out height) || width <= 0 || height <= 0))
            {
                Shutdown(2);
                return;
            }
            try
            {
                await InteractivePreview.Capture(e.Args[1], e.Args[2], width, height, e.Args.ElementAtOrDefault(5), pairs);
                Shutdown();
            }
            catch (Exception error)
            {
                try { File.WriteAllText(e.Args[1] + ".error.txt", error.ToString()); }
                finally { Shutdown(1); }
            }
            return;
        }
        if (e.Args.FirstOrDefault() == "--rename-endpoint")
        {
            if (!StartupOptions.TryParse(e.Args, out var helper) || helper?.Rename is not { } command)
            {
                Shutdown((int)EndpointRenameResult.InvalidCommand);
                return;
            }
            try
            {
                var renamer = new WindowsAudioEndpointRenamer(new WindowsEndpointAccess());
                Shutdown((int)renamer.RunHelper(command!));
            }
            catch (Exception error)
            {
                CrashLog.Write("Windows endpoint rename helper", error);
                Shutdown((int)EndpointRenameResult.Failed);
            }
            return;
        }
        if (e.Args.FirstOrDefault() is "--inspect-endpoints" or "--render-preview")
        {
            bool inspect = e.Args[0] == "--inspect-endpoints";
            int width = 1560, height = 920;
            int pairs = VirtualChannels.DefaultVirtualPairs;
            bool valid = inspect ? e.Args.Length == 2 :
                (e.Args.Length is 2 or 3 or 5 or 6 or 7) &&
                (e.Args.Length < 6 || e.Args[5] is "en" or "ko") &&
                (e.Args.Length != 7 || int.TryParse(e.Args[6], out pairs) && VirtualChannels.ValidCount(pairs)) &&
                (e.Args.Length == 2 || e.Args[2] is "io" or "io-linked" or "io-armed" or "io-unlinked-phantom" or "daw" or "daw-renamed" or "mix" or "hardware-loopback" or "direct-loopback" or "collapsed" or "showcase" or "showcase-mix" or "disconnected" or "connected-toast" or "workspace-toast" or "warning-toast" or "stream-mix" or "hardware-inputs" or "hardware-outputs") &&
                (e.Args.Length < 5 || int.TryParse(e.Args[3], out width) && int.TryParse(e.Args[4], out height) && width > 0 && height > 0);
            if (!valid)
            {
                Shutdown(2);
                return;
            }
            try
            {
                if (inspect) File.WriteAllText(e.Args[1], new WindowsEndpointAccess().Inspect());
                else RenderPreview(e.Args[1], e.Args.ElementAtOrDefault(2), width, height, e.Args.ElementAtOrDefault(5), pairs);
                Shutdown();
            }
            catch (Exception error)
            {
                try { File.WriteAllText(e.Args[1] + ".error.txt", error.ToString()); }
                finally { Shutdown(1); }
            }
            return;
        }

        if (!StartupOptions.TryParse(e.Args, out var options) || options is null)
        {
            Shutdown(2);
            return;
        }
        if (options.SmokeTest)
        {
            var smoke = new MainWindow(readOnly: true);
            MainWindow = smoke;
            await smoke.SmokeTestAsync();
            return;
        }

        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        string mode = options.Mock ? "Mock" : "Live";
        if (options.ReadOnly) mode += ".ReadOnly";
        string name = @"Local\ToppingEnhanced." + identity.User!.Value + "." + mode;
        activate = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activate");
        instance = new Mutex(true, name, out bool first);
        if (!first)
        {
            if (!options.Minimized) activate.Set();
            instance.Dispose();
            instance = null;
            Shutdown();
            return;
        }

        var window = new MainWindow(options.Mock, readOnly: options.ReadOnly);
        MainWindow = window;
        activationWait = ThreadPool.RegisterWaitForSingleObject(activate,
            (_, _) => Dispatcher.InvokeAsync(window.RestoreWindow), null, Timeout.Infinite, false);
        if (!options.Minimized) window.Show();
    }

    private static void RenderPreview(string location, string? tab, int width, int height, string? language, int pairs)
    {
        var window = new MainWindow(preview: true, previewLanguage: language,
            previewPairs: tab == "stream-mix" ? VirtualChannels.MaxVirtualPairs : pairs);
        window.SelectHardwareTab(tab switch
        {
            "hardware-outputs" => HardwareTab.Outputs,
            "mix" or "showcase-mix" => HardwareTab.Mixer,
            "hardware-loopback" => HardwareTab.HardwareLoopback,
            "direct-loopback" => HardwareTab.VirtualLoopback,
            _ => HardwareTab.Inputs
        });
        if (tab == "collapsed") window.SetHardwareExpanded(false);
        if (tab is "io-linked" or "io-armed") window.QaAnalogIo(armed: tab == "io-armed");
        if (tab == "io-unlinked-phantom") window.QaAnalogIo(armed: false, linked: false, phantom: true);
        if (tab is "daw" or "daw-renamed" or "showcase" or "showcase-mix" or "io-unlinked-phantom") window.QaEnableDaw();
        if (tab == "daw-renamed")
            window.QaRenameEndpoint(EndpointKey.Bus(3), language == L10n.Korean ? "방송용 DAW" : "Studio Return").GetAwaiter().GetResult();
        if (tab == "disconnected") window.QaShowDisconnected();
        if (tab == "connected-toast") window.QaShowReconnected();
        if (tab == "workspace-toast") window.QaShowNotice("WorkspaceRead", "Main");
        if (tab == "warning-toast") window.QaShowNotice("StreamMixRestartBlocked", "AudioHost.exe");
        if (tab == "stream-mix") window.QaShowStreamMix();
        if (tab == "hardware-outputs") window.QaHardwareOutputs();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(RenderPreviewBitmap(window, width, height)));
        using var stream = File.Create(location);
        encoder.Save(stream);
    }

    private static RenderTargetBitmap RenderPreviewBitmap(MainWindow window, int width, int height)
    {
        var layout = window.PreviewContent;
        layout.Measure(new Size(width, height));
        layout.Arrange(new Rect(0, 0, width, height));
        layout.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(layout);
        return bitmap;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        activationWait?.Unregister(null);
        activate?.Dispose();
        if (instance is not null) { instance.ReleaseMutex(); instance.Dispose(); }
        base.OnExit(e);
    }
}
