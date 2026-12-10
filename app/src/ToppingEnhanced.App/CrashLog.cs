using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace ToppingEnhanced.App;

internal static class CrashLog
{
    private static readonly object Gate = new();

    public static void Write(string source, object? error)
    {
        try
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "topping-enhanced");
            string timestamp = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);
            string entry = $"[{timestamp}] {source} (PID {Environment.ProcessId}, .NET {Environment.Version})"
                + Environment.NewLine + error + Environment.NewLine + Environment.NewLine;
            lock (Gate)
            {
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, "crash.log"), entry);
            }
        }
        catch (Exception loggingError)
        {
            Debug.WriteLine(loggingError);
        }
    }
}
