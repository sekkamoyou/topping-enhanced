using System.Text.Json;
using LatencyProbe;
using ToppingEnhanced.App;
using ToppingEnhanced.Core.Endpoints;

try
{
    if (args is ["self-test"])
    {
        Timing.SelfTest();
        Console.WriteLine("Marker detection checks passed.");
        return 0;
    }

    var endpoints = new WindowsEndpointAccess().ReadEndpoints().Where(e => e.Key != null).ToArray();
    if (args is [] or ["list"])
    {
        foreach (var endpoint in endpoints.Where(e => e.Key!.Value.Flow == AudioFlow.Render))
        {
            var profile = endpoint.Key!.Value.StorageKey;
            try
            {
                using var client = new Wasapi(endpoint.Id);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    profile, client.Rate, client.Default, client.Step, client.Min, client.Max, current = client.Current()
                }));
            }
            catch (Exception error)
            {
                Console.WriteLine(JsonSerializer.Serialize(new { profile, error = error.Message, error.HResult }));
            }
        }
        return 0;
    }

    if (args.Length != 5 || args[0] != "measure" ||
        !EndpointKey.TryParse(args[1], out var play) || play.Flow != AudioFlow.Render ||
        !int.TryParse(args[4], out int count) || count is < 1 or > 300)
        throw new ArgumentException("Use list | self-test | measure plb/sdN endpoint|rec/sdN default|min|FRAMES 1..300");

    AudioEndpoint Resolve(EndpointKey key) =>
        endpoints.SingleOrDefault(e => e.Key == key) ?? throw new ArgumentException($"Missing endpoint {key.StorageKey}.");
    var render = Resolve(play);
    bool loopback = args[2] == "endpoint";
    var capture = render;
    if (!loopback)
    {
        if (!EndpointKey.TryParse(args[2], out var record) || record.Flow != AudioFlow.Capture ||
            record.Profile < 3 || record.IsStreamMix)
            throw new ArgumentException("Choose an internal loopback. Microphone and Stream Mix capture are excluded.");
        capture = Resolve(record);
        if (!string.Equals(capture.InstancePath, render.InstancePath, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Capture and playback must belong to the same device.");
    }

    using var output = new Wasapi(render.Id);
    using var input = new Wasapi(capture.Id);
    uint before = output.Current();
    uint? request = args[3] switch
    {
        "default" => null,
        "min" => output.Min,
        _ => uint.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture)
    };
    using var helper = request.HasValue ? new Wasapi(render.Id) : null;
    helper?.Start(requested: request);
    var (complete, result) = Timing.Measure(output, input, helper, loopback, count);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        render = args[1], capture = args[2], before, helperFrames = request, output.Default, output.Min, result
    }));
    return complete ? 0 : 2;
}
catch (Exception error)
{
    Console.Error.WriteLine($"0x{error.HResult:X8} {error.Message}");
    return 1;
}
