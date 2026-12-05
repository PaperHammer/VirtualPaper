param(
    [string]$OutputDirectory,
    [string]$SourceArchive,
    [string]$MinGWBin,
    [string]$BashPath,
    [int]$Jobs = 8
)
$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$configPath = Join-Path $repositoryRoot 'resources/ffmpeg/build.json'
$config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repositoryRoot 'src/VirtualPaper.ML/obj/ffmpeg' }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
[IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null
$dist = Join-Path $OutputDirectory 'dist'
$manifestPath = Join-Path $dist 'build.json'
$executable = Join-Path $dist 'ffmpeg.exe'
$fingerprint = (Get-FileHash -LiteralPath $configPath -Algorithm SHA256).Hash + (Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash
# Several project references may prepare the same native payload concurrently.
$lock = $null
$deadline = [DateTime]::UtcNow.AddMinutes(20)
while ($null -eq $lock) {
    try { $lock = [IO.File]::Open((Join-Path $OutputDirectory 'build.lock'), 'OpenOrCreate', 'ReadWrite', 'None') }
    catch [IO.IOException] {
        if ([DateTime]::UtcNow -ge $deadline) { throw 'Timed out waiting for the FFmpeg build lock.' }
        Start-Sleep -Milliseconds 200
    }
}
try {
    if ((Test-Path -LiteralPath $manifestPath) -and (Test-Path -LiteralPath $executable)) {
        $previous = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
        if ($previous.fingerprint -ceq $fingerprint -and
            $previous.sha256 -eq (Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash -and
            (Test-Path -LiteralPath (Join-Path $dist 'COPYING.LGPLv2.1'))) {
            Write-Host 'FFmpeg mux-only: verified cached build.'
            return
        }
    }
    if (-not $MinGWBin) {
        $gcc = Get-Command gcc.exe -ErrorAction SilentlyContinue
        $candidates = @(
            $(if ($gcc) { Split-Path -Parent $gcc.Source }),
            'C:/mingw64/bin', 'C:/ProgramData/mingw64/mingw64/bin',
            'C:/msys64/mingw64/bin', 'C:/msys64/ucrt64/bin'
        )
        $MinGWBin = $candidates | Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ 'gcc.exe')) } | Select-Object -First 1
    }
    if (-not $MinGWBin -or -not (Test-Path -LiteralPath (Join-Path $MinGWBin 'mingw32-make.exe'))) {
        throw 'Building FFmpeg requires x64 MinGW GCC and mingw32-make. Pass -MinGWBin or add them to PATH. See resources/ffmpeg/README.md.'
    }
    if (-not $BashPath) {
        $git = Get-Command git.exe -ErrorAction SilentlyContinue
        $gitRoot = if ($git) { Split-Path -Parent (Split-Path -Parent $git.Source) }
        $candidates = @(
            $(if ($gitRoot) { Join-Path $gitRoot 'usr/bin/bash.exe' }),
            "$env:ProgramFiles/Git/usr/bin/bash.exe", 'C:/msys64/usr/bin/bash.exe'
        )
        $BashPath = $candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
    }
    if (-not $BashPath) { throw 'Building FFmpeg requires Git for Windows Bash or MSYS2. Pass -BashPath.' }
    $archive = Join-Path $OutputDirectory "ffmpeg-$($config.version).tar.xz"
    if ($SourceArchive) { Copy-Item -LiteralPath $SourceArchive -Destination $archive -Force }
    if (-not (Test-Path -LiteralPath $archive)) {
        Invoke-WebRequest -Uri $config.sourceUrl -OutFile $archive
    }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $config.sourceSha256) {
        throw 'FFmpeg source checksum mismatch. The archive will not be extracted or compiled.'
    }
    $sourceRoot = Join-Path $OutputDirectory ('source/' + $fingerprint.Substring(0, 16))
    [IO.Directory]::CreateDirectory($sourceRoot) | Out-Null
    & tar -xf $archive -C $sourceRoot
    if ($LASTEXITCODE -ne 0) { throw 'FFmpeg source extraction failed.' }
    $source = Join-Path $sourceRoot "ffmpeg-$($config.version)"
    # Header-only NVENC dependency and maintainer pkg-config tool; neither adds a runtime DLL to the application.
    $headersArchive = Join-Path $OutputDirectory 'nv-codec-headers.tar.gz'
    if (-not (Test-Path -LiteralPath $headersArchive)) { Invoke-WebRequest -Uri $config.nvCodec.sourceUrl -OutFile $headersArchive }
    if ((Get-FileHash -LiteralPath $headersArchive -Algorithm SHA256).Hash -ine $config.nvCodec.sourceSha256) { throw 'NVENC header checksum mismatch.' }
    & tar -xf $headersArchive -C $sourceRoot
    if ($LASTEXITCODE -ne 0) { throw 'NVENC header extraction failed.' }
    $headers = Join-Path $sourceRoot "nv-codec-headers-n$($config.nvCodec.version)"
    $pkgArchive = Join-Path $OutputDirectory 'pkgconf.pkg.tar.zst'
    if (-not (Test-Path -LiteralPath $pkgArchive)) { Invoke-WebRequest -Uri $config.pkgConfig.url -OutFile $pkgArchive }
    if ((Get-FileHash -LiteralPath $pkgArchive -Algorithm SHA256).Hash -ine $config.pkgConfig.sha256) { throw 'pkg-config checksum mismatch.' }
    $pkgRoot = Join-Path $OutputDirectory 'pkgconf'
    [IO.Directory]::CreateDirectory($pkgRoot) | Out-Null
    & tar -xf $pkgArchive -C $pkgRoot
    if ($LASTEXITCODE -ne 0) { throw 'pkg-config extraction failed.' }
    $pcDirectory = Join-Path $headers 'pkgconfig'
    [IO.Directory]::CreateDirectory($pcDirectory) | Out-Null
    $includePath = (Join-Path $headers 'include').Replace('\', '/')
    "Name: ffnvcodec`nDescription: NVIDIA codec headers`nVersion: $($config.nvCodec.version)`nCflags: -I$includePath`nLibs:`n" |
        Set-Content -LiteralPath (Join-Path $pcDirectory 'ffnvcodec.pc') -Encoding utf8NoBOM
    $oldPath = $env:PATH
    $oldTmp = $env:TMPDIR
    $oldPkg = $env:PKG_CONFIG_PATH
    $env:PKG_CONFIG_PATH = $pcDirectory
    $env:PATH = "$(Join-Path $pkgRoot 'mingw64/bin');$MinGWBin;$(Split-Path -Parent $BashPath);$oldPath"
    $env:TMPDIR = Join-Path $OutputDirectory 'tmp'
    [IO.Directory]::CreateDirectory($env:TMPDIR) | Out-Null
    Push-Location $source
    try {
        $machine = & gcc -dumpmachine
        if ($LASTEXITCODE -ne 0 -or $machine -notmatch '^x86_64-.*mingw32$') { throw 'FFmpeg requires an x64 Windows MinGW toolchain.' }
        $compiler = (& gcc --version | Select-Object -First 1)
        & $BashPath --noprofile --norc ./configure @($config.configure) *> (Join-Path $OutputDirectory 'configure.log')
        if ($LASTEXITCODE -ne 0) { throw "FFmpeg configure failed. See $OutputDirectory/configure.log" }
        & $BashPath --noprofile --norc -c "mingw32-make -j$([Math]::Max(1, $Jobs)) ffmpeg.exe" *> (Join-Path $OutputDirectory 'build.log')
        if ($LASTEXITCODE -ne 0) { throw "FFmpeg compilation failed. See $OutputDirectory/build.log" }
        [IO.Directory]::CreateDirectory($dist) | Out-Null
        Copy-Item -LiteralPath (Join-Path $source 'ffmpeg.exe') -Destination $executable -Force
        Copy-Item -LiteralPath (Join-Path $source 'COPYING.LGPLv2.1') -Destination $dist -Force
        $notices = foreach ($header in (Get-ChildItem -LiteralPath (Join-Path $headers 'include/ffnvcodec') -Filter '*.h' | Sort-Object Name)) {
            $notice = [regex]::Match((Get-Content -LiteralPath $header.FullName -Raw), '(?s)\A/\*.*?\*/').Value
            if (-not $notice) { throw "Missing NVIDIA header notice: $($header.Name)" }
            "$($header.Name)`n$notice`n"
        }
        $notices -join "`n" | Set-Content -LiteralPath (Join-Path $dist 'NV-CODEC-LICENSE.txt') -Encoding utf8NoBOM
        @{
            version = $config.version; sourceUrl = $config.sourceUrl; sourceSha256 = $config.sourceSha256
            configure = $config.configure; compiler = $compiler; fingerprint = $fingerprint
            nvCodec = $config.nvCodec; pkgConfig = $config.pkgConfig
            sha256 = (Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash
        } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifestPath -Encoding utf8
        Write-Host "FFmpeg container copy and HEVC hardware encoder ready: $executable"
    }
    finally { Pop-Location; $env:PATH = $oldPath; $env:TMPDIR = $oldTmp; $env:PKG_CONFIG_PATH = $oldPkg }
}
finally { $lock.Dispose() }
