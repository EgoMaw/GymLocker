# GymLocker

Download FitGirl repacks without the clicking. Paste a game page, pick a folder, click Add. GymLocker grabs every part, downloads several at once and extracts the game.

Desktop app for Linux and Windows. A C# port of [FitFast Downloader](https://github.com/DEM9N101/FitFast-Downloader).

> **Early days.** Works end to end on Linux. The Windows build is untested.

## What it does

Normally you'd open every part's page and click Download by hand. GymLocker automates this entire process for you.
Slow or failed downloads retry, and download progress persists even after a restart.

## Install

Grab the Linux `.tar.gz` or Windows `.zip` from the [releases page](https://github.com/EgoMaw/GymLocker/releases), unpack it and run `GymLocker`.
You don't need to install the .NET runtime.

On first launch, the setup card lets you download anything it needs to work like aria2 and CamouBrowser, if they aren't available in the PATH.
To extract games, install `unrar` (Linux) or 7-Zip/WinRAR (Windows).

## How to use it

1. Paste a FitGirl game page into **FitGirl page** and click **Fetch links**.
2. Choose where to Download the files.
3. Click **Add to downloads**.

**Run when done** runs a program/script once a game finishes downloading all its parts.
It gets `GYMLOCKER_FOLDER`, `GYMLOCKER_NAME` and `GYMLOCKER_UNZIP` (`ok`, `failed` or `off`). Only pick programs you trust.

Hover over any setting for a short explanation.

## If something goes wrong

- **No links found:** use a game page, not the homepage or an "upcoming repacks" post.
- **A part crawls:** leave **Swap slow files to a faster server** on. **Test my connection** shows whether your line is the slow part.
- **Parts failed:** click **Resume / retry** on the game. Finished parts are kept.
- **Didn't extract:** install an extract tool, then click **Recheck** under Setup.
- **Anything else:** the error window has **Copy details** and **Report on GitHub**.

## Build from source

Needs [mise](https://mise.jdx.dev/). or install the .NET 11 SDK manually and skip mise.

```sh
mise install
dotnet run --project src/GymLocker
```

## License

MIT, see [LICENSE](LICENSE). Uses [CamouBrowser](https://camoufox.com), [aria2](https://aria2.github.io/) and [Avalonia](https://avaloniaui.net/), which keep their own licenses.

## Disclaimer

GymLocker is unofficial and **not affiliated with FitGirl, FitGirl Repacks or any file host.**
It hosts nothing and downloads only the links you give it.
What you download is your responsibility. We give no warranty; use at your own risk.
