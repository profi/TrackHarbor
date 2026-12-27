namespace MusicDownloader.Core;

// Deliberately excludes authentication, engine paths, archive policy and network settings.
public sealed record PresetValues(string Destination, MediaMode MediaMode, AudioFormat Format, AudioQuality Quality,
    VideoContainer Container, VideoResolution Resolution, bool NormalizeLoudness, int TargetLufs, double FadeOutSeconds,
    bool EmbedCoverArt, OutputTemplatePreset OutputTemplate, string CustomOutputTemplate)
{
    public static PresetValues Capture(AppSettings settings, string? destination = null) => new(destination ?? settings.Destination,
        settings.MediaMode, settings.Format, settings.Quality, settings.VideoContainer, settings.VideoResolution, settings.NormalizeLoudness,
        settings.TargetLufs, settings.FadeOutSeconds, settings.EmbedCoverArt, settings.OutputTemplatePreset, settings.CustomOutputTemplate);

    public void Apply(AppSettings target)
    {
        target.Destination = Destination;
        target.MediaMode = MediaMode; target.Format = Format; target.Quality = Quality;
        target.VideoContainer = Container; target.VideoResolution = Resolution;
        target.NormalizeLoudness = NormalizeLoudness; target.TargetLufs = TargetLufs; target.FadeOutSeconds = FadeOutSeconds;
        target.EmbedCoverArt = EmbedCoverArt; target.OutputTemplatePreset = OutputTemplate; target.CustomOutputTemplate = CustomOutputTemplate;
    }

    public bool IsValid(out string? error)
    {
        if (string.IsNullOrWhiteSpace(Destination) || !Path.IsPathFullyQualified(Destination))
        { error = "Choose an absolute destination path."; return false; }
        if (!Enum.IsDefined(MediaMode) || !Enum.IsDefined(Format) || !Enum.IsDefined(Quality) || !Enum.IsDefined(Container) || !Enum.IsDefined(Resolution))
        { error = "Choose a valid media format and quality."; return false; }
        if (TargetLufs is < -30 or > -5 || !double.IsFinite(FadeOutSeconds) || FadeOutSeconds is < 0 or > 60)
        { error = "Loudness must be -30 to -5 LUFS and fade-out 0 to 60 seconds."; return false; }
        return MusicDownloader.Core.OutputTemplate.TryResolve(OutputTemplate, CustomOutputTemplate, default, null, out _, out error);
    }
}

public sealed record DownloadPreset(string Id, string Name, PresetValues Values)
{
    public const string DownloadsId = "downloads", MixxxId = "mixxx";
    public bool IsBuiltIn => Id is DownloadsId or MixxxId;
}

public static class PresetLibrary
{
    public static void EnsureBuiltIns(AppSettings settings)
    {
        settings.DownloadPresets ??= [];
        var sameAsMixxx = string.Equals(settings.Destination, settings.MixxxDestination, StringComparison.OrdinalIgnoreCase);
        if (!settings.DownloadPresets.Any(p => p.Id == DownloadPreset.DownloadsId))
        {
            var downloads = sameAsMixxx ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads") : settings.Destination;
            settings.DownloadPresets.Insert(0, new(DownloadPreset.DownloadsId, "Downloads", PresetValues.Capture(settings, downloads)));
        }
        if (!settings.DownloadPresets.Any(p => p.Id == DownloadPreset.MixxxId))
            settings.DownloadPresets.Insert(1, new(DownloadPreset.MixxxId, "Mixxx / Kizomba Party", PresetValues.Capture(settings, settings.MixxxDestination)));
        if (!settings.DownloadPresets.Any(p => p.Id == settings.SelectedPresetId))
            settings.SelectedPresetId = sameAsMixxx ? DownloadPreset.MixxxId : DownloadPreset.DownloadsId;
    }

    public static DownloadPreset Add(AppSettings settings, string name, PresetValues values)
    {
        name = ValidateName(settings, name);
        if (!values.IsValid(out var error)) throw new ArgumentException(error);
        var preset = new DownloadPreset(Guid.NewGuid().ToString("N"), name, values);
        settings.DownloadPresets.Add(preset);
        settings.SelectedPresetId = preset.Id;
        return preset;
    }

    public static DownloadPreset Rename(AppSettings settings, string id, string name)
    {
        var index = settings.DownloadPresets.FindIndex(p => p.Id == id && !p.IsBuiltIn);
        if (index < 0) throw new ArgumentException("Choose a custom preset to rename.");
        var preset = settings.DownloadPresets[index] with { Name = ValidateName(settings, name, id) };
        settings.DownloadPresets[index] = preset;
        return preset;
    }

    public static bool Remove(AppSettings settings, string id)
    {
        var removed = settings.DownloadPresets.RemoveAll(p => p.Id == id && !p.IsBuiltIn) != 0;
        if (removed && settings.SelectedPresetId == id) settings.SelectedPresetId = DownloadPreset.DownloadsId;
        return removed;
    }

    private static string ValidateName(AppSettings settings, string name, string? except = null)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 60 || name.Any(char.IsControl)) throw new ArgumentException("Enter a preset name of 1–60 characters.");
        if (settings.DownloadPresets.Any(p => p.Id != except && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("A preset with this name already exists.");
        return name;
    }
}
