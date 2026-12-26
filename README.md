# Video Compressor

Makes video files smaller. It runs entirely on your own computer: nothing is uploaded to the internet, and your original files are never changed.

## Setup

You need [Python](https://www.python.org/downloads/) 3.10 or newer and [ffmpeg](https://ffmpeg.org/download.html):

- Mac: `brew install ffmpeg`
- Windows: `winget install ffmpeg`
- Linux: `sudo apt install ffmpeg`

## Use it in your browser

```bash
python3 compress.py
```

(On Windows, use `python` instead of `python3`.) A page opens where you drop in videos, pick a setting and save the results. Press Ctrl+C in the terminal to stop the app; compressed videos you haven't saved are deleted then.

## Use it from the command line

```bash
python3 compress.py holiday.mov                  # balanced quality
python3 compress.py clip.mp4 --size 10           # fit under 10 MB
python3 compress.py *.mp4 -q small -r 720        # several files, small, up to 720p
python3 compress.py film.mkv -c h265 -o smaller/ # H.265, saved in another folder
```

Results are saved next to the original as `name-compressed.mp4`. Run `python3 compress.py --help` for every option.

## Good to know

- With a target size, the resolution is lowered automatically when that looks better. Set a maximum resolution yourself to turn that off.
- If a result would be bigger than the original, it is discarded and you are told.
- The result is always an MP4 with one video and one audio track. Subtitles and extra audio tracks are not kept.
- For HDR videos (many recent phones), choose H.265 to keep the full 10-bit color.

## Tests

```bash
python3 -m unittest
```
