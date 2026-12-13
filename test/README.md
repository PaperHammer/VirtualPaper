# Testing and local acceptance

`-Module Privacy` independently verifies the real privacy page without depending on mouse-back navigation: input save/cancel and unknown-value fallback, management/tab synchronization, consent cancellation, ten UI languages in both themes and reopening. It does not enable audio capture or modify Windows permissions.

Automatic status refresh preserves permission-card and button instances; only language changes recreate their localized presentation. The real activation-refresh check also retains the input button's automation runtime ID, so a late status response cannot silently detach the control.

System audio capture has an explicit opt-in real-device module: `pwsh -NoProfile -File test/Run-UIOperationTests.ps1 -Configuration Release -NoBuild -Module SystemAudio -TimeoutSeconds 300 -ReportPath TestResults/system-audio-ui/ui.json`. Run it only with permission to analyze the current system output. It uses the real consent dialog and quiet in-memory low/mid/high-frequency tones to check all 32 bands, then verifies rendered spectrum response and silence in desktop playback, ordinary preview and screen saver. It also checks three UI reopen cycles, revoke/zeroing and normal Core restart. Preview/screen-saver pixel comparisons capture the owned test window in the foreground rather than relying on PrintWindow caching of WebView2 composition layers. It checks that no recording files are left in the isolated profile. Standard and Extended suites do not enable capture. Device switching, unplug/replug and OS access denial remain separate hardware checks; a silent observation is reported without silencing other applications.

The audio module also uses a quiet in-memory rhythmic multiband source for all eight spectrum styles, cycling position and palette. It checks permission revocation while the desktop renderer is paused, recovery, response after a real loop-member change, and render smoke for all nine atmospheres with spectrum disabled. This is reproducible functional evidence, not a music-quality benchmark.

Background Core tests simulate missing/blocked/unavailable devices through the existing backend interface, retaining the production capture service, named-pipe RPC, client and playback bridge. They check status/device-name updates, stale spectrum clearing, recovery within one session, and revocation during delayed backend release. Production device-notification callbacks are also tested for concurrent-change coalescing and obsolete endpoint filtering. These tests do not open a device or verify WASAPI/driver reconnection and retry timing; keep that distinction in acceptance reports.

[English](README.md) | [简体中文](README.zh-CN.md)

Spectrum retains thin/medium bars, smooth/angular rings and the enhanced wave, then appends Aurora silk, Orbital core and Spectral terrain. Existing thin-bar, wave and angular-ring IDs remain unchanged; saved ring selections use the smooth ring. The renderer uses a bounded logarithmic display range to make weak bands visible; it applies the same mapping to every band and palette, hides levels below the existing approximate display floor, and never synthesizes high-frequency content from overall volume. Bars retain short baseline ticks for quiet positions while another band is active; full silence hides the entire overlay. All eight styles reuse fixed point buffers, cached gradients and the shared canvas/frame loop. Aurora/orbital geometry reacts independently to bass/mid/treble/onsets even with atmosphere music reaction off. Terrain stores only a 16×32 normalized-feature ring buffer at 100 ms intervals; paused redraws do not invent history. Top/center/bottom choices preserve the complete shape; paused repositioning must not accumulate offsets or change audio history, and wave placement reserves room for its reflection. Revocation, style changes, disabling, zero intensity and disposal clear retained history and geometry. Script tests cover weak-band response, silence/revocation, geometry, position separation, default contrast, gradient reuse and style dispatch; real-music appearance remains a separate foreground check.

Music-reactive atmospheres use the wallpaper's Atmosphere - React to music checkbox and the separate global system-audio consent. Desktop playback, normal previews and screen saver windows consume normalized volume through the same bounded bridge in `Common/Runtime/PlayerWeb`, consuming only the read-only `ISystemAudioSource` contract; slow windows retain only the latest pending update. Core pushes desktop/screen-saver volume through the existing IPC with matching acknowledgements; only one frame can be in flight, and the windows share one process subscription. Those two processes do not create audio RPC clients. Normal previews reuse the UI client. Core tests cover opt-in, consent/status gating, stale queued levels, cancellation/disposal and config/preset persistence. Screen saver tests cover wallpaper choice and fallback defaults. `node .github/scripts/test-atmosphere.cjs` checks attack/release smoothing, return to saved intensity, particle/sprite reuse and all atmosphere presets under audio modulation. These headless checks do not replace real rendering acceptance.

Core also computes bass (20–250 Hz), mid (250–2000 Hz), treble (2000–12000 Hz, bounded by the device Nyquist frequency) and a spectral-flux onset envelope using shared 2048-sample Hann windows. Channels are analyzed separately before combining power, preserving opposite-phase stereo. Fixed analysis buffers exist only in memory and are cleared on silence/reconnect/exit; no waveform is saved or sent to players. Onset IDs survive notification coalescing; pause/hidden windows discard pending accents. This is not BPM or instrument recognition. Each preset owns its response: local star/firefly flashes, bokeh expansion/rings, bounded meteor triggers, rain highlights, sideways snow/petal wind, soft fog density and light-shaft breathing. Tests cover equal-volume tones, chunking, phase cancellation, silence/reset, buffer allocation, RPC/IPC compatibility, onset deduplication/wrap and actual per-preset paint/movement changes. Normalization uses the actual mean-square Hann weights, separately from the initial visual gain. Known-sinusoid tests verify absolute RMS across 1/2/8 channels; backend onset counter wrap must retain its cooldown.

The independent Audio spectrum overlay offers eight styles backed by 32 logarithmic bands (20–12000 Hz, limited by the FFT resolution and device Nyquist frequency), reusing the existing FFT, consent and IPC/RPC sessions. Spectrum position, size, palette and sensitivity persist with wallpaper settings and effect presets. Only normalized band levels are sent; legacy or incomplete spectra render no bars. FFT buffers are reused, and publication copies 32 values so later analysis/reset cannot mutate an older snapshot. Headless tests verify tone locations/energy, snapshot isolation, wire compatibility, sanitization, preset round trips and bounded linear/radial drawing, opt-out/silence and buffer reuse. Actual UI layout and real-music calibration remain separate acceptance tasks. It composes with an atmosphere on one canvas/frame loop, with separate enable/style/intensity controls. Either effect can request the same read-only audio bridge; disabling one leaves the other subscribed. Silence produces no bars. Early single-select Spectrum settings/presets migrate to the overlay while retaining their original audio opt-in, style and intensity.

Wallpaper information uses the same tag splitting, deduplication and sorting as the library. Information pages combine included and personal tags without changing source metadata; saving or batch-editing personal tags updates the information model already used by open library previews/details. Included tags remain read-only in the editor and use the same compact token style. Tokens wrap by measured width, including long individual values; there is no application tag character limit or display ellipsis. Authors follow the remaining information. Headless tests cover tag/author separation, merged tags, binding notifications, removal/visibility and long-text retention. Actual compact wrapping and open-window interaction still require real UI verification.

The local test chain combines MSTest project tests, real installer acceptance and WinUI interaction tests. Start with `Run-Tests.ps1` for the complete flow; the focused runners below reuse its individual stages.

Offline legal notices are checked by `Test-LegalDocuments.ps1` (all catalog languages, section links, UI labels and original license/media notices), included in workflow contracts. UI logic tests cover section selection, repeated language changes and aliases, locale fallback and local-link containment; artifact tests compare every shipped document to its authored bytes. MSIX archive validation requires the same `Plugins/UI/Legal` payload. The General Settings real-UI case opens all three notices after switching to each catalog language and checks their localized titles and body text.

Feedback component acceptance (`-Module Feedback`) uses production WinUI controls with controlled task states/RPC replies. It verifies successful, empty, partially failed and canceled import counts; one error summary with complete, virtualized and selectable details; independent operations; and action, auto-close and withdrawn-state messages. Both AI task views are checked in English/Russian and light/dark themes for bounded summaries and removal/rebinding without stale errors. Style tasks retain selectable expanded details; enhancement tasks use plain rows with the full failure reason in a tooltip. Both task headers use an animated activity ring only while running; the fixture verifies queue/completion/failure transitions, accessible status names and removal of footer progress bars. Enhancement summaries keep FPS inline with output settings. Both views share second-resolution task timing: progress-based video estimates, bounded in-session history for comparable image/style tasks, and frozen actual elapsed time after processing. Headless tests use a controlled monotonic clock for queue exclusion, countdown, retries, invalid/late progress, expiration and history bounds, plus completion/failure/cancellation and language refresh. The enhancement comparison fixture checks the centered manual divider, clipping updates and image-reference cleanup. These are component fixtures, not real inference or installed-app acceptance. The production multi-format application case separately checks import-count bars, unsupported-only input, nested folders, persisted entries and unchanged source bytes. Unit tests cover directory junction aliases/ancestor cycles and enumeration disposal/cancellation. Installed extended acceptance requires every selected case exactly once. Contracts compare the required policy in `UIOperationTestSupport.ps1` with host registration and reject each missing or duplicate case; opt-in idle and explicit MSIX profile stages remain separate. Message details use a finite dialog body with list-owned scrolling; the Feedback case also checks a 1,000-message batch remains virtualized and the last row and close button stay reachable.

The first-use AI notice is shared by intelligent tasks, 3D depth selection and screen-fit enhancement. Only an explicit acknowledgement followed by a successful settings save permits the operation; cancellation preserves the form. `AiUseNoticeVersion` survives UI restarts, language changes and ordinary updates. Core/logic tests cover old profiles and RPC clients, stale writes, shared pending confirmation, cancellation and save failures. Ordinary application fixtures start with an acknowledged profile; Intelligent and ScreenFit explicitly use version zero to verify cancellation and retained inputs, while the extended inference/rendering cases acknowledge before actual processing. ScreenFit closes its current modal before the notice and reopens the same form afterwards, avoiding nested dialogs. The full legal text expands inside the notice.

Builds use the .NET 10 SDK selected by the root `global.json`. EXE installation and upgrades, including silent updates, require and provision the x64 .NET 10 Desktop Runtime and ASP.NET Core 10 Runtime used by Web previews. MSIX includes a serviced .NET 10 runtime for each process. Artifact tests check all four EXE runtime configurations; package validation rejects MSIX payloads without the matching self-contained runtime. Cross-version acceptance resolves each snapshot's target framework separately, allowing .NET 8 → .NET 10 upgrades.

Windows projects target and support Windows 10 build 19041 (`10.0.19041.0`) or newer. `Test-RuntimeDeployment.ps1` checks their target frameworks and explicit minimums, both package manifests, the MSIX packaging minimum and the EXE installer's OS restriction. Test projects without an explicit minimum inherit the target-framework version. The MSIX packaging SDK remains independently selected at 26100.

CI Artifact Tests downloads the fixed build output without checking out source. Its test assembly embeds the language catalog, source translations and UI/Core/Common mappings, then compares them with the actual Release resources, including the UI copy of Common. Script fixtures run separately inside workflow contracts; the project runner needs no source-only localization scripts or files.

For manual FP32/FP16 model measurements without application/UI startup, see [InferencePrecision](InferencePrecision/README.md). This separate headless probe uses actual Release native runtimes and does not replace project tests or installed acceptance.

`VirtualPaper.UIOperationTest` is a standalone, unpackaged WinUI executable that also serves as the test host. Component cases load production pages through project references. Application cases start an isolated, real Core process, which launches the real UI. Neither uses Sandbox or connects to a user's running VirtualPaper instance.

## Layout

```text
test/
  Run-Tests.ps1                      Complete local Release/installed acceptance
  Run-ProjectTests.ps1               One prebuilt project test job
  Run-InstallerTests.ps1             Real package install/open/UI/uninstall
  Run-UIOperationTests.ps1
  Summarize-TestResults.ps1          Validate raw reports and coverage
  VirtualPaper.InstallerTest/        Installation wizard and first-run probes
  VirtualPaper.UIOperationTest/
    App.xaml / App.xaml.cs          UI thread, case registration, JSON results
    Cases/
      Components/                   Production-page interaction tests
      Application/                  Real Core + UI tests, grouped by module
    Infrastructure/
      UiTestContext.cs              Page lifecycle, waits, UI Automation, temporary files
      AppProcessSession.cs          Processes, RPC readiness, UI restarts, shutdown
      ApplicationUi.cs              Cross-process control discovery and interaction
```

## Running the tests

Before the first .NET 8 → .NET 10 release, use a disposable Windows VM without either .NET 10 Desktop Runtime or ASP.NET Core Runtime to verify EXE prerequisite provisioning. Test fresh installation and an upgrade from the previous .NET 8 release, then start Core/UI and a Web preview; verify retained language, configuration and wallpaper data. Repeat with a failed/canceled prerequisite download: installation must not report success or replace the working previous version. On a VM without system .NET 10, also verify the self-contained MSIX startup path. Run the existing EXE/MSIX cross-version runners with two versioned artifacts and their matching test tools. Source contracts and a machine that already has .NET 10 do not establish these clean-machine results; never uninstall the developer's runtimes to simulate this check.

Run commands from the repository root. AI agents should start with [AGENTS.md](../AGENTS.md) and the [VirtualPaper testing skill](../.agents/skills/testing/SKILL.md). The skill explains test selection, process isolation, report interpretation and workflow gates.

| Goal | Entry point | Scope |
| --- | --- | --- |
| Complete local acceptance | `test/Run-Tests.ps1` | Fresh Release rebuild, parallel project tests, ISS/installer smoke and independent extended UI |
| Focused project regression | `test/Run-ProjectTests.ps1 -JobId <id>` | One project using existing Release output; no build |
| Real UI module or suite | `test/Run-UIOperationTests.ps1` | Builds the solution unless `-NoBuild`; runs component/application cases |
| Existing installer | `test/Run-InstallerTests.ps1 -InstallerPath <setup.exe>` | Required installer smoke: real install/reinstall, startup/normal exit, language/data retention and uninstall |
| MSIX payload | `test/Test-MsixPackage.ps1 -PackagePath <application.msix>` | Checks the archive; no installation/UI acceptance. See [MSIX packaging](../packaging/msix/README.md). |
| Complete MSIX acceptance | `test/Run-MsixTests.ps1` | Release rebuild, nine project jobs, signed test MSIX, installed first-run/extended UI/reinstall/profile retention/uninstall; administrator and unlocked desktop required |
| Workflow/script contracts | `.github/scripts/validate-test-workflow.ps1` | Isolated checks; no install or real UI |

