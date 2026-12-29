# CodeSwitchX

A WPF tray app for Windows that watches Claude Code chats (via hooks and transcripts), docks VS Code windows
(the "Cab"), shows workspaces as tiles (the "Yard"), and runs Raven, a voice assistant built on headless Claude.

Long-form conventions with code examples: the `csharp-conventions` skill (`.claude/skills/csharp-conventions/SKILL.md`).
Load it before writing C#/XAML here.

## Solution layout (`CodeSwitchX.slnx`)

| Project | Role |
|---|---|
| `src/CodeSwitchX.Core` | Domain: sessions and their state machine, event bus, workspaces, GitHub reads, persistence interfaces. No UI, no EF. |
| `src/CodeSwitchX.Data` | EF Core + SQLite: `CodeSwitchXDbContext`, stores, `PersistenceWriter`, migrations. |
| `src/CodeSwitchX.Ingest` | Event API (named pipe + 127.0.0.1, ASP.NET Core), hook ingestion, transcript indexer, MCP tools for Raven. |
| `src/CodeSwitchX.Hook` | `csx-hook.exe`: the relay Claude Code runs as a hook. Exe, AOT-compatible, no reflection. |
| `src/CodeSwitchX.Hosting` | VS Code windows: launch, hide/show, dock, Win32 (CsWin32), the companion extension installer. |
| `src/CodeSwitchX.Telemetry` | Token usage, cost estimate, context fill, cache warmth. |
| `src/CodeSwitchX.Chats` | Claude Code's transcripts read as the items of a conversation (prompt, answer, step, change, question, note), for the project view. No UI. |
| `src/CodeSwitchX.ChatHost` | `CodeSwitchX.ChatHost.exe`: the background program that runs the chats CodeSwitchX hosts, one `claude` process each, and serves the app over a named pipe. References no project here; compiles `Chats/Protocol` in, so a build of the app does not make another host. |
| `src/CodeSwitchX.Conductor` | Raven's brains on `LittleGod.Llm.ClaudeCli` (headless Claude Code sessions). |
| `src/CodeSwitchX.Voice` | Raven's voice wired onto the shared `LittleGod.Speech` packages (Whisper, microphone and Open mic, Kokoro/Qwen3-TTS sidecars, speakers); the app's own part: the engine picks (`SpeechSettings`) and the chat sounds. |
| `src/CodeSwitchX.UI` | WPF app (`CodeSwitchX.exe`): App/DI, views and ViewModels per feature folder. |
| `tests/<Project>.Tests` | One xUnit v3 project per `src` project; `tests/Shared` is compiled into all of them. `tests/CodeSwitchX.FakeClaude` plays Claude Code for the chat host's tests. |
| `vscode-companion/` | JS VS Code extension, embedded into Hosting as resources and packed at run time. |
| `scripts/build.ps1` | The **stable build**: bumps `<Version>`, publishes to `E:\StableVersion` (or the folder in the user environment variable `STABLE_VERSION_ROOT`), commits and pushes. `-NoBump`: same build, no version change, no commit, no push. Only run when asked. |

## Build and test

- Build: `dotnet build CodeSwitchX.slnx` (about 30 s incremental). For a change confined to one project,
  `dotnet build src/<Project>` or `dotnet build tests/<Project>.Tests` is enough.
- All tests: `dotnet test --solution CodeSwitchX.slnx` (Microsoft Testing Platform, set in `global.json`).
  About 75 s for ~5100 tests.
- One test project: `dotnet test --project tests/<P>.Tests [--filter-class "*NameTests"] [--filter-method "*Name*"]`
  (MTP filters, not `--filter "FullyQualifiedName~…"`). The built exe takes the same filters:
  `tests/<P>.Tests/bin/Debug/net10.0-windows/<P>.Tests.exe`.
- **After every change: build, and run the affected tests, before reporting back.** Warnings are errors here
  (see below), so a green build means zero warnings.
- Raven's prompts are measured, not felt (#502): `scripts/measure-raven.ps1` has a real headless Claude Code play made-up
  cases (`tests/CodeSwitchX.UI.Tests/Raven/Measure/MeasureCases*.cs`) with the prompts the code has, on the app's own
  tools, and prints a score. It uses the plan's limit, 167 turns for every case once, so run it only when asked:
  `.\scripts\measure-raven.ps1 -Runs 2 -Label baseline`; the result is a file in `artifacts/raven-measure`, which a run
  after a change takes as `-Compare`. No other test run starts it.
  A change to the prompts (`BrainSettings.cs` in Conductor) is measured with it before and after: ask for both runs.

### Building on a new machine

