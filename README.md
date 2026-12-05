# GymLocker

**Download FitGirl Repacks from fuckingfast.co without the clicking.** Paste a game page, pick a folder, hit Add. GymLocker fetches every part, opens each part's page for you, downloads several parts at once, and unzips the game when it's done.

A desktop app for Linux and Windows, written in C# with Avalonia. It started as a port of [FitFast Downloader](https://github.com/DEM9N101/FitFast-Downloader), a Windows app written in Python.

> **Early days.** It works end to end on Linux, but it's young. The Windows build is new and not yet tested on a real Windows machine.

---

## What problem does this solve?

FitGirl repacks come as a stack of `.rar` parts, often 30 to 100+ of them, hosted on **fuckingfast.co**. That host:

- makes you open each part's page and click **Download** by hand,
- breaks the split downloads most download managers use to go faster.

GymLocker does that clicking for you, in a hidden browser, and then hands each real link to a fast downloader. You queue a game and walk away.

## What it does for you

- **One link in, whole game out.** Paste the FitGirl game page; GymLocker collects every fuckingfast link on it, in part order.
- **Several downloads at once.** Speed comes from running many parts at the same time (fuckingfast only allows one connection per file).
- **Fixes slow and failed parts by itself.** A part stuck on a slow server gets moved to a fresh link and carries on where it stopped. Failed parts retry automatically.
- **Unzips when done.** Once every part is in, the game is extracted into its own folder, ready to install. Optionally deletes the `.rar` files afterwards.
- **Queue several games.** Add a second game while the first is still downloading. Each gets its own folder.
- **Survives restarts.** Close the app mid-download; your list comes back next time and the parts resume where they left off.
- **Won't eat your RAM.** Each hidden browser uses about 1 GB, so GymLocker runs fewer of them when memory is tight.

## Getting started

### Install

Grab `GymLocker-<version>-linux-x64.tar.gz` (Linux) or `GymLocker-<version>-win-x64.zip` (Windows) from the [releases page](https://github.com/EgoMaw/GymLocker/releases), unpack it anywhere, and run `GymLocker`. Keep the `.playwright` folder next to the program; it needs it.

No .NET install needed; everything's inside.

### First launch

A short setup card shows what's ready:

| Item | What it is | If it's missing |
|---|---|---|
| **CamouBrowser** | The hidden browser that gets download links | Click **Download (1.3 GB)** once, or **I already have it…** to use a Camoufox you already have |
| **aria2** | The downloader | Downloaded automatically (8 MB) if not installed |
| **Unzip** | `unrar`, `7z` or `bsdtar` | Optional. Install `unrar` from your package manager for auto-unzip |
| **Disk space** | Free space where you save games | Big games need 100 GB+ while unzipping |

Nothing downloads until you click. You can keep using the app while the browser downloads.

### Download a game

1. Copy a FitGirl game page address, paste it in **FitGirl page**, click **Fetch links**.
2. Check **Save to**: the folder and the game's folder name (filled in for you).
3. Click **Add to downloads**.

Watch progress in **Active**, every file in **All files**, and each game's status and unzip progress in **Games**. Hover any setting for a short explanation.

To take a game off the list, click **Remove** on its card. You can also delete its downloaded `.rar` files. The unzipped game is never touched.

### Run a program when a game is done

Pick a program under **Save to › Run when done**. Each new game copies it. To change one game's program, use **Hook…** on its card; **✕** turns it off for that game.

**MAKE SURE YOU CAN TRUST/VERIFY THE HOOKS YOU WANT TO RUN**

- It runs once, after all files of the game have been downloaded, regardless of unzipping status. It doesn't run if any file failed or was stopped.
- When unzip is on, it waits for unzipping to finish.
- On Linux it must be executable (`chmod +x`), and scripts need a `#!` first line. On Windows, pick an `.exe`, `.bat` or `.cmd`.
- It starts inside the game folder and gets:

| What | Value |
|---|---|
| `$1`, `GYMLOCKER_FOLDER` | the game folder |
| `$2`, `GYMLOCKER_NAME` | the game name |
| `GYMLOCKER_UNZIP` | `ok`, `failed` or `off` |

- Exit code 0 shows "hook finished", any other exit code shows "hook failed". The app will never stop or manage the hook, even if you stop it, the hook will continue running in the background.

```sh
#!/bin/sh
[ "$GYMLOCKER_UNZIP" = ok ] && notify-send "Ready to install: $2"
```

## If something goes wrong

**"Couldn't get the download links from that page."**
Make sure it's a FitGirl **game** page, not the homepage or an "upcoming repacks" post, and that you're online.

**A part crawls at a few KB/s.**
That's fuckingfast handing you a slow server. Leave **Swap slow files to a faster server** on, and it'll move the part to a fresh link.
**Test my connection** (under Speed) can tell you if you are the bottleneck or not.

**Some parts failed.**
Signed links expire. Click **Resume / retry** on the game in the **Games** tab; finished parts are kept and the rest pick up where they stopped.

**It downloaded but didn't unzip.**
No unzip tool was found. On Linux, install `unrar` (the full non-free one works best) or `7z`. On Windows, install [7-Zip](https://www.7-zip.org) or [WinRAR](https://www.win-rar.com). Then click **Recheck** under Setup.

**Something else broke.**
The error window has **Copy details** and **Report on GitHub**: paste the details into the issue it opens. Logs live in `~/.config/GymLocker/logs/` on Linux and `%APPDATA%\GymLocker\logs\` on Windows.

## FAQ

**Is it free?** Yes.

**Does it work on Windows or macOS?** Windows x64: yes, new and lightly tested. macOS: not yet.

**Why is the browser 1.3 GB?** It's a full Firefox build. It's downloaded once.

**Can I use a Camoufox I already have?** Yes: **I already have it…** and pick its `camoufox-bin` (`camoufox.exe` on Windows). GymLocker is tested with Camoufox `156.0.1-beta.36`; other versions may work but are flagged.

**Where do games end up?** In the folder you chose, inside a subfolder named after the game. Re-adding the same game reuses that folder, so downloads resume.

**Does it collect any data?** No. Nothing leaves your machine except the downloads themselves.

## Building from source

Needs [mise](https://mise.jdx.dev/) (installs the .NET 11 SDK and tools for you).

```sh
mise install
dotnet run --project src/GymLocker      # run it
dotnet test Tests/GymLocker.Tests.csproj
mise run publish:linux                   # → publish/linux-x64/
mise run publish:windows                 # → publish/win-x64/
```

Contributors and coding agents: see [AGENTS.md](AGENTS.md) for the architecture and conventions.

## Credits

- [FitFast Downloader](https://github.com/DEM9N101/FitFast-Downloader): the original Python app this is ported from. The download tuning and slow-server swapping come from there.
- [Camoufox](https://camoufox.com), [aria2](https://aria2.github.io/), [Avalonia](https://avaloniaui.net/), [Playwright](https://playwright.dev/dotnet/).

## License

MIT, see [LICENSE](LICENSE). Includes code ported from FitFast Downloader (MIT). Camoufox, aria2 and the other tools it uses keep their own licenses.

## Disclaimer

GymLocker is an independent, unofficial tool. It is **not affiliated with, endorsed by, or connected to FitGirl, FitGirl Repacks, fuckingfast.co, or any file host.** Those names only describe what it works with.

It doesn't host or distribute any files. It downloads only the links you give it. What you download, and whether you're allowed to, is your responsibility. Respect the laws where you live and the terms of the sites you use.

Provided as is, without warranty of any kind. Use at your own risk.
