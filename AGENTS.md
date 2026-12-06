# Repository Guidelines

## Project Overview

GymLocker is a desktop app for Linux and Windows (C#, .NET 11, Avalonia 12) that downloads FitGirl repacks hosted on fuckingfast.co. It is a port of the Python app at `~/Git/FitFast-Downloader` and replaces an abandoned Rust fork (`~/Git/Personal/ffgrab`). fuckingfast shows each file on its own web page, so a headless **Camoufox** (patched Firefox), driven over its Juggler pipe by our own client (`Core/Juggler.cs`, no Playwright or Node), opens the page and clicks Download to get a signed link, and **aria2c** downloads it.

## Architecture & Data Flow

```
FitGirl page ──HttpClient──▶ Scraper ──▶ links ──▶ Scheduler.AddBatchAsync (Batch + Jobs)
  ──▶ Engine.Fresh channel ──▶ resolver workers (Resolver: Camoufox click → hx-redirect)
  ──▶ Aria2.AddAsync ──▶ 500 ms poll loop (one system.multicall)
  ──▶ retry ×3 / stall swap ──▶ batch settled ──▶ Extractor ──▶ queue.json
```

- **`Core/` has no UI dependencies.** It's grouped by feature, and each folder is its own namespace:
  - `Core/` (`GymLocker.Core`): shared bits: `AppInfo`, `Settings`, `Log`, `Format`, `SysInfo`, `Tools`.
  - `Core/Browser/` (`.Browser`): `Juggler` (pipe client), `Resolver` (+ `Resolver.Page.cs`), `ResolverPool`, `BrowserSetup`.
  - `Core/Downloads/` (`.Downloads`): `Scheduler`, `Aria2`, `StallMonitor`, `QueueStore`, `SpeedTest`.
  - `Core/Site/` (`.Site`): `Scraper`, `Links`. `Core/Unpack/` (`.Unpack`): `Extractor`, `Hook`.
- **`Scheduler` is the hub,** split into partial files by concern: `.Types.cs` (`Batch`, `JobView`, `Snapshot`, enums), `Scheduler.cs` (state, `Job`, `Engine`, dispose), `.Commands.cs` (add, pause, retry, cancel, remove), `.Snapshot.cs` (`PublishAsync`, change signature), `.Engine.cs` (engine start/stop, workers), `.Poll.cs` (loop, retries, stall swap, settle, extract, hook), `.Persistence.cs` (`queue.json`).
- **Types only `Core` uses are `internal`** (tests see them via `InternalsVisibleTo`). Keep a type `public` only when the UI or `spikes/Smoke` needs it.
- **The engine is lazy:** aria2 and the browsers start with the first work and stop once every job is terminal. `Aria2` and `ResolverPool` (one `Resolver` per worker, each launching its own `Juggler` browser on first use) each clean up after themselves.
- **aria2 calls stay outside `_gate`** where possible: the poll collects finished gids under the gate and purges/removes them after release.
- **Locks:**
  - `_gate` guards `_jobs`, `_byId`, job fields and `_engine`.
  - `_engineLock` serializes engine start and stop.
  - `Engine.Permits` (`ConcurrentFiles + workers`) paces resolving just ahead of downloads, because signed links expire.
  - **Never call `PublishAsync` while holding `_gate`;** it takes the gate itself.
- **Threading:** `Scheduler.Changed` and `Notice` fire off the UI thread. `MainViewModel` marshals them with `Dispatcher.UIThread.Post`, then `Apply(Snapshot)` diffs rows by job id.
- **UI seam:** view models talk to the UI only through `IUi` (defined in `ViewModels/MainViewModel.cs`), which `Views/DialogService.cs` implements. Keep dialogs and pickers behind it.
- **Restart behavior:** on launch, unfinished jobs come back as `Cancelled` ("Stopped"). Re-queuing them resumes from aria2's `.aria2` files, because the file name is kept.
- **Duplicate adds:** a batch is keyed by its folder and a job by `Links.FileId`. Adding an existing link skips it, or re-queues it if it failed or was stopped.

## Key Directories

- `src/GymLocker/Core/`: download engine, site logic, persistence, logging.
- `src/GymLocker/ViewModels/`: `MainViewModel` (form, commands, snapshot apply), `JobViewModel` / `BatchViewModel` rows.
- `src/GymLocker/Views/`: `MainWindow` (includes the welcome/readiness card), `Dialogs/*.axaml` (Message, ErrorReport, Help), `DialogService`, `Converters`.
- `src/GymLocker/Styles/AppStyles.axaml`: shared style classes and `State*Brush` resources.
- `Tests/`: xUnit tests for pure `Core` logic.
- `spikes/`: throwaway live-site probes. `Juggler` resolves one link over the raw Juggler pipe (the reference for `Core/Juggler.cs`); `Resolve` is the old Playwright version, kept for protocol comparisons (`DEBUG=pw:protocol`); `Smoke` runs a real end-to-end download through `Scheduler`.

## Development Commands

```sh
dotnet build GymLocker.slnx --disable-build-servers         # VBCSCompiler fails with "Function not implemented" here
dotnet run --project src/GymLocker
dotnet test Tests/GymLocker.Tests.csproj                    # add --filter "FullyQualifiedName~LinksTests" for one class
dotnet run --project spikes/Smoke -- [fitgirl-page] [files=2] [seconds=40]   # live network + Camoufox
mise run publish:linux                                      # or publish:windows → publish/<rid>/
csharpier format .                                          # or: hk fix --all
```

- **Builds:** the user prefers that agents don't run builds. Check C# with csharp-ls and AXAML with axsg-lsp (both in `.omp/lsp.json`, installed by mise): `lsp diagnostics --file 'src/GymLocker/Core/**/*.cs'` or `--file 'src/GymLocker/**/*.axaml'`. Let the user build in Rider.
- **LSP limits:**
  - csharp-ls cannot see the members AXAML generates (`InitializeComponent`, `x:Name` fields). Errors about those in `Views/Dialogs/*.axaml.cs` are expected until a build runs.
  - axsg-lsp cannot see `[RelayCommand]`-generated commands, so it flags every `…Command` binding with AXSG0111. Ignore those; any other AXSG warning is real.

## Code Conventions & Common Patterns

- **UI and user-facing text:** before building or changing UI or any text the user sees, read `DESIGN.md`. For UI or copy changes, propose options (current vs. draft) and wait for the user's pick before editing.
- **Comments:** short, and only where the code can't explain itself: non-obvious intent, or a constraint from outside the code (e.g. a Juggler protocol quirk). Never restate what the code does. If code needs a comment because it is complex or convoluted, the comment also carries a `TODO: rethink/simplify …`.
- **Formatting:** CSharpier is the only formatter (`hk.pkl`). `.editorconfig` sets LF, 4-space C# and 2-space XML/AXAML indents, file-scoped namespaces, and `using` outside the namespace.
- **Build settings:** implicit usings are on, so write no `using System…` lines.
- **Analyzers:** `AnalysisLevel=latest-recommended`, and nullable warnings are errors. Watch for:
  - CA1305: parse with `CultureInfo.InvariantCulture`.
  - CA1310: compare strings with `StringComparison.Ordinal`.
  - CA1001: classes that own a `SemaphoreSlim` or `CancellationTokenSource` must dispose it.
- **MVVM:** CommunityToolkit 8.4 **partial properties**: `[ObservableProperty] public partial string X { get; set; }`, and `[RelayCommand] private async Task DoThingAsync()` generates `DoThingCommand`. Settings go through `MainViewModel` properties that wrap `Settings`.
- **AXAML:**
  - Compiled bindings are on project-wide. Every `DataTemplate` needs `x:DataType`.
  - Row buttons bind with `$parent[ListBox].((vm:MainViewModel)DataContext).XCommand`.
  - Long lists use `ListBox Classes="cards"`, which virtualizes, not `ItemsControl`.
- **Errors:**
  - Catch only expected failures, with filters: `catch (Exception e) when (Aria2.IsRpcFailure(e))` covers `Aria2Exception`, `HttpRequestException` and `TaskCanceledException`.
  - Show the user's own mistakes with `IUi.InfoAsync` or `Toast`. Show real failures with `IUi.ErrorReportAsync`, which offers a copyable report plus `Log.Tail()`.
  - Log through `Log.Info/Warn/Error`, never `Console`.
- **Naming:**
  - Private fields are `_camelCase`, and async methods end in `Async`.
  - Partial files are named `Type.Concern.cs`.
  - DTOs are records (`JobView`, `Snapshot`, `Aria2Status`).
  - Regexes use `[GeneratedRegex]`.
  - JSON uses source-generated `sealed partial` contexts in snake_case.
- **HTTP:** use the shared `AppInfo.Downloads` client for one-off downloads, or the static clients in `Scraper`/`Aria2`. Never `new HttpClient()` per call.

## Important Files

- `src/GymLocker/GymLocker.csproj` `<Product>`: the app's display name (still being decided). Code reads it as `AppInfo.Name`, XAML as `{Binding AppName}`; it also names the config/data folders. UI naming rules (app name, CamouBrowser, link resolvers) are in `DESIGN.md` › Copy.
- `src/GymLocker/App.axaml.cs`: composition root. It wires `MainWindow`, `DialogService`, `MainViewModel` and `Settings.Load()`.
- `src/GymLocker/Core/Browser/BrowserSetup.cs`: Camoufox pin (version, URL, SHA-256), the `Tested` list, and `CheckAsync`. The browser is either the user's `browser_path` from `config.json` (used exactly as given) or our own install (the newest tested version on disk). Nothing else is searched. The version comes from `version.json` next to the binary, falling back to `camoufox-bin --version`. A version not in `Tested` is `Untested`: usable, but flagged.
- `src/GymLocker/ViewModels/MainViewModel.Setup.cs`: first-launch readiness (browser, aria2, unzip tool, disk space) and the background setup download. Nothing downloads until the user clicks Download; Add waits for a running setup.
- `src/GymLocker/Core/Browser/Resolver.cs`: the click flow. It blocks images, ads and `dl.fuckingfast.co`, so the browser never downloads the file itself. Each browser is recycled every 25 resolves.
- `src/GymLocker/Core/Downloads/Aria2.cs`: daemon flags and the JSON-RPC client.
- `src/GymLocker/Core/AppInfo.cs` (paths, version, shared HTTP client) and `Core/Settings.cs` (`Settings`, saved as `config.json`).
- **Runtime files:**
  - `~/.config/GymLocker/{config.json,queue.json}`
  - `~/.config/GymLocker/logs/{gymlocker,aria2}.log`
  - `~/.local/share/GymLocker/{camoufox/,aria2c}`
  - Windows: `%APPDATA%\GymLocker\` (config, queue, logs) and `%LOCALAPPDATA%\GymLocker\` (camoufox, aria2c.exe)

## Runtime/Tooling Preferences

- **mise** manages the toolchain (`mise.toml`): .NET 11 SDK, `dotnet:csharp-ls`, `dotnet:csharpier`, plus Fedora libraries for Avalonia (`libICE`, `libSM`, `libgdiplus`, `fontconfig`).
- **Linux x64 and Windows x64.** No fixed `RuntimeIdentifier`; the `publish:*` mise tasks pass `-r`. Per-OS differences live in `Tools.Exe`, `BrowserSetup` (asset, SHA, `camoufox.exe`), `Aria2.Install` (official Windows zip), `Extractor.FindTool` (7-Zip/WinRAR install folders) and `SysInfo.AvailableRamMb`. Windows users install 7-Zip or WinRAR themselves; nothing is bundled. `app.manifest` turns on `longPathAware`.
- **Tests:** ones that run `/bin/sh` stand-ins use `[LinuxFact]` and skip elsewhere; don't add Windows variants of them.
- **Camoufox pin:** **159.0-beta.43** (`BrowserSetup.Version`, installed for new users). `BrowserSetup.Tested` also lists 156.0.1-beta.36, so existing installs stay Ready; each version installs to its own folder. Before bumping, run `spikes/Juggler` against the new build, then add it to the front of `Tested`. Juggler quirks: `executionContextId` is a string; `Browser.close` never replies; Windows takes the pipe handles from `PW_PIPE_READ` / `PW_PIPE_WRITE`.
- **fuckingfast limits:** keep `ConnectionsPerFile` at 1, since the host sends a broken `Content-Range` for split ranges, and speed comes from `ConcurrentFiles`. Never add `--lowest-speed-limit` to aria2.
- **aria2's RPC** rejects chunked bodies. Send a sized `StringContent`, and use `system.multicall` for statuses.

## Testing & QA

- **Framework:** xUnit 2.9, one file per area (`Tests/LinksTests.cs`, `QueueTests.cs`, `BrowserSetupTests.cs`, …), methods named as plain sentences like `FlagsSlowFileWhenAPeerIsFast`. Offline and fast; a few start tiny `/bin/sh` scripts standing in for `camoufox-bin` and `unrar` (`TestEnv.Script`).
- **Isolation:** `Tests/TestEnv.cs` points `XDG_CONFIG_HOME`/`XDG_DATA_HOME` at a temp dir before anything touches `AppInfo`, so tests never read or write the user's real config, queue or log. Use `TestEnv.NewDir()` for scratch folders. Tests that write `queue.json` share `[Collection("queue file")]`.
- **Covered:** `Links`, `Scraper.Parse`, `StallMonitor`, `SysInfo.SafeResolverWorkers`, `Extractor` (volumes, progress parsing, failures), `BrowserSetup.CheckAsync`, queue save/restore through `Scheduler`, `Aria2.ParseMulticall`, `JobViewModel.Update`, plus `CopyRulesTests` for `DESIGN.md` › Copy.
- **Not covered on purpose:** `Resolver`, the aria2 process, `SpeedTest` and all views. They depend on the live site or real processes: verify with `spikes/Smoke` and by driving the app.
- **Rule:** a test must catch a bug a user would hit. No tests for wiring, defaults or framework behaviour. Internals are visible to `GymLocker.Tests` (`InternalsVisibleTo`); pull pure logic out to an `internal static` function rather than testing through a process.
- **Coverage:** `dotnet test Tests/GymLocker.Tests.csproj --collect:"XPlat Code Coverage"` (generated `obj/` code is excluded by `coverlet.runsettings`). No coverage target. In a full run coverlet drops the `Extractor` and `BrowserSetup` hits; filter to those test classes to see them.
