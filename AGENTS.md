# AGENTS.md

Project guide for AI agents working in this repository. **Read this before touching anything.**

---

## 1. What this is

Kunai is a Windows download manager: a WinUI 3 desktop app shipped as MSIX.

Core features: multi-segment concurrent downloads, resume, speed limiting, proxy support, completion notifications, bilingual UI.

Size: ~40 source files (35 `.cs`, 5 `.xaml`), one project, no backend.

---

## 2. Tech stack

| Area | Version / choice | Notes |
|---|---|---|
| UI framework | WinUI 3 (Windows App SDK) | **2.7.0, split component packages**, no metapackage |
| Runtime | .NET 10 | `net10.0-windows10.0.26100.0` |
| Packaging | MSIX, x64 | `AppxBundle=Never`, single package |
| MVVM | CommunityToolkit.Mvvm 8.4.2 | **partial properties required**, see §4 |
| DI / logging | Microsoft.Extensions.* 10.0.15 | singleton registrations |
| Window helpers | WinUIEx 2.9.3 | min size, window handle, file picker |
| Serialization | System.Text.Json | **source-generated context required**, see §6 |
| Localization | x:Uid + `Loc.Get()` | `Strings/{en-US,zh-CN}/Resources.resw` |

Windows App SDK component packages (replace the metapackage, saves ~41 MB):
`Microsoft.WindowsAppSDK.Base` / `.Foundation` / `.WinUI` / `.InteractiveExperiences` / `.Runtime`

---

## 3. Architecture

```
Kunai/
├── App.xaml.cs              entry point, DI wiring, single instance, theme/language, close guard
├── MainWindow.xaml(.cs)     NavigationView shell, derives from WinUIEx.WindowEx
├── Views/                   three Pages + shared dialogs (DeletionPrompt)
├── ViewModels/              DownloadingViewModel / FinishedViewModel / SettingsViewModel
├── Services/                DownloadService (engine), MissionStore, SettingsService,
│                            NotificationService, DemoTasks
├── Models/                  DownloadMission, AppSettings, enums, JSON contexts
├── Infrastructure/          AppPaths, RateLimiter, FileLoggerProvider, DiagnosticsExporter
├── Localization/Loc.cs      ResourceLoader wrapper
└── Strings/{en-US,zh-CN}/   UI strings
```

**Four non-obvious design decisions:**

- **Downloads are written with random access.** `DownloadService` uses `RandomAccess.WriteAsync` so each chunk writes its own byte range of one file. Finishing is a `File.Move` (rename) — **there is no merge step**. Work is pulled from a shared chunk queue rather than split into one range per connection, so a fast connection takes over from a slow one; the chunk map (`ChunkSize` / `ChunkDone` on the mission) is what resumes. The in-progress file lives beside its target (`<name>.<mission-id>.part`) unless a temporary path is configured, which keeps the rename on the same volume.
- **Persistence uses two files.** `missions-active.json` (frequent, coalesced to one write per 5 s) and `missions-completed.json` (rare). Splitting them keeps progress checkpoints from rewriting the whole history.
- **`App.Services` is static.** Pages created by `Frame.Navigate` cannot take constructor injection, so they resolve their ViewModel from `App.Services`.
- **Demo tasks** (developer option) are placeholder rows added to the same collections. They are isolated three ways via `DownloadMission.IsDemo`: commands ignore them, the store skips them, and delete still prompts but does nothing on confirm.

---

## 4. Code style

**Language.** Identifiers, comments, log messages and commit messages are **English**. UI text is **Chinese + English**, and the two `Strings/*/Resources.resw` files must stay in sync.

**C# layout.** Follow the original Kunai 1.0.3 sources. Use block-scoped namespaces,
four-space indentation and braces on their own lines, including single-statement branches.
Keep short expression-bodied members where they read naturally. Give each property in a
multi-line initializer its own line. Keep dialog construction and validation in a dedicated
prompt, following `ProxyCredentialsPrompt`.

**WinUI layout.** Match the surrounding page and its built-in theme resources. Settings use
full-width expanders with an icon and a strong heading. The standard row has a title and
secondary caption on the left, a vertically centred control on the right, and a themed
divider between rows. Follow the existing 16-pixel column gap and 6-pixel vertical padding.
Task rows keep the icon, file details and right-aligned progress/status columns. Put
additional actions below the details when applicable. Use one attribute per line for
multi-line XAML elements.