Workflow contracts also validate project icons and activation declarations with `test/Test-ProjectFileAssociations.ps1`. Core tests cover `.vpd`/`.vpw` arguments, pending-request acknowledgement, subscription catch-up and isolated named-pipe forwarding. A secondary process forwards paths to the existing Core over a named pipe and then exits. A primary instance initializes its background services and shared context, then submits startup project paths directly to its local UI runner; a first run without paths still opens UI. UI startup and IPC notifications drain the same Core queue; project paths are not copied into UI startup arguments. UI logic tests cover ordering, close confirmation, failed projects and interrupted-open replay. Core retains unacknowledged requests in memory: normal closing hands pending requests to a replacement UI, while an unexpected exit gets one recovery attempt. A normal close without pending requests stays closed. Requests do not survive Core exit, and replay does not restore unsaved edits. `Test-MsixPackage.ps1` checks associations, menu parameters and icons inside the actual package. These checks do not replace installed Explorer activation and editor interaction acceptance.

Opening an existing project activates its tab without reloading the editor. UI logic tests cover equivalent paths, a removed source directory, successful/failed saves, cancelled/failed Save As and loader-resolved paths for both project types. Queue/coordinator tests also verify concurrent enqueues, failed RPC reads/acknowledgements, interrupted writes and subscription cleanup. Cold project startup shows the splash even for a returning user and keeps it until UI is visible; startup errors or a 30-second visibility timeout close it. Splash completion is separate from project opening and also handles first-run UI startup without projects.

Package localization checks validate each shell string against its language qualifier in the merged PRI. Contract fixtures reject swapped languages, missing/duplicate candidates, stale values and a wrong resource-map identity. The MSIX checker reuses one PRI dump for shell strings, embedded XAML and file paths, respecting the supplied MakePri tool.

`Application.ProjectActivation.StartForwardReuseAndReopen` exercises real project opening with Unicode/spaces in paths, a cold executable launch, splash cleanup after UI appears, same-instance forwarding, repeated image/Web tab activation, unsaved-edit preservation, UI reopening and an emptied workspace. Installed EXE runs use `-InstalledExe` and Windows Shell file associations, checking the installed command, icon and localized verb without replacing another application's default. Installed MSIX invokes its own `IAssocHandler` from the Windows Shell file-association list for cold and forwarded requests, selecting the package by AUMID without changing user defaults. A temporary `IPackageDebugSettings` environment and resume helper preserve process-test isolation without changing the package manifest; debugging is disabled immediately after activation. Release-output runs retain direct project arguments. Run it with `-Module ProjectActivation`; Standard and Extended both include it, and Extended requires the module.

For installed-package diagnosis, use `pwsh -NoProfile -File test/Run-MsixTests.ps1 -Mode Focused -Module ProjectActivation -PackageArtifact dist/msix/package.json`. It installs and removes only the selected test package and runs that application module. Its `Focused` report cannot satisfy `UI`, `Smoke` or `Full` acceptance; CI continues to require the complete UI suite.

MSIX has a separate complete local entry point. Run `pwsh -NoProfile -File test/Run-MsixTests.ps1` as administrator on an unlocked Windows desktop. It creates a unique test package identity and temporary signing certificate, rebuilds Release, runs all nine project jobs and script checks without skips, builds/checks the self-contained MSIX, and installs it for the current user. The existing extended UI suite runs against that installed package: shell AUMID activation → Core → production UI/players. Native package identity is asserted for Core/UI, including restarted UI. First-run automatic UI startup, real import, same-package reinstall, saved preferences/imported cards/built-in wallpaper preservation, a fresh profile and uninstall are mandatory. A separate profile is retained across reinstall; the extended suite keeps its own isolation. The runner removes only its own package and certificate, and retains raw reports/profiles under a new `TestResults/msix-acceptance-*` directory. Failed/absent/locked-desktop UI blocks success; forced process cleanup never counts as a normal exit. CI consumes the same package in independent Smoke and UI jobs on separate VMs; see the workflow guide for dual-channel gates.

For the complete Inno local acceptance used before merging, start PowerShell 7.2 or later **as administrator** and run:

```powershell
./test/Run-Tests.ps1
# Include the optional ML project integration tests as well:
./test/Run-Tests.ps1 -IncludeMLIntegration
```

This entry point rebuilds the full solution in **Release**, runs nine project jobs in parallel, compiles ISS, then runs mandatory installer smoke: English install/first launch → Chinese same-package reinstall → preserved/fresh-profile startup checks → uninstall. After smoke completes, an independent **Extended** UI suite runs against the Release output with its own Core/UI sessions. A failed local phase blocks subsequent phases; smoke always attempts uninstall after installation. Reports use a fresh `TestResults/local-acceptance-*` directory. Visual Studio MSBuild, .NET 10, Node.js and Inno Setup 6.7.1 are required; use `-InnoSetupCompiler <ISCC.exe>` for a nonstandard compiler location.

It refuses an existing Virtual Paper installation or Start menu shortcut. Remove a daily installation explicitly while preserving its data, or use a clean Windows test machine. Installation and uninstallation change the OS uninstall registration and shortcuts; UI cases still exclude startup registration, session locking and other persistent system-setting writes. Without a desktop, independent UI is explicitly skipped, but smoke cannot pass because its required startup/profile checks did not run.

`-IncludeMLIntegration` selects the regular ML project's optional integration category. It does not control the independent UI suite: complete local acceptance always requests **Extended**, including real inference and depth rendering. That suite requires its model files even when the switch is omitted.

The complete flow is:

```mermaid
flowchart LR
    A[Workflow contracts] --> B[Release rebuild]
    B --> C[9 parallel project jobs]
    C --> D[ISS package]
    D --> E[English install and first launch]
    E --> R[Chinese reinstall and profile checks]
    R --> U[Uninstall - smoke complete]
    U --> F[Independent extended UI suite]
    F --> G[Summary]
```

Failures block later local phases; installation cleanup still runs. Local runners use the working tree and remain sequential around real UI. CI freezes the PR/versioned source, then starts selected packaging and all nine shared project jobs in parallel after the Release build. Selected packages feed `Packages Ready`, and the nine project outcomes feed `Tests Passed`. Each EXE/MSIX acceptance call waits for its own package and Tests Passed, then starts independent Smoke and UI Acceptance jobs without waiting for the other package: four parallel hosted Windows VMs, each with its own installation/uninstall and profile. Project tests and smoke must pass without skips; only extended UI runs are non-blocking when their required reports are uploaded. Local testing does not set PR status or synchronize versions. See the [workflow guide](../.github/workflows/README.md).

Installer runtime profiles use short, isolated temporary paths to stay within Inno Setup 6 path limits. They are copied to the installer report's `.artifacts/profiles` directory after acceptance, then removed from the temporary location.

Use `-ResultsRoot <new-directory>` to choose the complete run's report root. It contains `build.log`, `workflow-contracts.log`, nine `test-*.log` files, `installer-build.log`, `installer-smoke.log`, `ui-acceptance.log`, the fresh `installer-package`, and raw `test-results-*` reports. Failed reports are retained. To validate a completed run with the release no-skip gate:

```powershell
./test/Summarize-TestResults.ps1 -Root '<result-directory>' -RequireFullAcceptance
```

This checks existing evidence; it does not run omitted tests or prepare a release. A desktop skip or skipped selected project test fails this stricter gate.

### Focused project tests

After building the complete Release solution with Visual Studio MSBuild, use a fresh report directory:

```powershell
msbuild src/VirtualPaper.sln /t:Build /p:Configuration=Release '/p:Platform=Any CPU' /restore /m
./test/Run-ProjectTests.ps1 -JobId test-core -ResultsDirectory "TestResults/core-review-$([guid]::NewGuid().ToString('N'))"
```

Use Developer PowerShell so `msbuild` is available. The solution's platform mapping must be preserved; standalone host builds with a different architecture can leave mismatched dependency copies.

Application plugins share output directories across configurations. Before returning to VS debugging after a Release/MSIX run, rebuild the complete Debug solution. An incremental build can leave a Release `resources.pri` beside Debug UI assemblies:

```powershell
msbuild src/VirtualPaper.sln /t:Rebuild /p:Configuration=Debug '/p:Platform=Any CPU' /m
```

| Job ID | Project |
| --- | --- |
| `test-artifacts` | `VirtualPaper.ReleaseBuildData.Test` |
| `test-core` | `VirtualPaper.Core.Test` |
| `test-screensaver` | `VirtualPaper.ScreenSaver.Test` |
| `test-ui-logic` | `VirtualPaper.UI.Test` |
| `test-images` | `StaticImg.Test` |
| `test-web-backdrop` | `WebBackdrop.Test` |
| `test-ui-components` | `VirtualPaper.UIComponent.Test` |
| `test-ml` | `VirtualPaper.ML.Test` |
| `test-shader` | `VirtualPaper.Shader.Test` |

`Get-ProjectTestSpecs` in `TestReportSupport.ps1` is the authoritative job/report mapping. CI and complete local acceptance also run `node .github/scripts/test-atmosphere.cjs` and `node .github/scripts/test-depth-player.cjs` alongside UI logic tests. A focused project run does not invoke those two script checks.

`test-atmosphere.cjs` also runs `test-player-content.cjs` against the shipped default player scripts. Its dependency-free DOM fixture checks image decode/video first-frame/iframe document readiness, correlated startup/update results, loading errors and timeouts, old-content retention, cancellation and superseded loads, playback/mute/effect preservation, completed transitions and cleanup after 200 rapid mixed-type switches. Core cases in `WallpaperControl_ModeTests.Reuse`, `UpdateReady` and `PlayerWebRuntimeTests` verify all compatible image/video/Web pairs in all three arrangements, 3D page boundaries, parallel readiness waits, partial failures, missing displays, cancellation, resource URL containment and legacy IPC. `test-depth-player.cjs` also verifies 3D texture readiness and first-frame receipts, paused startup, texture/renderer failures, timeouts, cancellation, stale callbacks and bounded timer/GPU-object cleanup across repeated switches. The existing real UI case `Application.WallpaperLibrary.BuiltInsApplyRenderAndClose` additionally switches the full built-in collection without closing the player, verifies a stable PID across compatible types and checks both nonblank and advancing frames. `WpPlayerWebLifetimeTests` covers disposal before process startup, pending wait completion and rejection of restart. Script/Core checks are headless; actual browser decoding and visual smoothness require real UI acceptance.

`test-atmosphere.cjs` also invokes `test-time-perception.cjs`. It checks the actual four-phase time interpolation, sunrise/sunset targets, continuous transitions, short daylight windows, zero-duration transitions, bounded hue and white-balance adjustments, legacy configurations, preserved user filters, single SVG filter reuse, next-day timing and interval replacement/cleanup. Disabling the effect must restore the user's filter. Both player hosts must send identical defaults. These script assertions run independently of real desktop acceptance.

### Focused real UI tests

The focused UI runner below is for module development; it does not replace installed-package acceptance:

Use PowerShell 7.2 or later on a Windows desktop with a graphical session:

```powershell
./test/Run-UIOperationTests.ps1 -Configuration Release
# Full regression: also run real inference, repeated UI lifecycles and 3D rendering.
./test/Run-UIOperationTests.ps1 -Configuration Release -Suite Extended
# Run one application module. The default suite excludes opt-in integration cases.
./test/Run-UIOperationTests.ps1 -Configuration Release -Module WallpaperLibrary
# Select one exact application case without repeating its entire module:
./test/Run-UIOperationTests.ps1 -Configuration Release -NoBuild -Module WallpaperLibrary.ImportMultipleFormatsAndReopen
# Component groups or exact case names also work:
./test/Run-UIOperationTests.ps1 -Configuration Release -NoBuild -Module Localization
# Requires an existing Real-ESRGAN model in the installation; no automatic download.
./test/Run-UIOperationTests.ps1 -Configuration Release -Module ModelInference -TimeoutSeconds 900
```

The runner builds the full solution with Visual Studio MSBuild before starting the tests. Use `-NoBuild` when the binaries are ready. Core is loaded from `src/VirtualPaper/bin/<Configuration>/net10.0-windows10.0.19041.0` by default. Use `-CoreExe` to select another complete build, including its production UI plugin.

Use `-ReportPath` to specify a new JSON report path; the default is in the system temporary directory. Existing report or artifact paths are rejected to prevent stale results from being reused. The runner checks the exit code, expected case count, and report completeness. Failures throw an error; a timeout terminates the host and child processes started by this run. **Do not run this WinUI executable with `dotnet test`.**

The default overall timeout is 180 seconds, or 900 seconds for `-Suite Extended`. Set `-TimeoutSeconds` to a value from 30 to 900 as needed. The report's adjacent `.artifacts` directory retains isolated settings and Core/UI logs; temporary runtime directories are cleaned up.

An adjacent `.progress.log` records each case's start and end, so a native host crash can be located even before the final JSON report exists. This diagnostic log is not a passing report.

The depth-rendering case also loads a deliberately missing depth texture through the real player update path, waits for the transition to finish, checks the sharp-image fallback and restores the valid texture. Only that named missing-file resource error is expected; every other runtime error still fails. Layout checks use the actual connected displays and the production settings/restart path for Duplicate, Expand and Per. Shared-layout screenshot RPC samples the first player; target counts are checked separately. Effect-option component cases cover German, French and Russian at 480 pixels in both themes.

`Library.Information.ReplaceTagsAndReopen` repeatedly replaces, clears and restores the production information page's tags, including long mixed-script text, light/dark themes and wide/narrow windows. It checks live realized content, wrapping bounds and reopening, alongside the application's open-details/preview refresh case.

The standard suite runs the regular component and application cases; the current inventory is in `VirtualPaper.UIOperationTest/App.xaml.cs`. Prepared 3D playback needs the bundled Depth Anything model to validate its cache key, without running inference. The extended suite adds real model inference and queue cancellation, CPU/GPU device choices and style enhancement, 1× video interpolation to 60 FPS with comparison playback and normal result preview, 12 generations of UI open/close and screen-saver page notifications, and depth inference with rendered-frame pause/resume checks. Its Real-ESRGAN, RIFE, AdaIN (including external weights) and Depth Anything models must already be installed; missing models fail acceptance rather than silently reducing coverage. The video case checks output dimensions/FPS, the larger comparison dialog, seeking, result-audio controls, reopening, source preservation and file release after normal exit. Grouped native source pickers use real pointer clicks so a synchronous UIA Invoke cannot block waiting for the modal dialog to close. CI runs this extended suite. Real idle screen-saver testing is still opt-in; session locking and registry modifications remain excluded.

### Machines without a usable desktop

Before building or launching test processes, a read-only preflight checks the Windows interactive session, access to the current input desktop, physical or virtual display bounds, and the Explorer desktop required for wallpaper acceptance.

