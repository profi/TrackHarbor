using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class MetadataCleanupTests
{
    [Fact]
    public void DisabledProducesNoArgs()
    {
        Assert.Empty(MetadataCleanup.BuildArgs(false, false));
    }

    [Fact]
    public void CleanAndInferEmitExpectedYtDlpFlags()
    {
        var args = MetadataCleanup.BuildArgs(cleanMetadata: true, inferArtistFromTitle: true);
        Assert.Contains("--replace-in-metadata", args);
        Assert.Contains("--parse-metadata", args);
        Assert.Contains(@"title:(?P<artist>.+?)\s+-\s+(?P<title>.+)", args);
    }

    [Fact]
    public void AudioArgumentsIncludeCleanupFlagsWhenRequested()
    {
        var args = YtDlpEngine.AudioArguments(new(AudioFormat.Mp3), "t.%(ext)s", cleanMetadata: true, inferArtistFromTitle: false);
        Assert.Contains("--replace-in-metadata", args);
        Assert.DoesNotContain("--parse-metadata", args);
    }
}
