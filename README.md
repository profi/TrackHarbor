<img src="docs/trackharbor.png" alt="" width="64" height="64">

# TrackHarbor

TrackHarbor is a Windows desktop app for collecting media links, choosing tracks from playlists, and saving audio, video, or just the section you need. It keeps your queue, inbox, and download history on your computer.

[Windows releases](https://github.com/profi/TrackHarbor/releases) · [Report an issue](https://github.com/profi/TrackHarbor/issues) · [MIT license](LICENSE)

![TrackHarbor in dark mode with a search results tab, cover artwork, and two checked tracks](docs/screenshots/search-results.png)

*Each search gets its own tab. Check the tracks you want and add them to the queue or download them.*

## What you can do

- **Find tracks.** Search YouTube or SoundCloud. Each search opens a closable results tab with cover art, selection checkboxes, and a right-click menu.
- **Build a queue.** Paste several links at once or preview a playlist before choosing tracks. The queue is restored when you reopen the app.
- **Save a clip.** Set start and end times per track or paste a timed link. Save audio as MP3, M4A, FLAC, WAV, or the best available source audio. Video output supports MP4 and MKV.
- **Organize downloads.** Filter your history, queue or redownload several tracks, save destination presets, and export an M3U8 playlist for Mixxx.
- **Collect links for later.** Save links in the Inbox, optionally send them from Chrome, and check watched playlists for new tracks.

![TrackHarbor in light mode showing per-track clip ranges, download status, and audio format controls](docs/screenshots/download-queue.png)

*The download queue shows each track’s clip range and progress alongside the audio and video controls.*

Screenshots use demo tracks and original sample artwork.

## Getting started

1. Get the Windows x64 portable ZIP from [Releases](https://github.com/profi/TrackHarbor/releases) when available. Extract the entire ZIP into a folder you can write to and open `TrackHarbor.exe`. The portable build includes the .NET Desktop Runtime.
2. Open Settings → Tools. Existing working yt-dlp and FFmpeg paths are detected, as is Deno or a supported Node runtime. If missing, select Install for each tool, review the version, source and size, and confirm. No tool is installed automatically.
3. Choose a destination and paste links to media you have permission to download. Select Download MP3 or Preview and select for collections.

TrackHarbor requires no account and sends no telemetry. Searches and downloads contact their provider. Optional tool installers fetch executables from their publishers, verify checksums, and install side by side under `%LOCALAPPDATA%/MusicDownloader/tools`. See [tool sources and advisories](docs/tool-sources.md) and [third-party notices](THIRD_PARTY_NOTICES.md).

The application does not bypass DRM. Only download media you own, have permission to download, or that is otherwise lawfully available for downloading.

## Daily workflow

To collect links for later, paste them and click **Save to inbox**. The **Inbox** tab keeps links in paste order across restarts, even when yt-dlp and FFmpeg are unavailable. Use **Copy link** to paste a saved URL back into the download field, or **Remove selected link** when you're done with it. The local database is `%LOCALAPPDATA%/MusicDownloader/inbox.db`.

1. Paste HTTP/HTTPS links from any mix of services, on separate lines or inside other text such as a chat message. The line under the box counts the links per service, and a link repeated in the same paste is used once. Lines without a link stay in the box. **Download MP3** handles the pasted tracks in order. **Add links to queue** adds links for later.
2. For a playlist, album, artist profile or channel, use **Preview and select**. Collection entries start unselected. Choose individual tracks or click **Select all**. Highlight a nested collection row and click **Expand collection**. YouTube links with both track and playlist IDs offer **This track** and **Entire playlist**.
3. Choose the **Downloads** or **Mixxx / Kizomba Party** folder preset and adjust the destination. Beside **Download selected**, pick MP3, Best available audio, M4A, FLAC, or WAV. MP3 and M4A offer best quality or a target bitrate for conversions. The **Download MP3** shortcuts in the paste area and Inbox always use MP3 at best quality. An optional basename is available for exactly one selected track. Default names use the source title plus source ID, with a suffix for best available audio or a target bitrate.
4. Each selected track is isolated: one error does not stop the others. **Retry failed** retries only selected failed rows. **Cancel** terminates yt-dlp and its FFmpeg children; remaining rows stay ready. A later attempt can resume partial downloads.

5. Use **Export .m3u8** after the queue finishes. The UTF-8 playlist uses selected row order and verified absolute paths; failed, cancelled, missing and unresolved entries are omitted and counted. Open the playlist in Mixxx; the app does not modify Mixxx's database.

Set a track's **Clip range** in the queue or paste one clip per line, such as `https://example.com/track\1:05\1:35`. **Download MP3** uses the pasted times, and **Add links to queue** saves the ranges for later. Enter times in seconds, `m:ss` or `h:mm:ss`. Leave the start blank to begin at zero, or leave the end blank to continue to the end. A row range overrides the queue defaults.

Keep archive skipping enabled to skip audio versions already downloaded. Different formats and bitrate choices have separate archive entries, so you can select another format and download the same track again. Existing archive entries still apply to MP3 at best quality. An archived version with a missing local file is marked **Missing file**. Use **Locate existing file…** in the queue's **More** (…) menu or disable archive skipping to download it again. The archive alone cannot recover old filenames.

Existing unknown filenames are skipped without overwrite and excluded from playlists. Choose another basename or explicitly locate the existing file. This is distinct from an archived source ID. Musical duplicate detection is not implemented; matching titles never cause silent skips.

## Presets, queue and watched playlists

- Queue rows are restored after restart, with no automatic download. Sort by length, browse available thumbnails and combine Failed only with the text filter.
- Save a named download preset, rename or delete it, or use the built-in Downloads and Mixxx destinations. Presets never contain cookies, tool paths or network settings.
- In Inbox, mark a playlist as watched. Its first successful check establishes a baseline. Later checks add only unseen matches, unselected; optional title filters and per-playlist errors are available.
- Settings → Watched playlist checks can run hourly, every six hours, or daily while TrackHarbor is open. Default is Off. Checks never automatically download anything.

## Settings and data

### Chrome integration

1. Open TrackHarbor from the folder where you extracted the ZIP, then go to **Settings**.
2. Expand **Chrome integration** and click **Register / repair host**. This registers the local helper for your Windows user. The packaged `Register-ChromeHost.ps1` script offers the same registration from PowerShell.
3. In Chrome, open `chrome://extensions`, enable **Developer mode**, and click **Load unpacked**. Select the `extension/chrome` folder inside the extracted TrackHarbor folder. **Open extension folder** under **Chrome integration** shows you where it is. Optionally pin **Send to TrackHarbor**.
4. Click the toolbar button to capture the page, or right-click a hyperlink and select **Send link to TrackHarbor**. A check mark confirms a saved link, an equals sign marks an existing link, and an exclamation mark signals an error. Hover over the icon to read the result.
5. Open **Inbox** in TrackHarbor, select a link, and choose **Download MP3** or **Preview / retry preview**. Collection entries wait for your selection in the download queue. Use **Edit link** to fix an unavailable URL.

If you build from source, run `scripts/Publish-TrackHarbor.ps1` first and open `dist/TrackHarbor/TrackHarbor.exe`. The extension folder is then `dist/TrackHarbor/extension/chrome`.

The helper can save links while TrackHarbor is closed. TrackHarbor checks for arrivals when it regains focus. If Chrome cannot connect after moving the package, register the host again and reload the extension from its new folder. **Unregister host** removes the browser connection and keeps the inbox.

Open **Settings** to see the application version (the first public beta candidate is v0.5.0-beta.1) and expand **Tools** to change the yt-dlp executable, FFmpeg directory or archive setting. Both `ffmpeg.exe` and `ffprobe.exe` are required. Settings, source-ID-to-path history and yt-dlp's archive remain in `%LOCALAPPDATA%/MusicDownloader` to preserve existing data after the TrackHarbor rename. Queue rows persist in `queue.json` and are restored without automatically starting jobs. Interrupted rows become Ready again; a missing output is marked Missing file. A second window cannot overwrite the saved queue.

The **History** tab stores completed downloads in `download-history.db`. Filter by title, service, source link, or filename. Check one or more tracks to add them to the queue, copy their links, download them again, or remove entries. History removal leaves downloaded files on disk. **Download again** can restore a missing file with its saved format and clip range. When the original file still exists, choose a different folder for the new copy. Older path-only entries can still open their files or folders.

Within a single paste, duplicate matching ignores hostname case, `utm_*` tracking parameters on known YouTube, SoundCloud and Spotify hosts, and YouTube's `si` parameter. Standard YouTube watch links and short links with matching IDs and remaining parameters are treated as equivalent. The first original URL is retained verbatim. Playlist IDs, indexes, timestamps, fragments, path case, unknown query parameters and unknown hosts remain distinct; the comparison does not change existing inbox or archive keys.

The MP3 shortcut uses yt-dlp audio extraction, embedded metadata, and audio quality `0`. Best available audio asks yt-dlp to choose the audio format, so the file extension varies by source. Collection selections become individual track jobs. No global yt-dlp configuration is read. No engine update happens automatically. Application errors do not persist raw engine output or credentials. HTTP sources are passed through `ProcessStartInfo.ArgumentList`, never through a shell.

New MP3 downloads automatically embed source metadata, including title, artist, album, album artist and genre when available. Missing source fields may remain blank; artist can fall back to the uploader. Existing or archived files are skipped as before and are not retagged.

## Developer notes

### Build and test

Install the .NET 10 SDK. Run:

~~~powershell
dotnet build MusicDownloader.sln -c Release
dotnet test tests/MusicDownloader.Core.Tests/MusicDownloader.Core.Tests.csproj -c Release --filter "Category!=Integration"
node --test tests/chrome-worker.test.cjs
pwsh -NoProfile -File scripts/Publish-TrackHarbor.ps1 -SelfContained -PortableZip
~~~

The optional WPF smoke executable checks window initialization, persisted queue, filtering, presets, history tab and close flushing using an isolated profile (no existing user data). Set TRACKHARBOR_DATA_ROOT to a new empty absolute test directory, then run `dotnet run --project tests/TrackHarbor.App.Smoke -c Release`. Do not register the browser host from a test profile.
For real-engine integration tests, configure TRACKHARBOR_TEST_YTDLP and TRACKHARBOR_TEST_FFMPEG to existing local executables and remove the filter. Tests serve generated audio over loopback, never external tracks. The publish script retains the original framework-dependent default; the self-contained ZIP requires runtime packs from NuGet.

### Structure

- `MusicDownloader.App`: single-window WPF interface and settings integration.
- `MusicDownloader.Core`: process adapter, metadata preview, ordered queue, source history and playlist export, with no WPF dependency.
- `MusicDownloader.Core.Tests`: queue continuation, cancellation, retry isolation, safe errors, archive/path independence, playlist ordering and real engine integration.

## Compatibility and limitations

Supported links, metadata, and available formats depend on the source and your yt-dlp version. Long-recording clip accuracy has been verified with a local 65-minute test fixture. Live-provider clip verification is pending. For a download problem, [open an issue](https://github.com/profi/TrackHarbor/issues) with the TrackHarbor version, provider, and the error shown in the app.
