using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MusicDownloader.Core;

public sealed class YtDlpEngine(AppSettings settings, Storage storage) : IDownloadEngine
{
    public void Validate()
    {
        ValidateEnginePath();
        if (!Path.IsPathFullyQualified(settings.FfmpegPath)) throw new InvalidOperationException("Choose an absolute FFmpeg folder in Settings.");
        foreach (var tool in new[] { "ffmpeg.exe", "ffprobe.exe" })
            if (!File.Exists(Path.Combine(settings.FfmpegPath, tool))) throw new InvalidOperationException($"Cannot find {tool} in the FFmpeg directory.");
    }
    private void ValidateEnginePath()
    {
        if (!Path.IsPathFullyQualified(settings.EnginePath) || !File.Exists(settings.EnginePath))
            throw new InvalidOperationException("Choose an existing yt-dlp executable in Settings.");
    }
    private string? engineVersion;
    public async Task<string> VersionAsync(CancellationToken token)
    {
        if (engineVersion != null) return engineVersion;
        var result = await RunAsync(["--ignore-config", "--version"], null, token);
        var version = result.Output.Trim();
        if (result.ExitCode != 0 || !Regex.IsMatch(version, @"^\d{4}\.\d{2}\.\d{2}(?:\.\d+)?$"))
            throw new InvalidOperationException("Could not read the yt-dlp version. Check the executable in Settings.");
        return engineVersion = version;
    }
    public async Task<string> HelpAsync(CancellationToken token) => (await RunAsync(["--ignore-config", "--help"], null, token)).Output;

    public async Task<EngineUpdateResult> UpdateAsync(CancellationToken token)
    {
        Validate();
        var result = await RunAsync(["--ignore-config", "--update"], null, token);
        engineVersion = null;
        if (result.ExitCode != 0)
            return new("Failed", FailureMessage("Update", result.ExitCode, result.Error));

        var combined = result.Output + "\n" + result.Error;
        var alreadyCurrent = combined.Contains("is up to date", StringComparison.OrdinalIgnoreCase);
        string? version = null;
        try { version = await VersionAsync(token); } catch (InvalidOperationException) { }

        return alreadyCurrent
            ? new("AlreadyCurrent", $"yt-dlp is already up to date ({version ?? "unknown version"}).", version)
            : new("Updated", $"yt-dlp updated to {version ?? "latest version"}.", version);
    }

    public async Task<IReadOnlyList<Track>> PreviewAsync(string url, bool collection, CancellationToken token) =>
        (await InspectSourceAsync(url, collection, token)).Tracks;

    public static string BuildSearchTarget(string query, SearchProvider provider, int limit = 10)
    {
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException("Enter a search query.", nameof(query));
        var count = Math.Clamp(limit, 1, 50);
        var prefix = provider == SearchProvider.SoundCloud ? "scsearch" : "ytsearch";
        return $"{prefix}{count}:{query.Trim()}";
    }

    public async Task<IReadOnlyList<Track>> SearchAsync(string query, SearchProvider provider, int limit, CancellationToken token)
    {
        ValidateEnginePath();
        var target = BuildSearchTarget(query, provider, limit);
        var args = new List<string> { "--ignore-config", "--no-cache-dir", "--flat-playlist", "--dump-single-json", "--skip-download", "--", target };
        var result = await RunSourceAsync(args, null, token, includeFfmpeg: false);
        if (result.ExitCode != 0)
            throw new InvalidOperationException(FailureMessage("Search", result.ExitCode, result.Error));
        using var json = ParseSearchResponse(result.Output);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(FailureMessage("Search", result.ExitCode, result.Error));
        var group = $"{provider}: {query.Trim()}";
        if (!root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            return [];
        return entries.EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.Object)
            .Select(e =>
            {
                var track = Parse(e, group);
                track.Selected = false;
                return track;
            })
            .ToList();
    }

    private static JsonDocument ParseSearchResponse(string response)
    {
        try { return JsonDocument.Parse(response); }
        catch (JsonException ex) { throw new InvalidOperationException("The search provider returned an unreadable response. Try again or switch providers.", ex); }
    }

