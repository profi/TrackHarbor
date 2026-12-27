using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class ThemeSettingsTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "MusicDownloader-theme-" + Guid.NewGuid());
    public ThemeSettingsTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public void LegacySettingsDefaultToLightTheme()
    {
        File.WriteAllText(Path.Combine(root, "settings.json"), """{ "UseArchive": true }""");
        var loaded = new Storage(root).Read<AppSettings>("settings.json")!;
        Assert.Equal(ThemeMode.Light, loaded.ThemeMode);
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.System)]
    public void ThemeChoicePersistsAcrossRestarts(ThemeMode mode)
    {
        var storage = new Storage(root);
        storage.Save("settings.json", new AppSettings { ThemeMode = mode });
        var reloaded = storage.Read<AppSettings>("settings.json")!;
        Assert.Equal(mode, reloaded.ThemeMode);
    }

    // settings.json stores the number, so files saved before "follow system" existed must keep their meaning.
    [Theory]
    [InlineData(0, ThemeMode.Light)]
    [InlineData(1, ThemeMode.Dark)]
    public void ExistingSavedThemeNumbersKeepTheirMeaning(int saved, ThemeMode expected)
    {
        File.WriteAllText(Path.Combine(root, "settings.json"), $$"""{ "ThemeMode": {{saved}} }""");
        Assert.Equal(expected, new Storage(root).Read<AppSettings>("settings.json")!.ThemeMode);
    }
}
