using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class FailureReasonTests
{
    [Theory]
    [InlineData("ERROR: [DRM] The requested site is known to use DRM protection. It will NOT be supported.")]
    [InlineData("ERROR: [youtube] abc: This video is DRM protected")]
    public void ExplainsDrmProtection(string error) =>
        Assert.Equal("This source is DRM-protected, so it can't be downloaded. Try the same track on another service.",
            YtDlpEngine.FailureReason(error));

    [Fact]
    public void KeepsUnsupportedLinkReason() =>
        Assert.StartsWith("Unsupported link", YtDlpEngine.FailureReason("ERROR: Unsupported URL: https://music.apple.com/us/album/1/2"));
}
