param(
    [string]$OutputDirectory,
    [string]$SourceArchive,
    [string]$MinGWBin,
    [string]$BashPath,
    [string]$CMakePath,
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
$probeExecutable = Join-Path $dist 'ffprobe.exe'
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
            (Test-Path -LiteralPath $probeExecutable) -and
            $previous.ffprobeSha256 -eq (Get-FileHash -LiteralPath $probeExecutable -Algorithm SHA256).Hash -and
            (Test-Path -LiteralPath (Join-Path $dist 'COPYING.GPLv3')) -and
            (Test-Path -LiteralPath (Join-Path $dist 'X264-LICENSE.txt')) -and
            (Test-Path -LiteralPath (Join-Path $dist 'X265-LICENSE.txt'))) {
            Write-Host 'FFmpeg video encoders: verified cached build.'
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
    if (-not $CMakePath) {
        $cmake = Get-Command cmake.exe -ErrorAction SilentlyContinue
        if ($cmake) { $CMakePath = $cmake.Source }
        else {
            $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
            if (Test-Path -LiteralPath $vswhere) { $CMakePath = & $vswhere -latest -products * -find '**\cmake.exe' | Select-Object -First 1 }
        }
    }
    if (-not $CMakePath) { throw 'Building x265 requires CMake. Pass -CMakePath or add it to PATH.' }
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
    # Software encoders are built once by maintainers, never by application/CI builds.
    foreach ($name in @('x264', 'x265', 'nasm')) {
        $dependency = $config.$name
        $suffix = if ($name -eq 'nasm') { 'zip' } else { 'tar.gz' }
        $dependencyArchive = Join-Path $OutputDirectory "$name.$suffix"
        if (-not (Test-Path -LiteralPath $dependencyArchive)) { Invoke-WebRequest -Uri $dependency.sourceUrl -OutFile $dependencyArchive }
        if ((Get-FileHash -LiteralPath $dependencyArchive -Algorithm SHA256).Hash -ine $dependency.sourceSha256) { throw "$name source checksum mismatch." }
        if ($name -eq 'nasm') { Expand-Archive -LiteralPath $dependencyArchive -DestinationPath $sourceRoot -Force }
        else { & tar -xf $dependencyArchive -C $sourceRoot; if ($LASTEXITCODE -ne 0) { throw "$name extraction failed." } }
    }
    $x264Source = Join-Path $sourceRoot "x264-$($config.x264.version)"
    $x265Source = Join-Path $sourceRoot "x265_$($config.x265.version)"
    $nasmDirectory = Join-Path $sourceRoot "nasm-$($config.nasm.version)"
    $codecPrefix = Join-Path $sourceRoot 'codec-libs'
    $oldPath = $env:PATH
    $oldTmp = $env:TMPDIR
    $oldPkg = $env:PKG_CONFIG_PATH
    $env:PKG_CONFIG_PATH = "$pcDirectory;$(Join-Path $codecPrefix 'lib/pkgconfig')"
    $env:PATH = "$nasmDirectory;$(Join-Path $pkgRoot 'mingw64/bin');$MinGWBin;$(Split-Path -Parent $BashPath);$oldPath"
    $env:TMPDIR = Join-Path $OutputDirectory 'tmp'
    [IO.Directory]::CreateDirectory($env:TMPDIR) | Out-Null
    Push-Location $source
    try {
        $machine = & gcc -dumpmachine
        if ($LASTEXITCODE -ne 0 -or $machine -notmatch '^x86_64-.*mingw32$') { throw 'FFmpeg requires an x64 Windows MinGW toolchain.' }
        $compiler = (& gcc --version | Select-Object -First 1)
        Push-Location $x264Source
        try {
            & $BashPath --noprofile --norc ./configure --enable-static --disable-cli --disable-opencl --bit-depth=8 --chroma-format=420 "--prefix=$($codecPrefix.Replace('\', '/'))" *> (Join-Path $OutputDirectory 'x264-configure.log')
            if ($LASTEXITCODE -ne 0) { throw "x264 configure failed. See $OutputDirectory/x264-configure.log" }
            & $BashPath --noprofile --norc -c "mingw32-make -j$([Math]::Max(1, $Jobs)) install" *> (Join-Path $OutputDirectory 'x264-build.log')
            if ($LASTEXITCODE -ne 0) { throw "x264 build failed. See $OutputDirectory/x264-build.log" }
        }
        finally { Pop-Location }
        $x265Build = Join-Path $sourceRoot 'x265-build'
        & $CMakePath -S (Join-Path $x265Source 'source') -B $x265Build -G 'MinGW Makefiles' -DCMAKE_BUILD_TYPE=Release '-DCMAKE_POLICY_VERSION_MINIMUM=3.5' "-DCMAKE_INSTALL_PREFIX=$codecPrefix" "-DCMAKE_C_COMPILER=$(Join-Path $MinGWBin 'gcc.exe')" "-DCMAKE_CXX_COMPILER=$(Join-Path $MinGWBin 'g++.exe')" "-DNASM_EXECUTABLE=$(Join-Path $nasmDirectory 'nasm.exe')" -DENABLE_SHARED=OFF -DENABLE_CLI=OFF -DENABLE_ASSEMBLY=ON -DENABLE_HDR10_PLUS=OFF *> (Join-Path $OutputDirectory 'x265-configure.log')
        if ($LASTEXITCODE -ne 0) { throw "x265 configure failed. See $OutputDirectory/x265-configure.log" }
        & $CMakePath --build $x265Build --parallel ([Math]::Max(1, $Jobs)) *> (Join-Path $OutputDirectory 'x265-build.log')
        if ($LASTEXITCODE -ne 0) { throw "x265 build failed. See $OutputDirectory/x265-build.log" }
        & $CMakePath --install $x265Build *> (Join-Path $OutputDirectory 'x265-install.log')
        if ($LASTEXITCODE -ne 0) { throw "x265 install failed. See $OutputDirectory/x265-install.log" }
        # MinGW's generated pc file may request shared libgcc even for a static x265.
        # The final static C++ link supplies its own exception runtime instead.
        $x265Pc = Join-Path $codecPrefix 'lib/pkgconfig/x265.pc'
        (Get-Content -LiteralPath $x265Pc -Raw).Replace('-lgcc_s', '') | Set-Content -LiteralPath $x265Pc -Encoding utf8NoBOM
        & $BashPath --noprofile --norc ./configure @($config.configure) *> (Join-Path $OutputDirectory 'configure.log')
        if ($LASTEXITCODE -ne 0) { throw "FFmpeg configure failed. See $OutputDirectory/configure.log" }
        & $BashPath --noprofile --norc -c "mingw32-make -j$([Math]::Max(1, $Jobs)) ffmpeg.exe ffprobe.exe" *> (Join-Path $OutputDirectory 'build.log')
        if ($LASTEXITCODE -ne 0) { throw "FFmpeg compilation failed. See $OutputDirectory/build.log" }
        foreach ($tool in @('ffmpeg.exe', 'ffprobe.exe')) {
            $imports = & (Join-Path $MinGWBin 'objdump.exe') -p (Join-Path $source $tool)
            if ($LASTEXITCODE -ne 0 -or ($imports -match 'DLL Name:\s*lib(?:gcc|stdc\+\+|winpthread|iconv|gomp)')) { throw "$tool must not depend on MinGW runtime DLLs." }
        }
        [IO.Directory]::CreateDirectory($dist) | Out-Null
        Copy-Item -LiteralPath (Join-Path $source 'ffmpeg.exe') -Destination $executable -Force
        Copy-Item -LiteralPath (Join-Path $source 'ffprobe.exe') -Destination $probeExecutable -Force
        Copy-Item -LiteralPath (Join-Path $source 'COPYING.LGPLv2.1') -Destination $dist -Force
        Copy-Item -LiteralPath (Join-Path $source 'COPYING.GPLv3') -Destination $dist -Force
        Copy-Item -LiteralPath (Join-Path $x264Source 'COPYING') -Destination (Join-Path $dist 'X264-LICENSE.txt') -Force
        Copy-Item -LiteralPath (Join-Path $x265Source 'COPYING') -Destination (Join-Path $dist 'X265-LICENSE.txt') -Force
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
            x264 = $config.x264; x265 = $config.x265; nasm = $config.nasm
            sha256 = (Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash
            ffprobeSha256 = (Get-FileHash -LiteralPath $probeExecutable -Algorithm SHA256).Hash
        } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifestPath -Encoding utf8
        Write-Host "FFmpeg container copy, hardware and CPU software encoders ready: $executable"
    }
    finally { Pop-Location; $env:PATH = $oldPath; $env:TMPDIR = $oldTmp; $env:PKG_CONFIG_PATH = $oldPkg }
}
finally { $lock.Dispose() }
