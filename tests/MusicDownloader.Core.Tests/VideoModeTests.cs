using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class VideoModeTests
{
    [Fact]
    public void VideoSelectionUsesSeparateProfileAndMergeArgs()
    {
        var audio = new AudioSelection(AudioFormat.Mp3);
        var video = new AudioSelection(AudioFormat.Mp3, Mode: MediaMode.Video, Container: VideoContainer.Mkv, Resolution: VideoResolution.P1080);

        Assert.NotEqual(audio, video);
        Assert.Equal("mp3", audio.Profile);
        Assert.Equal("video-mkv-1080p", video.Profile);
        Assert.True(video.IsVideo);
        Assert.False(video.SupportsQuality);
        Assert.True(video.MatchesFile(@"C:\media\clip.mkv"));
        Assert.False(video.MatchesFile(@"C:\media\clip.mp3"));
        Assert.False(video.CanEmbedArt("mp4"));

        var args = YtDlpEngine.AudioArguments(video, "%(title)s.%(ext)s");
        Assert.DoesNotContain("--extract-audio", args);
        Assert.Contains("--merge-output-format", args);
        Assert.Contains("mkv", args);
        Assert.Contains("bestvideo[height<=1080]+bestaudio/best[height<=1080]/best", args);
    }

    [Fact]
    public void DefaultAudioSelectionRemainsAudioMp3()
    {
        var def = default(AudioSelection);
        Assert.False(def.IsVideo);
        Assert.Equal(MediaMode.Audio, def.Mode);
        Assert.Equal(AudioFormat.Mp3, def.Format);
        Assert.Equal("mp3", def.Profile);
    }
}
