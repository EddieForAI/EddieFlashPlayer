using MpvNet;
using Xunit;

namespace VideoPlayer.Tests;

/// <summary>
/// Playlist display name data source unit tests (V0.5.2-R1 R5).
/// Covers: original filename extraction (including UNC/SMB, trailing separators, streams),
/// mode normalization, title mode fallback.
/// </summary>
public class PlaylistNamesTests
{
    [Theory]
    [InlineData(@"C:\media\01-Landscape 1080p.mp4", @"01-Landscape 1080p.mp4")]
    [InlineData(@"\\files.example.org\share\Subdirectory\Test Video.mp4", @"Test Video.mp4")]
    [InlineData("/mnt/media/japanese-Test.mp4", "japanese-Test.mp4")]
    [InlineData(@"C:\media\trailing\", @"trailing")]
    [InlineData(@"single.mp4", @"single.mp4")]
    public void FileNameOf_ExtractsRealFilename(string path, string expected)
    {
        Assert.Equal(expected, PlaylistNames.FileNameOf(path));
    }

    [Theory]
    [InlineData("https://example.com/stream.mp4")]
    [InlineData("ytdl7://abc")]
    public void FileNameOf_StreamKeepsOriginal(string path)
    {
        Assert.Equal(path, PlaylistNames.FileNameOf(path));
    }

    [Fact]
    public void FileNameOf_EmptyReturnsEmpty()
    {
        Assert.Equal("", PlaylistNames.FileNameOf(""));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bogus")]
    [InlineData("TITLE")]
    public void NormalizeMode_UnknownFallsBackFilename(string? value)
    {
        Assert.Equal(PlaylistNames.ModeFilename, PlaylistNames.NormalizeMode(value));
    }

    [Fact]
    public void Resolve_FilenameMode_IgnoresKnownTitle()
    {
        string result = PlaylistNames.Resolve("filename",
            @"\\files.example.org\share\Episode 03.mkv", "Embedded Title");

        Assert.Equal("Episode 03.mkv", result);
    }

    [Fact]
    public void Resolve_TitleMode_UsesTitle()
    {
        string result = PlaylistNames.Resolve("title",
            @"C:\media\Episode 03.mkv", "Embedded Title");

        Assert.Equal("Embedded Title", result);
    }

    [Fact]
    public void Resolve_TitleMode_FallsBackToFilename()
    {
        string result = PlaylistNames.Resolve("title",
            @"C:\media\Episode 03.mkv", null);

        Assert.Equal("Episode 03.mkv", result);
    }
}