An unsuitable environment produces a report with `Status: Skipped`, `Passed: false`, `ExpectedCount: 0`, and a reason, then exits with code 0. Reasons include `WindowsRequired`, `NoInteractiveDesktop`, `NoDisplay`, and `NoDesktopShell`. Details are saved to `.artifacts/environment.json`.

Independent UI can be skipped when no suitable desktop is available, and summaries report it explicitly. CI smoke rejects skips; uploaded extended UI skips remain non-blocking and explicitly reported; strict local acceptance also rejects failures, timeouts and missing reports. Desktop detection does not modify the session, registry or display configuration.

## Default coverage

Line coverage is displayed by **product module**, not by the test project that loaded it. The eight regular project reports are merged by normalized source path and line number: a line is covered when any report hits it, and repeated classes/methods or dependent assemblies do not add duplicate lines. Local, MSIX and CI summaries use the same merger; each project must still supply exactly one valid canonical coverage report. This describes instrumented product source only, not all repository files or a percentage of tested features. Real UI acceptance, PowerShell/JavaScript contracts, GPU shader execution and uncollected processes remain separate evidence. Existing instrumentation exclusions are unchanged.

Headless rendering tests draw supported effects into software Win2D targets, verify pixel results and preserve source bitmaps. Image-editor tests also resize multiple layers at 96/144/192 DPI, spill undo snapshots to disk and verify exact pixels after undo/redo. Web property-panel tests check real file metadata and transitions between text/image/unsupported files, folders and empty selections. Navigation payload tests preserve session identity and context while merging/projecting parameters. These tests do not activate an application window.

Image command tests additionally cover region snapshots, overlapping selection moves and layer rebuilds, including disk replay, removed/replaced targets and missing undo files. Fill tests compare connected regions against an independent four-neighbor reference, preserve holes in undo data, check premultiplied transparency against native drawing, round-trip multi-chunk compressed payloads, and reject stale requests after supersession, cancellation, disposal or layer changes. They exercise computation and commit eligibility without synthesizing pointer input; actual tool gestures remain in the UI layer. `PanelMessageCenterTests` check panel/type isolation, handler failures, in-flight unregistering, subscription changes during publishing and concurrent delivery. Web file-enumeration tests use owned temporary directories to check exclusions, limits, cancellation, disappearing/unreadable directories and junction skipping; permission changes are restored before cleanup.

Additional persistence tests synchronize Web wallpaper information with its manifest while retaining media paths and extension fields, and cover missing/corrupt/locked manifests and retry. Basic metadata commits before the Web manifest; these tests do not imply a transaction across both files. Settings-client tests use an isolated named-pipe server and real files for application rules, layout reloads, recent-project ordering/deduplication, restart retention and RPC write failures. Web save/copy tests verify exact UTF-8/BOM/UTF-16 bytes, unchanged sources and unsaved content after failures. Markdown tests check HTML escaping, code-block closure and extension classification. Weak-cache tests check actual collection, replacement, concurrent access and expiration without waiting for timer intervals. Drawing tests call the production protected rendering stages on software Win2D targets, compare native pixels and undo/redo, and cover continuous strokes, bounded long-stroke caches, erasing and buffer lifetime; they do not simulate pointer gestures.

`GrpcClientLifecycleTests` uses isolated named-pipe servers to check disposal before subscription startup, while waiting for messages, during notifications and from a notification handler. Every established subscription must receive server-side cancellation, and a handler's semaphore remains alive until that handler exits. `SubscriptionStreamTests` checks local cancellation without forwarding its token into the transport queue, cancellation/completion races and transport failures. These are headless client-lifecycle tests.

Monitor-client tests also cover initialization and both refresh streams without a primary display. `WpSettingsViewModelTests` checks empty shared-layout targets, reconnection, safe close/adjust actions without a selection, and closing the original display when selection changes during an RPC wait.

### Downloads and plugin replacement

Core tests use an isolated loopback HTTP server for single/batch download bytes and progress, HTTP failures, pause/resume, cancellation followed by reuse, checksum responses and dependency-container disposal. Batch tests also cover preparation before downloaders are registered, pre-cancelled requests, cancellation while paused, early progress-enumerator disposal and initialization failures without a completion event; tests check that file handles are released before returning. Plugin installation tests use a separate application directory, real ZIP files and SHA256 verification. They check successful replacement, verification failure, partial backup failure, rollback after a partial replacement or manifest update, newly added/removed plugins, retained backups after failed recovery, cancellation and cleanup failures after commit. Assertions compare original file contents and manifests; plugin process control is mocked, and no installed application or real UI is touched.

### Image project persistence

Image project tests use offscreen Win2D canvases to verify multi-layer VPD save/reopen, pixel bytes, visibility/order, selected-layer and palette data, v1 encoding preservation and v2 upgrades. They exercise incremental business/layer saves, locked destinations, unchanged originals/caches and staging cleanup, recovered layers saved to a new file, and preserving the unsaved state after a failed write. Layer deletion and rotation are undone/redone and then saved/reopened. No editor window or file picker is opened.

### Task execution and Web file workflows

Headless UI-logic tests run the production style-transfer and super-resolution queues with controlled model engines and real image outputs. They check concurrency limits, queued/running cancellation, disposal, failure cleanup and successful work after a failure. Enhancement tasks validate source files, target limits and image headers/video information before acquiring either model. Cases cover missing/corrupt inputs, oversized image/video targets, metadata failure and cancellation during validation, asserting no model acquisition/loading and returned concurrency permits. Pipeline and native multi-audio tests additionally verify reuse of the task's validated video information. They do not establish real model quality or hardware compatibility. Web tests exercise actual file/directory copy and move, collisions, interrupted imports, manifest/tree synchronization and locked recovery followed by retry. A loopback preview server is tested through real HTTP and WebSocket clients for file responses, request failures, live-reload notifications, stop and restart; no browser or foreground window is opened.

Style-transfer tests cover per-task strength/color options and their reset, zero-strength byte-preserving output without loading models, and mandatory enhancement back to the original dimensions after style transfer, including small inputs and explicit CPU selection. Read-only inputs remain unchanged and their copied results can be cleaned up; corrupt enhancement output is removed without blocking later tasks. ML tests verify original-size output, original chroma and exact 8/16-bit alpha restoration, format selection, EXIF orientation and cancellation/failure before output. Output tests inspect JPEG/PNG/WebP/BMP/TIFF file headers, lossless pixels and alpha compatibility; 16-bit alpha falls back to PNG when WebP is requested. These checks exercise the output helper without expanding the AI input picker's format list. Task parameter summaries are checked against submitted values after the form resets and after language changes. Double-clicking a style-library card selects it and closes its flyout without submitting a task. The optional `StyleTransferPipelineIntegrationTests` use the bundled CPU AdaIN and Real-ESRGAN models to verify strength changes and the combined enhancement/output path; missing weights are reported as skipped and fail strict no-skip validation.

Video enhancement accepts MP4, M4V, MOV, MKV, AVI, WMV, ASF, 3GP and 3G2 through the existing queue. The bundled FFprobe/FFmpeg tools read metadata and decode the main video track; 8-bit SDR is supported, while HDR/high-bit-depth inputs are rejected. The pipeline enhances/interpolates frames in memory, encodes directly into a single temporary container, copies all other source tracks/chapters/metadata, validates the result, then moves it to a new final path. No per-frame PNGs, silent intermediate video or format-conversion copy are produced. NVENC, Media Foundation hardware and x264/x265 software encoding share one implementation. Global hardware permission is independent of the AI GPU choice; disabling it uses software encoding without reducing size/FPS. Native tests do not establish real-time AI speed or support on every device.

Video limits remain 8192 pixels per edge and 147,456 padded 16x16 blocks. Odd targets replicate the final row/column for even encoding dimensions. Larger HEVC outputs require MP4/M4V, MOV or MKV. Frame rates are source/24/30/60; lowering FPS avoids unnecessary inference, and raising FPS optionally uses RIFE. Variable-rate input is normalized to the reported frame rate. Images keep the separate 100 MP/32768-edge limit. Preflight checks native encoder availability without inference and cancels stale checks; high-resolution CPU inference shows a non-blocking time hint. Video result playback can use the associated player; library import keeps its existing format support. Picker filters separate All supported files, Images and Videos; the first action row contains Preview, Compare and Import, with Save/Delete below; labels wrap within the buttons.

Enhancement tasks use plain list rows with a 96×64 source thumbnail on the left. Images use system thumbnails; videos load the first frame asynchronously even before enhancement completes. Unloading or rebinding a row cancels its thumbnail request and releases its image reference. Image comparison retains the manual divider and 2048-pixel preview limit. Video comparison opens the original and result files directly with two MediaPlayers sharing a MediaTimelineController for play/pause/seek; only result audio is enabled by default. Closing detaches both elements and releases the players, media sources and events. Unsupported playback shows a localized message and retains the associated-player action. No comparison PNG sidecars are generated. Headless tests cover direct media paths, missing files, result replacement, dialog guards/retry, first-frame validation before model acquisition, native 24/60 FPS shared transport, result-only audio, unreadable media, close-during-load and file-handle release; they do not verify visual clipping or decoded picture quality.

High-scale tests cover GPU-gated 8× selection, returning to 4× when GPU is unchecked, task/form reset, overflow and output-size limits. The shared pipeline uses a 2× intermediate followed by a 4× model pass for 8×, avoiding a full 16× intermediate. Its tests verify both model calls, unchanged sources and intermediate cleanup after cancellation or second-stage failure. Outputs are limited to 100 million pixels and 32768 pixels on either axis. An optional integration test runs both passes with the bundled CPU model to cover the fallback path; the native video integration cases also verify 8× frame processing with a controlled model.

`VideoEnhancementPipelineTests` and `VideoEncoderSelectorTests` cover backend selection, fresh readers on explicit unsupported results, global encoding policy, incomplete frame consumption, invalid final results, cancellation/failure cleanup and existing-file protection. `VideoResolutionInfoTests` reject missing tracks, changed codecs/languages/default flags, frame counts, timing, color metadata and chapters. Optional ML Integration includes actual common containers, multiple audio tracks, subtitles, attachments, chapters, metadata, source preservation, Unicode paths, thumbnails, cancellation, failure/retry and concurrent output creation. `FfmpegVideoEncoderTests` exercise CPU x264/x265 with hardware disabled, actual 4K/60 and 8K/60, fractional FPS, color/orientation and process/file release. `ImageSuperResolutionTests` verify multi-stage lifetime and equivalent memory/file inference. `FfmpegToolsTests` cover container selection, corrupt input, bounded diagnostics and child-process cancellation. Missing native dependencies fail explicitly selected integration tests.

Scale 1× skips the super-resolution model: images retain their original bytes/alpha, while videos can change FPS and optionally interpolate at the original size. Quality Restore still enhances at the source size. Headless tests verify separate model acquisition, unchanged read-only inputs, writable temporary outputs and recovery after interpolation-model acquisition failure. Task timing excludes queue waits, records actual elapsed time, and estimates video throughput from the second distinct progress sample so the first-frame cold start is not extrapolated across the full video. Remaining, elapsed and final durations use localized hours/minutes/seconds; clocks exist only for loaded, processing rows and stop on completion, unload or rebinding.

### Live language changes

Source translations live only in `localization/Strings`; the normal solution build generates UI/Core/Common resources from the shared language catalog and mappings. Artifact tests use embedded source and mapping snapshots to validate every catalog locale's packaged generated keys and values without relying on resource comments. See [localization resources](../localization/README.md) for editing and standalone generation/check commands.

`Localization.LiveText.RefreshAndPreserveState` traverses every catalog language on production controls, then restores English. Expected text comes from the requested locale's resources rather than the current localizer. It checks brush labels, preset style names, unnamed-style prompts, queued task labels and window titles, while preserving brush settings, selected styles, input paths and custom names. `Application.GeneralSettings.SaveLanguageThemeAndReopen` additionally verifies all catalog choices through the actual settings UI, Core RPC, saved JSON, unchanged UI process, full navigation tooltips and reopening with an additional language.

`Localization.LongText.IntelligentLayouts` exercises production introduction pages, both task forms and completed-task cards at wide/narrow widths in German, French and Russian, in light/dark themes. Assertions cover image aspect ratio, relative image/text positions, stacked forms, control bounds, action hit areas and untrimmed text. Style-transfer actions share one row; enhancement has three primary actions above Save/Delete. The owned host window is resized and restored.

The real intelligent configuration case also checks the production overlay/footer at both widths in those three languages. The existing extended inference case opens the real close reminder for its completed temporary result in each language, checks the reminder label and checkbox/command bounds, cancels closing without losing the session, then restores English. This reuses one real inference run.

For desktop layout review, also switch to German, French and Russian and resize the window, including at increased display/text scaling. Check sidebar captions, both introduction pages and intelligent-task forms, the style gallery, task actions and the close reminder. Keep the sidebar compact with readable captions and full-label tooltips. Introduction previews must keep their aspect ratio, with image/text side by side on wide pages and centered vertically on narrow pages. Task metadata, status and actions must remain in one row; long file paths use an ellipsis as the window narrows instead of moving the action buttons below. Long labels must wrap, narrow task forms must stack, and the form body must scroll while its command buttons remain visible. Run this desktop review when foreground use is authorized.

### Component effects

`GeneralEffect.RImage.EditRestoreSaveAndReopen` and `GeneralEffect.RImage3D.EditRestoreSaveAndReopen` cover ordinary and depth images:

1. Navigate to the production `GeneralEffect` page in a real WinUI window and check the appropriate effect groups.
2. Expand options with UI Automation ExpandCollapse, change loaded sliders with RangeValue, and check event delivery.
3. Invoke Restore, repeating five cycles to check values, control counts, and page attachment.
4. Save and verify the actual JSON and apply callback. Recreate the page, expand the options, and check that saved values are displayed.

### Navigation settings

`Application.NavigationSettings.SaveAndReopen`:

1. Start real `VirtualPaper.exe` and wait for readiness through a settings RPC with a timeout.
2. Use production ShowUI RPC to launch `VirtualPaper.UI.exe`, accepting only a direct child of this Core.
3. Navigate to General through cross-process UI Automation and disable interface animations without calling the ViewModel or SetSettings directly.
4. Independently check the backend RPC and persisted JSON.
5. Close UI normally, ask Core to start another UI process, and check that the switch remains off.
6. Close UI and Core normally and check exit codes. Record PIDs, persisted values, and shutdown results.

Reopening waits for the real window to become ready. If the OS reports process exit before Core finishes its exit callback, the runner makes bounded retries of the idempotent ShowUI command. `ShowUiRequests` records these attempts; an RPC response alone does not mean the window is ready.

