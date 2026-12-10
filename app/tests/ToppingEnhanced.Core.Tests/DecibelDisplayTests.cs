using ToppingEnhanced.Core.Dsp;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class DecibelDisplayTests
{
    [Theory]
    [InlineData(double.NegativeInfinity, false, "-∞")]
    [InlineData(-60, false, "-∞")]
    [InlineData(-59.5, false, "-∞")]
    [InlineData(-59.49, false, "-59 dB")]
    [InlineData(0, true, "-∞")]
    [InlineData(-2.5, false, "-3 dB")]
    [InlineData(-0.5, false, "-1 dB")]
    [InlineData(-0.0111, false, "0 dB")]
    [InlineData(0, false, "0 dB")]
    [InlineData(0.49, false, "0 dB")]
    [InlineData(0.5, false, "+1 dB")]
    [InlineData(1.5, false, "+2 dB")]
    public void FormatDbUsesWholeDecibels(double db, bool off, string expected) =>
        Assert.Equal(expected, DecibelDisplay.FormatDb(db, off));

    [Fact]
    public void FixedPointGainUsesTheSameDisplay()
    {
        Assert.Equal("-∞", DecibelDisplay.FormatGain(0));
        Assert.Equal("-∞", DecibelDisplay.FormatGain(DspMixerProtocol.DbToGain(-60)));
        Assert.Equal("-3 dB", DecibelDisplay.FormatGain(DspMixerProtocol.DbToGain(-3)));
        Assert.Equal("0 dB", DecibelDisplay.FormatGain(DspMixerProtocol.Unity - 1));
        Assert.Equal("0 dB", DecibelDisplay.FormatGain(DspMixerProtocol.Unity));
    }
}
