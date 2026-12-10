using ToppingEnhanced.Core.Native;

namespace ToppingEnhanced.Core.Hardware;

public sealed class TusbHardwareDriver : IHardwareDriver
{
    private readonly TusbAudioApi api = new();
    public HardwareDriverState Read() => api.ReadHardwareState();
    public void SetSampleRate(int hertz) => api.SetHardwareSampleRate(hertz);
    public void SetBufferSize(int frames) => api.SetHardwareBufferSize(frames);
    public void Dispose() => api.Dispose();
}