The same case verifies the explicit ArcExpander adapter with the native WinUI template: no template interception on enabled startup/reload, immediate expand/collapse when disabled, reuse of the visible static arrow, restoring template and shared-flyout defaults, disabling during expansion, and unload/reload cleanup without restarting the animated chevron during unload. Headless tests cover the app/system preference combinations, immediate policy changes without changing the hardware preference, interface subscription initialization/disposal/reload, and cleanup after an initial controller failure. The existing JSON/protobuf field name remains `NavigationAnimationsEnabled` for compatibility.

The comparison-slider checks cover automatic startup after a zero-width first layout, animation-policy off/on, unload/reload, and keeping manual comparison stationary after resize. The enhancement introduction explicitly opts out of interface animation settings: its content demonstration keeps playing without changing the global preference, and unloading still stops it.

### Performance settings

The main-interface hardware acceleration preference is covered by JSON/protobuf compatibility tests, real named-pipe settings save/reload/restart tests, and headless checks of the immutable UI startup policy and GPU/software WebView2 profile separation. Older clients that omit the optional field must preserve a saved disabled preference. Changing it saves the preference and shows a restart notice without restarting UI or changing the active policy. UI WebViews use dedicated profiles; desktop players and screen savers retain their existing profiles. Headless ML tests cover a real self-authored Identity model, model-scoped GPU failure caching, one CPU retry, cancellation, concurrent CPU operations, serialized accelerated operations and disposal. GPU faults in these regular tests are injected into CPU sessions; they do not establish physical GPU compatibility. Task-state tests check hidden CPU-only status, stage subscription cleanup and retained fallback history. Artifact tests require the shipped ONNX Runtime and DirectML DLLs. `-IncludeMLIntegration` additionally runs all three real models with acceleration off/on, validates readable output and original input bytes, and records the actual backend; a supported CPU fallback is valid on machines without a usable GPU. Native operator runtime failures also exercise CPU retry. The verified bundled AdaIN graph / native ORT 1.20.0 or 1.23.2 combination selects CPU before inference, avoiding a known DirectML Reshape failure; other graphs/runtime versions retain GPU attempts when GPU is preferred. Tests verify this compatibility boundary and CPU concurrency; selecting CPU for compatibility is not reported as a GPU fault. Depth tests count file bytes read to verify model-hash reuse, metadata/path invalidation, bounded cache size and failure/cancellation recovery; UI logic tests verify factory ownership, independent lifetimes and collection of disposed depth instances while the root container remains alive. Automatic-profile tests cover the global permission, per-model CPU/GPU preference, compatibility and failure-reason matrix. Session tests verify reuse without per-image backend recreation; CPU preference/compatibility preserve concurrency. Real integration rows run the UI defaults (depth/style CPU, super-resolution GPU preferred) alongside explicit device preferences. Task-state tests distinguish CPU processing from fault fallback, accumulate CPU + GPU across stages, and prevent an initial stale snapshot from overwriting a newer notification. Task GPU choices use the existing model precision; no processing tiers are exposed.

Main-UI Win2D drawing uses one startup-selected device for canvas controls, layer bitmaps, brushes and export. Acceleration off forces software rendering; recognized hardware-device creation failures retry software once. Device-loss notifications invalidate active sessions without rebuilding blank layers or saving them; new projects use software rendering for the rest of the UI process. Brush caches belong to their project. Image-project tests check device selection/reuse, fallback boundaries, software pixel output, per-project brush lifetimes, rejected layer writes after injected loss notifications, saved-project byte preservation, and safe export cancellation/commit failure. These are headless tests, not physical GPU-disconnection or Win2D control recovery acceptance. Clones adopt a single copied render target; full-layer snapshots use DIP dimensions at the original DPI. Image regressions verify independent pixels and background metadata at 72/96/120/144/192/300 DPI, successful/failed VPD loading, effect commit/undo/redo/cancel, failed commits without undo records, and loss notifications before/during effect operations. Failed initialization keeps both page interaction and editor commands disabled.

`Application.PerformanceSettings.SaveAndReopen` checks seven settings: playback policies for fullscreen, focus, battery, power saving, and Remote Desktop; multi-monitor detection; and desktop-only audio. The animation and hardware-acceleration controls live in General, below automatic startup. Their real UI coverage is described below.

Each real control is changed, confirmed through Core RPC and persisted JSON, and checked again after reopening UI. This tests settings persistence, not simulated battery/RDP states or actual wallpaper pause/mute behavior.

### Hardware acceleration

Headless super-resolution regressions check that horizontal, vertical and two-dimensional tile regions cover every pixel exactly once, including short tails around the 480-pixel step. A self-authored Identity ONNX graph checks patterned output pixels, unchanged inputs and repeatability without loading the bundled large model.

The standard suite includes three `Application.HardwareAcceleration` cases:

- `StartupPolicyAndOptions`: use the real General-settings toggle and Core JSON/RPC to switch on → pending off → restarted off → pending on → restarted on. The current UI retains its startup policy until a normal restart. Reverting a pending preference must clear the restart notice. Both AI forms check GPU-option visibility, recommended defaults, explicit CPU selection and reset after cancel/reopen; style transfer itself remains CPU-only. The independent animation preference must survive hardware-mode changes and must not itself require a restart.
- `SoftwareDrawingSaveReopenAndExport`: run the existing image-editor rotation, save/reopen and pixel-checked PNG export with acceleration disabled in the isolated startup settings.
- `SoftwareWebEditSaveReopenAndExport`: run the existing Web-editor edit, save/reopen, Save As and export flow with acceleration disabled. Both enabled and disabled Web-editor cases inspect WebView2 browser arguments under the isolated test profile, verify the mode-specific profile root, and require `--disable-gpu` for software mode. Shared WebView browser processes are identified by that owned profile, not by a potentially stale UI-parent PID.

Extended adds `DeviceChoiceAndEnhancement`: submit real CPU and GPU-requested super-resolution tasks, then style transfer with GPU-requested enhancement; export readable results, check dimensions and unchanged source hashes, remove the exported tasks and exit normally. Task rows show the submitted parameters. Actual backend observations are read from each row’s automation status and must agree with the choices. `DeviceChoiceResults` records the actual label, `GpuCompletedWithoutFallback` and `CpuFallbackObserved`; a successful CPU fallback verifies the supported fallback behavior, **not** successful GPU execution. No physical GPU removal or device-loss injection is performed. Queue/running cancellation remains in `ModelInference`, explicitly using the hardware-disabled CPU path so a fast GPU cannot invalidate its queue timing assumptions.

```powershell
# Startup policy/forms only; no model inference:
./test/Run-UIOperationTests.ps1 -Configuration Release -Module HardwareAcceleration.StartupPolicyAndOptions
# Complete module, including the real installed models:
./test/Run-UIOperationTests.ps1 -Configuration Release -Module HardwareAcceleration -TimeoutSeconds 900
```

These commands operate the real desktop; run them when foreground use is authorized. Software-editor cases verify working rendered/exported content under the disabled startup policy, not the internal adapter identity. Existing unit tests retain deterministic device-failure and fallback coverage. Installed EXE/MSIX extended acceptance requires all four hardware-acceleration cases and rejects reports that omit any of them, including reports with otherwise consistent counts and outcomes.

### Main navigation

The main Back button, Alt+Left and the window's native browser-back command share one navigation entry. Only the four main sections enter history; in-page tabs do not. `MainNavigationHistoryTests` cover initial/repeated selections, reverse order, navigation after Back, stale destinations, failed/uncommitted navigation, the 64-entry bound, text-editing modifier exclusions and mouse/keyboard command flags. History retains only page types and uses the existing page/workspace lifecycle.

Main-page types are assigned to native `NavigationViewItem.Tag` properties once; selection and sidebar synchronization share that mapping. Navigation calls are serialized on the UI thread; reentrant requests replace one pending slot, retaining only the latest request. `MainNavigationRequestsTests` cover scheduling once per batch, replacement with the original/active page, deferred native Back versus later selections, synchronous project navigation replacing a queued Back from another/current page, resolving Back after an active navigation commits, coalesced repeated Back, failure recovery, invalid requests and shutdown before/during execution. Project opening submits its target synchronously before accessing the editor workspace, even when Projects is already selected. These headless checks cover request/history state, not animation completion or native input delivery.

`Application.GeneralSettings.SaveLanguageThemeAndReopen` also checks the initial disabled Back button, sidebar synchronization and history exhaustion using the real Back button, Alt+Left and an owned-window XButton1 click. Its legal-document checks send a native Back command to the owned window while a dialog is open and require the dialog and underlying section to remain unchanged. These input assertions require a real desktop; headless policy/history tests do not prove native input delivery. Closing the window removes the key handler and disposes its native message monitor. No global input hook is installed.

### Wallpaper library

`Application.WallpaperLibrary.OrganizeAndReopen` imports two real images, checks context-menu favorite changes against the card and persisted state, commits author/tag tokens with Enter, saves pending tag text, and checks title/description, stable default order, combined favorite/tag filters, search and UI reopening. Media hashes must remain unchanged. `Application.EffectPresetManager.CreateCopyDeleteAndReopen` opens the production manager and checks built-in protection, untouched versus dirty drafts, creation/default parameters, an independent copy, delete cancellation/confirmation, discarded edits on close and saved entries after reopening.

`Application.WallpaperLibrary.ImportApplyCloseDelete`:

1. Import an isolated PNG through the actual Add button and system picker. Check metadata, thumbnail, and the source hash.
   Reopen a format-18 absolute-path fixture, invoke the real context-menu Update action, and verify format 19, relative stored paths, the same UID and unchanged source pixels.
2. Search for a nonmatch and clear the search to restore the entry. An ordinary image may initially have an empty title, so this does not validate nonempty-title matching.
3. Focus the card, open its production menu with Shift+F10, cancel deletion and check that files remain, then apply it as an ordinary image.
4. Check layout JSON, the PlayerWeb PID directly created by Core, and the player's actual WorkerW parent window.
5. Reopen UI and check that the entry persists. Close the wallpaper through display controls and check the empty layout and player exit.
6. Confirm deletion, check removal from disk and the list, and reopen UI to verify the empty library. The source PNG must remain unchanged.

Card containers expose an AutomationId based on wallpaper UID. Keyboard and mouse menus use the same production handler. Native input is restricted to owned test windows; any temporary topmost state is restored. Other desktop applications are not closed.

The real picker must submit successfully; storage services are not replaced. Menu lookup failures retain an owned-window screenshot in the artifacts. Cleanup waits for WebView2 to release delayed cache handles. Desktop mounting and shutdown assertions alone do not establish 3D rendering quality or pause correctness; the Rendering module covers those separately.

`Application.WallpaperLibrary.ImportMultipleFormatsAndReopen` selects the collection's image, GIF, video and Web-archive inputs in **one real native picker submission**, using actual Shell row multi-selection. It verifies every imported file/thumbnail, unique identities, all media types, unchanged input hashes, and every card after reopening UI.

`Application.WallpaperLibrary.BuiltInsApplyRenderAndClose` arranges the prepared collection in an isolated built-in library before Core starts. It discovers every card through the real library, applies each item, checks WorkerW attachment and a nonblank player screenshot, and requires changing rendered pixels for GIF/video/Web. The display close action must clear the layout and stop its owned player process; the player implementation intentionally terminates that process. It also applies a prepared image as 3D and checks that its depth cache is preserved. These arranged files do not prove ISS deployment; the independent mandatory smoke checks that separately.

The original single-image import/update/delete case and real depth-inference/pause/resume case remain: prepared content cannot substitute for those distinct paths. Playback checks reuse the existing picker, wallpaper and screenshot helpers.

Library organization logic is covered separately by `WallpaperOrganizationTests`, `WpSettingsViewModelTests` and `LibraryContentsViewModelTests`: full-index search across title/description/author/source and personal tags, combined favorites/type/tag filters, deterministic sorting before paging, skipped missing metadata and stale-query rejection. Tag filtering matches typed substrings after a short input delay (case-insensitive, ignoring surrounding whitespace), with suggestions from existing source and personal tags; selecting a suggestion is optional. Tests cover partial input, empty/no matches and inventory refresh without replacing the input. Preferences live in `wallpaper_library.json` under the application data directory, keyed by wallpaper UID. Tests check batch tag updates, concurrent writes, failed-save rollback, corrupt-file preservation, restart, built-in metadata refresh and library relocation without changing wallpaper metadata. Multi-selection operates on loaded cards.

Single-wallpaper editing uses an **Edit info** dialog for title, description, author and personal tags. Included wallpaper tags are read-only; favorites remain on cards and menus and are never overwritten by saving the form. Multi-selection retains batch tag operations. Context menus explicitly capture their target(s) before opening. Favorites actions are available only when they can change a target, using the same persisted state as card markers. Logic tests cover selected/unselected context targets, uniform/mixed favorites, saved metadata becoming searchable, preservation of included tags and current favorites, unchanged metadata for personal-tag-only edits, metadata-write failure, and retry after a preference-write failure. Metadata and preferences are separate saves: if the second fails, the first remains saved and searchable.

Author and personal-tag fields add removable items with Enter. `WallpaperInfoTokensTests` covers existing semicolon lists, empty/duplicate input, removal, pasted tags, commas within author names, and pending input included when saving/retrying. The metadata save test also checks multiple persisted authors and author search. The editor uses the dialog's existing scroll area instead of nesting another scroll viewer.

Library input queries wait 180 ms to coalesce typing; superseded queries leave the current cards intact and never query the index. Paging reuses the current filtered/sorted index snapshot. Batch imports publish successful items together and refresh once, including when a later import fails or is cancelled. Data refreshes preserve the loaded item count without requesting a scroll reset; changed filters start from the first page. Logic tests cover batch publication, empty batches, retained paging and a pending filter during import. Metadata changes, library rebuilds and saved personal preferences invalidate the affected query/tag caches; logic tests cover these paths, including relocation. The GridView owns its scroll viewport so cards can be recycled. Card actions reveal only after 120 ms of hover; leaving, scrolling, recycling or entering selection mode cancels the pending reveal and stops/hides an active animation. Hover refreshes only the affected card.

Preview resource cleanup is also covered by headless logic checks: `WebViewScriptExecutorTests` verifies ordered events, per-key coalescing of burst state updates, idempotent disposal, and termination of both worker loops even when dispatched callbacks never finish. `WallpaperThumbnailTests` checks distinct GIF/video frames after each temporary conversion buffer is disposed, and real process GDI object counts across repeated successful and failed saves. Conversion buffers are released per frame; the GIF encoder still retains its output frames until saving.

