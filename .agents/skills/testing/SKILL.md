---
name: testing
description: Run, select, extend or diagnose VirtualPaper local tests and installed-app acceptance; trace their relationship to Pre-merge Check and Pre-release workflows. Use for changes to test runners, UI acceptance, packaging verification or workflow test gates.
---

# VirtualPaper testing

Run commands from the repository root in PowerShell 7.2+. Read [AGENTS.md](../../../AGENTS.md) for the process/module map and execution boundaries. Use the existing runners; do not recreate their installer handling, process isolation or report validation in a temporary script.

## Select the test layer

| Request or changed area | Entry point |
| --- | --- |
| Complete local regression, before-merge installed acceptance | `test/Run-Tests.ps1` |
| Core, UI logic, image/Web editor logic, reusable components, ML, shaders or packaged files | `test/Run-ProjectTests.ps1` after the complete Release build |
| Actual controls, navigation, language/theme, tray, editors, UI process lifecycle | `test/Run-UIOperationTests.ps1` |
| A specific real installer, first-run language or install/uninstall behavior | `test/Run-InstallerTests.ps1` |
| Workflow DAG, report gates, desktop detection, version/release scripts | `.github/scripts/validate-test-workflow.ps1` |

Read the [testing guide](../../../test/README.md) ([中文](../../../test/README.zh-CN.md)) for module coverage and prerequisites. Read the [workflow guide](../../../.github/workflows/README.md) ([中文](../../../.github/workflows/README.zh-CN.md)) when working on CI, PR inputs, versioning or retries. Scripts and workflow YAML take precedence over stale examples or previous-run counts.

## Complete local acceptance

Requires Windows, elevated PowerShell, Visual Studio with the solution's Windows/WinUI tools, .NET 10 SDK, Node.js, Inno Setup 6.7.1 and the application runtime prerequisites. Real extended UI cases also require the bundled Real-ESRGAN and Depth Anything models; consult the testing guide for paths. A usable desktop is needed for real UI acceptance.

```powershell
pwsh -NoProfile -File test/Run-Tests.ps1
# Also select the regular ML project's optional integration category:
pwsh -NoProfile -File test/Run-Tests.ps1 -IncludeMLIntegration
# For a nonstandard Inno Setup installation:
pwsh -NoProfile -File test/Run-Tests.ps1 -InnoSetupCompiler 'C:\tools\InnoSetup\ISCC.exe'
```

The runner validates workflow contracts, rebuilds Release, runs nine project jobs in parallel, compiles ISS, then completes mandatory smoke: English install/startup/normal exit → Chinese same-package reinstall → preserved/fresh-profile startup/normal exits → uninstall. It then runs independent extended UI against the Release output with its own real Core/UI sessions. Local failures block later phases; smoke cleanup still runs. Reports use a fresh `TestResults/local-acceptance-*` directory. Do not describe UI as borrowing the smoke installation.

Installer runs change actual installed files, shortcuts and uninstall registration. Check the user's authorization and any current constraints before executing them. The clean-install guard rejects an existing daily installation; do not bypass it or automatically uninstall that application. Preserve user data. Test runs may occupy the foreground; honor any request to defer real UI interaction.

`-IncludeMLIntegration` controls the regular ML project only. The complete runner always requests the independent extended UI suite, which already includes real inference and depth rendering. Missing UI models fail that suite. Do not silently substitute the standard suite.

To inspect the result with release-strength no-skip validation, use the same completed result directory:

```powershell
pwsh -NoProfile -File test/Summarize-TestResults.ps1 -Root '<result-directory>' -RequireFullAcceptance
```

This validates existing evidence; it does not run missing tests, package a new release or synchronize versions. If selected ML integration cases were skipped for missing model files, strict validation fails.

## Focused development

Build application/UI/test dependencies together through the solution, using Visual Studio MSBuild:

```powershell
msbuild src/VirtualPaper.sln /t:Build /p:Configuration=Release '/p:Platform=Any CPU' /restore /m
pwsh -NoProfile -File test/Run-ProjectTests.ps1 -JobId test-core -ResultsDirectory "TestResults/core-review-$([guid]::NewGuid().ToString('N'))"
pwsh -NoProfile -File test/Run-ProjectTests.ps1 -JobId test-ui-logic -ResultsDirectory "TestResults/ui-review-$([guid]::NewGuid().ToString('N'))"
```

Use Developer PowerShell or locate MSBuild via `vswhere.exe`; do not hard-code another machine's Visual Studio path. Read `Get-ProjectTestSpecs` in `test/TestReportSupport.ps1` for all nine valid job IDs and their report paths. The focused project runner uses `--no-build`; UI project script checks also run separately in CI:

```powershell
node .github/scripts/test-atmosphere.cjs
node .github/scripts/test-depth-player.cjs
```

For actual UI operations:

```powershell
pwsh -NoProfile -File test/Run-UIOperationTests.ps1 -Configuration Release -NoBuild -Module GeneralSettings
pwsh -NoProfile -File test/Run-UIOperationTests.ps1 -Configuration Release -NoBuild -Suite Extended
```

Omit `-NoBuild` to have the UI runner build the complete solution first. `-Module` selects application cases by name; consult `test/VirtualPaper.UIOperationTest/App.xaml.cs` for valid names. It cannot be combined with `-Suite Extended`. Component cases run with the standard/extended suites. `VirtualPaper.UIOperationTest` is a WinUI executable, not a `dotnet test` project. Do not use Sandbox, mock away the backend or directly launch UI in place of the Core production path. Tests must retain session isolation, real persistence checks and normal-exit assertions.

For required smoke against an existing installer:

```powershell
pwsh -NoProfile -File test/Run-InstallerTests.ps1 -InstallerPath '<setup.exe>' -NoBuild
```

English installation followed by Chinese same-package reinstall is the default; `-InstallerLanguage chinese` reverses the order. Retained profiles must keep their language, preferences and wallpaper files; a fresh profile must follow the second installer language. Each session must exit normally. Smoke uninstalls before the independent UI suite starts locally. Application/host dependencies must match; rebuild the solution and installer if hashes differ.

## Results, failures and skips

- Read exit status **and** fresh raw reports. A process exit code of zero alone does not establish that UI ran.
- Project jobs produce TRX and, for the eight regular projects, Cobertura. Coverage measures executed source lines, not UI completeness. `TestReportSupport.ps1` validates counts, outcomes and unhandled exceptions.
- `test-results-installer/installer-results.json` records required install/open/reinstall/preserved-profile/fresh-start/uninstall; `test-results-ui-operation/ui-operation-results.json` records actual cases. `.artifacts` folders retain logs, isolated settings and environment evidence. Use `Summarize-TestResults.ps1` for combined validation.
- Headless smoke runs retain silent install/reinstall/uninstall diagnostics but fail because startup/profile checks were skipped. Independent UI may explicitly skip when its desktop is unavailable. A valid UI skip has `Status=Skipped`, `Passed=false`, `ExpectedCount=0` and desktop evidence. Never report it as UI passed. An activation failure or timeout after startup remains a failure.
- A Codex sandbox desktop is not the interactive Default desktop. If execution is authorized, use the environment's supported elevated/unsandboxed execution path for real desktop tests; do not change desktop eligibility checks.
- Session locking, startup registration and persistent system-setting UI cases remain excluded. Real idle tests are opt-in and require no input; do not include them in routine acceptance without the user's arrangement.
- Preserve failed reports. Fix the demonstrated failure and rerun with a new report path. Do not mask problems by deleting checks, increasing timeouts without evidence, or treating forced cleanup as normal exit.

## Workflow changes

Manual Package (manual-package.yml) builds a selected source branch and uploads EXE/MSIX/Both without running project test suites, installing applications or publishing. It reuses the existing package scripts and records the checked-out SHA; MSIX uses an isolated signed test identity and public certificate. Package creation is not acceptance evidence.

