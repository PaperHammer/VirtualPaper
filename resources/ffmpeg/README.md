# Prebuilt FFmpeg video dependency

The reviewed x64 executable, original licenses/notices and build manifest live
in `src/VirtualPaper.ML/Tools/FFmpeg`. Application builds and CI copy the payload
beside consuming hosts; they never compile or download FFmpeg. EXE and MSIX
include the same payload through existing copy/publish rules.

The payload contains FFmpeg and FFprobe. The same tools read media metadata,
decode local video to in-memory BGR frames, encode enhanced frames and copy the
remaining source tracks into one temporary result. FFprobe verifies the result
before it is moved to the final path. There are no per-frame PNGs or silent-video
intermediates. Network protocols and FFplay are disabled.

Variable-frame-rate inputs are sampled by presentation time at the selected
output FPS. Enhancement streams per-frame timing from FFprobe alongside the raw
pixel decoder, with bounded pipe buffers rather than a complete in-memory frame
table. Thumbnail and first-frame reads do not start the timing reader. Both
processes are stopped on cancellation or early disposal.

One encoder implementation selects NVIDIA NVENC, Windows Media Foundation
hardware encoding, then x264/x265 CPU encoding. Global hardware acceleration
permission controls encoding independently of each task's AI GPU choice; disabling
it selects software encoding. CPU encoding keeps the requested size/FPS and does
not promise real-time speed. NVIDIA encoding uses the installed driver without a
CUDA toolkit. Source decoding is limited to the codecs listed in `build.json`;
HDR and greater-than-8-bit video are rejected before BGR conversion.

Enhancement retains the source container, other video/audio/subtitle/attachment
or data tracks, chapters and metadata through explicit stream copy. Only the
selected main video is re-encoded. Validation checks packet counts, dimensions,
FPS, duration, aspect ratio, color information, copied track formats/timing/tags
and chapters. Muxer-generated codec/format tags may be regenerated; user metadata
must be retained. ASF/WMV rates are calibrated from at most 64 packet timestamps,
and ASF encoding disables B frames to preserve track synchronization. Unsupported
or unpreserved content fails without committing output.
Larger HEVC outputs require MP4/M4V, MOV or MKV input. WebM is excluded. Non-MP4
results open through the associated video player; library import keeps its existing
supported formats.

FFmpeg 9.1 is built with GPL 3 or later enabled. x264/x265 source URLs and checksums
are pinned in `build.json`; all original licenses accompany the tools and offline
legal documents. Both executables are shipped prebuilt; their combined size is
about 26 MiB before installer compression.

Odd video target dimensions are accepted. After enhancement, the last column
and row are replicated when needed to produce even encoding dimensions; the
displayed output size includes this padding. The aligned result is limited to
8192 pixels per edge and 147,456 padded 16x16 encoding blocks. Images retain their separate 100 MP/32768-edge
limit. Actual encoder support is checked against the chosen size, FPS and
container; accepting an 8K/60fps output does not promise real-time AI inference.

## Optional dependency maintenance

`build.json` pins FFmpeg, x264/x265, NV codec headers, NASM and a maintainer-only pkg-config tool
with SHA-256 checksums. Use x64 MinGW GCC/mingw32-make, CMake and Git Bash (or MSYS2):

```powershell
pwsh -NoProfile -File .github/scripts/Build-Ffmpeg.ps1 -MinGWBin 'C:/mingw64/bin'
```

`-BashPath`, `-CMakePath`, `-SourceArchive` and `-OutputDirectory` support nonstandard paths.
For offline maintenance, also prepopulate `x264.tar.gz`, `x265.tar.gz`, `nasm.zip`,
`nv-codec-headers.tar.gz` and `pkgconf.pkg.tar.zst` in the output cache using the pinned recipe. Source and
objects stay under `src/VirtualPaper.ML/obj/ffmpeg`. After media verification,
replace both executables, manifest and all license/notice files together. Retain the source recipe and original
notices when redistributing an updated binary. NVIDIA headers and pkg-config
are build inputs; no maintainer DLLs are copied into the application.

`FfmpegPayloadTests` validates deployed hashes, recipes and notices against
embedded expectations, without checking out source in artifact-test jobs.