The library toolbar's More menu opens one effect-preset dialog: a bounded, virtualized preset list on the left and the selected preset's name, type and effect controls on the right. Built-ins use the short Built-in label and cannot be edited, renamed or deleted. Selecting a built-in shows a compact read-only status beside New; unchanged user presets show no status message. Read-only mode disables hosts around value controls while keeping scrolling and grouped-detail buttons enabled. Built-in group summaries wrap without truncation, and atmosphere/parallax details can open for inspection. Native UI acceptance must verify scrolling, opening details, blocked value changes and restored editing on a copy, including after language changes. Wallpaper type describes preset compatibility and never applies a preset. New (defaults) and New from selected create independent drafts and clear the left selection; copying uses the saved source values, a new ID and a copy suffix without changing the source. Saving selects the newly saved entry again. User presets can be renamed and adjusted in the same editor. Built-ins intentionally use common color/atmosphere parameters supported by all types, preserving each wallpaper's scale/parallax settings on application. Copy a built-in and choose an image/video/3D type to include those type-specific parameters. The More menu retains Create from wallpaper and Discard edits; the optional wallpaper step is cancelable and offers configuration selection only when multiple saved configurations exist. Native footer buttons retain a minimum width of 128.

The unsaved status appears to the right of New/New from selected only after user edits to the name, type or effect values. It is a sticky edit flag: changing values back does not clear it or require comparison with the original. Creating/copying/importing a draft alone shows no unsaved warning, but the new draft can still be saved or discarded immediately. The full discard warning is in the status tooltip. A fixed-height toolbar keeps status changes from resizing the dialog. Built-in read-only, unsaved and saving states share the same toolbar slot. Unsaved drafts use the native InfoBar warning background with theme-aware colors; read-only/saving states use the informational background. After saving or selecting an unchanged user entry the status disappears. Switching, New/Copy, Discard edits, Close and Escape act directly without a leave-confirmation dialog or automatic saving. Save validation/write failures preserve the draft and display an error. Only an in-flight write temporarily blocks closing. Delete opens a button-anchored confirmation flyout showing the target name; Cancel, Escape and light dismissal leave the catalog unchanged. Confirmation rechecks the captured ID against the selected user preset; switching drafts or closing hides the flyout and clears its target. Catalog loading never waits for the wallpaper index or blocks closing; closing cancels outstanding source reads, clears lists and disposes the single effect editor. List/configuration labels use compiled bindings. The wallpaper effects panel continues to try compatible presets in memory; Apply and close persists to that wallpaper, and Cancel preset preview restores previous parameters.

`EffectPresetTests` and `EffectPresetStoreTests` cover the supported type combinations, built-ins preserving scaling/parallax/playback settings, exclusion of resource paths and control definitions, independent capture/application snapshots, missing property definitions, atmosphere/style dependencies, parameter types/ranges, name limits and culture-independent validation. Dropdown indexes must be JSON integers readable by the controls; fractional, decimal and exponent forms are rejected. Persistence checks cover rename/copy/delete, built-in protection and editable independent copies, concurrent save/rename/delete across store instances, duplicate names/IDs, invalid identities/values, null/missing/corrupt/future-version catalogs, last-item deletion, open-reader snapshots and retry after a failed atomic replacement. Rejected operations preserve the existing file. User presets live in `effect_presets.json` in the application data directory and use the existing atomic file writer.

The native `GeneralEffect.RImage/RImage3D.EditRestoreSaveAndReopen` cases also check preset selection across parameter creation and dropdown reopening, numeric values sent to the effect service, Custom after a manual edit, and cancellation back to the parameters before the first trial without writing the wallpaper config. Catalog refresh keeps selection after a name-only change; revised parameters switch the label to Custom without changing the live effect, so selecting the same preset again applies its updated values while preserving the original cancellation snapshot. Headless tests cover parameter comparisons and independent catalog reloads; the native cases exercise the dropdown behavior using isolated user presets. Control initialization, duplicate value notifications and callbacks from detached controls must not count as manual edits. The manager uses synchronous name-change notifications so loading a saved name remains inside its update guard. Custom in the preview selector describes manual values and is not a selectable preset.

`WallpaperIndexEntryTests` covers preset-source display names: title → media file name → wallpaper ID, including blank/whitespace titles and using the ID even when a folder name is available. The list sorts by its displayed name, which is also the initial name when creating a preset from that wallpaper. File names are captured during existing index reads; this fallback neither reads extra metadata nor changes saved wallpaper titles.

The preset-source picker has a fixed search/favorites header above a bounded, virtualized list with thumbnails on the left and names/authors on the right. It loads an index/favorites snapshot and sorts once per opening; searches match only displayed names/authors after a 150 ms debounce. Filtering reuses the sorted snapshot without repeated disk reads or organization lookups. Thumbnails come from existing index reads, decode at width 144 and load through realized list items without a shared image cache; hiding the popup clears its inventory and cancels pending loading. Native virtualization owns container/image reuse. Closing the manager also cancels source reads and stops/unsubscribes the search timer. Empty results retain the committed wallpaper and saved-runtime selection. `WallpaperSourceQueryTests` covers matching, excluded metadata, empty results, deterministic sorting, persisted favorites, repeated searches over 10,000 items without further favorite lookups, and refreshing favorites on reopening.

The library toolbar keeps search, Filters and Sort on the left, with labeled Add wallpaper, Screen controls and More actions on the right. Favorites only lives inside Filters and contributes to its active-condition count. More contains Select wallpapers, Fit image to screen and Effect presets. Selection mode replaces browse actions with batch tools and a Done button; narrow windows place normal actions on a second row. Logic tests cover the combined filter count and its reset.

Upgrade availability uses the Core's live player inventory rather than the saved restore layout. `WallpaperControl_LayoutTests` and `LibraryContentsViewModelTests` cover stale saved layouts with no player, running players without a saved layout, exited players and failure to read live state. `AspectRatioUtilTests` covers legacy `FUnknown` aspect ratios using stored dimensions (including video frame-rate suffixes), invalid dimensions, familiar common-ratio labels and preserving a meaningful stored ratio. `GeneralInfoViewModelTests` checks the production details panel without changing metadata.

Upgrade Basic also refreshes derived image/GIF/video properties when the format is already current. `WallpaperMetadataRefreshTests` checks repairing blank/incorrect properties at versions 18/19, reading changed media on a second request, preserving identity, creation time, user text, media, thumbnails and effects, and rejecting unreadable images without saving zero dimensions. Installed Web projects keep their manifest and known original archive size; resolution/aspect ratio are not applicable. The production details panel uses the shared aspect-ratio formatter. Nonstandard ratios include the nearest common ratio in parentheses, for example `729:512 (≈ 3:2)`, with portrait equivalents matched by orientation. Exact/common ratios stay concise, and the display hint is never saved into metadata. gRPC carries creation time with UTC normalization and subscription state; wire-roundtrip tests and library refresh tests check that updated cards keep their position without remove/reinsert or scroll reset, including an older response without a creation timestamp. New imports still appear first under the default Newest order; explicit title/author sorting continues to follow its selected key.

### Screen saver settings

`VirtualPaper.ScreenSaver.Test` tests the actual WPF screen saver assembly in its own process, isolated from WinUI/WebView2 dependencies in Core tests. It covers content, display selection, overlays, multi-window batch failures/cancellation, invalid startup and disposal before startup. Placement tests construct a managed window without showing it or creating its HWND, and verify disposed event owners can be collected. Invalid-startup process cases launch the real executable with inputs rejected before cursor/browser/window initialization, require exactly one failed receipt and a normal nonzero exit, and clean up only their own process on timeout. Actual fullscreen placement, DPI and WebView2 rendering remain in real UI acceptance. The ninth project job is required in both CI workflows and complete local runners.

`Application.ScreenSaver.SettingsAndWhitelist`:

1. Enable the screen saver and change its wait time and effect through the real page, then independently check Core RPC and JSON.
2. Select system `notepad.exe` through the production asynchronous `IStoragePicker`. Register it in the whitelist without launching it.
3. Check its name, full path, and saved icon; test matching and nonmatching searches; reopen UI and check persistence.
4. Remove the entry and icon, disable the screen saver, and reopen UI to verify the disabled state and empty list.

Enabling waits for settings to finish saving before sending the start RPC. Whitelist paths round-trip through gRPC, and the notification pipe carries the isolated session suffix.

`Application.ScreenSaver.OptionsPreviewAndEffects` runs in the extended suite or with `-Module ScreenSaver`. It imports a bundled image through the library, applies it, saves clock/date/title positions and styles through the real controls, and previews all eight effect choices with automatic activation and locking disabled. Each preview must expose the selected text, produce a nonblack wallpaper frame and exit normally after input; reopening UI must retain the options. Native composition and logical WPF windows are checked separately because WebView2 can use different HWNDs. This is manual preview acceptance; it does not wait for real idle or exercise system locking.

Run the focused acceptance with:

```powershell
./test/Run-UIOperationTests.ps1 -Configuration Release -NoBuild -Module ScreenSaver -TimeoutSeconds 600 -ReportPath TestResults/screensaver-media/ui.json
```

Diagnostic PNGs are preserved under the report's `.artifacts/logs/UIOperation/ScreenSaverMedia` directory. PrintWindow exports only an owned screen saver window, excluding the cursor and unrelated windows. It does not record GIFs. Review the raw report and stills before selecting assets for `resources/readme/screen-saver`; raw reports remain ignored. When selecting documentation scenes, use dark/night backgrounds for meteors and fireflies, and check snow/rain against both bright and dark backgrounds.

Headless screen saver tests cover source/display settings compatibility, independent group playback, selected-display fallback and reconnection, physical display bounds, parallel content preparation and video-position reuse. They also verify that cancellation prevents playback, unchanged displays avoid reloads, and a failed display-update pipe closes the session without locking. UI-logic tests cover saved display choices and language refresh; these assertions do not establish native mixed-DPI window placement or visual synchronization.

Automatic-start tests check the same conditions when the idle timer expires and again before the first process launch, after asynchronous mode/content preparation. Full-screen/presentation states, foreground exclusions, failed queries, unknown states and unavailable window/process information defer startup for a full new idle interval. The existing quiet-time allowance is retained. Manual preview bypasses automatic foreground restrictions while preserving availability/shutdown checks. An already launched screen saver does not reapply these start restrictions to later content retries or rotation updates; no additional polling timer is introduced.

The playback coordinator refreshes on successful screen saver startup, actual exit and manual playback-status changes, while retaining periodic environment checks. Refreshes are serialized and pending notifications are coalesced. Policy tests verify that ending a screen saver uses the current manual choice and system rules; it never restores an older status snapshot. Lifecycle tests cover failed startup, first successful retry, duplicate receipts, observer failures, cancellation and subscription cleanup. Exit tests retain the session while termination is pending or fails, block another preview/start, retry at five-second intervals and release the launcher only after confirmed exit. Job-assignment failures abort startup; late receipts, status-query failures and synchronous exit callbacks must not bypass cleanup. Owned, windowless process tests verify process-tree termination and descendant termination when the Job closes; they do not launch the application or simulate a real Core crash.

Screen saver environment tests inject session-display power, suspend/resume and session notifications without turning off displays, sleeping or locking Windows. They cover combined restrictions, background wakes, initial locked/disconnected sessions, duplicate notifications, cancellation during mode creation and resume during process exit. An unavailable environment closes the active session without locking or changing preferences; availability restarts the full idle wait only after the old process is confirmed to have exited, including after timeout-driven termination.

Additional headless tests cover notifications during controller construction and the hidden window's message chain. They verify that environment and monitor handlers both run before a power message returns TRUE, and that closing releases the environment. These window tests never show a window, create an HWND or register native notifications.

Input tests separate detection from consumption. The pure InputActivityDetector covers bounded jitter, cumulative small moves, baseline resets, unknown positions and negative/extreme coordinates. Managed-window tests verify that raw movement remains unfiltered and UserActivity is published independently of wallpaper forwarding, with clicks and keyboard input accepted immediately. ScrControl consumes only UserActivity and requests a fresh baseline for each wait/startup cycle; virtual-time tests verify exact deadlines, remaining-wait scheduling, environment recovery and bounded subscriptions. High-frequency activity must not restart the timer. Timer-operation counts are functional evidence, not CPU or latency benchmarks.

The opt-in real-idle case uses a clear pointer displacement and restores the original position only after the screen saver process exits, so raw-input handling can observe the movement. It remains separate from headless verification.

Input-routing regressions also cover players without a monitor: enter/leave handling must continue through the forwarding path, independent/duplicate layouts skip unmatched players, and span layouts retain allowed-runtime forwarding with virtual-screen coordinates. These assertions use recorded callbacks rather than native input injection.

Screen saver preview tests use the existing controller and mocked player process. They cover manual startup while automatic activation is off, duplicate requests, input exit without locking, environment restrictions, caller cancellation, failed startup/timeout/disposal cleanup, and resuming only enabled automatic waiting. A group whose first item fails must report preview ready only after another item actually loads. UI logic tests verify settings synchronization before preview and button recovery after rejection/failure; an isolated named-pipe round trip exercises the production RPC client and server. These tests do not display a real screen saver or establish visual acceptance.

Screen saver time/date/title overlays default to off. Clock/date and title have independent choices of five positions; matching positions stack vertically, and opposite corners on the same row reserve separate text widths. Time offers regional default, 24-hour and 12-hour formats; date offers regional full/short dates and Gregorian year-month-day. Shared appearance offers three text sizes, 10–100% opacity and optional slow movement; old profiles retain bottom-left placement, standard size, full opacity and no movement. Titles are read once per displayed content, fall back to the media filename for absent/invalid/oversized metadata, and are not read while disabled. Headless tests cover legacy/null JSON and nonzero defaults, JSON/RPC/IPC round trips, old clients omitting whole messages or individual new fields, explicit resets, regional formats and midnight/noon, metadata cancellation/cache invalidation, bounded offscreen WPF layout and shared/separate position changes, animation unload/disable cleanup, and minute scheduling. An isolated production settings-RPC workflow saves/restarts/reloads the complete options. UI logic tests check independent edits, normalization, deduplication and language refresh without writes. All content windows share one minute timer; title-only overlays stop it, and movement uses WPF animations without another dispatcher timer. Tests never show the overlay or create its presentation source; real fullscreen/DPI placement, readability and perceived movement remain outside headless evidence.

Screen saver foreground effects include bubbles, stardust, snowfall, gentle rain, fireflies, soft bokeh and meteors, plus None. Existing None/Bubble identifiers remain unchanged. Each content window has a fixed particle cap and uses WPF transform/opacity animations without a managed frame loop or particle-generation timer. Resizing replaces only owned particles and stops their old animation clocks; unloading and disposal stop animations, and disposal removes canvas event subscriptions. Headless tests cover all effect shapes/animation categories, density limits, empty/invalid choices, resize/reload/disposal, collection after disposal, JSON/RPC identifiers and settings saved through the production RPC workflow. UI logic checks the complete list, persistence, invalid indices and language rebinding. These tests create no native window; visual appearance and smoothness require real UI evidence.

