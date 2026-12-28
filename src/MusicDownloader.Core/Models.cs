using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace MusicDownloader.Core;

public sealed class Track : INotifyPropertyChanged
{
    private bool selected = true;
    private string state = "Ready", detail = "", localPath = "", title = "";
    private double progress;
    private AudioSelection? lastAudioSelection;
    private ClipRange? clip;
    private List<string> additionalPaths = [];
    private double? durationSeconds;
    private string? thumbnailUrl;
    public string Url { get; set; } = "";
    public string Id { get; set; } = "";
    public string Extractor { get; set; } = "";
    public string Group { get; set; } = "";
    public bool IsCollection { get; set; }
    public bool RequiresPreview { get; init; }
    public AudioSelection? LastAudioSelection { get => lastAudioSelection; set => Set(ref lastAudioSelection, value); }
    public ClipRange? Clip
    {
        get => clip;
        set
        {
            if (clip == value) return;
            Set(ref clip, value);
            PropertyChanged?.Invoke(this, new(nameof(ClipDisplay)));
        }
    }
    public bool CanSetClip => !IsCollection && !RequiresPreview && InboxStore.IsSourceUrl(Url);
    public string ClipDisplay => Clip is { } range ? $"{ClipRange.FormatTime(range.StartMs)}–{(range.EndMs is { } end ? ClipRange.FormatTime(end) : "end")}" : "Set clip…";
    public AudioSelection ApplyClip(AudioSelection audio) => Clip is { } range ? audio with { Clip = range } : audio;
    public bool Selected { get => selected; set => Set(ref selected, value); }
    public string Title { get => title; set => Set(ref title, value); }
    public string State { get => state; set => Set(ref state, value); }
    public string Detail { get => detail; set => Set(ref detail, value); }
    public string LocalPath { get => localPath; set => Set(ref localPath, value); }
    public List<string> AdditionalPaths { get => additionalPaths; set => Set(ref additionalPaths, value); }
    public double? DurationSeconds
    {
        get => durationSeconds;
        set { Set(ref durationSeconds, value is { } d && double.IsFinite(d) && d >= 0 ? d : null); PropertyChanged?.Invoke(this, new(nameof(LengthDisplay))); }
    }
    public string? ThumbnailUrl { get => thumbnailUrl; set => Set(ref thumbnailUrl, value); }
    public string LengthDisplay
    {
        get
        {
            if (DurationSeconds is not { } seconds || seconds >= TimeSpan.MaxValue.TotalSeconds) return "";
            var length = TimeSpan.FromSeconds(Math.Floor(seconds));
            return length.TotalHours >= 1
                ? $"{(long)length.TotalHours}:{length.Minutes:00}:{length.Seconds:00}"
                : $"{length.Minutes}:{length.Seconds:00}";
        }
    }
    public double Progress { get => progress; set => Set(ref progress, value); }
    public string Key => Extractor.ToLowerInvariant() + ":" + Id;
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
    }
}

