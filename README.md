<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/logo-dark.png">
    <img src="docs/images/logo-light.png" alt="GymLocker" width="420">
  </picture>
</p>

<p align="center">
  Download FitGirl repacks without the clicking.<br>
  Paste a game page, pick a folder, click Add to downloads. GymLocker grabs every part, downloads several at once and extracts the game.
</p>

<p align="center">
  <a href="https://github.com/EgoMaw/GymLocker/releases/latest"><img src="https://img.shields.io/github/v/release/EgoMaw/GymLocker?color=E8417E" alt="Latest release"></a>
  <img src="https://img.shields.io/badge/platform-Linux%20%7C%20Windows-2b2140" alt="Linux | Windows">
  <img src="https://img.shields.io/badge/.NET-11-512BD4" alt=".NET 11">
  <a href="LICENSE"><img src="https://img.shields.io/github/license/EgoMaw/GymLocker?color=2b2140" alt="MIT license"></a>
</p>

<p align="center">
  <img src="docs/images/screenshot.png" alt="GymLocker with two example games: one downloading with its extras, one extracted">
</p>

Desktop app for Linux and Windows. A C# port of [FitFast Downloader](https://github.com/DEM9N101/FitFast-Downloader).

> [!NOTE]
> **Early days.** The Linux build is actively tested, Windows not so much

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
2. Turn on any **Extras** you want.
3. Choose a folder under **Save to**.
4. Click **Add to downloads**.

You can also start it with a page: `GymLocker https://fitgirl-repacks.site/some-game/`. If GymLocker is already running, the page opens in that window.

**Run when done** runs a program once a game is downloaded, and extracted if **Extract when finished** is on.
It gets `GYMLOCKER_FOLDER`, `GYMLOCKER_NAME` and `GYMLOCKER_UNZIP` (`ok`, `failed` or `off`). Only pick programs you trust.

After extracting, GymLocker checks the files against the MD5 list in the repack. Damaged files are named on the game card.
To move a game to the front of the queue, right-click the game and pick **Download first**.

Hover over any setting for a short explanation.

When the window isn't in front, finished, extracted and failed games also show a desktop notification, with **Retry**, **Open folder** or **Run program** where they help.
Closing the window while downloading or extracting hides GymLocker in the tray; quit from the tray menu.
On Linux, the tray needs a StatusNotifierItem host (KDE, most bars, or the AppIndicator extension on GNOME). Without one, closing quits as before.

## Uninstall

1. Open **Help** and click **Remove app data**. This deletes settings, the queue, logs, CamouBrowser and aria2 (on Windows also the Start menu entry used for notifications), then closes GymLocker.
2. Delete the unpacked GymLocker folder.

Downloaded games stay where you saved them.

## If something goes wrong

| Problem | Fix |
|---|---|
| No links found | Use a game page, not the homepage or an "upcoming repacks" post. |
| A part crawls | Leave **Swap slow files to a faster server** on. **Test my connection** shows whether your line is the slow part. |
| Parts failed | Click **Resume / retry** on the game, or **Retry all**. Finished parts are kept. |
| Didn't extract | Install an extract tool, then click **Recheck** under Setup. |
| Anything else | The error window has **Copy details** and **Report a problem**. |

## Build from source

Needs [mise](https://mise.jdx.dev/), or install the .NET 11 SDK manually and skip mise.

```sh
mise install
dotnet run --project src/GymLocker -f net11.0
```

## License

MIT, see [LICENSE](LICENSE). Third-party tools have their own licenses: [CamouBrowser](https://camoufox.com) (MPL-2.0), [aria2](https://aria2.github.io/) (GPLv2), [Avalonia](https://avaloniaui.net/) (MIT), and unrar/7z from your system.

## Disclaimer

GymLocker is unofficial and **not affiliated with FitGirl, FitGirl Repacks or any file host.**
It hosts nothing and downloads only the links you give it.
What you download is your responsibility. We give no warranty; use at your own risk.