Picker submission uses an asynchronous click on a verified native Button within the owned picker, identified by class and native ID. It does not send a global Enter key; this also avoids synchronous UIA/COM errors during Save As validation. The case uses a long idle timeout with locking disabled. It does not validate real idle activation, screen saver process startup, or system locking.

Library imports skip unsupported files and continue after individual import failures. Completed items remain in the library when a later item fails or the user cancels; progress counts every attempted item, including skipped and failed files. After the progress overlay closes, a virtualized summary lists unsupported paths with clickable file paths that reveal the source in Explorer. The multi-format UI case also imports a mixed folder, checks the summary, reveal targets and Explorer's actual selection, preserves source bytes, and verifies the successful import after reopening. Logic tests cover null/invalid responses, exceptions, unsupported-only input and both cancellation paths.

The library distinguishes an empty collection (Add wallpaper) from no matching results (Clear search and filters); clearing synchronizes the toolbar search text and preserves sort order. Recent-project filtering restores the original order and retained item instances when a search is cleared, and removed records stay removed. Input uses a single 180 ms dispatcher timer that stops on unload. Repeated conditions skip filtering until records are reloaded or removed; returning to the cached page reapplies its retained search text. These transitions have UI-logic assertions; the library UI case also exercises the no-results action.

### Lock screen

The library's Lock screen tab initially attempts to preview the original image file identified by Windows. Library, local-file and recent-image choices update only the preview; the separate Apply to lock screen action performs the system change. A content fingerprint drives the unsaved badge: selecting an identical copy or returning to the original clears it without applying. Failed applies retain the choice for retry. Refresh and page exit discard an unapplied choice without a confirmation dialog; the badge does not change layout height. Applying verifies that the source has not changed since its preview, and accepts the successful selection as the new baseline without a mandatory Windows preview readback. `WindowsLockScreenService` owns the WinRT calls; the card context menu and new page share it. `LockScreenImageReader` opens only a supported local URI supplied by `LockScreen.OriginalImageFile`. Missing/relative/remote/unreadable sources produce an explicit unavailable state. It never falls back to `GetImageStream`, which returned the default Windows image on a machine using a different lock screen, or to recent-image history. Spotlight/slideshow modes without an accessible original file cannot be confirmed; private system caches and registry heuristics are not used. Preview data is kept only in memory, bounded to 32 MiB and decoded to a limited display size. Cancellation, leaving the page and read failures release streams and bitmap references. Both MSIX manifests retain `picturesLibrary` for image access; the implementation never enumerates the Pictures library. Source/runtime and actual MSIX payload checks require this declaration.

Windows Spotlight/slideshow mode is managed by Windows. The page opens `ms-settings:lockscreen` and explains that the user must choose the desired source there; opening settings is never reported as restoring a mode. It does not back up an old image, modify registry policies or use the obsolete RSS image-feed APIs.

The full-width page places the current preview on the left. On the right, Refresh, Choose picture and Apply share one toolbar with a right-aligned unsaved badge, above a wrapping recent-image thumbnail grid. A separate card below opens Windows settings. It labels supported picture formats and explains that external Windows changes require Refresh. The grid keeps up to five app-applied images as independent copies under the isolated/application data `LockScreen` directory, with relative filenames in `recent.json`. The shared system-setting service records only after a successful native call; recording failures do not turn an already-successful system change into a failure. `LockScreenRecentStoreTests` cover restart/moved-source reuse, deduplication, the retention bound, reordering an existing entry at capacity without another copy, replacement, copy/index-write failures, cancellation and invalid/unowned paths without changing actual Windows settings.

Headless `LockScreenViewModelTests` cover preview bytes/disposal, empty/protected/failed/oversized reads, cancellation with late resources, retry, preservation of action results across preview refreshes, loss of a previously readable source, missing image files, system-setting failure, concurrent action rejection and truthful results after an already-issued setting operation. Additional selection assertions cover deferred apply, content-based reversion across paths, discard, failed-read preservation, source changes/removal/growth after preview, cancelled selections, completion after page discard and retry. Their platform calls are mocked. `LockScreenImageReaderTests` exercise URI rejection and complete reads/handle release with actual WinRT file operations against owned temporary files, including cancellation and an explicitly supplied file named `img100.jpg`; no filename blacklist substitutes for source verification. No test changes the actual lock screen or opens Windows settings. `Application.LockScreen.ReadOnlyPreviewAndReopen` checks navigation, localized actions, preview/fallback completion, refresh, the five-entry recent grid from isolated fixtures, absence of duplicate preview notices and UI reopening through the production Core path. It also selects recent-image fixtures for preview, checks the unsaved/apply states and closes with an unapplied choice. It deliberately does not invoke either system-changing action and can run with `-Module LockScreen`.

### Fit to screen

The image picker reuses the preset picker's thumbnail/name rows, name/author search and favorites filter, restricted to static images. The list is virtualized, thumbnails decode on demand, and closing releases the snapshot. Loading appears beside the source button without increasing dialog height. Logic tests cover type filtering, existing-library reuse, enhanced copies and retaining the previous selection on read failure.

`Application.ScreenFit.PreviewCancelApplyAndReopen`:

1. Open More → Fit image to screen, choose Select image → Browse files to pick a portrait image through the system picker, wait for the sample preview to disappear, switch contain/cover, and check the visible-area description.
2. Cancel and check that no wallpaper, layout, or player was created. Reopening must require a new source selection.
3. Apply with enhancement off and contain selected. Check the source hash, target monitor, and Scaling in three effect JSON files.
4. Check PlayerWeb mounting under WorkerW, then reopen UI and verify the library entry, current preview, and persisted settings. Search for and select the imported image in the source list, apply again, and verify the identity is unchanged with no duplicate library entry.
5. Close the player and delete the fixture through production UI. Check the unchanged source and normal Core/UI shutdown.

This case does not run super-resolution or validate inference, preview pixel quality, monitor switching, or actual cover-mode rendering.

### Wallpaper effects

`Application.WallpaperEffects.EditRestoreSaveAndReopen` uses real Core, UI, player, and effect services:

1. Import and apply an image, then open its production adjustment window from display controls.
2. Change atmosphere and intensity, restore the saved values, then select Snow with intensity 71.
3. Check that applied configuration is unchanged before Save; after Save, verify effect, style, and intensity on disk while the default template remains unchanged.
4. Reopen UI and the adjustment window, check all three controls, then close the player and delete the fixture.

Changes use production RPC/IPC while the player remains running. The case does not inspect renderer state or pixels and does not replace particle-quality, depth-model, mouse-parallax, or pause/resume checks.

### General settings

`Application.GeneralSettings.SaveLanguageThemeAndReopen`:

1. Switch light/dark theme and change backdrop, startup preference, and language. Check each change through Core RPC and JSON.
2. Navigate among General, System, and Other, then verify retained settings and the About image's accessible name.
3. After a backdrop change, observe Core automatically relaunch UI. Switch Chinese/English in the same UI process and verify that tab labels and backdrop choices update immediately without restarting.
4. Close and reopen UI, check Chinese labels, backdrop options, language, and startup preference, then restore English and disable the startup preference.
5. Traverse all supported languages in the same UI process. Open and close privacy, AI rights, and copyright notices in each language, compare their titles and displayed paragraphs with the shipped documents, and finally reopen UI with the last selected language.

Explicit test sessions skip OS startup registration. This case does not validate real registration, backdrop pixels, About image decoding, or update downloads.

### Main window and tray themes

`Application.ThemeSync.MainWindowAndTray` cycles Light → Dark → Auto → Light → Dark through the real theme button. It checks RPC and JSON persistence, captures the real main window and the owned Core tray menu, and verifies their rendered background luminance. It then reopens UI and checks Dark again. Auto is checked against the current system preference; the test never changes the system theme or registry.

The same case opens and cancels a new AI task in both Light and Dark, checks the button's accessible name, keyboard focus and hit target, and retains screenshots. Test sessions label their tray icon with the session ID so acceptance cannot click another running instance's icon.

### Log export

`Application.SystemSettings.ExportLogsAndCancel` cancels the production save picker, then exports a ZIP to the case's temporary directory. It waits until the archive is fully readable and checks settings against the session JSON, the presence of layout data, nonempty Core/UI logs, and safe archive entry paths. It then reopens UI and checks normal shutdown.

Only isolated session diagnostics are exported, not production user logs. The backend debug window is not opened.

### Static editor

`Application.StaticEditor.RotateCancelSaveReopenAndExport`:

1. Open an isolated PNG through the production entry point and picker. Rotate the current default 1920×1080 canvas to 1080×1920.
2. Cancel the unsaved-close prompt and verify UI remains open. Cancel one design save, then save a `.vpd`.
3. Read dimensions and layer count using the production file-header reader. Reopen UI, load the `.vpd`, and check the canvas.
4. Export PNG through the production menu; check dimensions, nonempty image content, source hash, and normal shutdown.

This uses real Win2D and shader resources. Brushes, layer renaming, cross-DPI behavior, and pixel-perfect output are outside its coverage.

### Web editor

`Application.WebEditor.CreateFilesSaveReopenAndExport`:

1. Create an isolated project from a production template, create a folder, cancel file creation once, then create and delete files.
2. Open the entry file through the tree and wait for Monaco's current-file state. Verify native focus belongs to the browser before sending real keyboard input.
3. Save through the production menu and independently read the edited marker from disk; a cleared dirty indicator is insufficient.
4. Reopen UI and load the `.vpw` through the system picker. Check the tree and entry file, export the complete ZIP, and verify edited content, manifest, and deleted files.
5. Edit without saving, cancel project Save As, then choose an empty destination folder. Verify the copy contains the unsaved edit and empty asset directory, the source bytes remain unchanged, and the editor switches to the copy.
6. Save another edit into the copy, export it, and reopen both projects independently. Check the copied manifest name and original file contents.

Context menus and keyboard input operate only on owned windows with foreground and obstruction checks. No DOM injection, test-only save endpoint, or substituted service is used. Preview quality, every editor command, OCR, and pixel-level rendering are outside this case. `WebProjectCopyTests` separately verifies complete copies, text encodings, source preservation, manifest edits, rejected destinations, cancellation before work and during unsaved-edit preparation, locked-source failure cleanup, and the contents of wallpaper/full-project ZIPs. View-model tests cover reopening evicted files and preserving the source file's dirty state during single-file Save As; they do not replace acceptance of the complete editor session switch. `FileUtilTests` also verifies the legacy copy overload's overwrite and recursion behavior.

### Exit with unsaved editors

`Application.EditorExit.ImageCancelSaveAndExit` and `Application.EditorExit.WebCancelSaveAndDiscard` leave real image/Web editors dirty and cancel a window-close prompt. They then request Core shutdown through the production RPC (image) or the actual tray Exit action (Web), cancel the real unsaved dialog, and confirm UI and Core remain usable.

The image case also cancels the save picker, then requests exit again and saves a `.vpd`, checking its edited canvas dimensions. The Web case opens the session's actual tray menu, chooses Exit, discards the edit and checks the entry file remains unchanged. Both require normal UI/Core exit codes, unchanged source files, and no ERROR logs. Cancelled Core requests must finish before the next request. Dialog buttons are located inside the ContentDialog to avoid confusing Cancel with a TabView close button.

### Intelligent task configuration

`Application.Intelligent.ConfigureCancelAndReopen`:

1. Cancel the production image picker and check that submission remains disabled.
2. Select a 256×144 image, switch between 2×, 4×, and restoration, and check the 512×288, 1024×576, and original-size descriptions. Also select 1×: it must retain the original size and skip super-resolution; Quality Restore must still enhance at that size.
3. Cancel and reopen to verify source and scale reset. For style transfer, select only a style image and check that submission stays disabled until a source is added.
4. Repeat cancellation and reopening, checking usability, unchanged source hashes, and normal shutdown.

This does not submit inference tasks or download models. The report explicitly records `ModelInferenceAndQueueTested=false`. Inference, queueing, running-task cancellation, and result import/export require the opt-in case below.

## Opt-in integration cases

These cases are excluded from the default suite. Select a module explicitly, or use `-Suite Extended` to include model inference, screen saver lifecycle, and rendering. Real idle screen saver testing requires an explicit module selection.

### Model inference and queue

`Application.ModelInference.SuperResolutionQueueCancelSaveAndImport`:

1. Submit three tasks through production UI using the installed Real-ESRGAN ONNX model.
2. Verify the third task is queued and the second running, cancel both, and let the first complete real inference.
3. Export PNG through the system save picker, check 2× dimensions, import through the production button, and compare exported/imported hashes.
4. Delete the completed task, reopen UI, and verify the library entry, unchanged source, normal shutdown, and absence of ERROR logs.

The same case also cancels tray exit while inference is active, navigates away before checking window close, and checks temporary/exported/imported result badges. Cancelling exit or a save picker preserves the result and reminder preference; deleting a temporary result requires confirmation. A second real result verifies confirmed reminder suppression, UI reopening, and re-enabling the reminder in settings. Unfinished tasks always require confirmation, independently of this preference.

`Application.ModelInference.VideoInterpolateCompareAndClose` uses bundled RIFE for 1× video interpolation from 24 to 60 FPS. A two-second pan over the bundled Emerald Morning still provides a reproducible UI illustration, not live-action footage or a quality benchmark. The case checks dimensions, complete frame counts, source protection, the larger comparison dialog, seek/audio controls, reopening, the separate normal-preview entry and recovery of its preview button. It also processes and exports real Quality/Fast 2× tasks, checks their submitted options and complete 640×360/24 FPS outputs, then confirms Close anyway during real 8× inference and verifies prompt hiding followed by normal UI/Core exit. Native, pointer-free configuration/comparison captures are retained with the report. Normal shutdown must release the files and leave no thumbnail warnings for this input. `-Module ModelInference` selects both cases; select the full case name to run either independently.

```powershell
./test/Run-UIOperationTests.ps1 -Configuration Release -Module ModelInference -TimeoutSeconds 900
```

Missing models fail these cases; there is no automatic download or silent skip. The queue case disables hardware acceleration, checks that backend badges stay hidden, and verifies CPU ONNX inference and basic queue behavior. The video case uses the normal accelerated preference with supported CPU fallback. Hardware-accelerated choices are exercised separately by `HardwareAcceleration.DeviceChoiceAndEnhancement`; these cases do not measure subjective quality or long-running stress.

### Screen saver lifecycle

