using System;
using System.Text.Json;
using MpvNet;
using Xunit;

public class PlayerReleaseTests
{
    static string Data(string tag, bool preview = false, int length = 64) =>
        JsonSerializer.Serialize(new {
            tag_name = tag, draft = false, prerelease = preview, body = "## 更新\n**修复**",
            assets = new[] { new { name = $"EddieFlashPlayer-{tag}-win-x64.zip", digest = "sha256:" + new string('a', length), size = 42 } }
        });

    [Theory]
    [InlineData("v0.5.6", false)]
    [InlineData("v0.5.6-R1", false)]
    [InlineData("v0.5.6-R10", true)]
    [InlineData("v0.5.10", true)]
    public void NumericVersion(string tag, bool newer)
    {
        var result = PlayerRelease.Parse(Data(tag), new Version(0,5,6,1));
        Assert.Equal(newer, result != null);
        if (newer) Assert.Equal("更新\n修复", result!.Notes);
    }

    [Fact]
    public void RejectInvalidAsset()
    {
        Assert.Null(PlayerRelease.Parse(Data("v1.0.0", true), new Version()));
        Assert.Throws<FormatException>(() => PlayerRelease.Parse(Data("v1.0.0", false, 63), new Version()));
        Assert.Throws<FormatException>(() => PlayerRelease.Parse(Data("v1.0.0/../../"), new Version()));
    }
}