public sealed class AppSettings
{
    public string EnginePath { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "yt-dlp.exe");
    public string FfmpegPath { get; set; } = "";
    public string JavaScriptRuntimePath { get; set; } = "";
    public string Destination { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    public string MixxxDestination { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "4K YouTube to MP3", "Kizomba Party");
    public bool UseArchive { get; set; } = true;
    // Defaults apply when an older settings.json lacks these keys.
    public bool EmbedCoverArt { get; set; } = true;
    public AudioFormat Format { get; set; } = AudioFormat.Mp3;
    public AudioQuality Quality { get; set; } = AudioQuality.Best;
    public bool RemoveSponsorSegments { get; set; }
    public string SponsorBlockCategories { get; set; } = "music_offtopic";
    public SearchProvider SearchProvider { get; set; } = SearchProvider.YouTube;
    public int SearchLimit { get; set; } = 10;
    public bool NormalizeLoudness { get; set; }
    public int TargetLufs { get; set; } = -14;
    public double FadeOutSeconds { get; set; }
    public LyricsMode LyricsMode { get; set; } = LyricsMode.None;
    public string LyricsLanguages { get; set; } = "en,.*";
    public AuthMode AuthMode { get; set; } = AuthMode.None;
    public string CookieBrowser { get; set; } = "chrome";
    public string CookieFilePath { get; set; } = "";
    public string LimitRate { get; set; } = "";
    public int Retries { get; set; }
    public int SleepMinSeconds { get; set; }
    public int SleepMaxSeconds { get; set; }
    public OutputTemplatePreset OutputTemplatePreset { get; set; } = OutputTemplatePreset.TitleAndId;
    public string CustomOutputTemplate { get; set; } = "";
    public bool CleanMetadata { get; set; }
    public bool InferArtistFromTitle { get; set; }
    public int MinDurationSeconds { get; set; }
    public int MaxDurationSeconds { get; set; }
    public MediaMode MediaMode { get; set; } = MediaMode.Audio;
    public VideoContainer VideoContainer { get; set; } = VideoContainer.Mp4;
    public VideoResolution VideoResolution { get; set; } = VideoResolution.Best;
    public int MaxConcurrentDownloads { get; set; } = 1;
    public ThemeMode ThemeMode { get; set; } = ThemeMode.Light;
    public List<DownloadPreset> DownloadPresets { get; set; } = [];
    public string? SelectedPresetId { get; set; }
    public WatchInterval WatchedPlaylistInterval { get; set; } = WatchInterval.Off;
}

public enum AudioFormat { Mp3, Best, M4a, Flac, Wav }
public enum AudioQuality { Best, Kbps320 = 320, Kbps192 = 192, Kbps128 = 128 }
public enum SearchProvider { YouTube, SoundCloud }
public enum LyricsMode { None, SidecarLrc, EmbedIfSupported }
public enum AuthMode { None, Browser, CookieFile }
public enum OutputTemplatePreset { TitleAndId, ArtistDashTitle, AlbumTrackNumber, Custom }
public enum MediaMode { Audio, Video }
public enum VideoContainer { Mp4, Mkv }
public enum VideoResolution { Best, P1080 = 1080, P720 = 720, P480 = 480 }
// Saved as a number, so add new values at the end.
public enum ThemeMode { Light, Dark, System }
public enum WatchInterval { Off = 0, Hourly = 1, Every6Hours = 6, Daily = 24 }

public static class MetadataCleanup
{
    private const string NoiseTagPattern = @"(?i)\s*[\(\[]\s*(?:official\s+(?:music\s+)?video|official\s+audio|lyric(?:s|\s+video)?|visualizer|audio\s+only|hq|hd|4k)\s*[\)\]]\s*";
    private const string OfficialSuffixPattern = @"(?i)\s*\|\s*official.*$";

    public static string[] BuildArgs(bool cleanMetadata, bool inferArtistFromTitle)
    {
        var args = new List<string>();
        if (cleanMetadata)
        {
            args.AddRange(["--replace-in-metadata", "title", NoiseTagPattern, " "]);
            args.AddRange(["--replace-in-metadata", "title", OfficialSuffixPattern, ""]);
        }
        if (inferArtistFromTitle)
            args.AddRange(["--parse-metadata", @"title:(?P<artist>.+?)\s+-\s+(?P<title>.+)"]);
        return [..args];
    }
}

public static class DurationFilter
{
    public static bool TryBuildExpression(int minSeconds, int maxSeconds, out string? expression, out string? error)
    {
        expression = null;
        error = null;
        if (minSeconds < 0)
        {
            error = "Min duration cannot be negative.";
            return false;
        }
        if (maxSeconds < 0)
        {
            error = "Max duration cannot be negative.";
            return false;
        }
        if (maxSeconds > 0 && maxSeconds < minSeconds)
        {
            error = "Max duration must be greater than or equal to min duration.";
            return false;
        }

        var clauses = new List<string>(2);
        if (minSeconds > 0) clauses.Add($"duration >= {minSeconds.ToString(CultureInfo.InvariantCulture)}");
        if (maxSeconds > 0) clauses.Add($"duration <= {maxSeconds.ToString(CultureInfo.InvariantCulture)}");
        if (clauses.Count > 0) expression = string.Join(" & ", clauses);
        return true;
    }

    public static bool Matches(double? durationSeconds, int minSeconds, int maxSeconds)
    {
        if (durationSeconds is not { } d) return true;
        if (minSeconds > 0 && d < minSeconds) return false;
        if (maxSeconds > 0 && d > maxSeconds) return false;
        return true;
    }
}

public sealed record EngineUpdateResult(string Status, string Message, string? Version = null);

public static class AuthOptions
{
    public static readonly IReadOnlySet<string> AllowedBrowsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "edge", "firefox", "brave", "opera", "vivaldi"
    };

