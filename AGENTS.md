# Repository Guidelines

GymLocker: C# / .NET 11 / Avalonia 12 desktop app (Linux + Windows) that downloads FitGirl repacks from their file host. Port of `~/Git/FitFast-Downloader` (Python). A headless Camoufox, driven over its Juggler pipe by our own client (`Core/Browser/Juggler.cs`, no Playwright), clicks Download to get a signed link; aria2c downloads it.

## Architecture

- `Core/` has no UI dependencies; each subfolder is its own namespace (`Browser`, `Downloads`, `Site`, `Unpack`). Types only `Core` uses are `internal`.
- `Scheduler` (`Core/Downloads/Scheduler*.cs`, partial files by concern) is the hub, built as an actor: one loop owns every game and job, and commands (`Do`), the 500 ms poll and resolver results (`Post`) run there one at a time. No locks. Resolving and extracting run off the loop and post results back; off-loop code reads game state only through `Ask`. Never await anything that waits on the loop from inside a step (deadlock).
- The engine is lazy: aria2 and browsers start with the first job and stop when all jobs are terminal.
- State is typed: `JobState` and `BrowserCheck` are C# 15 `closed` records (switches need no default arm); `ResolveOutcome` is a `union`. Only `JobState.InAria2` carries a gid.
- `Scheduler.Changed` (a full `Snapshot` after every step) and `Notice` (a `Notice` record; game notices carry id, name and `NoticeActions` buttons) fire off the UI thread; `MainViewModel` marshals with `Dispatcher.UIThread.Post`.
- View models reach the UI only through `IUi` (`ViewModels/MainViewModel.cs`). `IUi.Notify` shows the in-app toast and, while the window isn't active, a desktop notification.
- Desktop integration lives in `Views/Desktop/` (notifications) and `Views/Tray.cs`. Linux: freedesktop Notifications over `Tmds.DBus.Protocol`. Windows: WinRT toasts behind a Start menu shortcut, only in the `net11.0-windows10.0.19041.0` TFM (`#if WINDOWS`). Moving to the Windows App SDK waits for Windows CI: `.omp/todo/windows-app-notifications.md`.

## Building and checking

- Don't run builds; the user builds in Rider. Check with LSP: `lsp diagnostics --file 'src/GymLocker/**/*.cs'` (csharp-ls) or `'**/*.axaml'` (axsg-lsp).
- Expected LSP noise: csharp-ls can't see AXAML-generated members (`InitializeComponent`, `x:Name` fields); axsg-lsp flags every `[RelayCommand]` binding with AXSG0111.
- If a build is needed: `dotnet build GymLocker.slnx`. The app multi-targets `net11.0` and `net11.0-windows10.0.19041.0` (both build on Linux), so `dotnet run`/`publish` need `-f`.
- CI (`.github/workflows/`): `ci.yml` runs `hk check --all` (CSharpier, jactionlint), the build and the tests. `release.yml` builds the release on a `v*` tag pushed by `mise run release` and opens a draft; a manual run only builds. Actions are pinned to commit SHAs: `jactionlint update --freeze --apply`.
- Releases: four files. Linux and Windows each ship the self-extracting single file and a Native AOT build (`mise run publish:linux-aot`) whose archive holds a `GymLocker` folder with the binary and its Skia libraries. AOT can't be cross-compiled, so only CI builds the Windows one. `mise run release [patch|minor|major|1.2.3]` bumps `<Version>`, commits, tags and pushes. The release notes written on GitHub show in the app's update dialog (`UpdateCheck.CleanNotes`).

## Conventions

- Before changing UI or user-facing text, read `DESIGN.md`, propose options (current vs. draft) and wait for the user's pick.
- Comments only for what the code can't say. A comment explaining convoluted code also gets `TODO: rethink/simplify …`.
- Analyzers are strict: `Directory.Build.props` sets warnings as errors, `latest-recommended`, code style in build, Meziantou and Roslynator (spikes opt out). Noisy rules are off in `.editorconfig` with the reason. Keep methods under 60 lines (MA0051), `CultureInfo.InvariantCulture` for parsing, `StringComparison.Ordinal`/`StringComparer.Ordinal`, dispose owned `CancellationTokenSource`s.
- CommunityToolkit partial properties (`[ObservableProperty] public partial …`). Every AXAML `DataTemplate` needs `x:DataType`; long lists use `ListBox Classes="cards"`.
- Catch only expected failures with filters (e.g. `when (Aria2.IsRpcFailure(e))`). User mistakes → `IUi.InfoAsync`/`Toast`; real failures → `IUi.ErrorReportAsync`. Log via `Log`, never `Console`.
- Reuse the shared HTTP clients (`AppInfo.Downloads`, `Scraper`, `Aria2`); never `new HttpClient()` per call.
- Format with CSharpier only.

## Hard limits

- File host: keep `ConnectionsPerFile` at 1 (broken `Content-Range` on split ranges); speed comes from `ConcurrentFiles`. Never add `--lowest-speed-limit`.
- aria2 RPC rejects chunked bodies: send sized `StringContent`; use `system.multicall` for statuses.
- Camoufox pin lives in `BrowserSetup` (`Version`, `Tested`). Before bumping, run `spikes/Juggler` against the new build. Juggler quirks: `executionContextId` is a string; `Browser.close` never replies; Windows passes pipes via `PW_PIPE_READ`/`PW_PIPE_WRITE`.

## Tests

- xUnit, offline, one file per area, method names as plain sentences. `TestEnv` isolates config/data dirs; tests writing `queue.json` share `[Collection("queue file")]`; `/bin/sh` stand-ins use `[LinuxFact]`.
- A test must catch a bug a user would hit; no tests for wiring or defaults. `Resolver`, the aria2 process and views are verified with `spikes/Smoke` and by running the app.
