using System.Text.RegularExpressions;

namespace MusicDownloader.Core;

public sealed record SourceLink(string Url, ClipRange? Clip = null, string? ClipLine = null);

/// <summary>The links found in pasted text, in paste order and without repeats.</summary>
public sealed partial record LinkScan(IReadOnlyList<SourceLink> Sources, int DuplicateCount, IReadOnlyList<string> LinesWithoutLinks,
    IReadOnlyList<string> ClipErrors)
{
    public IReadOnlyList<string> Links => Sources.Select(source => source.Url).ToArray();

    // Display names only. Sites missing here still download when yt-dlp supports them.
    private static readonly (string Host, string Name)[] Services =
    [
        ("youtube.com", "YouTube"), ("youtu.be", "YouTube"),
        ("soundcloud.com", "SoundCloud"), ("bandcamp.com", "Bandcamp"), ("mixcloud.com", "Mixcloud"),
        ("audiomack.com", "Audiomack"), ("audius.co", "Audius"), ("hearthis.at", "HearThis"),
        ("jamendo.com", "Jamendo"), ("reverbnation.com", "ReverbNation"), ("freesound.org", "Freesound"),
        ("nts.live", "NTS"), ("beatport.com", "Beatport"),
        ("spotify.com", "Spotify"), ("deezer.com", "Deezer"), ("tidal.com", "Tidal"), ("music.apple.com", "Apple Music"),
        ("vimeo.com", "Vimeo"), ("tiktok.com", "TikTok"), ("instagram.com", "Instagram"), ("facebook.com", "Facebook"),
        ("twitch.tv", "Twitch"), ("dailymotion.com", "Dailymotion"), ("archive.org", "Archive.org"),
        ("x.com", "X"), ("twitter.com", "X"),
    ];

    /// <summary>For example "3 links: 2 YouTube, 1 SoundCloud". Empty when there are no links.</summary>
    public string Summary
    {
        get
        {
            if (Sources.Count == 0) return ClipErrors.Count == 0 ? "" : ClipErrors[0];
            var services = Sources.GroupBy(source => ServiceName(source.Url))
                .OrderByDescending(group => group.Count())
                .Select(group => $"{group.Count()} {group.Key}");
            var summary = $"{Count(Sources.Count, "link")}: {string.Join(", ", services)}";
            var clips = Sources.Count(source => source.Clip != null);
            if (clips > 0) summary += $" · {Count(clips, "clip")}";
            if (DuplicateCount > 0) summary += $" · {Count(DuplicateCount, "duplicate")} ignored";
            var withoutLinks = LinesWithoutLinks.Count - ClipErrors.Count;
            if (withoutLinks > 0) summary += $" · {Count(withoutLinks, "line")} without a link";
            if (ClipErrors.Count > 0) summary += $" · {ClipErrors[0]}";
            return summary;
        }
    }

    public static LinkScan Parse(string text)
    {
        var links = new List<SourceLink>();
        var linesWithoutLinks = new List<string>();
        var clipErrors = new List<string>();
        var seen = new HashSet<(string Url, ClipRange? Clip)>();
        var duplicates = 0;
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Trim();
            if (line.Length == 0) continue;
            try
            {
                if (ReadClipLine(line) is { } source)
                {
                    if (seen.Add((DuplicateKey(source.Url), source.Clip))) links.Add(source);
                    else duplicates++;
                    continue;
                }
            }
            catch (ArgumentException ex)
            {
                linesWithoutLinks.Add(line);
                clipErrors.Add($"Line {index + 1} has an invalid clip. {ex.Message}");
                continue;
            }
            var found = LinkPattern().Matches(line)
                .Select(match => TrimSurroundingText(match.Value))
                .Where(InboxStore.IsSourceUrl)
                .ToArray();
            if (found.Length == 0) linesWithoutLinks.Add(line);
            foreach (var link in found)
            {
                if (seen.Add((DuplicateKey(link), null))) links.Add(new(link));
                else duplicates++;
            }
        }
        return new(links, duplicates, linesWithoutLinks, clipErrors);
    }

    private static SourceLink? ReadClipLine(string line)
    {
        string[] fields;
        if (BracketedClipStart().IsMatch(line))
        {
            var match = BracketedClip().Match(line);
            fields = match.Success ? [match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value] : [];
        }
        else if (BackslashClipStart().IsMatch(line))
        {
            fields = line.Split('\\', StringSplitOptions.TrimEntries);
        }
        else return null;

        if (fields.Length != 3 || !InboxStore.IsSourceUrl(fields[0]))
            throw new ArgumentException(@"Use one clip per line in the form URL\start\end.");
        var clip = ClipRange.FromText(fields[1], fields[2])
            ?? throw new ArgumentException("Enter at least one clip time.");
        return new(fields[0], clip, line);
    }

    [GeneratedRegex("""^\\?<https?://[^<>]+>\s*(?:\\\s*|<)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BracketedClipStart();

    [GeneratedRegex("""^\\?<(https?://[^\s<>]+)>\s*\\?\s*<([^<>]*)>\s*\\?\s*<([^<>]*)>$""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BracketedClip();

    [GeneratedRegex("""^https?://[^\s\\]+\s*\\(?!https?://)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BackslashClipStart();

    public static string ServiceName(string url)
    {
        var host = new Uri(url).Host;
        foreach (var service in Services)
            if (host == service.Host || host.EndsWith("." + service.Host, StringComparison.Ordinal))
                return service.Name;
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    /// <summary>Links with equal keys count as the same link. The key is only compared, never downloaded.</summary>
    private static string DuplicateKey(string url)
    {
        var uri = new Uri(url);
        // Only normalize familiar public-facing hosts, not arbitrary URLs (which may be signed).
        if (!uri.IsDefaultPort || uri.UserInfo.Length != 0) return uri.AbsoluteUri;
        var youtube = uri.Host is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com" or "youtu.be";
        var known = youtube || uri.Host is "soundcloud.com" or "www.soundcloud.com" or "m.soundcloud.com"
            or "on.soundcloud.com" or "open.spotify.com" or "spotify.com" or "www.spotify.com";
        if (!known) return uri.AbsoluteUri;

        var query = uri.Query.Length == 0 ? new List<string>() : uri.Query[1..].Split('&').ToList();
        query.RemoveAll(part => QueryName(part).StartsWith("utm_", StringComparison.OrdinalIgnoreCase)
            || (youtube && QueryName(part) == "si"));

        // Fold standard watch and short URLs only when the video ID is unambiguous.
        // Keep list/index, timestamps, fragments and all other query parameters intact.
        var path = uri.GetLeftPart(UriPartial.Path);
        var videoParameters = query.Where(part => QueryName(part) == "v").ToArray();
        string? videoId = null;
        if (uri.Host == "youtu.be" && videoParameters.Length == 0)
            videoId = uri.AbsolutePath[1..];
        else if (uri.Host is "youtube.com" or "www.youtube.com" or "m.youtube.com"
            && uri.AbsolutePath == "/watch" && videoParameters.Length == 1 && videoParameters[0].StartsWith("v=", StringComparison.Ordinal))
            videoId = videoParameters[0][2..];

        if (videoId is { Length: > 0 } && videoId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            path = $"{uri.Scheme}://www.youtube.com/watch";
            query.RemoveAll(part => QueryName(part) == "v");
            query.Insert(0, "v=" + videoId);
        }

        return path + (query.Count == 0 ? "" : "?" + string.Join('&', query)) + uri.Fragment;
    }

    private static string QueryName(string part)
    {
        var equals = part.IndexOf('=');
        return equals < 0 ? part : part[..equals];
    }

    // Stops at whitespace, quotes and angle brackets, or where a comma or Markdown "](" leads into another link.
    // A nested "https://" alone is not a boundary: archive.org links contain one.
    [GeneratedRegex("""https?://[^\s<>"]+?(?=(?:[,;|]|\]\()https?://|[\s<>"]|$)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinkPattern();

    private static string TrimSurroundingText(string link)
    {
        while (link.Length > 0)
        {
            var last = link[^1];
            var trim = last switch
            {
                ')' => link.Count(c => c == ')') > link.Count(c => c == '('),
                ']' => link.Count(c => c == ']') > link.Count(c => c == '['),
                '}' => link.Count(c => c == '}') > link.Count(c => c == '{'),
                _ => ".,;:!?'*…’”»".Contains(last),
            };
            if (!trim) break;
            link = link[..^1];
        }
        return link;
    }

    private static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
}