    public static bool TryBuildArgs(AuthMode mode, string? browser, string? cookieFilePath, out string[] args, out string? error)
    {
        args = [];
        error = null;
        switch (mode)
        {
            case AuthMode.None:
                return true;
            case AuthMode.Browser:
                var normalized = browser?.Trim().ToLowerInvariant() ?? "";
                if (!AllowedBrowsers.Contains(normalized))
                {
                    error = $"Choose a supported browser: {string.Join(", ", AllowedBrowsers.OrderBy(b => b))}.";
                    return false;
                }
                args = ["--cookies-from-browser", normalized];
                return true;
            case AuthMode.CookieFile:
                var path = cookieFilePath?.Trim() ?? "";
                if (path.Length == 0 || !File.Exists(path))
                {
                    error = "Choose an existing Netscape cookie file in Settings.";
                    return false;
                }
                args = ["--cookies", Path.GetFullPath(path)];
                return true;
            default:
                error = "Choose a supported authentication mode.";
                return false;
        }
    }
}

public static class NetworkOptions
{
    private static readonly System.Text.RegularExpressions.Regex RatePattern =
        new(@"^\d+(?:\.\d+)?[KMG]?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    public static bool TryBuildArgs(string? limitRate, int retries, int sleepMinSeconds, int sleepMaxSeconds, out string[] args, out string? error)
    {
        args = [];
        error = null;
        var list = new List<string>();

        if (!string.IsNullOrWhiteSpace(limitRate))
        {
            var rate = limitRate.Trim();
            if (!RatePattern.IsMatch(rate))
            {
                error = "Rate limit must be a number with optional K, M, or G suffix (e.g. 2M, 500K).";
                return false;
            }
            list.AddRange(["--limit-rate", rate.ToUpperInvariant()]);
        }

        if (retries < 0 || retries > 20)
        {
            error = "Retries must be between 0 and 20.";
            return false;
        }
        if (retries > 0)
            list.AddRange(["--retries", retries.ToString(CultureInfo.InvariantCulture), "--fragment-retries", retries.ToString(CultureInfo.InvariantCulture)]);

        if (sleepMinSeconds < 0 || sleepMinSeconds > 60)
        {
            error = "Min sleep interval must be between 0 and 60 seconds.";
            return false;
        }
        if (sleepMaxSeconds < 0 || sleepMaxSeconds > 120)
        {
            error = "Max sleep interval must be between 0 and 120 seconds.";
            return false;
        }
        if (sleepMaxSeconds > 0 && sleepMaxSeconds < sleepMinSeconds)
        {
            error = "Max sleep interval must be greater than or equal to min sleep interval.";
            return false;
        }
        if (sleepMinSeconds > 0)
            list.AddRange(["--sleep-interval", sleepMinSeconds.ToString(CultureInfo.InvariantCulture)]);
        if (sleepMaxSeconds > 0)
            list.AddRange(["--max-sleep-interval", sleepMaxSeconds.ToString(CultureInfo.InvariantCulture)]);

        args = [..list];
        return true;
    }
}

public static class OutputTemplate
{
    public static bool TryResolve(
        OutputTemplatePreset preset,
        string? customTemplate,
        AudioSelection audio,
        string? filenameOverride,
        out string baseTemplate,
        out string? error)
    {
        baseTemplate = "";
        error = null;

        if (!string.IsNullOrWhiteSpace(filenameOverride))
        {
            if (filenameOverride.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || filenameOverride is "." or "..")
            {
                error = "The optional filename must be a basename without path separators or Windows-invalid characters.";
                return false;
            }
            baseTemplate = filenameOverride.Replace("%", "%%");
            return true;
        }

        switch (preset)
        {
            case OutputTemplatePreset.TitleAndId:
                baseTemplate = "%(title)s [%(id)s]" + audio.FilenameSuffix;
                return true;
            case OutputTemplatePreset.ArtistDashTitle:
                baseTemplate = "%(artist,uploader)s - %(title)s [%(id)s]" + audio.FilenameSuffix;
                return true;
            case OutputTemplatePreset.AlbumTrackNumber:
                baseTemplate = "%(album,playlist_title)s/%(track_number,playlist_index)02d - %(title)s" + audio.FilenameSuffix;
                return true;
            case OutputTemplatePreset.Custom:
                var custom = customTemplate?.Trim() ?? "";
                if (custom.Length == 0)
                {
                    error = "Enter a custom output template or choose a preset.";
                    return false;
                }
                if (Path.IsPathRooted(custom) || custom.StartsWith('/') || custom.StartsWith('\\'))
                {
                    error = "Custom output template must be a relative path.";
                    return false;
                }
                if (custom.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0)
                {
                    error = "Custom output template contains invalid Windows filename characters.";
                    return false;
                }
                var segments = custom.Split(['/', '\\'], StringSplitOptions.None);
                if (segments.Any(s => s is ".." or "."))
                {
                    error = "Custom output template cannot contain '.' or '..' path segments.";
                    return false;
                }
                baseTemplate = custom + audio.FilenameSuffix;
                return true;
            default:
                error = "Choose a supported output template preset.";
                return false;
        }
    }
}

public static class SponsorBlock
{
    public static readonly IReadOnlySet<string> AllowedCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "sponsor", "intro", "outro", "selfpromo", "preview", "filler",
        "interaction", "music_offtopic", "poi_highlight", "chapter", "all", "default"
    };

