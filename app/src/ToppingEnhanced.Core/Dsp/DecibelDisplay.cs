using System.Globalization;

namespace ToppingEnhanced.Core.Dsp;

public static class DecibelDisplay
{
    public static string FormatDb(double db, bool off = false)
    {
        if (off || db <= -59.5) return "-∞";
        double rounded = Math.Round(db, MidpointRounding.AwayFromZero);
        return rounded == 0 ? "0 dB" : rounded.ToString("+0;-0", CultureInfo.InvariantCulture) + " dB";
    }

    public static string FormatGain(uint gain) => FormatDb(DspMixerProtocol.GainToDb(gain));
}