`Application.ScreenSaverLifecycle.NavigateNotifyCloseAndReopen` starts and normally closes 12 UI generations under one real Core. Each visits the screen saver page twice and receives settings notifications through the real session pipe, with receipt confirmed in UI logs. It checks listener recovery and shutdown, not real idle or locking.

```powershell
./test/Run-UIOperationTests.ps1 -Configuration Release -Module ScreenSaverLifecycle -TimeoutSeconds 300
```

If UI shutdown exceeds 10 seconds, visible controls and an owned-window screenshot are retained. The case still fails; the timeout is not extended to hide the issue.

### Rendering

`Application.Rendering.DepthInferenceDrawPauseAndResume` uses the real picker, 3D type selection, and installed Depth Anything V2. It checks the depth cache, enables automatic camera movement, and captures WebView pixels through the production screenshot RPC. Assertions cover fixture colors, moving-frame differences, paused stability, and resumed movement.

```powershell
./test/Run-UIOperationTests.ps1 -Configuration Release -Module Rendering -TimeoutSeconds 300
```

Captures come only from the owned player and are retained under the report's `logs/UIOperation/rendering`. Missing models fail without downloading. This checks basic rendering correctness, not subjective quality, multiple GPUs/monitors, or pause support in third-party Web wallpapers.

### Real idle screen saver

`Application.ScreenSaverIdle.RealIdleInputWakeAndRepeat` waits for one minute of actual idle time, checks screen saver loading, wakes it with mouse input, verifies normal exit, and repeats the cycle.

```powershell
./test/Run-UIOperationTests.ps1 -Configuration Release -Module ScreenSaverIdle -TimeoutSeconds 300
```

Always-move input forwarding is disabled; screen saver activity notifications must still work. The case uses the screen saver's visible HWND, accounting for its hidden WPF owner. Each round waits at most two minutes. Real keyboard or mouse activity resets the timer; observed OS idle seconds are reported to identify interference. Only non-locking screen savers run. Locking, startup registration, and persistent system-setting writes are skipped.

## Isolation, results, and limits

Core metadata tests verify relative basic/runtime JSON paths, relocation of a complete wallpaper directory, legacy absolute-path loading, and empty optional paths. Runtime consumers use resolved absolute paths; packaging must preserve the complete directory and its relative layout. The UI cases independently resolve paths read from raw JSON against that JSON file's directory before checking actual files.

Migration tests cover legacy rebuild routing, unchanged current-version files, invalid/future version rejection, runtime version validation before writes, cancellation, and retry after a partial migration. Failed writes must not advance the live metadata version.

`Passed` means the case's stated interaction and persistence assertions passed, not that the whole application is healthy. An environment skip is not a pass. `Evidence.RuntimeErrors` retains ERROR logs separately, and the runner warns about them even when the exit code is 0. Failed cases snapshot Core/UI logs and configuration before later process generations can rotate the logs.

Child-process-only environment variables carry a test session GUID and data root. Common reads them during initialization to isolate settings, logs, Core/UI singletons, pipes, and shared file locks. Process tests **do not enable `Constants.IsTestMode`**: shader paths, messages, and desktop mounting checks retain production behavior. Regular unit tests can still use `IsTestMode`; data isolation is independent of that flag.

Explicit sessions skip startup registration, startup notifications, and pending plugin updates, while settings still save through production code. Real locking and registry-modification test cases are **skipped** under the project test policy, are not registered, and do not request permission. Process cases keep screen saver locking disabled and skip wallpaper refresh with `SPIF_UPDATEINIFILE`, which would persist system settings. `SkippedSystemOperations` records these limits; they are not counted as passes. Without the environment variables, application behavior is unchanged. Tests do not read or write the user's wallpaper library or production configuration.

