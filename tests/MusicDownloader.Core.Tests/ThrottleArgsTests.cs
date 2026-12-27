using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class ThrottleArgsTests
{
    [Fact]
    public void DefaultsProduceNoArguments()
    {
        Assert.True(NetworkOptions.TryBuildArgs("", 0, 0, 0, out var args, out var error));
        Assert.Null(error);
        Assert.Empty(args);
    }

    [Fact]
    public void ValidSettingsProduceExpectedFlags()
    {
        Assert.True(NetworkOptions.TryBuildArgs("2.5m", 5, 2, 10, out var args, out var error));
        Assert.Null(error);
        Assert.Equal(
            ["--limit-rate", "2.5M", "--retries", "5", "--fragment-retries", "5", "--sleep-interval", "2", "--max-sleep-interval", "10"],
            args);
    }

    [Theory]
    [InlineData("fast", 0, 0, 0)]
    [InlineData("2M", -1, 0, 0)]
    [InlineData("2M", 25, 0, 0)]
    [InlineData("", 0, 10, 5)]
    [InlineData("", 0, 61, 0)]
    [InlineData("", 0, 0, 121)]
    public void InvalidSettingsAreRejected(string rate, int retries, int sleepMin, int sleepMax)
    {
        Assert.False(NetworkOptions.TryBuildArgs(rate, retries, sleepMin, sleepMax, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
}