The restore takes the `LittleGod.*` packages from GitHub Packages, which has no anonymous access: it needs the
environment variable `GITHUB_PACKAGES_TOKEN`, a classic token of `Little-God1983` with `read:packages`. A 401 on
restore means the variable is missing in that process (reopen the terminal and Visual Studio after setting it) or the
token has expired. How to get one: "Token" in the
[LittleGod.Llm README](https://github.com/Little-God1983/LittleGod.Llm#token).

## Language and build settings (`Directory.Build.props`, applies to every project)

- `net10.0-windows`, `LangVersion latest` (C# 14), `Nullable enable`, `ImplicitUsings enable`.
- `TreatWarningsAsErrors`, `MSBuildTreatWarningsAsErrors` and `EnforceCodeStyleInBuild` are on: an `.editorconfig`
  violation with warning severity (block-scoped namespace, missing braces) **fails the build**.
- Central package management: versions live in `Directory.Packages.props`; `<PackageReference>` has no `Version`.
  Adding a package means asking first (global rule) and adding a `<PackageVersion>` there.
- Conventions used: file-scoped namespaces (enforced), braces always (enforced), `_camelCase` private fields,
  collection expressions (`[]`, `[.. x]`), records for messages and snapshots, `required` and primary constructors
  sparingly (services take explicit constructors with `readonly` fields). The C# 14 `field` keyword and
  `[ObservableProperty]` on partial properties are not used: stay with field-based `[ObservableProperty]`.

## UI (WPF) conventions

- MVVM: CommunityToolkit.Mvvm. ViewModels are `sealed partial class XViewModel : ObservableObject` with
  `[ObservableProperty] private T _name;` fields and `[RelayCommand]` methods. No Prism, no ReactiveUI.
- DI: Generic Host built in `App.CreateHostBuilder` (`App.xaml.cs`); registrations in `App.ConfigureServices`,
  plus one `AddCodeSwitchX<Layer>()` extension per library. Almost everything is a singleton. Hosted services
  start in registration order and the order matters (comment in `ConfigureServices`, `AppHostTests`).
- DataContext: `MainWindow` gets `ShellViewModel` in its constructor; child views get theirs by binding
  (`<yard:YardView DataContext="{Binding Yard}"/>`); items use implicit `DataTemplate DataType=…`. Dialog windows
  take their ViewModel in the constructor. XAML declares `d:DataContext="{d:DesignInstance …}"`. No ViewModel locator.
- UI thread: ViewModels and services never touch `Dispatcher` directly; they take `IUiDispatcher` and `Post`
  (tests substitute `ImmediateDispatcher`; the Raven panel tests run on one thread with `[WpfFact]`/`[WpfTheory]` and
  `PanelThreadDispatcher`, #468). `UiDispatcherExtensions.InvokeAsync/RunAsync` for reads with a timeout.
- Time: inject `TimeProvider` (tests use `FakeTimeProvider`); never `DateTime.Now` or `Task.Delay` without it.
- Code-behind is allowed for view-only work (dialogs, Win32, drawing, focus, hotkeys); business logic goes in the
  ViewModel or a service.
- Converters: `UI/Infrastructure/Converters.cs` (one file), registered once in `App.xaml` with a short key.
  Attached-property behaviours sit in `Infrastructure` or the feature folder; there is no Behaviors package.
- Styling: `ThemeMode="Dark"` (WPF Fluent, .NET 9+), shared styles in `App.xaml`, view-local styles in each
  `UserControl.Resources`. No separate ResourceDictionary files, no third-party UI library.

## Where new files go

- Feature folders, not layer folders: `UI/<Feature>/XView.xaml(.cs)` + `XViewModel.cs` side by side
  (`Yard`, `Cab`, `Raven`, `Settings`, `Telemetry`, `Voice`, `Workspaces`, `Shell`); cross-cutting UI helpers in
  `UI/Infrastructure`. Namespace = folder (`CodeSwitchX.UI.Yard`).
- Tests mirror the source path: `tests/CodeSwitchX.UI.Tests/Yard/YardViewModelTests.cs`; big suites split into
  partial files (`RavenPanelViewModelTests.Mute.cs`).

## Gotchas

- WPF projects lose `System.IO` from implicit usings (clash with `Shapes.Path`): write `using Path = System.IO.Path;`.
- EF migrations: `dotnet tool restore`, then `dotnet ef migrations add <Name> --project src/CodeSwitchX.Data`.
  Migrations keep the block-scoped namespaces `dotnet ef` writes (the one exempted rule); their bodies may be edited.
- `src/CodeSwitchX.Hook` must stay AOT-safe: JSON goes through `RelayJsonContext` (source-generated), no reflection.
- Win32 APIs in Hosting come from CsWin32: add the name to `src/CodeSwitchX.Hosting/NativeMethods.txt`. Hook and UI
  have no CsWin32 and keep their few hand-written P/Invokes.
- `LittleGod.Llm.ClaudeCli` and the `LittleGod.Speech.*` packages come from GitHub Packages (`nuget.config`), pinned to an exact version.
- `<Version>` in `Directory.Build.props` is bumped by `scripts/build.ps1` only; don't edit it by hand.
- `docs/review/decisions.md` lists settled "by design" rulings; read it before calling something a bug.
- Building a test project rebuilds `CodeSwitchX.exe` from the checked-out branch. Three `HotkeyServiceTests` are skipped
  while another CodeSwitchX (e.g. the stable build) runs and holds the global hotkeys.
- Git stores LF; working copies may be CRLF. Never mix line endings inside one file.
- The repo is public: no private repo names, issue titles or tokens in code, tests or commits.
