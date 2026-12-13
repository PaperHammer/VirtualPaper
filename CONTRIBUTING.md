# Contributing to VirtualPaper

[English](CONTRIBUTING.md) | [简体中文](CONTRIBUTING.zh-CN.md)

Contributions to code, translations, documentation and bug reports are welcome. Please follow the [code of conduct](CODE_OF_CONDUCT.md). Report security vulnerabilities through the [security policy](SECURITY.md).

## Before starting

- Search existing [issues](https://github.com/PaperHammer/VirtualPaper/issues) and pull requests before opening a new one.
- Use the issue forms for bugs, feature requests, documentation and translations. Include the application version, Windows version, steps to reproduce and expected behavior when reporting a bug. Remove personal information from logs and screenshots.
- Discuss larger features, architecture changes and new dependencies in an issue before implementation.

## Development and validation

VirtualPaper is a Windows application using .NET 10, WPF, WinUI 3 and WebView2. Start with the [developer documentation](doc/README.md) and [development guide](doc/development-guide.md) for prerequisites and process entry points.

From Visual Studio Developer PowerShell at the repository root, build the complete Release solution:

```powershell
msbuild src/VirtualPaper.sln /t:Build /p:Configuration=Release '/p:Platform=Any CPU' /restore /m
```

The solution supplies individual project architecture mappings. Build application and test dependencies together before running focused project tests. For example, for a Core change:

```powershell
pwsh -NoProfile -File test/Run-ProjectTests.ps1 -JobId test-core -ResultsDirectory TestResults/core-review
```

Choose checks appropriate to the change and use a fresh results directory. Report the commands, actual results and any skipped or unavailable checks in the PR. Documentation-only changes need link and formatting checks rather than an application rebuild.

The [testing guide](test/README.md) lists project jobs, real UI tests and complete acceptance. Real UI tests need an active, unlocked Windows desktop. Installer acceptance changes installed files and registration; use a clean test environment and keep the existing daily-install and user-data guards. Focused tests do not replace complete installed acceptance.

CI workflows are manually dispatched by maintainers. Pushing a branch or opening a PR does not start acceptance automatically. See the [workflow guide](.github/workflows/README.md) for CI and release rules.

## Translations and assets

- Edit product translations in `localization/Strings/<locale>/Resources.resw` and supported-language metadata in `localization/LanguageCatalog.json`. Follow the [localization guide](localization/README.md); do not edit generated translation outputs.
- Keep new assets and dependencies attributable and compatible with distribution. Include their source and original license notices where appropriate; see the [copyright and license guide](doc/legal/en-US/README.md#copyright-and-licenses).
- Keep build output, `TestResults`, downloaded models, archives and other temporary files out of commits. Do not manually patch generated or vendored bundles; use the relevant documented build process.

## Pull requests

- Branch from and target `dev` for feature, bug-fix, translation and documentation PRs. Maintainers handle the `dev` to `main` release flow separately.
- Keep each PR focused. Explain the problem, resulting behavior and validation; link a related issue when available.
- Include screenshots for visible UI changes and identify the themes, languages and window sizes actually checked.
- Update affected documentation and localization sources. Preserve existing user data, unrelated work and process boundaries.
- Follow nearby code conventions. AI-assisted contributions follow the same review and validation requirements; repository-specific guidance is in [AGENTS.md](AGENTS.md).
