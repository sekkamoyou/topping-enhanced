using System.Buffers.Binary;
using ToppingEnhanced.Core.Dsp;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class ProtocolTests
{
    [Fact]
    public void ScalarsHaveExactLengthAndLittleEndianHeader()
    {
        var version = DspMixerProtocol.Scalar(42);
        Assert.Equal(16, version.Length);
        Assert.Equal("4D0000002A000000", Convert.ToHexString(version.AsSpan(0, 8)));
        BinaryPrimitives.WriteUInt64LittleEndian(version.AsSpan(8), 2);
        Assert.Equal(2UL, DspMixerProtocol.ReadVersion(version));
        Assert.Equal("4D0000002C01000001000000", Convert.ToHexString(DspMixerProtocol.Scalar(300, 1)));
        Assert.Equal(8u, DspMixerProtocol.ReadScalar(DspMixerProtocol.Scalar(100, 8), 100));
        Assert.Throws<InvalidDataException>(() => DspMixerProtocol.ReadVersion(DspMixerProtocol.Scalar(100)));
    }

    [Fact]
    public void MatrixAndOutputPacketsUseEightAndSixByteRecords()
    {
        MatrixRoute route = new(new(ChannelGroup.Virtual, 10), new(ChannelGroup.Device, 0));
        var bytes = DspMixerProtocol.Matrix([route], [0x00203A7E]);
        Assert.Equal("4D000000C8000000020A01007E3A2000", Convert.ToHexString(bytes));
        Assert.Equal([0x00203A7Eu], DspMixerProtocol.ReadGains(bytes, 200, 1));
        var output = DspMixerProtocol.Outputs([new(ChannelGroup.Virtual, 3)], [uint.MaxValue]);
        Assert.Equal("4D000000C9000000020300000004", Convert.ToHexString(output));
        Assert.Equal([0x04000000u], DspMixerProtocol.ReadGains(output, 201, 1));
        Assert.Throws<InvalidDataException>(() => DspMixerProtocol.ReadGains(output, 200, 1));
        Assert.Throws<ArgumentException>(() => DspMixerProtocol.Matrix([route], []));
    }

    [Fact]
    public void MeterResultsAreSignedCentiDbInEightByteRecords()
    {
        var packet = DspMixerProtocol.Meters([new(false, new(ChannelGroup.Virtual, 10)), new(true, new(ChannelGroup.Device, 3))]);
        Assert.Equal("4D0000002D01000000000000020A00000100000001030000", Convert.ToHexString(packet));
        BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(14), -12000);
        BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(22), -1837);
        Assert.Equal([-120, -18.37], DspMixerProtocol.ReadMeters(packet, 2));
    }

    [Fact]
    public void ReusableMeterQueryRestoresSelectorsAfterEachResponseAndFailure()
    {
        MeterAddress[] selectors = [new(true, new(ChannelGroup.Device, 1))];
        var expected = DspMixerProtocol.Meters(selectors);
        int calls = 0;
        var read = DspMixerProtocol.PrepareMeters(selectors, packet =>
        {
            Assert.Equal(expected, packet);
            calls++;
            if (calls == 2) Array.Clear(packet);
            else BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(14), (short)(-100 * calls));
        });
        Assert.Equal(-1, read()[0]);
        Assert.Throws<InvalidDataException>(() => read());
        Assert.Equal(-3, read()[0]);
    }

    [Theory]
    [InlineData(-72)]
    [InlineData(-18)]
    [InlineData(-6)]
    [InlineData(0)]
    [InlineData(9)]
    public void PerceptualSliderRoundTrips(double db) =>
        Assert.Equal(db, DspMixerProtocol.SliderToDb(DspMixerProtocol.DbToSlider(db)), 8);

    [Fact]
    public void GainConversionClampsAndMatchesApprovedWeights()
    {
        Assert.Equal(0x01000000u, DspMixerProtocol.DbToGain(0));
        Assert.Equal(0x00203A7Eu, DspMixerProtocol.DbToGain(-18));
        Assert.Equal(0u, DspMixerProtocol.DbToGain(double.NegativeInfinity));
        Assert.Equal(0x04000000u, DspMixerProtocol.DbToGain(20));
        Assert.Equal(-6.0205999133, DspMixerProtocol.GainToDb(0x00800000), 8);
        Assert.Throws<ArgumentOutOfRangeException>(() => DspMixerProtocol.DbToGain(double.NaN));
    }
}
