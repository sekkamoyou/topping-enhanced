using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Models;

namespace ToppingEnhanced.App;

internal static class EndpointNameBatch
{
    public const string Argument = "--rename-endpoint-batch";

    public static async Task<long> ApplyAsync(Dictionary<string, string> names)
    {
        var access = new WindowsEndpointAccess();
        string payload = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(names, new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
        if (access.IsElevated) return await Task.Run(() => Apply(names, access));

        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true,
            Verb = "runas"
        };
        start.ArgumentList.Add(Argument);
        start.ArgumentList.Add(payload);
        try
        {
            using var helper = Process.Start(start);
            if (helper is null) return -1;
            await helper.WaitForExitAsync();
            if (helper.ExitCode != 0) return -1;
            var endpoints = await Task.Run(access.ReadEndpoints);
            var matches = endpoints.ToLookup(endpoint => endpoint.Key?.StorageKey);
            long applied = 0;
            int i = 0;
            foreach (var (key, name) in names)
            {
                var candidates = matches[key].Take(2).ToArray();
                if (candidates.Length == 1 && candidates[0].Description == name) applied |= 1L << i;
                i++;
            }
            return applied;
        }
        catch (Win32Exception) { return -1; }
    }

    public static int Run(string payload)
    {
        try
        {
            if (payload.Length > 24000) return -1;
            var access = new WindowsEndpointAccess();
            if (!access.IsElevated) return -1;
            var names = JsonSerializer.Deserialize<Dictionary<string, string>>(Convert.FromBase64String(payload));
            if (names is null || Apply(names, access) < 0) return -1;
            return 0;
        }
        catch (Exception error)
        {
            CrashLog.Write("Preset Windows endpoint helper", error);
            return -1;
        }
    }

    private static long Apply(Dictionary<string, string> names, WindowsEndpointAccess access)
    {
        if (names.Count > 9 + VirtualChannels.MaxVirtualPairs * 2 ||
            names.Any(pair => !EndpointKey.TryParse(pair.Key, out _) || !ChannelName.IsValid(pair.Value))) return -1;
        var renamer = new WindowsAudioEndpointRenamer(access);
        var live = renamer.ReadEndpoints().ToLookup(endpoint => endpoint.Key);
        long applied = 0;
        int i = 0;
        foreach (var (id, name) in names)
        {
            EndpointKey.TryParse(id, out var key);
            var matches = live[key].Take(2).ToArray();
            if (matches.Length == 1)
            {
                try
                {
                    var result = renamer.RunHelper(new(matches[0].Id, name, key.ProfileKey));
                    if (result is EndpointRenameResult.Success or EndpointRenameResult.LiveOnly) applied |= 1L << i;
                }
                catch (Exception error) { CrashLog.Write("Preset Windows endpoint name", error); }
            }
            i++;
        }
        return applied;
    }
}
