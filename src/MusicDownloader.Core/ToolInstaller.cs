using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace MusicDownloader.Core;

public enum ToolKind { YtDlp, Ffmpeg, Deno }
public sealed record ToolPackage(ToolKind Kind, string Version, string Asset, Uri Source, Uri? Checksum,
    string? Sha256, string Size, long Limit);
public static class ToolCatalog
{
    public static ToolPackage Get(ToolKind kind) => kind switch
    {
        ToolKind.YtDlp => new(kind, "2026.12.12", "yt-dlp.exe",
            new("https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/yt-dlp.exe"),
            new("https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/SHA2-256SUMS"),
            "4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6", "23 MB", 40_000_000),
        ToolKind.Ffmpeg => new(kind, "9.1", "ffmpeg-9.1-essentials_build.zip",
            new("https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip"),
            null, "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd", "114 MB", 180_000_000),
        ToolKind.Deno => new(kind, "2.9.9", "deno-x86_64-pc-windows-msvc.zip",
            new("https://github.com/denoland/deno/releases/download/v2.9.9/deno-x86_64-pc-windows-msvc.zip"),
            new("https://github.com/denoland/deno/releases/download/v2.9.9/deno-x86_64-pc-windows-msvc.zip.sha256sum"),
            "efdeb5d780faba02b4af2dddaaae6b360c188f97f0e43774df56e0240b7aeade", "about 40 MB", 100_000_000),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

public sealed class ToolInstaller
{
    private readonly string root;
    private readonly HttpClient http;
    private readonly Func<ToolKind, string, CancellationToken, Task<bool>> verify;
    public ToolInstaller(string root, HttpClient http) : this(root, http, ToolDetection.VerifyAsync) { }
    internal ToolInstaller(string root, HttpClient http, Func<ToolKind, string, CancellationToken, Task<bool>> verify)
    { this.root = Path.GetFullPath(root); this.http = http; this.verify = verify; }
    public static HttpClient CreateClient() => new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(10) };
    public Task<string> InstallAsync(ToolKind kind, IProgress<long>? progress, CancellationToken token) =>
        InstallAsync(ToolCatalog.Get(kind), progress, token);

    internal async Task<string> InstallAsync(ToolPackage package, IProgress<long>? progress, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        token = timeout.Token;
        Directory.CreateDirectory(root);
        var stage = Path.Combine(root, ".stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var expected = package.Sha256;
            if (package.Checksum != null)
            {
                using var checksum = new MemoryStream();
                await DownloadAsync(package.Checksum, checksum, 128 * 1024, null, token);
                var published = ParseChecksum(System.Text.Encoding.UTF8.GetString(checksum.ToArray()), package.Asset);
                if (expected != null && !expected.Equals(published, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Publisher checksum differs from pinned checksum.");
                expected = published;
            }
            if (expected == null || !Regex.IsMatch(expected, @"\A[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("A valid publisher checksum is required.");
            var artifact = Path.Combine(stage, package.Asset);
            await using (var file = File.Create(artifact))
                await DownloadAsync(package.Source, file, package.Limit, progress, token);
            await using (var file = File.OpenRead(artifact))
                if (!Convert.ToHexString(await SHA256.HashDataAsync(file, token)).Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-256 verification failed; no tools were changed.");
            var payload = Path.Combine(stage, "payload");
            Directory.CreateDirectory(payload);
            if (package.Kind == ToolKind.YtDlp) File.Move(artifact, Path.Combine(payload, "yt-dlp.exe"));
            else await Task.Run(() => Extract(artifact, payload, token), token);
            var name = ToolDetection.Executable(package.Kind);
            var matches = Directory.GetFiles(payload, name, SearchOption.AllDirectories);
            if (matches.Length != 1) throw new InvalidDataException("Unexpected tool archive layout.");
            var path = package.Kind == ToolKind.Ffmpeg ? Path.GetDirectoryName(matches[0])! : matches[0];
            if (!await verify(package.Kind, path, token)) throw new InvalidDataException("The verified tool did not run correctly.");
            token.ThrowIfCancellationRequested();
            var destination = Path.Combine(root, package.Kind.ToString().ToLowerInvariant(), package.Version);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (Directory.Exists(destination)) destination += "-" + Guid.NewGuid().ToString("N")[..8];
            var relative = Path.GetRelativePath(payload, path);
            Directory.Move(payload, destination);
            return Path.GetFullPath(Path.Combine(destination, relative));
        }
        finally
        {
            try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    internal static string ParseChecksum(string text, string name)
    {
        var matches = text.Split('\n').Select(x => x.Trim()).Select(x => Regex.Match(x, @"\A([0-9a-fA-F]{64})(?:\s+\*?(.+))?\z"))
            .Where(m => m.Success && (m.Groups[2].Value.Replace((char)92, '/').Split('/').Last() == name || (!m.Groups[2].Success && text.Trim().Length == 64)))
            .Select(m => m.Groups[1].Value.ToLowerInvariant()).Distinct().ToArray();
        return matches.Length == 1 ? matches[0] : throw new InvalidDataException("Missing or ambiguous asset checksum.");
    }

    internal static void Extract(string archive, string root, CancellationToken token)
    {
        using var zip = ZipFile.OpenRead(archive);
        long total = 0;
        if (zip.Entries.Count > 10_000) throw new InvalidDataException("Unexpected archive entry count.");
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            if (name.StartsWith('/') || name.Contains(':') || name.TrimEnd('/').Split('/').Any(UnsafeWindowsSegment) ||
                ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new InvalidDataException("Unsafe archive path.");
            var target = Path.GetFullPath(Path.Combine(root, name));
            if (!target.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Archive path escapes installation folder.");
            if (name.EndsWith('/')) { Directory.CreateDirectory(target); continue; }
            total = checked(total + entry.Length);
            if (total > 600_000_000) throw new InvalidDataException("Archive exceeds extraction size limit.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = new FileStream(target, FileMode.CreateNew);
            var buffer = new byte[81920];
            int count;
            long written = 0;
            while ((count = input.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                written += count;
                if (written > entry.Length) throw new InvalidDataException("Archive entry exceeds declared size.");
                output.Write(buffer, 0, count);
            }
        }
    }

    // Windows device names can resolve to devices even with an extension. Validate them
    // independently of the current OS so archive tests also run on non-Windows hosts.
    private static bool UnsafeWindowsSegment(string part)
    {
        if (part.Length == 0 || part is "." or ".." || part.EndsWith(' ') || part.EndsWith('.') ||
            part.Any(c => c < 32 || c is '<' or '>' or '"' or '|' or '?' or '*'))
            return true;
        var stem = part.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
            "123456789¹²³".Contains(stem[3]);
    }
    private async Task DownloadAsync(Uri uri, Stream output, long maximum, IProgress<long>? progress, CancellationToken token)
    {
        for (int redirect = 0; redirect < 6; redirect++)
        {
            if (!Allowed(uri)) throw new InvalidDataException("Untrusted download address.");
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                var location = response.Headers.Location ?? throw new InvalidDataException("Missing redirect address.");
                uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri is { } final && !Allowed(final))
                throw new InvalidDataException("Untrusted download response.");
            if (response.Content.Headers.ContentLength > maximum) throw new InvalidDataException("Download exceeds size limit.");
            await using var input = await response.Content.ReadAsStreamAsync(token);
            var buffer = new byte[81920];
            long total = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, token)) > 0)
            {
                total += count;
                if (total > maximum) throw new InvalidDataException("Download exceeds size limit.");
                await output.WriteAsync(buffer.AsMemory(0, count), token);
                progress?.Report(total);
            }
            return;
        }
        throw new InvalidDataException("Too many download redirects.");
    }
    private static bool Allowed(Uri uri) => uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.Host is "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com";
}

public static class ToolDetection
{
    internal static string Executable(ToolKind kind) => kind == ToolKind.YtDlp ? "yt-dlp.exe" : kind == ToolKind.Ffmpeg ? "ffmpeg.exe" : "deno.exe";
    public static async Task<string?> FindAsync(ToolKind kind, string? preferred, string root, CancellationToken token)
    {
        var name = Executable(kind);
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(preferred)) candidates.Add(preferred);
        try
        {
            if (Directory.Exists(root))
                candidates.AddRange(Directory.EnumerateFiles(root, name, SearchOption.AllDirectories)
                    .Where(p => !p.Contains(Path.DirectorySeparatorChar + ".stage-", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase)
                    .Select(p => kind == ToolKind.Ffmpeg ? Path.GetDirectoryName(p)! : p));
        }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var folder in folders)
            candidates.Add(kind == ToolKind.Ffmpeg ? folder.Trim('"') : Path.Combine(folder.Trim('"'), name));
        if (kind == ToolKind.YtDlp) candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", name));
        if (kind == ToolKind.Deno)
        {
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".deno", "bin", name));
            foreach (var folder in folders) candidates.Add(Path.Combine(folder.Trim('"'), "node.exe"));
        }
        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (await VerifyAsync(kind, candidate, token)) return candidate;
        }
        return null;
    }
    public static async Task<bool> VerifyAsync(ToolKind kind, string path, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(path)) return false;
        if (kind == ToolKind.Ffmpeg)
            return await Probe(Path.Combine(path, "ffmpeg.exe"), ["-version"], "ffmpeg version", token) != null &&
                   await Probe(Path.Combine(path, "ffprobe.exe"), ["-version"], "ffprobe version", token) != null;
        if (kind == ToolKind.YtDlp)
            return await Probe(path, ["--ignore-config", "--version"], @"^\d{4}\.\d{2}\.\d{2}", token) != null;
        var node = Path.GetFileName(path).Equals("node.exe", StringComparison.OrdinalIgnoreCase);
        var result = await Probe(path, ["--version"], node ? @"^v(\d+\.\d+\.\d+)" : @"^deno (\d+\.\d+\.\d+)", token);
        return result != null && Version.TryParse(result.Groups[1].Value, out var version) &&
            version >= (node ? new Version(22, 0) : new Version(2, 3));
    }
    private static async Task<Match?> Probe(string path, string[] args, string pattern, CancellationToken token)
    {
        if (!File.Exists(path)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var info = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            using var process = Process.Start(info)!;
            using var cancel = timeout.Token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (Exception) { } });
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            var match = Regex.Match(await stdout, pattern, RegexOptions.Multiline);
            await stderr;
            return process.ExitCode == 0 && match.Success ? match : null;
        }
        catch (Exception) when (!token.IsCancellationRequested) { return null; }
    }
}
