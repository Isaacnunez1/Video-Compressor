# Leve by Noctera

**Drop in a video and get a lighter one.** Leve (Spanish for "light") is a video compressor for Windows 10 and 11. Everything happens on your PC, and the original stays as it is.

## Installing it

1. Download **Leve-Setup-….exe** from [the latest release](https://github.com/Isaacnunez1/Video-Compressor/releases/latest).
2. Open it. Windows may show a blue "Windows protected your PC" box, because the installer isn't signed yet: choose **More info**, then **Run anyway**.

ffmpeg, the engine that does the compressing, comes with it. Leve looks for updates when it opens.

## Using it

Drop videos on the window (or right-click one, **Send to**, **Leve**), pick how small, and press **Compress**. The result is saved beside the original as `name-compressed.mp4`.

- **Exact size** fits a limit, such as 25 MB for an email. With the resolution on Automatic, it is lowered when that looks better.
- **H.265** makes smaller files and keeps HDR, but is slower and plays in fewer places. With H.264, HDR videos are turned into ordinary colour.
- If the result would be bigger than the original, it isn't kept and Leve says so.
- The result has one picture and one sound track: subtitles and extra sound tracks are left out.

## Building it

| Where | What |
| --- | --- |
| `src/Leve.Core` | Compression plans, running ffmpeg, the update check. Builds and tests on any OS. |
| `src/Leve.App` | The window (WPF, .NET 8). |
| `tests/Leve.Core.Tests` | `dotnet test tests/Leve.Core.Tests`: compresses real videos, so it needs ffmpeg on the PATH. |
| `build/` | The installer, its test, the artwork script and third-party notices. |

Every push builds, installs and tries Leve on Windows. A push to the default branch also publishes a release.