**Native UI text and layout.** Do not use middle dots (`U+00B7`) as generic separators
in UI text. Use native WinUI controls, spacing, alignment and text hierarchy to group
related information. Keep input guidance separate from labels. Follow Windows design
conventions and avoid generic AI-generated SaaS dashboard styling. Preserve punctuation
in user-provided content and proper names.

**Comments explain why, not what.** Reference example:

```csharp
// The caption buttons are drawn by the window manager, not by the XAML tree, so they
// do not follow RequestedTheme. Without this they stay white-on-white in light mode.
```

Comments that restate the code get deleted.

**CommunityToolkit.Mvvm properties must be partial properties:**

```csharp
// Correct
[ObservableProperty]
public partial bool NotifyOnDownloadCompleted { get; set; }

// Wrong — triggers MVVMTK0045 (not AOT safe)
[ObservableProperty]
private bool notifyOnDownloadCompleted;
```

**Derived properties need explicit notification.** Computed properties do not refresh on their own:

```csharp
public string ProgressText => ...;

partial void OnStateChanged(MissionState value) => RaiseDerived();

private void RaiseDerived()
{
    // Every computed property that depends on state must be listed here.
    OnPropertyChanged(nameof(ProgressText));
    ...
}
```

**Collection expressions need a concrete target type** (trimming / AOT):

```csharp
// Correct
public static List<DemoTask> Create() => [...];

// Wrong — CsWinRT1032
public static IEnumerable<DemoTask> Create() => [...];
```

**Threading.** `ObservableCollection` may only be mutated on the UI thread. After `ConfigureAwait(false)` do not touch UI collections — either stay on the UI thread for the whole method, or wrap every UI mutation in `UiInvoke(...)`.

**Do not commit** unless explicitly asked.

---

## 5. Build and deploy

**Target:** Windows 10 LTSC 2019 (build 17763) or later; the consumer editions of 1809 left
support in 2020 and are outside .NET 10's supported OS range. `Platform` may be `x86`, `x64` or
`ARM64`; the commands below use `x64` as the example.

**`dotnet run` does not work here** (crashes with `0xC000027B`). The reliable path is MSIX unpack + register, which `scripts/build-msix.ps1` automates:

```powershell
# package for this machine's architecture, then unpack and register it
.\scripts\build-msix.ps1 -Deploy

# x86 + x64 + arm64 bundle
.\scripts\build-msix.ps1 -PackageType msixbundle

# Store submission artifact
.\scripts\build-msix.ps1 -Configuration Release -PackageType msixupload
```

The manual equivalent, if the script ever needs debugging:

```powershell
Get-Process Kunai -EA SilentlyContinue | Stop-Process -Force
Get-AppxPackage -Name "*Kunai*" -EA SilentlyContinue | Remove-AppxPackage
dotnet build Kunai\Kunai.csproj -p:Platform=x64 -p:GenerateAppxPackageOnBuild=true `
  -p:AppxPackageSigningEnabled=false -c Debug -t:Rebuild
# single-platform MSIX lands in Kunai\bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\
# a bundle lands in Kunai\AppPackages\
Copy-Item <msix> "$env:TEMP\k.zip" -Force
Expand-Archive "$env:TEMP\k.zip" "$env:LOCALAPPDATA\Kunai\Deployed" -Force
Add-AppxPackage -Register "$env:LOCALAPPDATA\Kunai\Deployed\AppxManifest.xml"
Start-Process explorer.exe "shell:AppsFolder\Skarledd.Kunai_t05qxqj0r0xz2!App"
```

**Launch through `explorer.exe shell:AppsFolder\...`.** Starting the exe directly gets killed when the launching shell exits.

**Bundles.** `AppxBundlePlatforms` lists `x86|x64|arm64`, so packaging a bundle builds all three.
That only works when `RuntimeIdentifiers` (plural, restore-time) covers the same set;
`RuntimeIdentifier` (singular) affects just the current build, so leaving it alone produces
assets for one RID and the other architectures fail with `NETSDK1047`. A bundle build looks like:

```powershell
dotnet build Kunai\Kunai.csproj -c Debug -p:GenerateAppxPackageOnBuild=true `
  -p:AppxPackageSigningEnabled=false -p:AppxBundle=Always `
  -p:AppxBundlePlatforms="x86|x64|arm64"