    public static bool TryValidate(string? raw, out string normalized, out string? error)
    {
        normalized = "";
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "Enter at least one SponsorBlock category (e.g. music_offtopic).";
            return false;
        }
        var items = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();
        if (items.Length == 0)
        {
            error = "Enter at least one SponsorBlock category (e.g. music_offtopic).";
            return false;
        }
        var invalid = items.Where(c => !AllowedCategories.Contains(c)).ToArray();
        if (invalid.Length > 0)
        {
            error = $"Unsupported SponsorBlock category: {string.Join(", ", invalid)}.";
            return false;
        }
        normalized = string.Join(",", items);
        return true;
    }

    public static bool IsYouTubeExtractor(string? extractor) =>
        !string.IsNullOrEmpty(extractor) && extractor.StartsWith("Youtube", StringComparison.OrdinalIgnoreCase);
}

public sealed record AudioProcessing(bool NormalizeLoudness = false, int TargetLufs = -14, double FadeOutSeconds = 0)
{
    public bool IsActive => NormalizeLoudness || FadeOutSeconds > 0;
    public int ClampedLufs => Math.Clamp(TargetLufs, -30, -5);
    public double ClampedFadeOut => double.IsNaN(FadeOutSeconds) || double.IsInfinity(FadeOutSeconds) ? 0 : Math.Clamp(FadeOutSeconds, 0, 60);

    public string Key
    {
        get
        {
            var parts = new List<string>(2);
            if (NormalizeLoudness) parts.Add($"lufs{ClampedLufs}");
            if (ClampedFadeOut > 0) parts.Add(string.Create(CultureInfo.InvariantCulture, $"fade{ClampedFadeOut:0.#}"));
            return string.Join("-", parts);
        }
    }

    public string BuildFilter(double? durationSeconds)
    {
        var filters = new List<string>(2);
        if (NormalizeLoudness)
            filters.Add(string.Create(CultureInfo.InvariantCulture, $"loudnorm=I={ClampedLufs}:TP=-1.5:LRA=11"));
        if (ClampedFadeOut > 0 && durationSeconds is { } duration && duration > ClampedFadeOut)
        {
            var start = duration - ClampedFadeOut;
            filters.Add(string.Create(CultureInfo.InvariantCulture, $"afade=t=out:st={start:0.###}:d={ClampedFadeOut:0.###}"));
        }
        return string.Join(",", filters);
    }
}

public static class LyricsHelper
{
    public static bool TryValidateLanguages(string? raw, out string normalized, out string? error)
    {
        normalized = "en,.*";
        error = null;
        if (string.IsNullOrWhiteSpace(raw)) return true;
        var trimmed = raw.Trim();
        if (trimmed.Any(char.IsWhiteSpace) || trimmed.Length > 64 || !System.Text.RegularExpressions.Regex.IsMatch(trimmed, @"^[A-Za-z0-9,.*_-]+$"))
        {
            error = "Lyrics languages must be comma-separated codes such as en,.* or en,es.";
            return false;
        }
        normalized = trimmed;
        return true;
    }
}

