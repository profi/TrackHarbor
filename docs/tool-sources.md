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
signature verification. Real network installation remains to be validated
with explicit consent on a clean Windows account.

## Security release gate

Public advisories published after FFmpeg 9.1 (including
https://github.com/advisories/GHSA-q3hp-mj5p-mggf and
https://github.com/advisories/GHSA-v88j-5vwq-w67m) require review of the
selected tool build before a public release. TrackHarbor does not invoke
the affected filters in its ordinary download pipeline, but that alone
does not establish safety. A patched build, publisher checksum and real
installation verification must be assessed before distribution.