```

**Localisation in packages.** The csproj sets `AppxBundleAutoResourcePackageQualifiers` per build
shape, because the packager otherwise splits zh-CN strings and non-200% art into resource
packages that a sideload install never receives:

| Build | Qualifier value | Chinese UI |
|---|---|---|
| single-platform `msix` | `None` | works — strings and art inline |
| `msixbundle` | `Scale\|DXFeatureLevel` | works — strings inline, art split |
| `msixupload` | `Scale\|DXFeatureLevel` | works — strings inline, art split (verified on a Release upload) |

`None` must never reach a bundle or StoreUpload build: the PRI indexer fails with `PRI175` and
the build stops. `Language` must never be added to either value: the packaging targets then split
the strings into language resource packages and immediately filter them out again, which produces
a green build that ships an English-only UI (see §6). `scripts/build-msix.ps1` unpacks whatever it
just built and fails if any application package lost zh-CN.

**Trimming is off.** `PublishTrimmed` is false in every configuration. A trimmed Release package
starts and then throws `NullReferenceException` inside
`WinRT.TypeExtensions.GetAbiToProjectionVftblPtr` while the first page sets `ItemsSource`: the
CsWinRT projection metadata it needs has been removed, and the NRE points at the wrong place
entirely. The cost is size — the Release single-platform package is ~59 MB self-contained versus
~18 MB trimmed. Re-enabling it needs ILLink descriptors **and** a startup check of the Release
package, not just a green build.

**Package identity:**
- PFN: `Skarledd.Kunai_t05qxqj0r0xz2`
- Data directory: `%LOCALAPPDATA%\Packages\Skarledd.Kunai_t05qxqj0r0xz2\LocalState`
- Logs: `LocalState\Logs\*.log` (daily rolling)

**Versioning.** The version lives in two places: `<Version>` in `Kunai.csproj` (drives the
assembly version, which the settings page displays) and `Identity Version` in
`Package.appxmanifest` (drives the package version). MakeAppx validates the manifest against a
schema and rejects MSBuild properties there, so the manifest value cannot be generated — it has
to be written as a literal four-part number.

A `VerifyPackageVersion` target fails the build when the two disagree, so bump both together:

```
csproj:    <Version>1.1.0</Version>
manifest:  Version="1.1.0.0"
```

`scripts/set-version.ps1` does the pair for you:

```powershell
.\scripts\set-version.ps1              # show what is set now
.\scripts\set-version.ps1 1.2.0        # update both files
.\scripts\set-version.ps1 1.2.0 -DryRun
```

---

## 6. Known pitfalls

Ordered by how often they actually bite.

| Symptom | Cause | Fix |
|---|---|---|
| Startup crash `0xC000027B` | `%LOCALAPPDATA%\Packages\<PFN>` was deleted by hand | Only `Remove-AppxPackage` then reinstall. **Never delete the package data directory manually** |
| `IL2026` / JSON silently stops round-tripping | reflection-based `JsonSerializer` | use `AppSettingsJsonContext` / `MissionJsonContext` |
| `MVVMTK0045` | `[ObservableProperty]` on a field | switch to a partial property |
| `CsWinRT1032` | collection expression targeting `IEnumerable<T>` | use `List<T>` or an array |
| Setting reverts after restart | a field was missed in `SettingsService.Apply` | adding a field requires updating `Apply` too (the method carries a comment about this) |
| Half the UI in the wrong language | only one `.resw` was edited | both `.resw` files must be updated |
| Numbers in the UI look wrong | trusting the UI | logs and `settings.json` are the source of truth |
| Deleted item still in the list | `ObservableCollection` mutated off the UI thread | see the threading rule in §4 |
| Odd control sizing | `ToggleSwitch` defaults to `MinWidth=154`; `ComboBox` changes selection on hover-wheel | set `MinWidth="0"`; swallow the wheel event and forward it to the ScrollViewer |
| `NETSDK1047 ... win-x86` when packaging a bundle | only `RuntimeIdentifier` (singular) is set, so restore produces assets for one RID | set `RuntimeIdentifiers` to every architecture in `AppxBundlePlatforms` |
| UI is English after a fresh deploy | `AppxBundleAutoResourcePackageQualifiers` is empty, which the targets treat as unset and replace with `Language\|Scale\|DXFeatureLevel`; zh and non-200% art go to separate resource packages that a sideload install never gets | set it to `None` (see the comment in the csproj) |
| `msixupload` / bundle ships an English-only UI | `Language` was in `AppxBundleAutoResourcePackageQualifiers` (e.g. `Language\|Scale\|DXFeatureLevel`): the packager splits the strings into `split.language-*.pri` file maps and `WinAppSdkFilterOutUnusedLanguagesResourceFileMaps` then drops them, because it compares against `_ManifestResources`, which nothing populates in the .NET SDK single-project MSIX path. The main package keeps an EN-US-only `resources.pri` (79 KB) and its generated manifest declares only `EN-US`, so the zh-CN strings end up nowhere at all | keep `Language` out of the qualifier list — `Scale\|DXFeatureLevel` keeps both languages inline (101 KB PRI, manifest lists `EN-US` **and** `ZH-CN`). `scripts/build-msix.ps1` now unpacks every application package it produced and fails unless both languages are present |
| Tests cannot see a type | the class is `internal` | add the containing assembly to `<InternalsVisibleTo>` in Kunai.csproj |

**Verification discipline.** After a change, actually run the app. UI changes need a screenshot; logic changes need a log excerpt. **Do not conclude "this should work" from reading the code.**

---

## 7. Testing

`Kunai.Tests` covers the pure model logic — mission capability rules and the diagnostics exporter.
Everything else is verified manually and evidence-based:

> Run the suite with `dotnet test Kunai.Tests/Kunai.Tests.csproj -p:Platform=x64`; CI runs the same
> command. The test host is unpackaged, so the test project consumes a build of the app without the
> Windows App SDK deployment initializer — that initializer calls `DeploymentManager.Initialize()`,
> which needs package identity and otherwise kills the host with `REGDB_E_CLASSNOTREG` before any
> test body runs (see the comment on the `ProjectReference` in `Kunai.Tests.csproj`).

1. **Local test server:** `scripts/testserver.ps1` (`HttpListener`)
   - `/range.bin` — 8 MB, honours Range (206)
   - `/norange.bin` — 4 MB, ignores Range (200)
   - `/fail` — returns 403
   - listens on `http://localhost:8899/`

