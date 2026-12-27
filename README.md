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

## Cutting and cropping

Press **Edit** on a video in the list.

- **Keep only some parts.** Play to where a part starts and press **Start a part here** (or K), then **End the part here**. Or type the times: 1:00 to 5:00, then 8:00 to 15:00. The parts are joined in order, and what's between them is left out. **Play the result** shows it before you save.
- **Crop.** Pick a shape and drag the frame over the picture.
- **Save video** makes `name-edited.mp4`; **Save only the sound** makes `name-sound.mp3`. With parts picked, both keep only those.

The space bar plays and stops, the arrow keys move a second (with Shift, a tenth).

## Finding the best parts by itself

In the editor, **Find the best parts** cuts a long recording down for you. Say what you want to keep ("police chases, big fights, funny deaths"), and about how many minutes if you like.

- Leve listens on your PC (speech recognition and loudness) and makes small still pictures. Those pictures, the words and the loudness go to **your own Claude account**, through Claude Code; the video itself never leaves the PC. Leve installs Claude Code and opens its sign-in if needed. If Dilo is installed, its speech engine and Claude account are used.
- Claude describes and rates every moment, and the best ones become the parts to keep. **Left out** shows the best of the rest, to watch or put back.
- **It learns.** When you save, Leve compares your version with its picks: what you took out, put back or shortened, and whether you like parts to start earlier or end later. It tells Claude next time. This stays in `%LOCALAPPDATA%\Noctera\Leve`; **Forget** clears it.
- **Save by itself when it's done** skips the look before saving. Leve learns nothing from those.

Speech recognition is in English.

## Making TikToks

**Make TikToks** in the editor turns the parts you keep into tall videos (1080 x 1920) of one to three minutes, as many as there is good material for. With no parts yet, Leve finds the best ones first, so it is one press from recording to TikToks.

- Each tells one small story, in the order things happened, and no moment is used twice. Claude plans them from pictures and words, as above; Leve makes them on your PC.
- The middle of the picture fills the width, over a blurred copy, with large text on it that says what is going on. The game's sound stays, evened out.
- They are saved in a folder beside the recording, numbered in order, with `Descriptions.txt`: a title, a description and hashtags for each. **Copy** in the editor copies a description.

Look through them before posting: Claude can misread what happens in a game.

## Building it

| Where | What |
| --- | --- |
| `src/Leve.Core` | Compression plans, cuts and crops, running ffmpeg, the update check. Builds and tests on any OS. |
| `src/Leve.App` | The windows (WPF, .NET 8). |
| `tests/Leve.Core.Tests` | `dotnet test tests/Leve.Core.Tests`: compresses real videos, so it needs ffmpeg on the PATH. |
| `build/` | The installer, its test, the artwork script and third-party notices. |

Every push builds, installs and tries Leve on Windows. A push to the default branch also publishes a release, unless its message says `[no release]`.
