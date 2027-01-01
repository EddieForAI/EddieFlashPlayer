using MpvNet;
using Xunit;

public class SeekPreferencesTests
{
    [Theory]
    [InlineData(11, 10)]
    [InlineData(15, 10)]
    [InlineData(19, 20)]
    public void NearestKeyframe(double target, double expected) =>
        Assert.Equal(expected, SeekPreferences.Nearest(target, 10, 20));

    [Fact]
    public void Defaults()
    {
        var p = new SeekPreferences();
        Assert.False(p.Enabled);
        Assert.Equal((5,30,60), (p.Span(1),p.Span(2),p.Span(3)));
        Assert.False((p with { Percentage = 100 }).IsValid());
        Assert.False((p with { Small = 0 }).IsValid());
    }
}
