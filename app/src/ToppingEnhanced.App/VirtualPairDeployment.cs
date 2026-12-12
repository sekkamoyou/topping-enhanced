using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ToppingEnhanced.Core.Models;

namespace ToppingEnhanced.App;

internal enum VirtualPairOutcome { Failed, Applied, RestartRequired, Cancelled }
internal sealed record VirtualPairStatus(VirtualPairOutcome Outcome, string? Detail = null, int? HelperExitCode = null,
    string? Blocker = null);
internal sealed record VirtualPairRequest(int Pairs, string BackupRoot, Guid Token, string Language);
internal sealed record VirtualPairCompletion(VirtualPairStatus Status, bool Reconnected);

internal enum StreamPoolProvisioning { Unknown, Legacy, RestartPending, AwaitingPins, WindowsReady }
internal enum StreamPoolAction { None, Expand, RetryRestart }

internal static class VirtualResizeLifecycle
{
    internal static StreamPoolAction PoolAction(bool dspAvailable, StreamPoolProvisioning provisioning) =>
        dspAvailable ? StreamPoolAction.None : provisioning switch
        {
            StreamPoolProvisioning.Legacy => StreamPoolAction.Expand,
            StreamPoolProvisioning.RestartPending => StreamPoolAction.RetryRestart,
            _ => StreamPoolAction.None
        };

    internal static async Task<VirtualPairCompletion> RunAsync(Func<Task> release, Func<Task<VirtualPairStatus>> change,
        Func<Task<bool>> reconnect, Action resume)
    {
        try
        {
            await release();
            var status = await change();
            bool ready = status.Outcome == VirtualPairOutcome.Applied && await reconnect();
            return new(status, ready);
        }
        finally { resume(); }
    }

    internal static async Task<bool> WaitForReconnectAsync(Func<bool> probe, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        int delay = 250;
        do
        {
            if (await Task.Run(probe)) return true;
            TimeSpan remaining = timeout - clock.Elapsed;
            if (remaining <= TimeSpan.Zero) break;
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(delay, remaining.TotalMilliseconds)));
            delay = Math.Min(delay * 2, 1000);
        } while (clock.Elapsed < timeout);
        return false;
    }
}

internal static class VirtualPairDeployment
{
    internal const string Argument = "--set-virtual-pairs";

