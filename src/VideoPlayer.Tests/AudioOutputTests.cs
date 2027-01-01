using MpvNet;
using Xunit;

public class AudioOutputTests
{
    static readonly AudioRoute First = new("wasapi/{fe4014e8-90b7-494d-8028-74ff8a130ba1}", "A", false, 44100);
    static readonly AudioRoute Second = new("wasapi/{fe4014e8-90b7-494d-8028-74ff8a130ba2}", "B", true, 0);

    [Fact]
    public void RequiresDistinctEndpoints()
    {
        Assert.True(new AudioOutputs(false, []).Valid);
        Assert.False(new AudioOutputs(true, [First]).Valid);
        Assert.False(new AudioOutputs(true, [First, First]).Valid);
        Assert.False(new AudioOutputs(true, [First, Second with { Id = "auto" }]).Valid);
        Assert.False(new AudioOutputs(true, [First with { Rate = -1 }, Second]).Valid);
        Assert.True(new AudioOutputs(true, [First, Second]).Valid);
    }

    [Fact]
    public void RejectSilentFormatFallback()
    {
        Assert.False(First.Accepts("float", 6, 44100));
        Assert.False(First.Accepts("float", 2, 48000));
        Assert.True(First.Accepts("s16", 2, 44100));
        Assert.True((First with { Rate = 0 }).Accepts("float", 2, 48000));
        Assert.False(Second.Accepts("float", 2, 48000));
        Assert.True(Second.Accepts("spdif-ac3", 2, 48000));
        Assert.False(AudioRoute.SupportsBitstream("aac"));
        Assert.True(AudioRoute.SupportsBitstream("truehd"));
    }

    [Fact]
    public void EnumeratePhysicalDevicesOnly()
    {
        var devices = AudioRoute.Devices("""[{"name":"auto"},{"name":"openal"},{"name":"wasapi/{fe4014e8-90b7-494d-8028-74ff8a130ba1}","description":"A"}]""");
        Assert.Single(devices);
        Assert.Equal("A", devices[First.Id]);
    }
}
