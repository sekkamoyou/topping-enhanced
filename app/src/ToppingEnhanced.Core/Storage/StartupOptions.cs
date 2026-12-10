using ToppingEnhanced.Core.Endpoints;

namespace ToppingEnhanced.Core.Storage;

public sealed record StartupOptions(bool Minimized, bool ReadOnly, bool Mock, bool SmokeTest, EndpointRenameCommand? Rename)
{
    public static bool TryParse(string[] args, out StartupOptions? options)
    {
        options = null;
        if (args.FirstOrDefault() == "--rename-endpoint")
        {
            if (!EndpointRenameCommand.TryParse(args, out var rename)) return false;
            options = new(false, false, false, false, rename);
            return true;
        }

        string[] flags = ["--minimized", "--tray", "--read-only", "--mock", "--smoke-test"];
        if (args.Except(flags).Any()) return false;
        bool readOnly = args.Contains("--read-only");
        bool mock = args.Contains("--mock");
        bool smoke = args.Contains("--smoke-test");
        if (smoke && (!readOnly || mock)) return false;
        options = new(args.Contains("--minimized") || args.Contains("--tray"), readOnly, mock, smoke, null);
        return true;
    }
}