Component cases run serially on the UI thread. Cross-process UI Automation runs on a separate MTA thread; see [Microsoft's UI Automation threading guidance](https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-threading). Component cases use recording implementations for effect services and apply callbacks. Application cases use the real backend. Library, screen-fit, and effect cases start a real player and verify desktop mounting within their stated limits.

The default suite does not validate WebView rendering quality, multi-monitor layouts, video playback policies, or AI inference. The eight regular test projects remain in their existing locations. `Core.Test/T_Workflows` continues to cover file, service, and gRPC integration rather than moving into the UI host.

## Installer smoke and independent UI acceptance

Before real UI execution on a disposable GitHub-hosted Windows VM, `CIUiDisplay.ps1` prepares a 1920×1080 session display when needed and records its original and observed dimensions in `environment.json`. Unsupported modes produce a failed diagnostic report. Local and self-hosted displays are never changed, and an unavailable desktop remains an explicit skip. Native picker helpers bind to the owned dialog HWND, enter filenames through real keyboard input and verify the retained value, wait through UIA provider replacement and require the native dialog to close after one submission. `logs/UIOperation/native-picker.txt` records selection and closure; cases still verify the actual saved files and content. Virtualized list checks wait for the expected item text to bind and render before inspecting it.

The component-test host starts at 960×720 DIPs, capped and centered within the current display's work area. Layout-specific cases retain their explicit sizes, center the window and restore its original bounds afterward. An exact requested size that cannot fit at the current DPI fails with work-area evidence rather than silently reducing the tested layout. Production application window defaults are unchanged.

MSIX fresh-profile smoke identifies its imported fixture by media hash and retains its UID for reinstall checks; Windows wallpapers imported during a real first run do not invalidate the test. Depth pixel comparisons disable both auto drift and mouse parallax before capturing their stationary baseline; the existing pixel thresholds remain unchanged.

MSIX UI hosts on disposable GitHub-hosted VMs enable WER for `VirtualPaper.UIOperationTest.exe` only, keeping at most one full dump on an actual crash in the existing report artifact. The runner removes its temporary per-executable WER key and records bounded crash events, display-driver/memory information and runner image versions in `host-diagnostics.json`. Existing WER settings are left unchanged; setup/collection errors are recorded without replacing the real test failure. Local, self-hosted and EXE runs do not configure WER. The host also writes the loaded WinUI path/version and .NET runtime to `.runtime.json`, plus durable page/effect stages and managed UI exceptions to `.progress.log`. These diagnostics do not retry cases or change desktop checks, timeouts or pass criteria.

For packages without running acceptance, use [Manual Package](../.github/workflows/README.md#manual-branch-packages). It builds the selected branch and uploads EXE/MSIX artifacts; a successful packaging run does not establish test or installation acceptance.

Pre-merge and Pre-release each run their own acceptance. Release does not depend on a previous Pre-merge status. Pre-merge always tests EXE and MSIX; the merged PR's labels select the release channels when Pre-release starts. Contracts execute the real workflow scripts with absent, failed and differently selected prior checks, and still reject invalid PRs, version labels and source snapshots.

CI SDK setup, NuGet cache and artifact upload/download actions use a bundled Node.js 24 runtime and require Actions Runner `2.327.1` or later; this is independent of local/Web script Node.js settings. Transfer version and digest-check details are documented in the [workflow guide](../.github/workflows/README.md).

After the shared Release build, CI runs selected packaging and the nine shared project jobs concurrently. Project jobs do not wait for `packages-ready`; `tests-passed` aggregates all nine outcomes without checkout, downloads or reruns, rejecting failed/cancelled/skipped/missing results. Each of `test-exe-acceptance` and `test-msix-acceptance` calls `package-acceptance.yml` after its own package and `tests-passed` pass, independently of the other package. `packages-ready` remains required by the final summary. Each call starts independent `smoke` and `ui` jobs: four fresh GitHub-hosted Windows VMs running in parallel, with no smoke/UI dependency. Every job consumes the same existing channel artifact, verifies its source SHA/hashes, and owns its installation/profile/uninstall. Smoke or its cleanup failure still blocks overall acceptance; independent UI can finish and retain its own diagnostics. Both raw smoke/UI reports per selected channel remain mandatory; separate runner processes on one Windows desktop are not an allowed substitute. The local complete runner still finishes smoke/uninstall before standalone Release UI.

Only the UI job uses job-level `continue-on-error`; UI run steps retain their failure/check status. The parent summary requires `smoke_result=success` for the complete smoke job, including its report upload, even when UI also fails. It also requires `ui_upload_result=success`, validates uploaded reports and preserves the actual `ui_run_result`; failed/missing uploads still block. If the host crashes or times out before writing a report, the runner records a Failed report with the error/available exit code and no invented case results. Existing reports are never replaced; local acceptance still fails.

`Run-InstallerTests.ps1` only runs required smoke against one installer in a unique temporary installation directory:

1. Install in English. The installed Core opens UI through its real first-run path; verify language through UI, RPC and saved settings. Set test theme/animation preferences, import an actual PNG, and exit UI/Core normally. Retain the isolated profile and wallpaper hashes.
2. Reinstall the same package in Chinese over this run's own installation. Check package identity, program hashes, version, registration, shortcuts and language marker.
3. Open the retained profile through Core's production ShowUI RPC; verify original English, preferences and wallpaper files/UID. Verify Chinese initialization with a separate empty profile. Both sessions must exit normally.
4. Always attempt the real uninstall, including after earlier failures; check process, file, shortcut and registration residue. Forced cleanup is recovery, never a passing normal exit.

Schema-3 `InstallerSmoke` reports contain Install, Open, Reinstall, VerifyPreserved, OpenFresh and Uninstall. **Every stage must pass without skips** in both workflows. Without a desktop, silent install/reinstall/uninstall diagnostics may be retained, but skipped startup/profile checks fail smoke. `-InstallerLanguage chinese` reverses the languages. The optional `-InstallerLanguage french` checks French initialization, English reinstall, retained French settings/data and a fresh English profile using the same required wizard/lifecycle stages. CI's default remains English → Chinese.

Installer smoke changes actual installed files, OS uninstall registration and shortcuts. Use a clean CI machine or explicitly prepared local administrator session. The existing-installation/AppId/shortcut guards remain strict; preserve user data. This is separate from UI cases that exclude persistent system-setting changes.

```powershell
# Required smoke on a clean Windows test machine:
./test/Run-InstallerTests.ps1 -InstallerPath <installer.exe> -ReportPath TestResults/Installer/installer-results.json
# Optional reverse order: Chinese first, then English reinstall:
./test/Run-InstallerTests.ps1 -InstallerPath <installer.exe> -InstallerLanguage chinese -ReportPath TestResults/InstallerChinese/installer-results.json
# Independent UI against the complete prebuilt Release output (no installation):
./test/Run-UIOperationTests.ps1 -Configuration Release -NoBuild -Suite Extended
# Contracts only: no installation, UI startup or registry writes:
./.github/scripts/validate-test-workflow.ps1
# Interactive fixture only, when a desktop is available:
./test/Test-InstallerWizard.ps1
```

Store marketing materials have an offline contract at `test/Test-StoreMaterials.ps1`, also run by the workflow contract validator. It checks all supported languages, Store field limits, initial/update release notes, PNG references/dimensions, deterministic material hashes, content-addressed image names and rejection before partial output. `Test-PackagePipeline.ps1` exercises the production draft path against HTTP mocks: package/image ZIP references, managed copy/image updates, preservation of other Store data, uploaded-image reuse, final readback and changed-material retry rejection. It does not capture UI, install packages or contact Partner Center. The unified source/capture/release standard is [resources/store](../resources/store/README.md).

CI uses `Summarize-PipelineTests.ps1 -AllowUIFailure`: shared TRX/coverage, selected packages and independent smoke remain required. Only extended UI run failures and valid environment skips are non-blocking; the channel must still upload readable lifecycle/UI reports and expose the actual step outcome. Missing uploads/reports, smoke failures/skips, invalid package identities and changed source/package hashes block PR success and release version/draft writes. A UI failure stays Failed/Skipped in the summary. Local acceptance remains strict. Workflow contracts evaluate the actual release conditions for the exact Store label, disabled-channel skips, independent draft execution, plugin releases and failed/cancelled/skipped prerequisites. Version synchronization contracts use isolated local Git repositories to verify a main-only bump, real merge ancestry into dev, preservation of concurrent dev work, idempotent retries, main-preferred text/binary/delete/rename conflict resolution, preservation of nonconflicting dev hunks, and atomic push rejection. The pipeline summary also uses `Summarize-TestResults.ps1` with the same UI policy; mandatory report-presence and artifact-identity checks remain in the pipeline summary. See the [workflow guide](../.github/workflows/README.md) for channel selection, formal Store variables and draft retries.

The workflow contracts include isolated Git tests for a single version commit on `main`, merging that history into `dev`, preserving newer development, conflict cleanup, retries, the next release, and rejected atomic pushes. These tests use local fixture remotes and never push to GitHub.

Package summary contracts also reject mismatched installer hashes/versions, MSIX source snapshots and package identities, missing profile reports, and incomplete built-in wallpaper evidence. Reports claiming successful extended UI must contain all required cases, including all four `HardwareAcceleration` cases; a reduced passing report is rejected in both channels. Contracts separately cover uploaded UI failures/skips, missing/malformed reports, required upload/job failures, and lower/mixed-case channel inputs without relaxing SHA/hash checks. Positive fixtures are restored and rechecked after negative cases; these contracts perform no real installation or UI interaction.

## Regional formats and cross-version upgrades

`Localization.RegionalFormats` drives the real effects page under Chinese, English, German and French regional cultures. It keeps custom regional overrides while switching UI languages, checks decimal slider steps/labels, saves numeric JSON and reopens the page. UI logic tests separately check the actual update-date label with custom date/time patterns. UI language must not change the user's regional formats; persisted JSON numbers remain culture independent. These cases change process-local cultures only, never Windows regional settings. Combined runs use a dedicated WinUI host for regional mutations and validate its raw result in the parent report.

`Localization.FontFallback` renders Simplified/Traditional Chinese, Japanese, Korean, Cyrillic, accented Latin and mixed symbols using the production text/input styles in light/dark themes. It checks text retention/layout and retains screenshots for glyph inspection in the current Windows environment. Review the images for missing glyphs or incorrect script shapes.

```powershell
./test/Run-UIOperationTests.ps1 -Configuration Release -NoBuild -Module Localization
```

Cross-version acceptance is independent of same-package installer smoke. Build two different source snapshots with their matching complete Release solutions/test tools; the candidate must have a higher product FileVersion. An invocation-local MSBuild `AssemblyVersion`/`FileVersion` override can version an unpublished candidate without editing tracked version fields. Both snapshots need the installed-profile probes; an older snapshot without Core-first MSIX support cannot be described as a historical Store upgrade.

```powershell
# Package already-built snapshots; creates one test MSIX family/certificate for the pair.
./.github/scripts/New-UpgradeTestPackages.ps1 -PreviousRoot <old-checkout> `
  -PreviousSourceSha <old-sha> -SourceSha <candidate-sha> `
  -OutputDirectory <new-paired-output> -InnoSetupCompiler <ISCC.exe>
foreach ($channel in @('EXE', 'MSIX')) {
  ./test/Run-UpgradeTests.ps1 -Channel $channel `
    -PreviousArtifact "<paired-output>/previous/$($channel.ToLowerInvariant())/package.json" `
    -PackageArtifact "<paired-output>/next/$($channel.ToLowerInvariant())/package.json" `
    -PreviousTestRoot <old-checkout> -ResultsRoot "TestResults/upgrade-$channel"
}
```

Run elevated on an unlocked desktop. The EXE clean-install guard remains mandatory. The runner installs the old version, uses its own matching probe/host to persist language/settings and an imported wallpaper, then upgrades without uninstalling, checks retained settings/UID/media bytes and new setting defaults, restarts and finally uninstalls its owned installation. EXE selects English first and Chinese for upgrade while preserving the saved English profile. MSIX requires the same test family/certificate, a strictly higher package version and ordinary `Add-AppxPackage` (no downgrade override). Built-in wallpaper checks preserve edited folders/deleted files, honor the saved library location and append missing/new folders. The public signing certificate is trusted only for the MSIX run and removed afterwards; the package builder deletes its temporary private key.

`upgrade-results.json` records both source revisions, package versions/hashes, phase outcomes and built-in preservation evidence. Missing/skipped/failed stages and forced process cleanup fail acceptance. Same-version/repacked-same-source packages and mismatched MSIX families/signatures are rejected. `Test-UpgradeTestSupport.ps1` exercises these guards and append-only expectations without installation. This local entry does not dispatch CI, change release versions or upload Store packages. It does not establish WACK, cross-channel migration or project-file format upgrades.

## Adding coverage

AI device-choice regression runs in the headless ML and UI logic projects: startup permission/defaults, per-task choice snapshots, forwarding to enhancement, same-device reuse, waiting/canceling before a backend switch, disposal and shared GPU failure memory. Depth generation retains its existing UI and policy.

Localization sources and language metadata live in [`localization`](../localization/README.md). `Test-LocalizationResources.ps1` runs inside workflow contracts without UI or installation. Core tests exercise matching, legacy/canonical installer markers, first-run preference ordering, upgrade retention and neutral/satellite fallback. Artifact tests compare all advertised UI locales with embedded source snapshots; MSIX package validation checks the catalog declarations and actual translation files.

EXE/MSIX startup probes read the expected General-tab label from the requested locale's resources, independently of the test host's language. Artifact tests verify this shared reader against each locale's embedded source snapshot. French is available as a representative optional installed run; it does not establish installed wizard acceptance for every advertised language.

`VirtualPaper.ReleaseBuildData.Test` compares every UI source/XAML key and value plus neutral/satellite Core and Common resources (including the UI copy of Common) with its embedded expectations. Missing, extra, stale, duplicate or malformed resources fail the artifact job and are recorded in TRX. `LocalizationResourceSupport.ps1` retains the equivalent checks against installed EXE files after install/reinstall and directly against final MSIX ZIP entries. Its `Test-LocalizationResourceSupport.ps1` fixtures run inside workflow contracts; optional `-PayloadDirectory <Release-bin>` also validates actual build DLLs and valid/corrupted archive fixtures. These resource checks never install or open UI. Core tests also lock the installer language marker and verify fallback to ordered system preferences with persisted language.

Built-in wallpaper folders are maintained under [`resources/BuiltInWallpapers`](../resources/BuiltInWallpapers/README.md). The build includes them in Core output; setup reads `BuiltInWallpapersDir`, falling back to a sibling of `WallpaperDir` for older profiles, and adds missing folders while preserving existing folders and edits. Installer acceptance supplies its isolated data root to setup, so this deployment never writes into the daily library. Core and UI logic tests cover legacy defaults, persisted independent paths through RPC/restart, combined scanning/deletion, preview settings, moving both libraries through one directory picker, index refresh, and preserving source data on failure. The authored metadata inventory is embedded into artifact tests, so a missing build folder or stale item fails. Core workflow tests relocate and decode the actual collection (including animated frames and prepared depth maps), scan it alongside a user item, and check that neither source assets nor user data changed. Real UI verifies multi-file import and prepared-item playback as described above. Installer smoke verifies complete initial deployment, then moves the isolated built-in library, edits an existing title, adds a user file, deletes an existing notice and removes another whole item. The real reinstall must honor the saved directory, preserve the edited folder exactly (including its deleted file), and deploy the missing item. Uninstall must preserve this library. These checks run inside required smoke stages; `BuiltInWallpapers` in the report records their evidence. `Test-BuiltInWallpaperTestSupport.ps1` checks positive and negative validator contracts without installing; it does not simulate or replace the actual ISS acceptance.

`WallpaperLoopStoreTests`, `WallpaperLoopEditorTests` and `WallpaperLoopQueryTests` cover group persistence, editing, filtering, order and disabled members. `UserDefaultsInstallerTests` checks initial deployment and additive default-group merging without overwriting user changes or restoring deleted defaults. Artifact tests compare `UserDefaults/wallpaper_loops.json` with its embedded source snapshot and verify bundled wallpaper UIDs. The extended UI case `Library.WallpaperLoop.ManageAddAndClose` covers group editing, multi-selection, save/reopen and close behavior. See [initial configuration](../resources/UserDefaults/README.md).

`LoopModeRuntimeTests` and the `WallpaperControl_ModeTests` scheduling/background cases use virtual time and controlled asynchronous completions to check deadlines, stale ticks, pause/resume, independent displays, cancellation, late results, partial failures, player reuse and mode cleanup. Navigation cases verify backward wrapping, bounded actual playback history, random selection without adjacent repeats, size-based recent-three/recent-five avoidance, unavailable-candidate fallback, recent events after history navigation, missing history entries, failed/cancelled selections and order changes queued behind an active switch. `WallpaperLoopRpcTests` covers validation, current-mode dispatch and notification-stream cleanup/coalescing; `WallpaperLoopWorkflowTests` exercises the real named pipe. The UI logic cases cover stale replies, target changes, busy/cancelled/failed operations, interval/order synchronization, previous availability and preserving another group's draft.

On-demand selection cases verify one metadata read per unavailable member across history/random fallback, a complete bounded random pass, last-use ordering of repeated recent entries, recovery after cancellation and collection of disposed modes while their restore-event publisher remains alive. Navigation/order RPC cancellation and connection failures must preserve the displayed state, release busy flags and allow retry. An allocation regression check compares ten selections over 8 and 50,000 members with completed in-memory resolvers, excluding construction/warmup; it guards against complete candidate-array allocation per switch and is not an end-to-end playback benchmark.

Playback fallback cases in `LoopModeRuntimeTests.ApplyFallback` share one candidate enumeration and group snapshot across failed applies. They verify next/previous/random and timed switching, each unavailable or failed member attempted at most once, no failed playback-history entries, pre-selection source failures, cancellation, stale retries after schedule changes and policy-pause boundaries, and bounded failure followed by manual recovery. Partial application retains successful players and pauses without selecting another member. Named-pipe workflow cases cover first-start fallback, all-startup-failed cleanup and retry for all three arrangements. These use player doubles; actual process startup is covered separately by real UI acceptance.

Live-group cases in `LoopModeFactoryTests`, `LoopModeRuntimeTests.GroupChanges` and `WallpaperLoopWorkflowTests` verify saved membership/order/disabled changes without recreating the mode, new member resolution, remapped navigation history, timer/pause preservation, empty/deleted/unreadable groups and recovery. A selection uses one group snapshot; repeated saves during delayed resolution apply the latest version on the next selection. Cancelled reads must not publish late state. Store/factory cases lock the catalog to prove unchanged selections use the cache, and RPC cases cover save notifications, UI connection synchronization and all three arrangements. Editor cases require publication before notification, no notification after a failed save, and a baseline matching the committed file with retryable state after failed notification; playback must not modify the saved group file.

Persistence cases in `WallpaperLoopPersistenceTests` recreate Core services from real isolated layout files and check direct mode restoration, independent/shared targets, current UID/options/pause preservation, disabled or missing members, malformed/unsupported state, normal fallback, all-unavailable repair, explicit close/stop and shutdown preservation. Cancellation cases block mode creation, close one/all targets during restoration, and require no fallback player or retained startup entry; failed replacement with a removed old mode must still allow a valid normal fallback. Runtime cases use virtual time to check a full interval after restore without restoring policy pause or navigation history. Mode tests check unchanged-state write suppression and write-failure retry. Factory restoration cases cover legacy-layout adaptation, explicit Normal/Loop dispatch, fallback ignoring damaged snapshots, target/cancellation forwarding, and preservation of saved image/3D runtime types, depth paths and effects across all three arrangements; layout cases retain missing-metadata close behavior and read-error preservation. Players remain test doubles; these cases do not establish installed-app or desktop acceptance.

`WallpaperLoopLayoutTests` covers all six directed layout transitions, primary-screen selection and fallback to the first available target, preserving current UID/options/pause and leaving the group catalog unchanged. Injected startup failures verify rollback of shared/independent targets, mixed Normal/Loop modes and the persisted arrangement. If both conversion and rollback fail, the saved files must remain intact and a repaired Core startup must restore the loop. Controlled concurrent restores must leave the newer loop intact, including when their requested arrangements differ; owner tests reject outdated restore requests and switches whose metadata read finishes after the arrangement changes. These cases use isolated files and player doubles, without opening application windows.

`WallpaperLoopReconnectTests` raises monitor events against isolated Core services to check independent Normal/Loop restoration without restarting another target, duplicate-player repair without replacing the active mode/player, shared Normal/Loop playback preservation, all-display disconnect/reconnect, explicit close, duplicate notifications and failed-restore retry. Failed duplicate-player startup must leave existing playback intact, clean up the failed player and allow repair after another reconnect. Resolution-only changes check exact native window positions/sizes without creating players, replacing modes or changing saved layouts/group files. Expand also checks the retained player's new primary-monitor association. Rapid reconnect and a user group selection still being created are covered across all three arrangements; an older automatic restore's normal fallback must not replace the newer request. Assertions read actual saved layouts and group files and preserve current UID/options/pause and shared history availability. Players and monitor events remain test doubles; physical display hotplug still requires desktop acceptance.

Policy-pause cases in `LoopModeRuntimeTests`, `WallpaperControl_ModeTests` and `PlaybackCoordinatorTests` use virtual time and explicit playback-state inputs to verify independent/shared targets, ordered state merging, unchanged-state coalescing, initial pause, manual/failure pause preservation, stale queued ticks, slow metadata resolution, player loss/recovery, notification lock boundaries, event teardown and bounded monitor-state caching. UI logic and RPC checks preserve the separate policy-pause flag; the float has localized status text. These are headless signals, not actual fullscreen, power-state or desktop acceptance.

`Application.WallpaperLoop.FloatStartPauseNextResumeStopAndReopen` uses isolated real Core/UI sessions and two imported images. It starts the loop through the production screen-controls float, observes a timed change, checks a full paused interval, previous/next and random history. While paused, it disables and re-enables a member through the production group manager, saves, and verifies the next selection uses the updated group without changing playback options. It reopens UI, then fully restarts Core with the retained profile and checks the restored current wallpaper, group, pause, order and interval. It resumes and stops while retaining the current player/layout, verifies playback did not modify the group catalog, then closes the wallpaper and exits normally. Run it with `-Module WallpaperLoop`; it is registered in both the host and required extended acceptance inventory. This case requires the interactive desktop; headless scheduling tests do not establish its outcome.

Implement new cases under `Cases` and register them in `App.xaml.cs`; the runner and CI do not maintain hardcoded case names or counts.

- Commit shared test infrastructure and the smallest real scenario separately.
- Add one module per subsequent commit, including any necessary shared helpers.
- Verify real interaction, backend persistence, reopened state, and process cleanup before moving to the next module.
- Document uncovered behavior and known errors in reports. Keep cross-module fixes in separate commits.
- Do not commit reports, runtime logs, or unrelated local changes with a feature.

The reviewed prebuilt FFmpeg/FFprobe executables, licenses and build manifest live in `src/VirtualPaper.ML/Tools/FFmpeg`. Build/publish only copy them beside consuming hosts; no compiler or FFmpeg download is required. The optional maintenance recipe is documented in [resources/ffmpeg](../resources/ffmpeg/README.md). Artifact tests compare the bundled tool with embedded source metadata and its executable checksum.

The shared image/video enhancement form provides scale (1x/2x/4x/8x) and target-resolution modes. Presets 2K/4K/6K/8K fit the original aspect ratio within 2560x1440, 3840x2160, 6144x3456 and 7680x4320, swapping bounds for portrait inputs and aligning even edges. Only videos expose original/24/30/60 FPS and optional local RIFE interpolation when raising FPS. Adjacent frames are selected on the original timeline before super-resolution; strong scene changes and the tail frame are held. No whole-video cache is used. RIFE CPU and DirectML integration tests verify motion, odd-size padding and source preservation; production-pipeline tests verify actual intermediate motion, frame counts, duration, audio and cancellation/failure cleanup. Resolution tests cover common aspect ratios and multi-stage targets beyond 8x. Image and video comparison dialogs share a preferred width of 1200 and a preview bounded to 1100×660, preserving aspect ratio within the host window.

RIFE follows the other ML models: implementation, Interfaces, Utils and ai_models live under `src/VirtualPaper.ML/FrameInterpolation`. The ONNX weights are included with the source and copied into `Plugins/ML/FrameInterpolation/ai_models/rife_v4.25.onnx` for application and test output. Build/runtime do not download the model. Artifact tests keep the expected file size and SHA-256 in the test assembly and verify the shipped weights and full license without a source checkout. Model provenance is recorded in `doc/legal/THIRD-PARTY.txt`.

Video restoration/upscaling defaults to Quality (x4plus), with an optional Fast (x4v3) setting. Images keep Quality; interpolation-only tasks acquire neither super-resolution model. ML tests cover keyed provider routing, task-owned model/session lifetimes, isolated CPU/GPU preferences and fallback state, cancellation/failure cleanup and unavailable Fast providers; UI logic tests cover task snapshots, image switching, reset and visibility. Integration tests run the actual Fast weights on CPU/requested GPU and verify restored/upscaled videos preserve frames, FPS, audio and source bytes. Artifact tests verify the bundled `Plugins/ML/SuperResolution/ai_models/realesr-general-x4v3.onnx` hash/size and existing BSD license. The maintainer export recipe is `resources/tools/Export-RealEsrganFast.py`; application builds use the pre-exported model.