/// <summary>
/// A part of a track, in whole milliseconds so that "1:05" and "65" are the same clip everywhere
/// it becomes part of an identity (history key, archive id, filename). End is null for "to the end".
/// </summary>
public sealed record ClipRange(long StartMs, long? EndMs)
{
    /// <summary>Blank start means zero. Blank end means the end of the source.</summary>
    public static ClipRange? FromText(string? start, string? end)
    {
        if (string.IsNullOrWhiteSpace(start) && string.IsNullOrWhiteSpace(end)) return null;
        long startMs = 0;
        if (!string.IsNullOrWhiteSpace(start) && !TryParseTime(start, out startMs))
            throw new ArgumentException("Enter a valid start time, such as 1:05 or 65.5.");
        if (string.IsNullOrWhiteSpace(end)) return Create(startMs, null);
        if (!TryParseTime(end, out var endMs))
            throw new ArgumentException("Enter a valid end time, such as 2:30 or 150.");
        return Create(startMs, endMs);
    }

    public static string FormatTime(long milliseconds)
    {
        var seconds = milliseconds / 1000;
        var minutes = seconds / 60;
        var fraction = milliseconds % 1000;
        var clock = minutes >= 60
            ? string.Create(CultureInfo.InvariantCulture, $"{minutes / 60}:{minutes % 60:00}:{seconds % 60:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes}:{seconds % 60:00}");
        return fraction == 0 ? clock : clock + "." + fraction.ToString("000", CultureInfo.InvariantCulture).TrimEnd('0');
    }

    /// <summary>Validates and builds a range; the message is meant to be shown to the user.</summary>
    public static ClipRange Create(long startMs, long? endMs)
    {
        if (startMs < 0) throw new ArgumentException("The start time cannot be negative.");
        if (endMs is { } end && end <= startMs) throw new ArgumentException("The end time must be after the start time.");
        if (startMs == 0 && endMs == null) throw new ArgumentException("Enter a start or an end time to save part of a track.");
        return new(startMs, endMs);
    }

    /// <summary>Stable text for archive ids and history keys, e.g. "5000-12000" or "5000-end".</summary>
    public string Key => $"{StartMs}-{(EndMs?.ToString(CultureInfo.InvariantCulture) ?? "end")}";
    /// <summary>The yt-dlp --download-sections value. Always built with the invariant culture.</summary>
    internal string Section => string.Create(CultureInfo.InvariantCulture, $"*{StartMs / 1000.0:0.###}-{(EndMs is { } end ? (end / 1000.0).ToString("0.###", CultureInfo.InvariantCulture) : "inf")}");
    internal string FilenameSuffix => $" [clip {Clock(StartMs)}-{(EndMs is { } end ? Clock(end) : "end")}]";
    // Windows-safe: no colons, so 65 s reads as 1m05s.
    private static string Clock(long ms)
    {
        var total = ms / 1000;
        var tenths = ms % 1000 == 0 ? "" : "." + (ms % 1000).ToString("000", CultureInfo.InvariantCulture).TrimEnd('0');
        return total >= 3600 ? $"{total / 3600}h{total % 3600 / 60:00}m{total % 60:00}{tenths}s"
            : $"{total / 60}m{total % 60:00}{tenths}s";
    }

    /// <summary>
    /// Reads a time typed by the user into milliseconds. Returns false for anything it cannot read.
    /// Accepts plain seconds ("65" or "65.5"), "m:ss" ("1:05"), and "h:mm:ss" ("1:02:03").
    /// </summary>
    public static bool TryParseTime(string? text, out long milliseconds)
    {
        milliseconds = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        if (trimmed.StartsWith('-') || trimmed.StartsWith('+')) return false;

        var parts = trimmed.Split(':');
        double totalSeconds;
        switch (parts.Length)
        {
            case 1:
                if (!double.TryParse(parts[0], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out totalSeconds))
                    return false;
                break;
            case 2:
                if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) ||
                    !double.TryParse(parts[1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) ||
                    seconds >= 60)
                    return false;
                totalSeconds = minutes * 60.0 + seconds;
                break;
            case 3:
                if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours) ||
                    !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var mins) ||
                    mins >= 60 ||
                    !double.TryParse(parts[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var secs) ||
                    secs >= 60)
                    return false;
                totalSeconds = hours * 3600.0 + mins * 60.0 + secs;
                break;
            default:
                return false;
        }

        if (double.IsNaN(totalSeconds) || double.IsInfinity(totalSeconds) || totalSeconds < 0)
            return false;
        milliseconds = (long)Math.Round(totalSeconds * 1000.0);
        return milliseconds >= 0;
    }
}