Pre-merge and Pre-release run independent acceptance. Release does not query prior Pre-merge statuses; channel labels select the current release only, while Pre-merge always tests both package channels.

Entry workflows remain manual `workflow_dispatch` only; `package-acceptance.yml` is `workflow_call` only. Pre-merge always packages EXE and MSIX; Pre-release selects MSIX using the merged PR's `channel:msstore` label. One Windows job builds Release once, runs all nine registered suites in independent PowerShell processes (at most three concurrently) through `test/Run-AllProjectTests.ps1`, then packages the selected channels. Each process reuses the no-build runner and retains its original reports. Only installers, one installed-test-tool artifact and original reports cross machines; no source/product/test-runtime/MSIX intermediate artifacts are generated or uploaded. Project suites do not depend on `packages-ready`; `Packages Ready` aggregates selected packages and `Tests Passed` aggregates all nine project outcomes without checkout, downloads or reruns. Each channel call to `package-acceptance.yml` waits for its own package, `Tests Passed`, tool upload and `Workflow Contracts`, without requiring the other channel to succeed; both calls wait for the shared Windows job to finish; `Packages Ready` remains required by the final summary; failures, cancellations, skips and missing results cannot pass the test gate. Build, project processes and packaging reuse one local NuGet cache. Rerunning build/test/package requires a complete new run so installed reports match the fresh package identities/hashes; UI-only or draft retries can reuse unchanged retained inputs. Each call creates independent `smoke` and `ui` jobs without a dependency between them. The four jobs run in parallel on separate fresh GitHub-hosted `windows-latest` VMs, each installing/uninstalling its own copy of the same frozen package and using its own profile. Keep the fixed hosted runner and runtime environment guard; two runner processes on a shared self-hosted desktop do not provide this isolation. Package verification, project tests, smoke and uploads remain mandatory. Only the extended UI job uses job-level `continue-on-error`; its steps do not mask failures, so failed UI checks remain visible. Both CI summaries pass `-AllowUIFailure` and require `ui_upload_result=success`, readable uploaded UI/lifecycle reports and the actual `ui_run_result`. A crashed/timed-out host writes a Failed diagnostic report without inventing case results. Failed/skipped extended UI remains visible and non-blocking; missing uploads/reports, failed smoke, changed source/package hashes and invalid identities still block success. Local runners and summaries remain strict by default. EXE UI installs its own copy through `Run-InstallerTests.ps1 -ExtendedUIReportPath`; MSIX jobs consume `Run-MsixTests.ps1 -PackageArtifact ... -Mode Smoke|UI` without rebuilding. Retain both raw smoke/UI artifacts for each selected channel even when it fails; its overall job result cannot replace those reports. After summary success, version synchronization creates one bump on main and merges that updated main into latest dev with `--no-ff`, then atomically pushes both refs. Conflicting text hunks prefer main (`-X theirs`); remaining conflicted paths use main content/deletion while nonconflicting dev work is preserved. Do not replace the whole dev tree. Git-operation failures abort the pending merge; rejected pushes must not advance either remote ref. Retries must not duplicate commits. Never independently rewrite dev version fields; GitHub gets the EXE/plugin draft, Partner Center gets an uncommitted MSIX draft. Formal Store configuration/credentials are supplied before the selected release; never silently fall back to a test identity. Local defaults remain strict and local tests perform no remote release/status operations. Plugin-only releases skip product-version synchronization and still require the complete selected MSIX.

After changes to scripts, reports or workflow dependencies, run:

```powershell
pwsh -NoProfile -File .github/scripts/validate-test-workflow.ps1
```

This exercises isolated/mock contracts without installing, locking, writing system registration or pushing. It does not replace actual build, install or UI acceptance. Keep the DAG, shared build/runner references and required release gates intact. Update the English/Chinese test and workflow guides alongside changed behavior; update `AGENTS.md` only when its stable entry points or architecture change.
