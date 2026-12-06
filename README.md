# GymLocker

GymLocker downloads FitGirl repacks from fuckingfast.co without the clicking. Paste a game page, pick a folder and click Add. GymLocker finds every part, opens each part's page for you, downloads several parts at once and extracts the game at the end.

It is a desktop app for Linux and Windows, written in C# with Avalonia. It started as a port of [FitFast Downloader](https://github.com/DEM9N101/FitFast-Downloader), a Windows app written in Python.

> **Early days.** It works end to end on Linux. The Windows build is new, and nobody has tested it on a real Windows machine yet.

---

## What problem does this solve?

A FitGirl repack comes as a set of `.rar` parts, often 30 to more than 100 of them, hosted on fuckingfast.co. That host:

- makes you open each part's page and click Download by hand,
- breaks the split downloads that most download managers use to go faster.

GymLocker does the clicking for you. It opens each part's page in CamouBrowser, a Firefox-based browser, clicks Download and takes the file's link. Then it hands the link to aria2, a fast downloader. You queue a game and leave it running.

## What it does

- **Takes one link per game.** Paste the FitGirl game page, and GymLocker collects every fuckingfast link on it in part order.
- **Downloads several parts at once.** fuckingfast allows one connection per file, so the speed comes from running many parts at the same time.
- **Fixes slow and failed parts.** When a part sits on a slow server, GymLocker moves it to a fresh link, and the download continues where it stopped. Failed parts retry on their own.
- **Extracts the game.** Once every part is in, GymLocker extracts the game into its own folder, ready to install. It can also delete the `.rar` files afterwards.
- **Queues several games.** You can add a second game while the first one downloads. Each game gets its own folder.
- **Survives restarts.** If you close the app mid-download, your list comes back next time, and the parts resume.
- **Watches memory.** Each CamouBrowser uses about 600 MB, so GymLocker runs fewer of them when free memory is low.

## Getting started

### Install