2. **Evidence formats:**
   - UI changes → screenshot in `artifacts/` (local only, never committed)
   - engine changes → log excerpt from `LocalState\Logs\`
   - persistence changes → contents of `settings.json` / `missions-*.json`
   - byte correctness → download the same file with `curl` and compare SHA256
   - package localisation → `build-msix.ps1` prints `EN-US + zh-CN present` per architecture; it
     throws instead when a package lost a language

3. **Close the loop.** Reproduce the original scenario to confirm a fix, then exercise an adjacent scenario to confirm nothing regressed.

---

## 8. Common commands

```powershell
# Everyday build
dotnet build Kunai\Kunai.csproj -p:Platform=x64 -v:q --nologo

# Bump the version in both places at once
pwsh -NoProfile -File scripts\set-version.ps1 1.1.0

# Release (self-contained + ReadyToRun; trimming is off, see §5)
dotnet publish Kunai\Kunai.csproj -p:Platform=x64 -c Release -v:q --nologo

# Unit tests (pure model + exporter logic)
dotnet test Kunai.Tests\Kunai.Tests.csproj -p:Platform=x64

# Start the test server
pwsh -NoProfile -File scripts\testserver.ps1 -Port 8899

# Tail the log
Get-ChildItem "$env:LOCALAPPDATA\Packages\Skarledd.Kunai_t05qxqj0r0xz2\LocalState\Logs" -Filter *.log |
  ForEach-Object { Get-Content $_.FullName -Tail 20 }

# Reset to factory state (app must be closed)
Remove-Item "$env:LOCALAPPDATA\Packages\Skarledd.Kunai_t05qxqj0r0xz2\LocalState\missions-*.json"
Remove-Item "$env:LOCALAPPDATA\Packages\Skarledd.Kunai_t05qxqj0r0xz2\LocalState\Temp" -Recurse
```

---

## 9. Pre-change checklist

- [ ] New setting: field in `AppSettings` → copy in `SettingsService.Apply` → ViewModel property + `Persist` → XAML → **both** `.resw` files
- [ ] New computed property: add it to `RaiseDerived()`
- [ ] Touching an `ObservableCollection`: confirm you are on the UI thread
- [ ] New third-party package: build and launch the Release package (`build-msix.ps1 -Configuration Release -Deploy`) — trimming is off, so a green build says nothing about startup
- [ ] Version bump: `<Version>` in the csproj **and** `Identity Version` in the manifest (build fails if they drift)
- [ ] Changing startup flow: verify single instance, language, theme and the close guard all still work
- [ ] When done: actually run it, and back the result with a screenshot or log
