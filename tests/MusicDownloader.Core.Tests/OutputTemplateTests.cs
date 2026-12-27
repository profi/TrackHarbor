using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class OutputTemplateTests
{
    [Fact]
    public void PresetsResolveExpectedTemplates()
    {
        var mp3 = new AudioSelection(AudioFormat.Mp3);
        Assert.True(OutputTemplate.TryResolve(OutputTemplatePreset.TitleAndId, null, mp3, null, out var t1, out _));
        Assert.Equal("%(title)s [%(id)s]", t1);

        Assert.True(OutputTemplate.TryResolve(OutputTemplatePreset.ArtistDashTitle, null, mp3, null, out var t2, out _));
        Assert.Equal("%(artist,uploader)s - %(title)s [%(id)s]", t2);

        Assert.True(OutputTemplate.TryResolve(OutputTemplatePreset.AlbumTrackNumber, null, mp3, null, out var t3, out _));
        Assert.Equal("%(album,playlist_title)s/%(track_number,playlist_index)02d - %(title)s", t3);
    }

    [Fact]
    public void SingleTrackFilenameOverrideWinsOverPreset()
    {
        var mp3 = new AudioSelection(AudioFormat.Mp3);
        Assert.True(OutputTemplate.TryResolve(OutputTemplatePreset.AlbumTrackNumber, null, mp3, "100% Custom", out var t, out _));
        Assert.Equal("100%% Custom", t);
    }

    [Theory]
    [InlineData("")]
    [InlineData("../escape")]
    [InlineData("album/../../escape")]
    [InlineData(@"C:\Windows\System32\bad")]
    [InlineData("/absolute/path")]
    [InlineData("bad|name")]
    public void UnsafeCustomTemplatesAreRejected(string custom)
    {
        var mp3 = new AudioSelection(AudioFormat.Mp3);
        Assert.False(OutputTemplate.TryResolve(OutputTemplatePreset.Custom, custom, mp3, null, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void SafeRelativeCustomTemplateIsAccepted()
    {
        var mp3 = new AudioSelection(AudioFormat.Mp3);
        Assert.True(OutputTemplate.TryResolve(OutputTemplatePreset.Custom, "%(artist)s/%(title)s", mp3, null, out var t, out var error));
        Assert.Null(error);
        Assert.Equal("%(artist)s/%(title)s", t);
    }
}
