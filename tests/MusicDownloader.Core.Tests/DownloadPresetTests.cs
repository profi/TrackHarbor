using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class DownloadPresetTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "presets-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    [Fact]
    public void MigratesOldFoldersWithoutChangingCurrentSettings()
    {
        var settings = new AppSettings { Destination = Path.Combine(root, "downloads"), MixxxDestination = Path.Combine(root, "mixxx"), Format = AudioFormat.Flac };
        PresetLibrary.EnsureBuiltIns(settings);
        Assert.Equal([DownloadPreset.DownloadsId, DownloadPreset.MixxxId], settings.DownloadPresets.Select(p => p.Id));
        Assert.Equal(settings.Destination, settings.DownloadPresets[0].Values.Destination);
        Assert.Equal(settings.MixxxDestination, settings.DownloadPresets[1].Values.Destination);
        Assert.Equal(AudioFormat.Flac, settings.DownloadPresets[0].Values.Format);
        Assert.Equal(DownloadPreset.DownloadsId, settings.SelectedPresetId);
        PresetLibrary.EnsureBuiltIns(settings);
        Assert.Equal(2, settings.DownloadPresets.Count);
    }

    [Fact]
    public void LegacyMixxxDestinationRemainsSelectedAfterMigration()
    {
        var mixxx = Path.Combine(root, "mixxx");
        var settings = new AppSettings { Destination = mixxx, MixxxDestination = mixxx };
        PresetLibrary.EnsureBuiltIns(settings);
        Assert.Equal(DownloadPreset.MixxxId, settings.SelectedPresetId);
        Assert.Equal(mixxx, settings.DownloadPresets[1].Values.Destination);
        Assert.NotEqual(mixxx, settings.DownloadPresets[0].Values.Destination);
    }

    [Fact]
    public void NamedPresetRoundTripsAndAppliesOnlyIncludedSettings()
    {
        var storage = new Storage(root);
        var source = new AppSettings { Destination = root, Format = AudioFormat.M4a, Quality = AudioQuality.Kbps192,
            MediaMode = MediaMode.Video, VideoContainer = VideoContainer.Mkv, VideoResolution = VideoResolution.P720,
            NormalizeLoudness = true, TargetLufs = -16, FadeOutSeconds = 3, EmbedCoverArt = false,
            OutputTemplatePreset = OutputTemplatePreset.ArtistDashTitle, AuthMode = AuthMode.CookieFile, CookieFilePath = "secret.txt" };
        PresetLibrary.EnsureBuiltIns(source);
        var values = PresetValues.Capture(source);
        var preset = PresetLibrary.Add(source, "Video prep", values);
        storage.Save("settings.json", source);
        var restored = storage.Read<AppSettings>("settings.json")!;
        var loaded = Assert.Single(restored.DownloadPresets, p => p.Id == preset.Id);
        Assert.Equal(preset, loaded);
        var target = new AppSettings { Destination = Path.Combine(root, "other"), EnginePath = "engine.exe", AuthMode = AuthMode.Browser,
            CookieBrowser = "firefox", MaxConcurrentDownloads = 4, UseArchive = false, LimitRate = "2M" };
        loaded.Values.Apply(target);
        Assert.Equal(values, PresetValues.Capture(target));
        Assert.Equal("engine.exe", target.EnginePath);
        Assert.Equal(AuthMode.Browser, target.AuthMode);
        Assert.Equal("firefox", target.CookieBrowser);
        Assert.Equal(4, target.MaxConcurrentDownloads);
        Assert.False(target.UseArchive);
        Assert.Equal("2M", target.LimitRate);
    }

    [Fact]
    public void CustomPresetNamesAreUniqueAndBuiltInsCannotBeRenamedOrDeleted()
    {
        var settings = new AppSettings { Destination = root };
        PresetLibrary.EnsureBuiltIns(settings);
        var custom = PresetLibrary.Add(settings, "DJ", PresetValues.Capture(settings));
        Assert.Throws<ArgumentException>(() => PresetLibrary.Add(settings, " dj ", custom.Values));
        Assert.Throws<ArgumentException>(() => PresetLibrary.Rename(settings, DownloadPreset.DownloadsId, "Other"));
        Assert.False(PresetLibrary.Remove(settings, DownloadPreset.MixxxId));
        Assert.Equal("DJ night", PresetLibrary.Rename(settings, custom.Id, "DJ night").Name);
        Assert.True(PresetLibrary.Remove(settings, custom.Id));
        Assert.Equal(DownloadPreset.DownloadsId, settings.SelectedPresetId);
    }
}
