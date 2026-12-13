# Monaco runtime

[English](README.md) | [简体中文](README.zh-CN.md)

VirtualPaper ships Monaco 0.55.1 with its vendored DOMPurify rebuilt at 3.5.0, covering GHSA-hrxw-jjj6-2g2j and GHSA-qm7q-q8h9-jg8q. The editor API and AMD loader stay on 0.55.1. Updating only `package.json` does not update the sanitizer embedded in the JavaScript bundles.

To reproduce the security patch from the repository root (PowerShell 7.2+, Node.js 22.12+ and npm):

```powershell
pwsh -NoProfile -File .github/scripts/rebuild-monaco.ps1
```

The script verifies the upstream source archive and DOMPurify package checksums, restores only the root dependencies required by the LSP/AMD build using the upstream lockfile, and restores the LSP client's own locked dependencies. Installation scripts are disabled. Unused upstream test/server tools, including `glob`, are not installed. The script replaces the core package's vendored sanitizer input and uses upstream's LSP and AMD builds. It stages the runtime under a new ignored `TestResults/monaco-rebuild-*/runtime/package` directory; it does not change tracked assets automatically.

The shipped `package.json` records runtime dependencies and upstream version/license metadata only; it does not include upstream development dependencies or build scripts. Rebuilds use the verified upstream source and lockfiles, not the shipped manifest as an npm build project.

Replace the tracked `monaco-editor-0.55.1/package/min` directory with the staged `min` directory, and copy the staged `package.json` and `DOMPurify.LICENSE`. Remove old hashed bundles instead of combining two builds. Keep the Monaco license and third-party notices. Do not commit the upstream checkout, `node_modules`, ESM sources or archives.

Rebuild the complete Release solution, run the relevant Web/artifact project tests, and check the editor runtime. For full UI acceptance, verify the real Web editor opens, edits, saves and reopens a project. Confirm the packaged bundle contains DOMPurify 3.5.0, rather than checking metadata alone. When adopting a newer upstream Monaco, inspect its actual bundled sanitizer version before removing this patch.
