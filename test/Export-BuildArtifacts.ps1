#Requires -Version 7.2
[CmdletBinding()]
param(
    [string] $RepositoryRoot = (Split-Path -Parent $PSScriptRoot),
    [string] $OutputDirectory = 'TestResults/BuildArtifacts',
    [bool] $IncludeMsix = $true
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/TestReportSupport.ps1"
$RepositoryRoot = [IO.Path]::GetFullPath($RepositoryRoot)
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory, $RepositoryRoot)
if (-not $OutputDirectory.StartsWith($RepositoryRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Build artifact staging must stay inside the repository.'
}
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Use a fresh build artifact staging directory.' }
[void](New-Item -ItemType Directory -Path $OutputDirectory)
$inventory = [Collections.Generic.List[object]]::new()
function Copy-ArtifactFiles([string] $Consumer, [string[]] $Files) {
    $destination = Join-Path $OutputDirectory $Consumer
    [long] $bytes = 0
    foreach ($relative in $Files) {
        $source = Join-Path $RepositoryRoot $relative
        $target = Join-Path $destination $relative
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        # Freeze authored sources; outputs are read-only until upload, so same-volume
        # hard links avoid staging another full build on the hosted runner's disk.
        if ($Consumer -eq 'sources') { [IO.File]::Copy($source, $target, $false) }
        else {
            # New-Item's native hard-link call needs extended paths for long asset names.
            $prefix = if ($IsWindows) { '\\?\' } else { '' }
            New-Item -ItemType HardLink -Path ($prefix + $target) -Target ($prefix + $source) -ErrorAction Stop | Out-Null
        }
        $bytes += [IO.FileInfo]::new($source).Length
    }
    $inventory.Add(@{ Consumer = $Consumer; Files = $Files.Count; Bytes = $bytes })
}
function Get-TreeFiles([string] $RelativeDirectory) {
    $directory = Join-Path $RepositoryRoot $RelativeDirectory
    if (-not (Test-Path -LiteralPath $directory -PathType Container)) { throw "Required build output is missing: $RelativeDirectory" }
    $files = @(Get-ChildItem -LiteralPath $directory -Recurse -File | ForEach-Object { [IO.Path]::GetRelativePath($RepositoryRoot, $_.FullName) })
    if (-not $files.Count) { throw "Required build output is empty: $RelativeDirectory" }
    $files
}
$framework = 'net10.0-windows10.0.19041.0'
$product = "src/VirtualPaper/bin/Release/$framework"
$specs = @(Get-ProjectTestSpecs)

# Retain authored source/fixtures and the runner context. Inference uses the models
# in each consumer's runtime output, so do not resend source model weights to every test.
# Project files are still required by dotnet test --no-build and its SDK resolver.
$sources = @(& git -C $RepositoryRoot -c core.quotepath=false ls-files -- src test global.json)
if ($LASTEXITCODE -ne 0 -or -not $sources.Count) { throw 'Could not inventory the fixed source snapshot.' }
$sources = @($sources | Where-Object { $_ -notmatch '^src/VirtualPaper\.ML/[^/]+/ai_models/.*\.onnx(?:\.data)?$' })
Copy-ArtifactFiles 'sources' $sources
Copy-ArtifactFiles 'product' (Get-TreeFiles $product)

# Installed acceptance launches the installed Core, not the Release product tree.
# EXE smoke needs only the built-in wallpaper baseline from that tree.
$acceptance = @(
    Get-TreeFiles "test/VirtualPaper.UIOperationTest/bin/x64/Release/$framework"
    Get-TreeFiles "test/VirtualPaper.InstallerTest/bin/Release/$framework"
    Get-TreeFiles "$product/BuiltInWallpapers"
)
Copy-ArtifactFiles 'acceptance' $acceptance
foreach ($spec in $specs) {
    [xml] $projectXml = Get-Content -LiteralPath (Join-Path $RepositoryRoot "src/$($spec.Project)/$($spec.Project).csproj") -Raw
    $testFramework = $projectXml.SelectSingleNode('//TargetFramework').InnerText
    if ([string]::IsNullOrWhiteSpace($testFramework)) { throw "Missing test target framework: $($spec.Project)" }
    $files = @(Get-TreeFiles "src/$($spec.Project)/bin/Release/$testFramework")
    # Keep restore metadata, but omit compilation intermediates and other test projects.
    $assets = "src/$($spec.Project)/obj/project.assets.json"
    if (-not (Test-Path -LiteralPath (Join-Path $RepositoryRoot $assets))) { throw "Test restore metadata is missing: $assets" }
    $files += $assets
    $files += @(Get-ChildItem -LiteralPath (Join-Path $RepositoryRoot "src/$($spec.Project)/obj") -File -Filter '*.nuget.*' |
        ForEach-Object { [IO.Path]::GetRelativePath($RepositoryRoot, $_.FullName) })
    Copy-ArtifactFiles $spec.Id $files
}
if ($IncludeMsix) {
    # MSIX rebuilds its process heads, but referenced WinUI libraries also expose
    # generated XAML/content from obj. Keep current Release inputs for this consumer only.
    $files = @(Get-TreeFiles 'src/VirtualPaper/Plugins')
    foreach ($project in Get-ChildItem -LiteralPath (Join-Path $RepositoryRoot 'src') -Directory) {
        if ($project.Name -in $specs.Project) { continue }
        if ($project.Name -ne 'VirtualPaper') {
            foreach ($configuration in @('bin/Release', 'bin/x64/Release')) {
                $relative = "src/$($project.Name)/$configuration"
                if (Test-Path -LiteralPath (Join-Path $RepositoryRoot $relative)) {
                    foreach ($target in Get-ChildItem -LiteralPath (Join-Path $RepositoryRoot $relative) -Directory -Filter 'net10.0*') {
                        $files += Get-TreeFiles ([IO.Path]::GetRelativePath($RepositoryRoot, $target.FullName))
                    }
                }
            }
        }
        $assets = Join-Path $project.FullName 'obj'
        if (Test-Path -LiteralPath $assets) {
            $files += @(Get-ChildItem -LiteralPath $assets -File | Where-Object { $_.Name -eq 'project.assets.json' -or $_.Name -like '*.nuget.*' } |
                ForEach-Object { [IO.Path]::GetRelativePath($RepositoryRoot, $_.FullName) })
            foreach ($configuration in @('Release', 'x64/Release')) {
                $compiled = Join-Path $assets $configuration
                if (-not (Test-Path -LiteralPath $compiled)) { continue }
                $files += @(Get-TreeFiles ([IO.Path]::GetRelativePath($RepositoryRoot, $compiled)) |
                    Where-Object { $_ -notmatch '[/\\]net(?!10\.)\d[^/\\]*[/\\]' })
            }
        }
    }
    Copy-ArtifactFiles 'msix' $files
}
$inventory | ConvertTo-Json | Set-Content (Join-Path $OutputDirectory 'inventory.json') -Encoding utf8NoBOM
$inventory | ForEach-Object { [pscustomobject]@{ Consumer = $_.Consumer; Files = $_.Files; MiB = [math]::Round($_.Bytes / 1MB, 1) } } | Format-Table