public readonly record struct AudioSelection(
    AudioFormat Format,
    AudioQuality Quality = AudioQuality.Best,
    ClipRange? Clip = null,
    bool SplitChapters = false,
    string? SponsorBlockCategories = null,
    AudioProcessing? Processing = null,
    MediaMode Mode = MediaMode.Audio,
    VideoContainer Container = VideoContainer.Mp4,
    VideoResolution Resolution = VideoResolution.Best)
{
    public bool IsVideo => Mode == MediaMode.Video;
    public bool SupportsQuality => !IsVideo && Format is AudioFormat.Mp3 or AudioFormat.M4a;
    public AudioQuality EncodingQuality => SupportsQuality ? Quality : AudioQuality.Best;
    internal string EngineFormat => IsVideo ? Container.ToString().ToLowerInvariant() : Format.ToString().ToLowerInvariant();
    internal string VideoFormatSelector => Resolution == VideoResolution.Best
        ? "bestvideo+bestaudio/best"
        : $"bestvideo[height<={(int)Resolution}]+bestaudio/best[height<={(int)Resolution}]/best";
    internal string Profile
    {
        get
        {
            if (IsVideo)
            {
                var videoProfile = $"video-{EngineFormat}";
                if (Resolution != VideoResolution.Best) videoProfile += $"-{(int)Resolution}p";
                if (!string.IsNullOrWhiteSpace(SponsorBlockCategories))
                    videoProfile += "-sb-" + SponsorBlockCategories.Replace(',', '+');
                return videoProfile;
            }
            var profile = SupportsQuality && EncodingQuality != AudioQuality.Best
                ? $"{EngineFormat}-{(int)EncodingQuality}k" : EngineFormat;
            if (SplitChapters) profile += "-chapters";
            if (!string.IsNullOrWhiteSpace(SponsorBlockCategories))
                profile += "-sb-" + SponsorBlockCategories.Replace(',', '+');
            if (Processing is { IsActive: true } proc && Format != AudioFormat.Best)
                profile += "-proc-" + proc.Key;
            return profile;
        }
    }
    internal string FilenameSuffix => (IsVideo ? (Resolution == VideoResolution.Best ? "" : $" [{(int)Resolution}p]")
        : Format == AudioFormat.Best ? " [best audio]"
        : EncodingQuality != AudioQuality.Best ? $" [{(int)EncodingQuality} kbps]" : "") + (Clip?.FilenameSuffix ?? "");
    /// <summary>The same selection without its clip: archives are per format, clips are told apart by id.</summary>
    internal AudioSelection WithoutClip => this with { Clip = null };
    internal string HistoryKey(Track track) => this == default ? track.Key
        : Clip is { } clip ? $"{Profile}@{clip.Key}|{track.Key}" : $"{Profile}|{track.Key}";
    /// <summary>The id recorded in the archive. A clip gets its own, so it can never mark the full track as done.</summary>
    internal string ArchiveId(Track track) => Clip is { } clip ? $"{track.Id}@{clip.Key}" : track.Id;
    public bool MatchesFile(string path) => !IsVideo && Format == AudioFormat.Best ||
        Path.GetExtension(path).Equals("." + EngineFormat, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the file this selection produces can hold embedded art. yt-dlp exits with an error for
    /// unsupported types (WAV) after saving the audio, so this must be decided before the download.
    /// <paramref name="sourceExtension"/> is the source's extension without a dot; it matters only for Best,
    /// which keeps the source codec.
    /// </summary>
    public bool CanEmbedArt(string? sourceExtension) => IsVideo ? false : Format switch
    {
        AudioFormat.Mp3 or AudioFormat.M4a or AudioFormat.Flac => true,
        AudioFormat.Wav => false,
        _ => SourceHoldsArt(sourceExtension)
    };

    private static bool SourceHoldsArt(string? sourceExtension) =>
        sourceExtension?.TrimStart('.').ToLowerInvariant() is "mp3" or "m4a" or "mp4" or "flac" or "ogg" or "opus" or "mka";
}

public sealed record DownloadOptions(
    string Destination,
    string? Filename,
    bool UseArchive,
    AudioSelection Audio = default,
    bool EmbedCoverArt = false,
    LyricsMode LyricsMode = LyricsMode.None,
    string LyricsLanguages = "en,.*");
public sealed record DownloadResult(string State, string Detail, string? Path = null, IReadOnlyList<string>? AdditionalPaths = null);
public sealed record EngineEvent(double? Percent = null, string? State = null);

public interface IDownloadEngine
{
    Task<DownloadResult> DownloadAsync(Track track, DownloadOptions options, IProgress<EngineEvent> progress, CancellationToken token);
}
