# Guided tool sources

Windows x64 only; pre-existing valid paths are preferred. No installation
is automatic. The confirmation names the tool, fixed HTTPS asset and
approximate transfer size. The package is staged and verified before execution,
then promoted to a new version directory; an existing installation is never
overwritten.

| Tool | Release | Publisher checksum | License |
|---|---|---|---|
| yt-dlp | [2026.12.12](https://github.com/yt-dlp/yt-dlp/releases/tag/2026.12.12) | SHA2-256SUMS plus pinned release asset digest | Windows binary GPLv3+ |
| FFmpeg essentials | [9.1](https://github.com/GyanD/codexffmpeg/releases/expanded_assets/9.1) | pinned SHA-256 published on GitHub release | GPLv3 |
| Deno | [2.9.9](https://github.com/denoland/deno/releases/tag/v2.9.9) | matching asset .sha256sum and pinned digest cross-checked with the Scoop packaging manifest, per [official installation guide](https://github.com/denoland/docs/blob/main/runtime/getting_started/installation.md) | MIT |

The FFmpeg Windows builds page confirms the essentials build includes both
ffmpeg and ffprobe: https://www.gyan.dev/ffmpeg/builds/.
Deno is recommended by yt-dlp for JavaScript challenges:
https://github.com/yt-dlp/yt-dlp-wiki/blob/master/EJS.md.
Existing Node 22+ is accepted as an alternative. Deno 2.3+ is accepted.
Publisher checksums are integrity checks over HTTPS; they are not independent
signature verification. Check a real network installation on a clean Windows
account, with explicit consent, before each release.

## Known FFmpeg 9.1 advisories

The pinned FFmpeg 9.1 build is **not patched** against the issues below, and
it should not be considered safe from them. As of 2026-12-28, ffmpeg.org and
the Windows build publisher list no stable release after 9.1.

Two High severity advisories were assessed for this beta:

| Advisory | CVE | Affected filter | Affected versions |
|---|---|---|---|
| [GHSA-q3hp-mj5p-mggf](https://github.com/advisories/GHSA-q3hp-mj5p-mggf) | CVE-2026-156405 | `afir` | through 9.1 |
| [GHSA-v88j-5vwq-w67m](https://github.com/advisories/GHSA-v88j-5vwq-w67m) | CVE-2026-156417 | `whisper` (builds with `--enable-whisper`) | 8.0 through 9.1 |

The only filters TrackHarbor itself adds are `loudnorm` and `afade`, not
`afir` or `whisper`. Exposure to these two is considered low, not zero. The
risk was accepted for v0.5.0-beta.1 only.

### Other open CVEs

These are not the only advisories. On 2026-12-28 the
[Debian security tracker](https://security-tracker.debian.org/tracker/source-package/ffmpeg)
marked 65 CVEs, including the two above, as open against its FFmpeg 9.1
package. The grouping below comes from reading the CVE descriptions against
the FFmpeg options TrackHarbor and yt-dlp use. It was **not tested** against
the pinned build.

| Group | Count | Assessment |
|---|---|---|
| Audio and video filters (libavfilter) | 56 | Run only when a filter is used. None is in `loudnorm` or `afade`, which TrackHarbor adds, or `setpts`, which yt-dlp can add. |
| Linux-only interfaces (V4L2, VAAPI) | 3 | Not applicable on Windows. |
| Needs an application that reuses a codec or bitstream filter context, or passes scaler parameters | 3 | Not how TrackHarbor or yt-dlp run FFmpeg. |
| Could be reached by a deliberately malformed source | 3 | See below. |

The three that a malformed or hostile source could reach:

- CVE-2026-120210: path traversal in the IMF demuxer, which could read local
  files or make network requests.
- CVE-2026-125243: the JPEG-LS decoder can expose leftover memory in a decoded
  image, such as cover art.
- CVE-2026-150003: a crash when converting video with unusual color metadata.

The first two CVE descriptions say "through 9.0.2", but the FFmpeg 9.1 source
still contains the flawed code.

One filter CVE, CVE-2026-151033 (`hflip`), needs a note: FFmpeg can add that
filter by itself for media that asks to be mirrored. Triggering the flaw also
needs a very unusual, malformed video.

The risk from these four CVEs (120210, 125243, 150003 and 151033) was also
accepted for v0.5.0-beta.1 only.

Download only from sources you trust. You can choose your own FFmpeg build in
Settings instead of the pinned one.
