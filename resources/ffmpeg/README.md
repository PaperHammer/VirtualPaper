# Prebuilt FFmpeg video dependency

The reviewed x64 executable, LGPL text, NVIDIA header notices and build manifest
live in `src/VirtualPaper.ML/Tools/FFmpeg`. Application builds and CI only copy
these four files beside consuming hosts; they never compile or download FFmpeg.
EXE and MSIX include the same payload through existing copy/publish rules.

This small build copies local container streams and provides one HEVC hardware
encoder (`hevc_nvenc`) plus raw-frame input. It has no network protocols, software
video encoders, FFplay, FFprobe or external codec libraries. Source is FFmpeg 9.1,
LGPL 2.1 or later; NVIDIA headers retain their original notices. The executable
is about 2.2 MB. HEVC hardware encoding uses the installed NVIDIA driver; a CUDA
toolkit is not required by the application. The application tries the Windows HEVC encoder first and uses NVENC if that is unavailable. GPU/driver support is checked before
an enhancement task is created. Unsupported devices receive a warning.

Enhancement preserves the source extension/container and its first audio track,
not the source video codec. Up to the existing 4K H.264 range, Windows/OpenCV is
used with a native Windows fallback. Larger outputs try native Windows HEVC, then bundled NVENC hardware encoding
and require MP4/M4V, MOV or MKV input. No extra conversion copy is produced. WebM
is excluded. Non-MP4 results open through the associated video player after the
comparison dialog; library import retains its existing supported formats.

Odd video target dimensions are accepted. After enhancement, the last column
and row are replicated when needed to produce even encoding dimensions; the
displayed output size includes this padding. The aligned result is limited to
8192 pixels per edge and 147,456 padded 16x16 encoding blocks. Images retain their separate 100 MP/32768-edge
limit. Actual encoder support is checked against the chosen size, FPS and
container; accepting an 8K/60fps output does not promise real-time AI inference.

## Optional dependency maintenance

`build.json` pins FFmpeg, NV codec headers and a maintainer-only pkg-config tool
with SHA-256 checksums. Use x64 MinGW GCC/mingw32-make and Git Bash (or MSYS2):

```powershell
pwsh -NoProfile -File .github/scripts/Build-Ffmpeg.ps1 -MinGWBin 'C:/mingw64/bin'
```

`-BashPath`, `-SourceArchive` and `-OutputDirectory` support nonstandard paths.
For offline maintenance, also prepopulate `nv-codec-headers.tar.gz` and
`pkgconf.pkg.tar.zst` in the output cache using the pinned recipe. Source and
objects stay under `src/VirtualPaper.ML/obj/ffmpeg`. After media verification,
replace all four payload files together. Retain the source recipe and original
notices when redistributing an updated binary. NVIDIA headers and pkg-config
are build inputs; no maintainer DLLs are copied into the application.

`FfmpegPayloadTests` validates deployed hashes, recipes and notices against
embedded expectations, without checking out source in artifact-test jobs.