Download `GymLocker-<version>-linux-x64.tar.gz` for Linux or `GymLocker-<version>-win-x64.zip` for Windows from the [releases page](https://github.com/EgoMaw/GymLocker/releases). Unpack it anywhere and run `GymLocker`.

You don't need to install .NET. The download contains everything.

### First launch

A setup card shows what is ready:

| Item | What it is | If it's missing |
|---|---|---|
| CamouBrowser | The browser that gets download links | Click **Download (1.3 GB)** once, or click **I already have it…** to use a Camoufox you already have |
| aria2 | The downloader | GymLocker downloads it for you, 8 MB |
| Extract | `unrar`, `7z` or `bsdtar` | Optional. Install `unrar` from your package manager to extract games automatically |
| Disk space | Free space where you save games | Big games need 100 GB or more while extracting |

Nothing downloads until you click. You can keep using the app while CamouBrowser downloads.

### Download a game

1. Copy a FitGirl game page address, paste it into **FitGirl page** and click **Fetch links**.
2. Check **Save to**. GymLocker fills in the folder and the game's folder name.
3. Click **Add to downloads**.

The **Active** tab shows the parts that are downloading. The **Games** tab shows each game's status, its files and its extract progress. Hover over any setting to see a short explanation.

To take a game off the list, click **Remove** on its card. You can also delete its downloaded `.rar` files. GymLocker never touches the extracted game.

### Run a program when a game is done

Pick a program under **Save to › Run when done**, and each new game copies that choice. To change the program for one game, click **Hook…** on its card. Click **✕** to turn it off for that game.

**Only run programs you trust.** GymLocker starts the program with your user's permissions.

- The program runs once, after every file of the game has downloaded, whether extracting worked or not. It doesn't run if any file failed or was stopped.
- When **Extract when finished** is on, the program waits until extracting finishes.
- On Linux the file must be executable with `chmod +x`, and a script needs a `#!` first line. On Windows, pick an `.exe`, `.bat` or `.cmd` file.
- The program starts inside the game folder and gets these values:

| What | Value |
|---|---|
| `$1`, `GYMLOCKER_FOLDER` | the game folder |
| `$2`, `GYMLOCKER_NAME` | the game name |
| `GYMLOCKER_UNZIP` | `ok`, `failed` or `off`, the result of extracting |

- Exit code 0 shows "hook finished". Any other exit code shows "hook failed".
- GymLocker never stops the program. It keeps running in the background even if you stop the downloads or close the app.

```sh
#!/bin/sh
[ "$GYMLOCKER_UNZIP" = ok ] && notify-send "Ready to install: $2"
```

## If something goes wrong

**"Couldn't get the download links from that page."**
Check that the address is a FitGirl game page, not the homepage or an "upcoming repacks" post. Check that you are online.

**A part downloads at a few KB/s.**
fuckingfast gave you a slow server. Leave **Swap slow files to a faster server** on, and GymLocker moves the part to a fresh link. **Test my connection**, under Speed, tells you whether your own connection is the slow part.

**Some parts failed.**
Signed links expire. Click **Resume / retry** on the game in the **Games** tab. GymLocker keeps the finished parts, and the rest resume where they stopped.

**It downloaded but didn't extract.**
GymLocker found no extract tool. On Linux, install `unrar` or `7z`. The full non-free `unrar` works best. On Windows, install [7-Zip](https://www.7-zip.org) or [WinRAR](https://www.win-rar.com). Then click **Recheck** under Setup.

**Something else broke.**
The error window has **Copy details** and **Report on GitHub**. Paste the details into the issue that opens. The logs are in `~/.config/GymLocker/logs/` on Linux and in `%APPDATA%\GymLocker\logs\` on Windows.

## FAQ

**Is it free?** Yes.

**Does it work on Windows or macOS?** It runs on Windows x64, but that build is new and has had little testing. It doesn't run on macOS yet.

**Why is the browser 1.3 GB?** CamouBrowser is a full Firefox build. You download it once.

**Can I use a Camoufox I already have?** Yes. Click **I already have it…** and pick its `camoufox-bin`, or `camoufox.exe` on Windows. GymLocker is tested with Camoufox `159.0-beta.43` and `156.0.1-beta.36`. Other versions may work, and the setup card flags them. To go back to the tested version, click the **✕** next to **I already have it…**.

**Where do games end up?** In the folder you chose, inside a subfolder named after the game. If you add the same game again, GymLocker reuses that folder, so the downloads resume.

**Does it collect any data?** No. Nothing leaves your machine except the downloads.

## Building from source

You need [mise](https://mise.jdx.dev/). It installs the .NET 11 SDK and the other tools.

```sh
mise install
dotnet run --project src/GymLocker        # run the app
dotnet test Tests/GymLocker.Tests.csproj  # run the tests
mise run publish:linux                    # build into publish/linux-x64/
mise run publish:windows                  # build into publish/win-x64/
```

Contributors and coding agents can read [AGENTS.md](AGENTS.md) for the architecture and the conventions.

## Credits

- [FitFast Downloader](https://github.com/DEM9N101/FitFast-Downloader), the original Python app. GymLocker's download tuning and slow-server swapping come from it.
- [Camoufox](https://camoufox.com), [aria2](https://aria2.github.io/) and [Avalonia](https://avaloniaui.net/).

## License

MIT. See [LICENSE](LICENSE). GymLocker includes code ported from FitFast Downloader, which is also MIT. Camoufox, aria2 and the other tools it uses keep their own licenses.

## Disclaimer

GymLocker is an independent, unofficial tool. It is **not affiliated with, endorsed by or connected to FitGirl, FitGirl Repacks, fuckingfast.co or any file host.** These names only describe what it works with.

GymLocker doesn't host or share any files. It downloads only the links you give it. You are responsible for what you download and for whether you may download it. Follow the laws where you live and the terms of the sites you use.

GymLocker comes as is, without warranty of any kind. Use it at your own risk.
