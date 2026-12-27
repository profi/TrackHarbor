using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class AudioProcessingTests
{
    [Fact]
    public void BuildsLoudnormAndFadeOutFilterWithInvariantCulture()
    {
        var proc = new AudioProcessing(NormalizeLoudness: true, TargetLufs: -14, FadeOutSeconds: 3.5);
        Assert.True(proc.IsActive);
        Assert.Equal("lufs-14-fade3.5", proc.Key);
        Assert.Equal("loudnorm=I=-14:TP=-1.5:LRA=11,afade=t=out:st=116.5:d=3.5", proc.BuildFilter(120));
    }

    [Fact]
    public void SkipsFadeOutWhenTrackIsShorterThanFade()
    {
        var proc = new AudioProcessing(NormalizeLoudness: false, FadeOutSeconds: 10);
        Assert.Equal("", proc.BuildFilter(5));
        Assert.Equal("", proc.BuildFilter(null));
    }

    [Fact]
    public void BestAudioDoesNotIncludeProcessingInProfileOrArgs()
    {
        var proc = new AudioProcessing(NormalizeLoudness: true, TargetLufs: -16);
        var mp3 = new AudioSelection(AudioFormat.Mp3, Processing: proc);
        var best = new AudioSelection(AudioFormat.Best, Processing: proc);

        Assert.Equal("mp3-proc-lufs-16", mp3.Profile);
        Assert.Equal("best", best.Profile);

        var mp3Args = YtDlpEngine.AudioArguments(mp3, "t.%(ext)s", audioFilter: proc.BuildFilter(60));
        var bestArgs = YtDlpEngine.AudioArguments(best, "t.%(ext)s", audioFilter: proc.BuildFilter(60));
        Assert.Contains("--postprocessor-args", mp3Args);
        Assert.DoesNotContain("--postprocessor-args", bestArgs);
    }
}
