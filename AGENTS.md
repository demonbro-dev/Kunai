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
├── Infrastructure/          AppPaths, RateLimiter, FileLoggerProvider
├── Localization/Loc.cs      ResourceLoader wrapper
└── Strings/{en-US,zh-CN}/   UI strings
```

**Four non-obvious design decisions:**

- **Downloads are written with random access.** `DownloadService` uses `RandomAccess.WriteAsync` so each segment writes its own byte range of one file. Finishing is a `File.Move` (rename) — **there is no merge step**. The in-progress file lives at `TempPath/{id}.part`.
- **Persistence uses two files.** `missions-active.json` (frequent, coalesced to one write per 5 s) and `missions-completed.json` (rare). Splitting them keeps progress checkpoints from rewriting the whole history.
- **`App.Services` is static.** Pages created by `Frame.Navigate` cannot take constructor injection, so they resolve their ViewModel from `App.Services`.
- **Demo tasks** (developer option) are placeholder rows added to the same collections. They are isolated three ways via `DownloadMission.IsDemo`: commands ignore them, the store skips them, and delete still prompts but does nothing on confirm.

---

## 4. Code style

**Language.** Identifiers, comments, log messages and commit messages are **English**. UI text is **Chinese + English**, and the two `Strings/*/Resources.resw` files must stay in sync.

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

**`dotnet run` does not work here** (crashes with `0xC000027B`). The only reliable path is MSIX unpack + register:

```powershell
Get-Process Kunai -EA SilentlyContinue | Stop-Process -Force
Get-AppxPackage -Name "*Kunai*" -EA SilentlyContinue | Remove-AppxPackage
dotnet build Kunai\Kunai.csproj -p:Platform=x64 -p:GenerateAppxPackageOnBuild=true `
  -p:AppxPackageSigningEnabled=false -c Debug -t:Rebuild
# MSIX lands in Kunai\AppPackages\Kunai_1.0.0.0_x64_Debug_Test\
Copy-Item <msix> "$env:TEMP\k.zip" -Force
Expand-Archive "$env:TEMP\k.zip" "$env:LOCALAPPDATA\Kunai\Deployed" -Force
Add-AppxPackage -Register "$env:LOCALAPPDATA\Kunai\Deployed\AppxManifest.xml"
Start-Process explorer.exe "shell:AppsFolder\Skarledd.Kunai_8jbhe794dw9w0!App"
```

**Launch through `explorer.exe shell:AppsFolder\...`.** Starting the exe directly gets killed when the launching shell exits.

**Package identity:**
- PFN: `Skarledd.Kunai_8jbhe794dw9w0`
- Data directory: `%LOCALAPPDATA%\Packages\Skarledd.Kunai_8jbhe794dw9w0\LocalState`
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

**Verification discipline.** After a change, actually run the app. UI changes need a screenshot; logic changes need a log excerpt. **Do not conclude "this should work" from reading the code.**

---

## 7. Testing

**There is no automated test suite.** Verification is manual and evidence-based:

1. **Local test server:** `testserver.ps1` at the repo root (`HttpListener`)
   - `/range.bin` — 8 MB, honours Range (206)
   - `/norange.bin` — 4 MB, ignores Range (200)
   - `/fail` — returns 403
   - listens on `http://localhost:8899/`

2. **Evidence formats:**
   - UI changes → screenshot in `artifacts/` (local only, never committed)
   - engine changes → log excerpt from `LocalState\Logs\`
   - persistence changes → contents of `settings.json` / `missions-*.json`
   - byte correctness → download the same file with `curl` and compare SHA256

3. **Close the loop.** Reproduce the original scenario to confirm a fix, then exercise an adjacent scenario to confirm nothing regressed.

---

## 8. Common commands

```powershell
# Everyday build
dotnet build Kunai\Kunai.csproj -p:Platform=x64 -v:q --nologo

# Release (enables PublishTrimmed; use this to catch AOT warnings)
dotnet publish Kunai\Kunai.csproj -p:Platform=x64 -c Release -v:q --nologo

# Start the test server
pwsh -NoProfile -File testserver.ps1 -Port 8899

# Tail the log
Get-ChildItem "$env:LOCALAPPDATA\Packages\Skarledd.Kunai_8jbhe794dw9w0\LocalState\Logs" -Filter *.log |
  ForEach-Object { Get-Content $_.FullName -Tail 20 }

# Reset to factory state (app must be closed)
Remove-Item "$env:LOCALAPPDATA\Packages\Skarledd.Kunai_8jbhe794dw9w0\LocalState\missions-*.json"
Remove-Item "$env:LOCALAPPDATA\Packages\Skarledd.Kunai_8jbhe794dw9w0\LocalState\Temp" -Recurse
```

---

## 9. Pre-change checklist

- [ ] New setting: field in `AppSettings` → copy in `SettingsService.Apply` → ViewModel property + `Persist` → XAML → **both** `.resw` files
- [ ] New computed property: add it to `RaiseDerived()`
- [ ] Touching an `ObservableCollection`: confirm you are on the UI thread
- [ ] New third-party package: check trim/AOT compatibility (`dotnet publish -c Release`)
- [ ] Version bump: `<Version>` in the csproj **and** `Identity Version` in the manifest (build fails if they drift)
- [ ] Changing startup flow: verify single instance, language, theme and the close guard all still work
- [ ] When done: actually run it, and back the result with a screenshot or log
