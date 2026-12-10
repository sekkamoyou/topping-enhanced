using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using ToppingEnhanced.App;
using ToppingEnhanced.Core.Storage;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class StartupAndSetupTests
{
    [Theory]
    [InlineData("--minimized --read-only", true, true)]
    [InlineData("--read-only --minimized", true, true)]
    [InlineData("--tray", true, false)]
    [InlineData("--read-only", false, true)]
    public void ParsesWindowAndReadOnlyFlags(string arguments, bool minimized, bool readOnly)
    {
        Assert.True(StartupOptions.TryParse(arguments.Split(' '), out var options));
        Assert.Equal(minimized, options!.Minimized);
        Assert.Equal(readOnly, options.ReadOnly);
        Assert.Null(options.Rename);
    }

    [Fact]
    public void SeparatesExplicitRenameHelperAndRequiresReadOnlyForSmoke()
    {
        const string id = "{0.0.0.00000000}.{22222222-2222-4222-8222-222222222222}";
        Assert.True(StartupOptions.TryParse(["--rename-endpoint", id, "Studio", "--sd-key", "sd1"], out var helper));
        Assert.Equal("Studio", helper!.Rename!.Name);
        Assert.False(StartupOptions.TryParse(["--read-only", "--rename-endpoint", id, "Studio"], out _));
        Assert.False(StartupOptions.TryParse(["--rename-endpoint", id, "Studio", "--read-only"], out _));
        Assert.False(StartupOptions.TryParse(["--smoke-test"], out _));
        Assert.True(StartupOptions.TryParse(["--read-only", "--smoke-test"], out var smoke));
        Assert.True(smoke!.SmokeTest);
    }

    [Fact]
    public void LoadsOldConfigWithCloseToTrayDefaultAndSavesBothPreferences()
    {
        var folder = Directory.CreateTempSubdirectory("ToppingEnhancedConfigTests-").FullName;
        try
        {
            var store = new ChannelConfigStore(folder);
            Assert.True(store.Load().MinimizeToTrayOnClose);
            store.Save(ChannelConfiguration.Default());
            string file = Path.Combine(folder, "channel-config.json");
            var old = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            old.Remove("MinimizeToTrayOnClose");
            old.Remove("StartWithWindows");
            File.WriteAllText(file, old.ToJsonString());

            Assert.True(store.Load().MinimizeToTrayOnClose);
            Assert.False(store.Load().StartWithWindows);
            store.Save(store.Load() with { StartWithWindows = true, MinimizeToTrayOnClose = false });
            Assert.True(store.Load().StartWithWindows);
            Assert.False(store.Load().MinimizeToTrayOnClose);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task ChecksReleaseScriptSyntaxAndDryRun()
    {
        var output = await RunPowerShell("-File", Path.Combine("scripts", "package-release.ps1"), "-CheckOnly");
        Assert.Contains("CheckOnly", output);
        Assert.Contains("Release scripts parsed successfully", output);
    }

    [Theory]
    [InlineData("ja-JP", "Check only")]
    [InlineData("de-DE", "Check only")]
    [InlineData("ko-KR", "확인 전용")]
    public async Task SetupAndUninstallFollowWindowsLanguage(string culture, string expected)
    {
        string command = $$"""
            $ErrorActionPreference = 'Stop'
            [Console]::OutputEncoding = [Text.Encoding]::UTF8
            $culture = [Globalization.CultureInfo]::GetCultureInfo('{{culture}}')
            [Globalization.CultureInfo]::DefaultThreadCurrentUICulture = $culture
            [Threading.Thread]::CurrentThread.CurrentUICulture = $culture
            $env:LOCALAPPDATA = Join-Path ([IO.Path]::GetTempPath()) ('ToppingEnhancedLanguage-' + [Guid]::NewGuid())
            function Get-PnpDevice { param([switch]$PresentOnly) }
            function Get-Service { param([string]$Name, $ErrorAction) }
            & .\scripts\setup.ps1 -CheckOnly -LegacyBackupRoot $env:LOCALAPPDATA 6>&1 | ForEach-Object { "setup: $_" }
            & .\scripts\uninstall.ps1 -CheckOnly 6>&1 | ForEach-Object { "uninstall: $_" }
            """;
        var output = await RunPowerShell("-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(command)));
        Assert.Contains($"setup: {expected}", output);
        Assert.Contains($"uninstall: {expected}", output);
    }

    [Fact]
    public async Task DeploymentBuildsMatchingSixAndTwelvePairPlansWithoutRegistryAccess()
    {
        const string command = """
            $ErrorActionPreference = 'Stop'
            . .\scripts\deployment.ps1 -PreferredLanguage en
            if ($VirtualPairs -ne 12) { throw 'Deployment must provision twelve pairs by default' }
            function Test-Path { throw 'Registry or filesystem access during pure plan generation' }
            function Get-Item { throw 'Registry access during pure plan generation' }
            $id = 'USB\VID_152A&PID_8756\SYNTHETIC'
            $small = New-VirtualProfilePlan $id 6
            $large = New-VirtualProfilePlan $id
            $a = @($small.Values | Where-Object Name -eq PinNameGuid)
            $b = @($large.Values | Where-Object Name -eq PinNameGuid)
            if ($a.Count -ne 12 -or $b.Count -ne 24 -or @($b.Value | Sort-Object -Unique).Count -ne 24) { throw 'Pin count or GUID collision' }
            foreach ($entry in $b) {
                if ($entry.Value -notmatch '^\{[a-f0-9-]{36}\}$') { throw 'Malformed pin GUID' }
            }
            foreach ($entry in $a) {
                $expected = $b | Where-Object Key -eq $entry.Key
                if ($expected.Value -ne $entry.Value) { throw 'An original pin changed' }
            }
            if ($a[0].Value -ne '{ed2f6647-563b-8811-ba22-e9e2cd242c4c}') { throw "Original render GUID changed: $($a[0].Value)" }
            foreach ($leaf in 'plb\sd16','rec\sd17','vc_out\Vchan_23','vc_in\Vchan_23') {
                if (-not ($large.Trees | Where-Object { $_.EndsWith($leaf) })) { throw "Missing $leaf" }
                if ($small.Trees | Where-Object { $_.EndsWith($leaf) }) { throw "Unexpected $leaf" }
            }
            foreach ($scenario in @(@{ Plan = $small; Channels = 12 }, @{ Plan = $large; Channels = 24 })) {
                $loopbacks = @($scenario.Plan.Values | Where-Object Name -Match '^w_VirtIn\d+_VirtOut\d+$')
                if ($loopbacks.Count -ne $scenario.Channels * $scenario.Channels) { throw 'Incomplete virtual loopback matrix' }
                foreach ($entry in $loopbacks) {
                    if ([BitConverter]::ToUInt32($entry.Value, 0) -ne 0) { throw "Loopback starts enabled: $($entry.Name)" }
                }
                $playback = @($scenario.Plan.Values | Where-Object Name -Match '^w_VirtIn\d+_DevOut\d+$')
                if ($playback.Count -ne $scenario.Channels * 8) { throw 'Incomplete playback matrix' }
                foreach ($entry in $playback) {
                    if ($entry.Name -notmatch '^w_VirtIn(\d+)_DevOut(\d+)$') { throw "Unexpected route: $($entry.Name)" }
                    $expected = if (([int]$Matches[1] % 2) -eq [int]$Matches[2]) { 0x01000000 } else { 0 }
                    if ([BitConverter]::ToUInt32($entry.Value, 0) -ne $expected) { throw "Wrong playback gain: $($entry.Name)" }
                }
            }
            $delta = Compare-VirtualProfilePlan $small $large
            $undo = Compare-VirtualProfilePlan $large $small
            if ($delta.Trees.Count -ne 48 -or $undo.Trees.Count -ne 0 -or $undo.Values.Count -ne 0) { throw 'Incorrect topology delta' }
            'Synthetic six and twelve pair profiles verified'
            """;
        var output = await RunPowerShell("-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(command)));
        Assert.Contains("Synthetic six and twelve pair profiles verified", output);
        var embedded = ToppingEnhanced.App.VirtualPairDeployment.EmbeddedPlanScript(12) +
            "\n(New-VirtualProfilePlan 'USB\\VID_152A&PID_8756\\SYNTHETIC').Trees.Count";
        var standalone = await RunPowerShellWithInput(embedded, "-Command",
            "$ErrorActionPreference = 'Stop'; [Console]::InputEncoding = [Text.Encoding]::UTF8; & ([ScriptBlock]::Create([Console]::In.ReadToEnd()))");
        Assert.Equal("96", standalone.Trim());
    }

    [Theory]
    [InlineData(@"C:\Build Space\bin\Release\ToppingEnhanced.App.exe", false)]
    [InlineData(@"C:\Published Space\ToppingEnhanced.App.exe", false)]
    [InlineData(@"C:\SDK\dotnet.exe", true)]
    public void VirtualPairHelperKeepsElevationArgumentsAcrossLaunchers(string executable, bool dotnetHost)
    {
        const string assembly = @"C:\Build Space\ToppingEnhanced.App.dll";
        var request = new VirtualPairRequest(12, @"C:\Studio's Backup\backups", Guid.NewGuid(), "ko");
        var start = VirtualPairDeployment.BuildStartInfo(executable, assembly, request);
        Assert.Equal(executable, start.FileName);
        Assert.True(start.UseShellExecute);
        Assert.Equal("runas", start.Verb);
        if (dotnetHost) Assert.Equal(assembly, start.ArgumentList[0]);
        var args = start.ArgumentList.Skip(dotnetHost ? 1 : 0).ToArray();
        Assert.True(VirtualPairDeployment.TryParse(args, out var parsed));
        Assert.Equal(request, parsed);
        Assert.False(VirtualPairDeployment.TryParse(args.Where(arg => arg != "--confirmed").ToArray(), out _));
        args[1] = "13";
        Assert.False(VirtualPairDeployment.TryParse(args, out _));
    }

    [Fact]
    public void FindsMatchingLegacyRollbackReceiptForBothBuilds()
    {
        const string instance = @"USB\VID_152A&PID_8756\SYNTHETIC";
        using var paths = new ResizeTestDirectory();
        string project = Path.Combine(paths.Root, "project");
        string local = Path.Combine(paths.Root, "local");
        Directory.CreateDirectory(Path.Combine(project, "app"));
        Directory.CreateDirectory(Path.Combine(project, "scripts"));
        File.WriteAllText(Path.Combine(project, "app", "ToppingEnhanced.sln"), "");
        File.WriteAllText(Path.Combine(project, "scripts", "deployment.ps1"), "");
        string legacy = WriteReceipt(Path.Combine(project, "backups"), "STUDIO");
        string canonical = WriteReceipt(Path.Combine(local, "ToppingEnhanced", "backups"), "OTHER");
        string standard = Path.Combine(project, "app", "bin", "Release", "ToppingEnhanced.App.exe");
        string single = Path.Combine(project, "dist", "ToppingEnhanced.App.exe");
        Assert.Equal(legacy, VirtualPairDeployment.FindBackupRoot(local, standard, paths.Root, instance, "STUDIO"));
        Assert.Equal(legacy, VirtualPairDeployment.FindBackupRoot(local, single, paths.Root, instance, "STUDIO"));
        Assert.Null(VirtualPairDeployment.FindBackupRoot(local, single, paths.Root, instance + "2", "STUDIO"));
        Assert.Equal(canonical, VirtualPairDeployment.FindBackupRoot(local, single, paths.Root, instance, "OTHER"));

        static string WriteReceipt(string directory, string computer)
        {
            Directory.CreateDirectory(directory);
            var receipt = new JsonObject { ["registryRequested"] = true, ["instanceId"] = instance, ["computer"] = computer };
            File.WriteAllText(Path.Combine(directory, "active.json"), receipt.ToJsonString());
            return directory;
        }
    }

    [Fact]
    public async Task DistinguishesSuccessfulRestartRebootRequiredAndNativeFailure()
    {
        const string command = """
            $ErrorActionPreference = 'Stop'
            . .\scripts\deployment.ps1 -PreferredLanguage en
            ConvertFrom-VirtualResizeRestart 0 ''
            ConvertFrom-VirtualResizeRestart 3010 'restart needed'
            try { ConvertFrom-VirtualResizeRestart 5 'synthetic native error' }
            catch { $_.Exception.Message }
            """;
        var output = await RunPowerShell("-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(command)));
        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.Equal("Applied", lines[0]);
        Assert.Equal("RestartRequired", lines[1]);
        Assert.Contains("5", lines[2]);
        Assert.Contains("synthetic native error", lines[2]);
    }

    [Fact]
    public void StatusFileReportsDetailsAndRejectsIncompleteOrContradictoryResults()
    {
        using var paths = new ResizeTestDirectory();
        string path = Path.Combine(paths.Root, "status.json");
        Assert.Equal(new VirtualPairStatus(VirtualPairOutcome.Failed, HelperExitCode: 17),
            VirtualPairDeployment.ReadStatus(path, 17));
        var failure = new VirtualPairStatus(VirtualPairOutcome.Failed, "synthetic restart failure");
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(failure));
        Assert.Equal(failure, VirtualPairDeployment.ReadStatus(path, 1));
        var restart = new VirtualPairStatus(VirtualPairOutcome.RestartRequired);
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(restart));
        Assert.Equal(restart, VirtualPairDeployment.ReadStatus(path, 0));
        Assert.Equal(VirtualPairOutcome.Failed, VirtualPairDeployment.ReadStatus(path, 1).Outcome);
        File.WriteAllText(path, "{");
        Assert.Equal(new VirtualPairStatus(VirtualPairOutcome.Failed, HelperExitCode: 0),
            VirtualPairDeployment.ReadStatus(path, 0));
    }

    [Fact]
    public async Task ResizeWaitsAsynchronouslyForBothHandlesAndTheReconnectBeforeResuming()
    {
        var dsp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hid = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var elevated = new TaskCompletionSource<VirtualPairStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reconnecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool resumed = false;
        var resize = VirtualResizeLifecycle.RunAsync(() => Task.WhenAll(dsp.Task, hid.Task),
            () => { started.SetResult(); return elevated.Task; },
            () => { reconnecting.SetResult(); return connected.Task; },
            () => resumed = true);
        Assert.False(resize.IsCompleted);
        dsp.SetResult();
        Assert.False(started.Task.IsCompleted);
        hid.SetResult();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(resize.IsCompleted);
        Assert.False(resumed);
        elevated.SetResult(new(VirtualPairOutcome.Applied));
        await reconnecting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(resize.IsCompleted);
        connected.SetResult(true);
        Assert.Equal(new VirtualPairCompletion(new(VirtualPairOutcome.Applied), true), await resize);
        Assert.True(resumed);
    }

    [Fact]
    public async Task ResizeResumesAfterRebootRequiredOrHandleReleaseFailure()
    {
        int resumes = 0;
        var expected = new VirtualPairStatus(VirtualPairOutcome.RestartRequired);
        var result = await VirtualResizeLifecycle.RunAsync(() => Task.CompletedTask, () => Task.FromResult(expected),
            () => throw new InvalidOperationException("Unexpected reconnect probe"), () => resumes++);
        Assert.Equal(new VirtualPairCompletion(expected, false), result);
        await Assert.ThrowsAsync<IOException>(() => VirtualResizeLifecycle.RunAsync(
            () => Task.FromException(new IOException("Synthetic handle error")),
            () => throw new InvalidOperationException("Unexpected elevation"),
            () => throw new InvalidOperationException("Unexpected reconnect probe"), () => resumes++));
        Assert.Equal(2, resumes);
    }

    [Fact]
    public async Task ReenumerationRetriesUntilExpectedCountsOrDeadline()
    {
        int probes = 0;
        Assert.True(await VirtualResizeLifecycle.WaitForReconnectAsync(() => ++probes == 2, TimeSpan.FromSeconds(5)));
        Assert.Equal(2, probes);
        Assert.False(await VirtualResizeLifecycle.WaitForReconnectAsync(() => false, TimeSpan.Zero));
    }

    private sealed class ResizeTestDirectory : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("ToppingEnhancedResize-").FullName;
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private static Task<string> RunPowerShell(params string[] arguments) => RunPowerShellWithInput(null, arguments);

    private static async Task<string> RunPowerShellWithInput(string? input, params string[] arguments)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "scripts", "package-release.ps1")))
            root = root.Parent;
        Assert.NotNull(root);

        var start = new ProcessStartInfo("powershell.exe")
        {
            WorkingDirectory = root.FullName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = input is not null,
            StandardInputEncoding = input is null ? null : new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass" }.Concat(arguments))
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var outputRead = process.StandardOutput.ReadToEndAsync();
        var errorRead = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            if (input is not null)
            {
                await process.StandardInput.WriteAsync(input.AsMemory(), timeout.Token);
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(timeout.Token);
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        var output = await outputRead;
        var error = await errorRead;
        Assert.True(process.ExitCode == 0, output + Environment.NewLine + error);
        return output;
    }
}
