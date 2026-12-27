using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using MusicDownloader.Core;
using MusicDownloader.Core.Tests;

internal static partial class Program
{
    private sealed record ClipObservation(string Provider, long StartSeconds, int RequestedSeconds, double? ActualSeconds, string Status);

    private static int ClipAcceptance(bool live)
    {
        // No external URL is used by default. Both the separate mode and the
        // owner's explicit authorization are required, with no default sources.
        string? youtube = null, soundcloud = null;
        if (live)
        {
            if (Environment.GetEnvironmentVariable("TRACKHARBOR_AUTHORIZED_MEDIA_CONFIRMED") != "YES")
            {
                Console.Error.WriteLine("Live test not run. Confirm that you own or have permission to download both recordings before opting in.");
                return 2;
            }
            youtube = Environment.GetEnvironmentVariable("TRACKHARBOR_AUTHORIZED_YOUTUBE_URL");
            soundcloud = Environment.GetEnvironmentVariable("TRACKHARBOR_AUTHORIZED_SOUNDCLOUD_URL");
            if (!IsDirectAuthorizedProviderUrl(youtube, true) || !IsDirectAuthorizedProviderUrl(soundcloud, false))
            {
                Console.Error.WriteLine("Live test not run. Provide direct HTTPS links to one authorized YouTube video and one authorized SoundCloud track, not playlists or short redirect links.");
                return 2;
            }
        }
        var root = Environment.GetEnvironmentVariable("TRACKHARBOR_DATA_ROOT");
        if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root) || File.Exists(root) ||
            Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
        {
            Console.Error.WriteLine("Set TRACKHARBOR_DATA_ROOT to a new, empty absolute test directory.");
            return 2;
        }
        var executable = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_YTDLP");
        var ffmpeg = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_FFMPEG");
        var runtime = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_JS");
        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable) || !File.Exists(executable) ||
            string.IsNullOrWhiteSpace(ffmpeg) || !Path.IsPathFullyQualified(ffmpeg) ||
            !File.Exists(Path.Combine(ffmpeg, "ffmpeg.exe")) || !File.Exists(Path.Combine(ffmpeg, "ffprobe.exe")) ||
            live && (string.IsNullOrWhiteSpace(runtime) || !Path.IsPathFullyQualified(runtime) || !File.Exists(runtime)))
        {
            Console.Error.WriteLine("Set existing yt-dlp and FFmpeg/ffprobe paths; the live test also requires an existing compatible JavaScript runtime.");
            return 2;
        }
        try
        {
            return RunClipAcceptanceAsync(root, executable, ffmpeg, runtime, youtube, soundcloud, live).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            // Do not emit extractor output, raw URLs, credentials or local paths.
            Console.Error.WriteLine("Clip acceptance failed or was incomplete. Review the isolated evidence report; no release acceptance is established.");
            return 1;
        }
    }

    private static bool IsDirectAuthorizedProviderUrl(string? text, bool youtube)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0) return false;
        var segments = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        if (!youtube) return (uri.Host is "soundcloud.com" or "www.soundcloud.com" or "m.soundcloud.com") && segments.Length == 2 &&
            !string.Equals(segments[1], "sets", StringComparison.OrdinalIgnoreCase);
        if (query.Any(q => q.StartsWith("list=", StringComparison.OrdinalIgnoreCase))) return false;
        if (uri.Host == "youtu.be") return segments.Length == 1;
        return (uri.Host is "youtube.com" or "www.youtube.com" or "m.youtube.com") && uri.AbsolutePath == "/watch" &&
            query.Any(q => q.StartsWith("v=", StringComparison.Ordinal) && q.Length > 2);
    }

    private static async Task<int> RunClipAcceptanceAsync(string root, string executable, string ffmpeg, string? runtime,
        string? youtube, string? soundcloud, bool live)
    {
        Directory.CreateDirectory(root);
        var storage = new Storage(Path.Combine(root, "state"));
        var settings = new AppSettings { EnginePath = executable, FfmpegPath = ffmpeg, JavaScriptRuntimePath = runtime ?? "", AuthMode = AuthMode.None };
        var engine = new YtDlpEngine(settings, storage);
        var observations = new List<ClipObservation>();
        string? version = null;
        var completed = false;
        using var timeout = new CancellationTokenSource(live ? TimeSpan.FromMinutes(20) : TimeSpan.FromMinutes(4));
        try
        {
            version = await engine.VersionAsync(timeout.Token);
            Console.WriteLine("yt-dlp version: " + version);
            if (!await ToolDetection.VerifyAsync(ToolKind.Ffmpeg, ffmpeg, timeout.Token) ||
                live && !await ToolDetection.VerifyAsync(ToolKind.Deno, runtime!, timeout.Token))
                throw new InvalidOperationException("Existing tool detection failed.");
            if (live)
            {
                await RunSourceAsync("YouTube", youtube!, null);
                await RunSourceAsync("SoundCloud", soundcloud!, null);
            }
            else
            {
                const int seconds = 65 * 60;
                var wave = MakeSilentWave(seconds);
                await using var server = new LoopbackMediaServer((prefix, path) => path switch
                {
                    "/page.html" => ("text/html", Encoding.UTF8.GetBytes($"<html><head><meta property=\"og:title\" content=\"Silent test recording\"><meta property=\"og:video\" content=\"{prefix}/silence.wav\"></head></html>")),
                    "/silence.wav" => ("audio/wav", wave),
                    _ => ("text/plain", null)
                });
                await RunSourceAsync("Local synthetic fixture", server.Prefix + "/page.html", seconds);
            }
            completed = observations.Count == (live ? 6 : 3) && observations.All(row => row.Status == "PASS");
            return completed ? 0 : 1;
        }
        finally
        {
            var report = new { Mode = live ? "Authorized live providers" : "Local synthetic fixture only", YtDlpVersion = version,
                RecordedAt = DateTimeOffset.UtcNow, AllChecksPassed = completed, Clips = observations };
            File.WriteAllText(Path.Combine(root, "clip-acceptance.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        }

        async Task RunSourceAsync(string provider, string url, double? fixtureDuration)
        {
            var preview = await engine.InspectSourceAsync(url, false, timeout.Token, strictWatchCheck: true);
            if (preview.IsCollection || preview.Tracks.Count != 1 || preview.Tracks[0].IsCollection)
                throw new InvalidOperationException("A single recording is required.");
            var track = preview.Tracks[0];
            var duration = fixtureDuration ?? track.DurationSeconds;
            if (duration is not { } length || !double.IsFinite(length) || length <= 3600 || length > 7 * 24 * 3600)
                throw new InvalidOperationException("A verified recording duration over one hour and at most seven days is required.");
            var destination = Path.Combine(root, live ? provider : "local");
            foreach (var start in new[] { 5L, (long)Math.Floor(length / 2), (long)Math.Floor(length) - 10 })
            {
                var clip = ClipRange.Create(start * 1000, (start + 5) * 1000);
                var audio = new AudioSelection(AudioFormat.Mp3, Clip: clip);
                var result = await engine.DownloadAsync(track, new DownloadOptions(destination, null, false, audio), new Progress<EngineEvent>(), timeout.Token);
                if (result.State != "Completed" || !File.Exists(result.Path))
                {
                    observations.Add(new(provider, start, 5, null, "DOWNLOAD FAILED"));
                    Console.WriteLine($"{provider}: clip at {start}s failed; no verified output.");
                    continue;
                }
                double seconds;
                try { seconds = await ProbeClipDurationAsync(ffmpeg, result.Path!, timeout.Token); }
                catch (Exception) when (!timeout.IsCancellationRequested)
                {
                    observations.Add(new(provider, start, 5, null, "PROBE FAILED"));
                    Console.WriteLine($"{provider}: clip at {start}s could not be measured.");
                    continue;
                }
                var status = Math.Abs(seconds - 5) <= 1 ? "PASS" : "WRONG LENGTH";
                observations.Add(new(provider, start, 5, seconds, status));
                Console.WriteLine(FormattableString.Invariant($"{provider}: clip at {start}s, requested 5.000s, measured {seconds:F3}s: {status}"));
            }
        }
    }

    private static async Task<double> ProbeClipDurationAsync(string ffmpeg, string path, CancellationToken token)
    {
        var info = new ProcessStartInfo(Path.Combine(ffmpeg, "ffprobe.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", path }) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        using var registration = token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (Exception) { } });
        var output = process.StandardOutput.ReadToEndAsync(token);
        var errors = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        _ = await errors;
        if (process.ExitCode != 0 || !double.TryParse((await output).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || !double.IsFinite(seconds))
            throw new InvalidOperationException("Could not measure clip duration.");
        return seconds;
    }

    private static byte[] MakeSilentWave(int seconds)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        const int rate = 8000;
        var size = rate * 2 * seconds;
        writer.Write("RIFF"u8); writer.Write(36 + size); writer.Write("WAVEfmt "u8); writer.Write(16); writer.Write((short)1); writer.Write((short)1);
        writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(size);
        stream.SetLength(44L + size);
        return stream.ToArray();
    }
}
