#Requires -Version 7.2
param(
    [Parameter(Mandatory)][string]$FfmpegPath,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../../src/VirtualPaper.ML.Test/Fixtures/Video')
)
$ErrorActionPreference = 'Stop'
[void](New-Item -ItemType Directory -Force -Path $OutputDirectory)
# Developer-only generation: the bundled tool decodes these legacy codecs but does not encode them.
# All pictures/audio are synthetic; CI only copies the tiny resulting fixtures.
$cases = @(
    @{ Name = 'mpeg4.mp4'; Arguments = @('-f','lavfi','-i','testsrc2=size=160x120:rate=30','-frames:v','6','-c:v','mpeg4','-q:v','3') },
    @{ Name = 'mjpeg.avi'; Arguments = @('-f','lavfi','-i','testsrc2=size=160x120:rate=30','-frames:v','6','-c:v','mjpeg','-q:v','3','-pix_fmt','yuvj420p') },
    @{ Name = 'wmv2.wmv'; Arguments = @('-f','lavfi','-i','testsrc2=size=160x120:rate=30','-frames:v','6','-c:v','wmv2','-q:v','3') },
    @{ Name = 'tone.m4a'; Arguments = @('-f','lavfi','-i','sine=frequency=440:sample_rate=48000:duration=0.6','-ac','2','-c:a','aac','-b:a','128k') },
    @{ Name = 'wmv2-wma.wmv'; Arguments = @('-f','lavfi','-i','testsrc2=size=320x240:rate=30','-f','lavfi','-i','sine=frequency=440:sample_rate=48000:duration=0.6','-frames:v','18','-c:v','wmv2','-q:v','3','-c:a','wmav2','-b:a','96k','-ac','2','-shortest') }
)
foreach ($case in $cases) {
    & $FfmpegPath -hide_banner -loglevel error -nostdin -n @($case.Arguments) (Join-Path $OutputDirectory $case.Name)
    if ($LASTEXITCODE -ne 0) { throw "Fixture generation failed: $($case.Name)" }
}
