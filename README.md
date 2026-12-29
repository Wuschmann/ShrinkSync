# ShrinkSync

Shrink and sync videos. ShrinkSync is a Windows app that converts a video library to HEVC (H.265) to free up space, and keeps a second copy of the library, for example on another NAS or an external drive, in step with the first.

Converting a library is nothing new. What ShrinkSync adds is that it shows you what the conversion actually did: not just a number, but the picture itself, compared frame by frame with the original before the original goes. And instead of buying bigger drives for the library and its backup, you shrink both, and they stay in step.

No server, no Docker: one exe and a short setup.

> **Status:** pre-release (0.x). It works, but it has not been audited. Use it at your own risk and keep an independent backup of anything you cannot lose.

## See what the compression costs

![Original and result of a 4K drone video, fit to the window](docs/vergleich-ganz.png)

A 4K drone video, original on the left, result on the right: 2.2 GB at 87.3 Mbit/s became 518 MB at 19.7 Mbit/s, about three quarters less. At normal size there is no visible difference.

![The same frame zoomed in 4:1](docs/vergleich-zoom.png)

Zoomed in 4:1 on the hazy hills in the distance, you see what the encoder does: the compression blocks of the original drone video are smoothed out, and with them some of the finest detail. That is what HEVC saves on, and you can judge for yourself whether it is worth it.

Original and result play in step, with a divider or side by side, frame by frame and with zoom up to 4:1. ShrinkSync finds the same frame in both files even when the encoder shifted the timing, and points to the places where the measured picture quality (VMAF) is weakest. The number is only a hint; your eyes decide. The comparison opens with one click from the list of finished jobs, also after a decision.

## What it does

- **Compare:** reads one or two libraries (D1 and D2), matches the files and shows per folder and per file what is there and what is planned.
- **Convert:** converts films and series with HandBrake, on the graphics card (NVIDIA NVENC, AMD VCN) or the CPU (x265). The result is checked against the original: duration, resolution, audio and subtitle tracks, chapters, HDR, a decode test and an optional picture quality measurement (VMAF).
- **Replace:** a result without findings replaces the original. A result that saves too little is discarded, and the original gets a note so it is not tried again with the same settings.
- **Sync:** copies what is missing on one side, replaces originals that were converted on the other side, and moves files on D2 to where they are on D1.
- **Decide:** anything unclear (warnings, two different versions, lost Dolby Vision or HDR10+) is shown to you. Nothing is replaced until you decide.
- **Several computers** can work on the same queue at the same time.

Only the picture is converted. All audio tracks, including Dolby Atmos, TrueHD and DTS-HD, and all subtitles are kept as they are, in their order and with their names. Only rare audio formats that cannot be passed through, such as PCM, become AC3.

## What it never does on its own

- Delete anything. Replaced originals go to a backup folder on the same drive and stay there until you delete them.
- Replace an original when something about the result looks wrong.
- Change your videos while scanning. Files are changed only after you confirm a job.
- Touch a file that has changed since the last scan.

## Requirements

- Windows 11, 64-bit (Windows 10 may work, but has not been tested)
- [HandBrakeCLI](https://handbrake.fr/), [FFmpeg](https://ffmpeg.org/) and [MKVToolNix](https://mkvtoolnix.download/). They are not included. If one is missing, ShrinkSync offers to install it with winget.

## Getting started

1. Build the app (see below) or take `ShrinkSync.exe` from a [release](https://github.com/Wuschmann/ShrinkSync/releases). It is a single file and needs no installation.
2. Start it. A short setup guides you through the mode (**Convert a library** on one drive, or **Compare two libraries** with a copy on D2), the folders, the tools, the graphics card and the quality. You can run it again at any time from **Set up** in the sidebar.
3. Scan the library, look at the plan, tick folders or files and start. Before anything happens, the app shows what it is going to do. Start with a small folder.

Good to know:

- **Windows SmartScreen** may warn on the first start, because the exe is not signed. Click **More info**, then **Run anyway**.
- **Graphics card slots:** set as many as the card has encoders, 2 fits most cards. The setup links NVIDIA's encoder table and a web search for AMD.
- **The CPU** does not convert by default. x265 gives excellent results, but even a fast CPU often needs hours for one film.
- **D2 not always connected:** if the backup drive is missing, ShrinkSync asks whether to work on D1 alone. The next comparison with D2 catches up.
- **Space** is freed only when you delete the originals from the backup folder.
- **Media servers** such as Plex or Jellyfin rescan converted files, because `Film.mp4` becomes `Film.mkv`.
- **Sleep:** while ShrinkSync is working, it keeps the computer awake (Settings, can be switched off). The screen may still turn off.

The user interface is available in English and German (Settings, takes effect after a restart).

## Where things are

| Place | Content |
|---|---|
| `<library>\ShrinkSync\Backup` | replaced originals, on D1 and D2 |
| `<D1>\ShrinkSync\Review` | results waiting for your decision |
| `<D1>\ShrinkSync\Jobs` | shared queue and settings of all computers |
| `<D1>\ShrinkSync\Logs` | one CSV per computer and day, HandBrake logs |
| `%LOCALAPPDATA%\ShrinkSync` | settings of this computer, cache of the scan |

Every conversion is documented in the file itself as global MKV tags (`CV_VERSION`, `CV_QUALITAET`, `CV_ENCODER`, `CV_QUELLE`, …). Files that were checked but deliberately not converted carry `CV_GEPRUEFT_*` tags instead.

## Building

Requires the .NET 11 SDK.

```
dotnet build Videoabgleich.slnx
dotnet publish src\Videoabgleich.App -c Release -o ausgabe
```

The second command produces a single `ShrinkSync.exe` with the .NET runtime included.

Tests: `dotnet test Videoabgleich.slnx`. Most tests convert, copy and replace small generated videos and need the three tools above. `testdaten\Erzeuge-Testdaten.ps1 -Ziel <folder>` creates two small artificial libraries with all cases, for trying the app without touching real files.

The source code, its identifiers and comments are in German. The project is called `Videoabgleich` internally.

## License

ShrinkSync is free software under the [GNU General Public License 3.0](LICENSE). © 2026 P.Uschi.

HandBrake, FFmpeg and MKVToolNix are separate programs under their own licenses. ShrinkSync only calls them and does not include them. The licenses of the components built into the app are in `src\Videoabgleich.App\Lizenzen.txt`.