    public async Task<(bool IsCollection, IReadOnlyList<Track> Tracks)> InspectSourceAsync(
        string url, bool collection, CancellationToken token, bool strictWatchCheck = false)
    {
        var args = new List<string> { "--ignore-config", "--no-cache-dir", "--flat-playlist", "--dump-single-json", "--skip-download", collection ? "--yes-playlist" : "--no-playlist", "--", url };
        if (strictWatchCheck)
        {
            if (!NetworkOptions.TryBuildArgs(settings.LimitRate, settings.Retries, settings.SleepMinSeconds, settings.SleepMaxSeconds, out var network, out var error))
                throw new InvalidOperationException(error);
            args.InsertRange(args.Count - 2, network);
        }
        var result = await RunSourceAsync(args, null, token);
        if (result.ExitCode != 0 && (strictWatchCheck || string.IsNullOrWhiteSpace(result.Output)))
            throw new InvalidOperationException(FailureMessage("Preview", result.ExitCode, result.Error));
        using var json = JsonDocument.Parse(result.Output);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(FailureMessage("Preview", result.ExitCode, result.Error));
        var group = Text(root, "title");
        if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
            return (true, entries.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Object ? Parse(e, group) : new Track { Title = "Unavailable collection entry", Group = group, State = "Failed", Selected = false, Detail = "The extractor returned no metadata for this position." }).ToList());
        var track = Parse(root, "");
        return (track.IsCollection, [track]);
    }
    private static string Text(JsonElement element, string key) => element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    internal static Track Parse(JsonElement e, string group)
    {
        var url = Text(e, "webpage_url");
        if (url.Length == 0) url = Text(e, "url");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            if (Text(e, "ie_key").StartsWith("Youtube", StringComparison.OrdinalIgnoreCase)) url = "https://www.youtube.com/watch?v=" + Text(e, "id");
        }
        var extractor = Text(e, "extractor_key");
        if (extractor.Length == 0) extractor = Text(e, "ie_key");
        var type = Text(e, "_type");
        var isCollection = type is "playlist" or "multi_video" || extractor.Contains("playlist", StringComparison.OrdinalIgnoreCase) || extractor.EndsWith("Tab", StringComparison.OrdinalIgnoreCase) || extractor.EndsWith("User", StringComparison.OrdinalIgnoreCase) || extractor.EndsWith("Set", StringComparison.OrdinalIgnoreCase) || extractor.EndsWith("Album", StringComparison.OrdinalIgnoreCase);
        var availability = Text(e, "availability");
        var preview = e.TryGetProperty("is_preview", out var previewValue) && previewValue.ValueKind == JsonValueKind.True;
        double? duration = e.TryGetProperty("duration", out var durationValue) && durationValue.ValueKind == JsonValueKind.Number
            && durationValue.TryGetDouble(out var seconds) && double.IsFinite(seconds) && seconds >= 0 ? seconds : null;
        var thumbnail = Text(e, "thumbnail");
        if (!IsThumbnailUrl(thumbnail) && e.TryGetProperty("thumbnails", out var thumbnails) && thumbnails.ValueKind == JsonValueKind.Array)
        {
            thumbnail = thumbnails.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object)
                .Select(item => (Url: Text(item, "url"), Width: item.TryGetProperty("width", out var width) && width.ValueKind == JsonValueKind.Number && width.TryGetInt32(out var w) && w > 0 ? w : int.MaxValue))
                .Where(item => IsThumbnailUrl(item.Url)).OrderBy(item => item.Width).Select(item => item.Url).FirstOrDefault() ?? "";
        }
        return new Track { Url = url, Id = Text(e, "id"), Extractor = extractor, Title = Text(e, "title") is { Length: > 0 } title ? title : "Untitled", Group = group, IsCollection = isCollection,
            DurationSeconds = duration, ThumbnailUrl = IsThumbnailUrl(thumbnail) ? thumbnail : null,
            State = isCollection ? "Collection — expand" : "Ready", Selected = !isCollection,
            Detail = preview ? "Source identifies this as a preview." : availability is "private" or "premium_only" or "subscriber_only" ? "Source access: " + availability : "" };
    }
    private static bool IsThumbnailUrl(string value) => InboxStore.IsSourceUrl(value) && new Uri(value).UserInfo.Length == 0;
    public async Task<DownloadResult> DownloadAsync(Track track, DownloadOptions options, IProgress<EngineEvent> progress, CancellationToken token)
    {
        Validate();
        var audio = options.Audio;
        if (!Enum.IsDefined(audio.Format) || !Enum.IsDefined(audio.Quality))
            return new("Failed", "Choose a supported audio format and quality.");
        if (!Enum.IsDefined(options.LyricsMode))
            return new("Failed", "Choose a supported lyrics mode.");

        string? validatedSponsorBlock = null;
        if (!string.IsNullOrWhiteSpace(audio.SponsorBlockCategories))
        {
            if (!SponsorBlock.TryValidate(audio.SponsorBlockCategories, out var normalizedSb, out var sbError))
                return new("Failed", sbError!);
            validatedSponsorBlock = normalizedSb;
        }

        var lyricsLanguages = "en,.*";
        if (options.LyricsMode != LyricsMode.None && !LyricsHelper.TryValidateLanguages(options.LyricsLanguages, out lyricsLanguages, out var lyricsError))
            return new("Failed", lyricsError!);

        // Resolve full metadata immediately before downloading: flat entries can use a different extractor key.
        // Best keeps the source codec, so art support depends on the format yt-dlp will pick.
        var needsSourceFormat = options.EmbedCoverArt && audio.Format == AudioFormat.Best;
        List<string> resolveArgs = ["--ignore-config", "--no-cache-dir", "--no-playlist", "--dump-single-json", "--skip-download"];
        if (needsSourceFormat) resolveArgs.AddRange(["--format", "bestaudio/best"]);
        var metadata = await RunSourceAsync([..resolveArgs, "--", track.Url], null, token);
        if (metadata.ExitCode != 0) return new("Failed", FailureMessage("Resolve source", metadata.ExitCode, metadata.Error));
        string? sourceExtension = null;
        double? duration = null;
        int chapterCount = 0;
        var hasStructuredArtist = false;
        using (var json = JsonDocument.Parse(metadata.Output))
        {
            if (json.RootElement.ValueKind != JsonValueKind.Object)
                return new("Failed", FailureMessage("Resolve source", metadata.ExitCode, metadata.Error));
            var resolved = Parse(json.RootElement, track.Group);
            if (resolved.IsCollection) return new("Failed", "This input is a collection. Use Preview and select first.");
            if (needsSourceFormat) sourceExtension = Text(json.RootElement, "ext");
            if (json.RootElement.TryGetProperty("duration", out var length) && length.ValueKind == JsonValueKind.Number) duration = length.GetDouble();
            if (json.RootElement.TryGetProperty("chapters", out var chapters) && chapters.ValueKind == JsonValueKind.Array)
                chapterCount = chapters.GetArrayLength();
            hasStructuredArtist = Text(json.RootElement, "artist").Length > 0;
            track.Id = resolved.Id;
            track.Extractor = resolved.Extractor;
            track.Title = resolved.Title;
            if (resolved.DurationSeconds != null) track.DurationSeconds = resolved.DurationSeconds;
            if (resolved.ThumbnailUrl != null) track.ThumbnailUrl = resolved.ThumbnailUrl;
            if (resolved.Detail.Length > 0) track.Detail = resolved.Detail;
        }
        if (!DurationFilter.TryBuildExpression(settings.MinDurationSeconds, settings.MaxDurationSeconds, out var durationExpr, out var durationError))
            return new("Failed", durationError!);
        if (!DurationFilter.Matches(duration, settings.MinDurationSeconds, settings.MaxDurationSeconds))
            return new("Skipped", $"Skipped by duration filter ({durationExpr}).");

        var shouldSplitChapters = !audio.IsVideo && audio.SplitChapters && chapterCount > 0;
        var chapterNote = !audio.IsVideo && audio.SplitChapters && chapterCount == 0 ? " No chapters found; saved as a single track." : "";
        var activeSponsorBlock = validatedSponsorBlock != null && SponsorBlock.IsYouTubeExtractor(track.Extractor)
            ? validatedSponsorBlock : null;
        var processingFilter = !audio.IsVideo && audio.Format != AudioFormat.Best ? audio.Processing?.BuildFilter(duration) : null;
        var processingNote = !audio.IsVideo && audio.Processing is { IsActive: true } && audio.Format == AudioFormat.Best
            ? " Audio processing skipped for Best (stream copy)." : "";
        var inferArtist = settings.InferArtistFromTitle && !hasStructuredArtist;

        if (audio.Clip is { } clip && duration is { } total)
        {
            if (clip.StartMs >= total * 1000) return new("Failed", $"The start time is past the end of this track ({FormatLength(total)}).");
            if (clip.EndMs > total * 1000 + 1000) return new("Failed", $"The end time is past the end of this track ({FormatLength(total)}).");
        }
        var located = storage.Locate(track, audio);
        if (options.UseArchive && storage.IsArchived(track, audio))
            return located != null ? new("Skipped", "This audio version is archived; existing local file located.", located) : new("Missing file", "This audio version is archived but its local file is missing. Locate the file or disable archive skipping to download again.");
        Directory.CreateDirectory(options.Destination);
        if (!OutputTemplate.TryResolve(settings.OutputTemplatePreset, settings.CustomOutputTemplate, audio, options.Filename, out var baseTemplate, out var templateError))
            return new("Failed", templateError!);
        if (!NetworkOptions.TryBuildArgs(settings.LimitRate, settings.Retries, settings.SleepMinSeconds, settings.SleepMaxSeconds, out var networkArgs, out var networkError))
            return new("Failed", networkError!);
        var template = baseTemplate + ".%(ext)s";
        var mediaArgs = AudioArguments(audio, template, shouldSplitChapters, activeSponsorBlock, processingFilter, options.LyricsMode, lyricsLanguages, settings.CleanMetadata, inferArtist, durationExpr);
        mediaArgs.AddRange(networkArgs);
        DownloadResult ExistingFile(string path) => string.Equals(located, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)
            ? new("Skipped", "Verified local file already exists.", located)
            : new("Skipped", "Filename exists; identity is unverified. Choose another filename or locate it explicitly. Excluded from playlist export.");

        if (!shouldSplitChapters && (audio.IsVideo || audio.Format != AudioFormat.Best))
        {
            var prediction = await RunSourceAsync([..mediaArgs, "--simulate", "--paths", options.Destination, "--print", "%(filename)j", "--", track.Url], null, token);
            if (prediction.ExitCode != 0) return new("Failed", FailureMessage("Check output filename", prediction.ExitCode, prediction.Error));
            var predicted = JsonSerializer.Deserialize<string>(prediction.Output.Trim());
            var finalPath = predicted == null ? null : Path.ChangeExtension(predicted, audio.EngineFormat);
            if (finalPath != null && File.Exists(finalPath)) return ExistingFile(finalPath);
        }

        // Isolate the source file and FFmpeg's intermediate output from other versions of the track.
        // The stable folder lets yt-dlp resume partial downloads for this selection.
        var stageId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(audio.HistoryKey(track) + "\n" + template)))[..24];
        var staging = Path.GetFullPath(Path.Combine(options.Destination, ".trackharbor-partials", stageId));
        Directory.CreateDirectory(staging);
        using var stageLock = new FileStream(Path.Combine(staging, ".lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        var report = Path.Combine(storage.Root, Guid.NewGuid() + ".paths.jsonl");
        try
        {
            // FFmpeg can leave unfinished output after cancellation. Only yt-dlp's partial
            // downloads and fragment state are safe to resume in a later attempt.
            // A clip goes through yt-dlp's FFmpeg downloader, which leaves nothing that is safe to resume,
            // so a clip always starts clean.
            foreach (var file in Directory.EnumerateFiles(staging))
            {
                var name = Path.GetFileName(file);
                var resumable = audio.Clip == null && (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase) ||
                    Regex.IsMatch(name, @"\.part-Frag\d+(?:\.part)?$", RegexOptions.IgnoreCase));
                if (name != ".lock" && !resumable) File.Delete(file);
            }
            var embedArt = options.EmbedCoverArt && audio.CanEmbedArt(sourceExtension);
            // JPEG is the one art format every tagger and DJ library reads; YouTube serves WebP.
            var args = BuildDownloadArguments(track, mediaArgs, baseTemplate, staging, report, shouldSplitChapters, embedArt);
            var output = await RunSourceAsync(args, line =>
            {
                if (line.StartsWith("MD_PROGRESS:") && double.TryParse(line[12..].Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var p)) progress.Report(new(p, "Downloading"));
                if (line.StartsWith("MD_CONVERT:")) progress.Report(new(null, "Converting"));
            }, token);
            if (output.ExitCode != 0) return new("Failed", FailureMessage("Download or convert", output.ExitCode, output.Error));

            if (shouldSplitChapters)
            {
                var producedChapters = Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories)
                    .Where(f => Path.GetFileName(f) != ".lock" && audio.MatchesFile(f) &&
                        !IsAuxiliaryFile(f) &&
                        Regex.IsMatch(Path.GetFileNameWithoutExtension(f), @" - \d{2,} - "))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (producedChapters.Count == 0)
                    return new("Failed", "Chapter splitting finished without any verified chapter files.");

                var moved = new List<string>(producedChapters.Count);
                foreach (var chapterFile in producedChapters)
                {
                    if (!TryResolveDestination(staging, chapterFile, options.Destination, out var chapterDest))
                        continue;
                    if (File.Exists(chapterDest))
                    {
                        File.Delete(chapterFile);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(chapterDest)!);
                    File.Move(chapterFile, chapterDest);
                    moved.Add(chapterDest);
                }
                if (moved.Count == 0)
                    return new("Skipped", "Chapter files already exist in the destination folder.");
                storage.Remember(track, audio, moved[0]);
                for (var i = 0; i < moved.Count; i++)
                    storage.Remember(audio.HistoryKey(track) + $"@ch{i + 1}", moved[i]);
                if (options.UseArchive) storage.RecordArchive(track, audio);
                var extras = moved.Skip(1).ToList();
                return new("Completed", $"Saved {moved.Count} chapter tracks.{processingNote}", moved[0], extras);
            }

            string? path = null;
            var stagingPrefix = Path.TrimEndingDirectorySeparator(staging) + Path.DirectorySeparatorChar;
            if (File.Exists(report))
                foreach (var line in File.ReadLines(report))
                {
                    try
                    {
                        var candidate = JsonSerializer.Deserialize<string>(line);
                        if (candidate != null && File.Exists(candidate))
                        {
                            var fullCandidate = Path.GetFullPath(candidate);
                            if (fullCandidate.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase))
                                path = fullCandidate;
                        }
                    }
                    catch (JsonException) { }
                }
            if (path == null) return new("Failed", "Engine finished without a verified output path. Inspect destination and source access.");
            if (!audio.MatchesFile(path))
                return new("Failed", "Engine returned a different audio format than requested.");
            // Judge the art from the finished file, not from yt-dlp's output: a missing thumbnail is only a warning.
            var artNote = "";
            if (options.EmbedCoverArt)
            {
                var hasArt = embedArt ? await HasEmbeddedArtAsync(path, token) : false;
                artNote = hasArt == true ? " Cover art embedded."
                    : !embedArt ? " No cover art was added: this file type cannot hold it."
                    : hasArt == false ? " No cover art was added: the source had no usable thumbnail."
                    : " Cover art could not be verified.";
            }
            if (!TryResolveDestination(staging, path, options.Destination, out var destination))
                return new("Failed", "Output path escapes the destination folder.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            try { File.Move(path, destination); }
            catch (IOException) when (File.Exists(destination))
            {
                File.Delete(path);
                return ExistingFile(destination);
            }

            var lyricsNote = "";
            if (options.LyricsMode == LyricsMode.SidecarLrc)
            {
                var subtitleFile = Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories)
                    .Where(IsSubtitleFile)
                    .OrderBy(f => Path.GetExtension(f).Equals(".lrc", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .FirstOrDefault();
                if (subtitleFile != null)
                {
                    var subDest = Path.ChangeExtension(destination, Path.GetExtension(subtitleFile));
                    if (!File.Exists(subDest))
                    {
                        File.Move(subtitleFile, subDest);
                        lyricsNote = $" Lyrics saved ({Path.GetExtension(subDest).TrimStart('.').ToUpperInvariant()}).";
                    }
                }
                else
                {
                    lyricsNote = " No lyrics available from source.";
                }
            }
            else if (options.LyricsMode == LyricsMode.EmbedIfSupported)
            {
                lyricsNote = " Lyrics embedding requested.";
            }

            storage.Remember(track, audio, destination);
            if (options.UseArchive) storage.RecordArchive(track, audio);
            var clipNote = audio.Clip is { } saved ? $" (part of track, {FormatClip(saved)})" : "";
            var kind = audio.IsVideo ? "video" : "audio";
            return new("Completed", $"Saved {Path.GetExtension(destination).TrimStart('.').ToUpperInvariant()} {kind}{clipNote}.{artNote}{chapterNote}{processingNote}{lyricsNote}", destination);
        }
        finally
        {
            if (File.Exists(report)) File.Delete(report);
            // Thumbnails and leftover subtitles are only intermediate files here; none should outlive the download.
            foreach (var temp in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories).Where(IsAuxiliaryFile))
                try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            stageLock.Dispose();
            foreach (var dir in Directory.EnumerateDirectories(staging, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
                try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { Directory.Delete(staging); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
    /// <summary>True when the file carries an attached picture, false when it does not, null when ffprobe could not tell.</summary>
    private async Task<bool?> HasEmbeddedArtAsync(string path, CancellationToken token)
    {
        var info = new ProcessStartInfo(Path.Combine(settings.FfmpegPath, "ffprobe.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-v", "error", "-select_streams", "v", "-show_entries", "stream_disposition=attached_pic", "-of", "csv=p=0", path })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        using var registration = token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        await process.WaitForExitAsync(CancellationToken.None);
        await error;
        token.ThrowIfCancellationRequested();
        return process.ExitCode != 0 ? null : (await output).Split('\n', StringSplitOptions.TrimEntries).Contains("1");
    }

    private static bool IsSubtitleFile(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".lrc" or ".srt" or ".vtt" or ".ass" or ".ttml";

    private static bool IsAuxiliaryFile(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp" or ".lrc" or ".srt" or ".vtt" or ".ass" or ".ttml";

    private static List<string> BuildDownloadArguments(
        Track track,
        List<string> mediaArgs,
        string baseTemplate,
        string staging,
        string report,
        bool splitChapters,
        bool embedArt)
    {
        string[] artArgs = embedArt ? ["--embed-thumbnail", "--convert-thumbnails", "jpg"] : [];
        List<string> chapterArgs = splitChapters
            ? ["--split-chapters", "--output", $"chapter:{baseTemplate} - %(section_number)02d - %(section_title)s.%(ext)s"]
            : [];
        return [..mediaArgs, ..chapterArgs, ..artArgs, "--no-overwrites", "--paths", staging, "--newline", "--progress",
            "--progress-template", "download:MD_PROGRESS:%(progress._percent_str)s", "--progress-template", "postprocess:MD_CONVERT:%(progress.status)s",
            "--print-to-file", "after_move:%(filepath)j", report, "--no-simulate", "--", track.Url];
    }

    public string PreviewCommand(Track track, DownloadOptions options)
    {
        var audio = options.Audio;
        var baseTemplate = OutputTemplate.TryResolve(settings.OutputTemplatePreset, settings.CustomOutputTemplate, audio, options.Filename, out var resolved, out _)
            ? resolved : "%(title)s [%(id)s]" + audio.FilenameSuffix;
        var sb = !string.IsNullOrWhiteSpace(audio.SponsorBlockCategories) && SponsorBlock.TryValidate(audio.SponsorBlockCategories, out var normalizedSb, out _)
            ? normalizedSb : null;
        DurationFilter.TryBuildExpression(settings.MinDurationSeconds, settings.MaxDurationSeconds, out var durationExpr, out _);
        var filter = !audio.IsVideo && audio.Format != AudioFormat.Best ? audio.Processing?.BuildFilter(null) : null;
        var mediaArgs = AudioArguments(audio, baseTemplate + ".%(ext)s", audio.SplitChapters, sb, filter, options.LyricsMode, options.LyricsLanguages, settings.CleanMetadata, settings.InferArtistFromTitle, durationExpr);
        if (NetworkOptions.TryBuildArgs(settings.LimitRate, settings.Retries, settings.SleepMinSeconds, settings.SleepMaxSeconds, out var netArgs, out _))
            mediaArgs.AddRange(netArgs);

        var fullArgs = new List<string> { settings.EnginePath, "--ffmpeg-location", settings.FfmpegPath };
        if (settings.AuthMode == AuthMode.Browser && AuthOptions.AllowedBrowsers.Contains(settings.CookieBrowser))
            fullArgs.AddRange(["--cookies-from-browser", settings.CookieBrowser.ToLowerInvariant()]);
        else if (settings.AuthMode == AuthMode.CookieFile)
            fullArgs.AddRange(["--cookies", "<redacted>"]);

        fullArgs.AddRange(BuildDownloadArguments(track, mediaArgs, baseTemplate, options.Destination, "<report>", !audio.IsVideo && audio.SplitChapters, options.EmbedCoverArt && audio.CanEmbedArt(null)));
        return string.Join(' ', fullArgs.Select(QuoteArg));
    }

    private static string QuoteArg(string arg) =>
        arg.Length == 0 || arg.Any(c => char.IsWhiteSpace(c) || c == '"')
            ? "\"" + arg.Replace("\"", "\\\"") + "\""
            : arg;

    internal static List<string> AudioArguments(
        AudioSelection audio,
        string template,
        bool splitChapters = false,
        string? sponsorBlockCategories = null,
        string? audioFilter = null,
        LyricsMode lyricsMode = LyricsMode.None,
        string lyricsLanguages = "en,.*",
        bool cleanMetadata = false,
        bool inferArtistFromTitle = false,
        string? durationMatchFilter = null)
    {
        List<string> args;
        if (audio.IsVideo)
        {
            args =
            [
                "--ignore-config", "--no-cache-dir", "--no-playlist",
                "--format", audio.VideoFormatSelector,
                "--merge-output-format", audio.EngineFormat,
                "--embed-metadata", "--restrict-filenames", "--output", template
            ];
        }
        else
        {
            args =
            [
                "--ignore-config", "--no-cache-dir", "--no-playlist",
                "--format", "bestaudio/best", "--extract-audio",
                "--embed-metadata", "--audio-format", audio.EngineFormat,
                "--restrict-filenames", "--output", template
            ];
            if (audio.SupportsQuality)
                args.AddRange(["--audio-quality", audio.EncodingQuality == AudioQuality.Best ? "0" : $"{(int)audio.EncodingQuality}K"]);
        }
        // The clip must not inherit the full track's chapter markers, which would point past its end.
        if (audio.Clip is { } clip)
            args.AddRange(["--download-sections", clip.Section, "--force-keyframes-at-cuts", "--no-embed-chapters"]);
        if (!string.IsNullOrWhiteSpace(sponsorBlockCategories))
            args.AddRange(["--sponsorblock-remove", sponsorBlockCategories]);
        if (!audio.IsVideo && !string.IsNullOrWhiteSpace(audioFilter) && audio.Format != AudioFormat.Best)
            args.AddRange(["--postprocessor-args", $"ExtractAudio+ffmpeg:-af {audioFilter}"]);
        if (lyricsMode == LyricsMode.SidecarLrc && !splitChapters)
            args.AddRange(["--write-subs", "--write-auto-subs", "--sub-langs", lyricsLanguages, "--sub-format", "lrc/srt/vtt/best"]);
        else if (lyricsMode == LyricsMode.EmbedIfSupported && !splitChapters)
            args.AddRange(["--embed-subs", "--sub-langs", lyricsLanguages]);
        if (cleanMetadata || inferArtistFromTitle)
            args.AddRange(MetadataCleanup.BuildArgs(cleanMetadata, inferArtistFromTitle));
        if (!string.IsNullOrWhiteSpace(durationMatchFilter))
            args.AddRange(["--match-filter", durationMatchFilter]);
        return args;
    }
    private static string FormatLength(double seconds) => TimeSpan.FromSeconds(Math.Floor(seconds)).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);
    private static string FormatClip(ClipRange clip) => $"{FormatLength(clip.StartMs / 1000.0)}–{(clip.EndMs is { } end ? FormatLength(end / 1000.0) : "end")}";
    private string FailureMessage(string stage, int exitCode, string error) =>
        $"{FailureReason(error)} ({stage} · yt-dlp {engineVersion} · exit {exitCode})";

    internal static string FailureReason(string error)
    {
        // Copy only recognized messages and numeric codes. Raw stderr can contain private URLs and tokens.
        bool Has(string value) => error.Contains(value, StringComparison.OrdinalIgnoreCase);
        var http = Regex.Match(error, @"\bHTTP(?: Error)?\s+([45][0-9]{2})\b", RegexOptions.IgnoreCase);
        return Has("no supported javascript runtime") ? "No supported JavaScript runtime was found for YouTube."
            : Has("nsig extraction failed") || Has("signature extraction failed") || Has("the page needs to be reloaded")
                ? "YouTube could not resolve playable media. Try a current yt-dlp build and supported JavaScript runtime."
            : Has("drm protect") ? "This source is DRM-protected, so it can't be downloaded. Try the same track on another service."
            : Has("unsupported url") ? "Unsupported link or landing page. Try a direct track URL."
            : Has("sign in") || Has("login required") || Has("private video") ? "The source requires sign-in or is private."
            : Has("requested format is not available") || Has("no video formats found") ? "The source did not return a playable format."
            : http.Success ? $"The source returned HTTP {http.Groups[1].Value}."
            : Has("timed out") || Has("getaddrinfo failed") || Has("connection refused") ? "The connection to the source failed or timed out."
            : Has("certificate verify failed") ? "The source's TLS certificate could not be verified."
            : Has("permission denied") || Has("access is denied") ? "Access was denied. Check destination permissions."
            : Has("no space left") || Has("not enough space") ? "The destination is out of disk space."
            : Has("postprocessing") ? "FFmpeg could not convert the downloaded media."
            : Has("unavailable") || Has("not available") ? "The source is unavailable or restricted."
            : "yt-dlp did not return a recognized error. Check the source link and try a current yt-dlp build.";
    }

    private static bool TryResolveDestination(string staging, string stagedFile, string destinationRoot, out string destination)
    {
        var relative = Path.GetRelativePath(staging, Path.GetFullPath(stagedFile));
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationRoot)) + Path.DirectorySeparatorChar;
        destination = Path.GetFullPath(Path.Combine(fullRoot, relative));
        return destination.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<(int ExitCode, string Output, string Error)> RunSourceAsync(
        IReadOnlyList<string> args, Action<string>? onLine, CancellationToken token, bool includeFfmpeg = true)
    {
        if (!AuthOptions.TryBuildArgs(settings.AuthMode, settings.CookieBrowser, settings.CookieFilePath, out var authArgs, out var authError))
            throw new InvalidOperationException(authError!);
        var version = await VersionAsync(token);
        string[] toolArgs = includeFfmpeg ? ["--ffmpeg-location", settings.FfmpegPath] : [];
        // Older releases reject this option. New releases can use Node on PATH alongside default Deno support.
        if (string.CompareOrdinal(version, "2025.11.12") >= 0)
            toolArgs = string.IsNullOrWhiteSpace(settings.JavaScriptRuntimePath)
                ? [..toolArgs, "--js-runtimes", "node"]
                : [..toolArgs, "--no-js-runtimes", "--js-runtimes", (Path.GetFileName(settings.JavaScriptRuntimePath).Equals("node.exe", StringComparison.OrdinalIgnoreCase) ? "node:" : "deno:") + settings.JavaScriptRuntimePath];
        return await RunAsync(toolArgs.Concat(authArgs).Concat(args), onLine, token);
    }
    private async Task<(int ExitCode, string Output, string Error)> RunAsync(IEnumerable<string> args, Action<string>? onLine, CancellationToken token)
    {
        var info = new ProcessStartInfo(settings.EnginePath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8 };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = info };
        token.ThrowIfCancellationRequested();
        process.Start();
        using var registration = token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
        async Task<string> ReadAsync(StreamReader reader)
        {
            var output = new System.Text.StringBuilder();
            while (await reader.ReadLineAsync() is { } line) { output.AppendLine(line); onLine?.Invoke(line); }
            return output.ToString();
        }
        var stdout = ReadAsync(process.StandardOutput);
        var stderr = ReadAsync(process.StandardError);
        await process.WaitForExitAsync(CancellationToken.None);
        var output = await stdout;
        var error = await stderr;
        token.ThrowIfCancellationRequested();
        return (process.ExitCode, output, error);
    }
}
