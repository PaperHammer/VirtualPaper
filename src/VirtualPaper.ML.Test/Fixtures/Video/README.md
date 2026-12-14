# Synthetic video test fixtures

These small first-party fixtures contain only FFmpeg-generated test patterns and a 440 Hz tone. They contain no recordings or downloaded media. They are copied only to the ML test output, never to the application/installer payload.

| File | Purpose |
| --- | --- |
| `mpeg4.mp4` | MPEG-4 Part 2, 160x120, six distinct frames at 30 FPS; remuxed into MOV/MKV/3GP/3G2 inputs |
| `mjpeg.avi` | Motion JPEG, 160x120, six distinct frames at 30 FPS |
| `wmv2.wmv` | WMV2, 160x120, six distinct frames at 30 FPS; also remuxed into ASF |
| `wmv2-wma.wmv` | WMV2 and WMA2, 320x240, eighteen distinct frames at 30 FPS |
| `tone.m4a` | AAC stereo, 48 kHz, 0.6 seconds; copied into generated H.264 fixtures |

Regenerate into a **new directory** with a full developer FFmpeg build:

```powershell
pwsh -NoProfile -File resources/tools/Generate-TestVideoFixtures.ps1 -FfmpegPath '<full-ffmpeg.exe>' -OutputDirectory '<new-directory>'
```

The checked-in files were generated with FFmpeg 9.1. The bundled application tool intentionally only decodes these legacy video/audio codecs; tests must not depend on additional Windows codecs, NVIDIA hardware, a downloaded tool or a new codec in the shipped application. Generated H.264 fixtures use the bundled `libx264` encoder directly. Codec, dimensions, frame count, decoded output and track preservation are asserted by the integration tests.
