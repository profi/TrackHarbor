using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class AuthArgsTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "MusicDownloader-auth-" + Guid.NewGuid());
    public AuthArgsTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public void NoneProducesNoArguments()
    {
        Assert.True(AuthOptions.TryBuildArgs(AuthMode.None, "chrome", "", out var args, out var error));
        Assert.Null(error);
        Assert.Empty(args);
    }

    [Theory]
    [InlineData("chrome", "chrome")]
    [InlineData(" Firefox ", "firefox")]
    [InlineData("EDGE", "edge")]
    public void AllowedBrowserProducesCookiesFromBrowserArgs(string browser, string expected)
    {
        Assert.True(AuthOptions.TryBuildArgs(AuthMode.Browser, browser, "", out var args, out var error));
        Assert.Null(error);
        Assert.Equal(["--cookies-from-browser", expected], args);
    }

    [Fact]
    public void UnsupportedBrowserIsRejected()
    {
        Assert.False(AuthOptions.TryBuildArgs(AuthMode.Browser, "safari_invalid", "", out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void CookieFileRequiresExistingFile()
    {
        Assert.False(AuthOptions.TryBuildArgs(AuthMode.CookieFile, null, Path.Combine(root, "missing.txt"), out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));

        var file = Path.Combine(root, "cookies.txt");
        File.WriteAllText(file, "# Netscape HTTP Cookie File");
        Assert.True(AuthOptions.TryBuildArgs(AuthMode.CookieFile, null, file, out var args, out error));
        Assert.Null(error);
        Assert.Equal(["--cookies", Path.GetFullPath(file)], args);
    }
}