    internal static bool TryParse(string[] args, out VirtualPairRequest? request)
    {
        request = null;
        if (args.Length != 9 || args[0] != Argument || args[2] != "--confirmed" ||
            args[3] != "--backup-root" || args[5] != "--status-token" || args[7] != "--lang" ||
            !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int pairs) ||
            !VirtualChannels.ValidCount(pairs) || !Path.IsPathFullyQualified(args[4]) ||
            !Guid.TryParseExact(args[6], "N", out var token) || token == Guid.Empty ||
            args[8] is not (L10n.English or L10n.Korean)) return false;
        request = new(pairs, args[4], token, args[8]);
        return true;
    }

    internal static ProcessStartInfo BuildStartInfo(string executable, string assembly, VirtualPairRequest request)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = true, Verb = "runas" };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(assembly);
        foreach (var argument in new[] { Argument, request.Pairs.ToString(CultureInfo.InvariantCulture), "--confirmed",
            "--backup-root", request.BackupRoot, "--status-token", request.Token.ToString("N"), "--lang", request.Language })
            start.ArgumentList.Add(argument);
        return start;
    }

    internal static string? FindBackupRoot(string localAppData, string executable, string workingDirectory, string instance, string computer)
    {
        IEnumerable<string> Candidates()
        {
            yield return Path.Combine(localAppData, "ToppingEnhanced", "backups");
            string executableDirectory = Path.GetDirectoryName(executable)!;
            yield return Path.Combine(executableDirectory, "backups");
            foreach (string start in new[] { executableDirectory, workingDirectory })
                for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
                    if (File.Exists(Path.Combine(dir.FullName, "app", "ToppingEnhanced.sln")) &&
                        File.Exists(Path.Combine(dir.FullName, "scripts", "deployment.ps1")))
                        yield return Path.Combine(dir.FullName, "backups");
        }

        foreach (var candidate in Candidates())
            if (MatchesReceipt(candidate, instance, computer)) return candidate;
        return null;
    }

    internal static bool HasPendingRestart(string instance, string? backupRoot = null)
    {
        string computer = Environment.MachineName;
        backupRoot ??= FindBackupRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.ProcessPath!, Environment.CurrentDirectory, instance, computer);
        return backupRoot is not null && MatchesReceipt(backupRoot, instance, computer, requirePendingRestart: true);
    }

    internal static bool MatchesReceipt(string root, string instance, string computer, bool requirePendingRestart = false)
    {
        try
        {
            var path = Path.Combine(root, "active.json");
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > 64 * 1024) return false;
            using var receipt = JsonDocument.Parse(File.ReadAllText(path));
            var values = receipt.RootElement;
            return values.ValueKind == JsonValueKind.Object &&
                values.TryGetProperty("registryRequested", out var written) && written.ValueKind == JsonValueKind.True &&
                Matches("instanceId", instance) && Matches("computer", computer) &&
                (!requirePendingRestart || values.TryGetProperty("restartPending", out var pending) &&
                    pending.ValueKind == JsonValueKind.True);
            bool Matches(string key, string expected) => values.TryGetProperty(key, out var value) &&
                value.ValueKind == JsonValueKind.String && string.Equals(value.GetString(), expected, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return false;
        }
    }

    internal static Task<VirtualPairStatus> ApplyAsync(int pairs, string backupRoot, string language) =>
        // ShellExecute can block during elevation even though the process wait is asynchronous.
        Task.Run(async () =>
        {
            var request = new VirtualPairRequest(pairs, backupRoot, Guid.NewGuid(), language);
            string statusPath = StatusPath(request.Token);
            try
            {
                using var helper = Process.Start(BuildStartInfo(Environment.ProcessPath!,
                    Path.Combine(AppContext.BaseDirectory, "ToppingEnhanced.App.dll"), request));
                if (helper is null) return new VirtualPairStatus(VirtualPairOutcome.Failed, HelperExitCode: -1);
                await helper.WaitForExitAsync().ConfigureAwait(false);
                return ReadStatus(statusPath, helper.ExitCode);
            }
            catch (Win32Exception error)
            {
                return error.NativeErrorCode == 1223 ? new(VirtualPairOutcome.Cancelled) : new(VirtualPairOutcome.Failed, error.Message);
            }
            finally
            {
                try { File.Delete(statusPath); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        });

    internal static async Task<int> RunAsync(VirtualPairRequest request)
    {
        VirtualPairStatus result;
        try
        {
            result = new WindowsEndpointAccess().IsElevated
                ? await RunPowerShellAsync(request)
                : new(VirtualPairOutcome.Failed, L10n.Text("VirtualPairAdminRequired"));
        }
        catch (Exception error)
        {
            result = new(VirtualPairOutcome.Failed, error.Message);
        }

        if (result.Outcome == VirtualPairOutcome.Failed) CrashLog.Write("Virtual channel profile update", result.Detail);
        using var status = new FileStream(StatusPath(request.Token), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(status, result);
        return result.Outcome == VirtualPairOutcome.Failed ? 1 : 0;
    }

    private static async Task<VirtualPairStatus> RunPowerShellAsync(VirtualPairRequest request)
    {
        string script = EmbeddedPlanScript(request.Pairs, request.Language) +
            "\nSet-InstalledVirtualPairs $VirtualPairs -BackupRoot $env:TOPPING_ENHANCED_RESIZE_BACKUP\n";
        string executable = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        start.Environment["TOPPING_ENHANCED_RESIZE_BACKUP"] = request.BackupRoot;
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command",
            "[Console]::InputEncoding = [Text.Encoding]::UTF8; [Console]::OutputEncoding = [Text.Encoding]::UTF8; " +
            "$ErrorActionPreference = 'Stop'; try { & ([ScriptBlock]::Create([Console]::In.ReadToEnd())); exit 0 } " +
            "catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }" })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Could not start Windows PowerShell.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteAsync(script);
        process.StandardInput.Close();
        await process.WaitForExitAsync();
        return ParseOutput(await output, await errors, process.ExitCode);
    }

    internal static VirtualPairStatus ParseOutput(string output, string error, int exitCode)
    {
        string value = output.EndsWith("\r\n", StringComparison.Ordinal) ? output[..^2] :
            output.EndsWith('\n') ? output[..^1] : output;
        if (exitCode == 0)
        {
            if (value == "Applied") return new(VirtualPairOutcome.Applied);
            if (value == "RestartRequired") return new(VirtualPairOutcome.RestartRequired);
            const string blocked = "RestartRequired|";
            if (value.StartsWith(blocked, StringComparison.Ordinal) && IsBlocker(value[blocked.Length..]))
                return new(VirtualPairOutcome.RestartRequired, Blocker: value[blocked.Length..]);
        }
        string detail = error.Trim();
        return new(VirtualPairOutcome.Failed, detail.Length > 0 ? detail :
            exitCode == 0 ? "PowerShell returned an invalid resize status." : $"PowerShell exit code {exitCode}.");
    }

    private static bool IsBlocker(string name) => name.Length <= 80 &&
        Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9_ .-]*\.exe\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static VirtualPairStatus ReadStatus(string path, int exitCode)
    {
        try
        {
            var file = new FileInfo(path);
            if (file.Exists && file.Length <= 64 * 1024 && (file.Attributes & FileAttributes.ReparsePoint) == 0 &&
                JsonSerializer.Deserialize<VirtualPairStatus>(File.ReadAllText(path)) is { } result &&
                Enum.IsDefined(result.Outcome) && (exitCode == 0 || result.Outcome == VirtualPairOutcome.Failed) &&
                (result.Blocker is null || result.Outcome == VirtualPairOutcome.RestartRequired && IsBlocker(result.Blocker)))
                return result;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return new(VirtualPairOutcome.Failed, HelperExitCode: exitCode);
    }

    private static string StatusPath(Guid token) => Path.Combine(Path.GetTempPath(), $"topping-enhanced-resize-{token:N}.json");

    internal static string EmbeddedPlanScript(int pairs, string language = "en")
    {
        string number = pairs.ToString(CultureInfo.InvariantCulture);
        return ReadResource("setup-strings") + "\n. {\n" + ReadResource("deployment") +
            $"\n}} -Embedded -PreferredLanguage {language} -VirtualPairs {number}\n";
    }

    private static string ReadResource(string name)
    {
        using var stream = typeof(VirtualPairDeployment).Assembly.GetManifestResourceStream($"VirtualPairs.{name}.ps1")
            ?? throw new InvalidOperationException("Missing embedded deployment script.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
