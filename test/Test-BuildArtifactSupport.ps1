#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/TestReportSupport.ps1"
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$fixture = Join-Path $repositoryRoot ('TestResults/build-artifact-contract-' + [guid]::NewGuid().ToString('N'))
$framework = 'net10.0-windows10.0.19041.0'
$passed = $false
function Require([bool] $Condition, [string] $Message) { if (-not $Condition) { throw $Message } }
function Reject([scriptblock] $Action) {
    $rejected = $false
    try { & $Action } catch { $rejected = $true }
    Require $rejected 'Invalid build artifact inputs were accepted.'
}
function Put([string] $Relative, [string] $Value = 'fixture') {
    $path = Join-Path $fixture $Relative
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    [IO.File]::WriteAllText($path, $Value)
}
try {
    Put '.gitignore' "bin/`nobj/`nPlugins/`nTestResults/"
    Put 'global.json' '{}'
    Put 'src/VirtualPaper/VirtualPaper.csproj' '<Project/>'
    Put 'src/VirtualPaper.ML/DepthEstimate/ai_models/model.onnx' 'source model'
    Put 'src/VirtualPaper.ML/StyleTransfer/ai_models/style.onnx.data' 'external model data'
    Put 'src/VirtualPaper.ML/DepthEstimate/ai_models/README.md' 'model documentation'
    Put 'src/test.runsettings' '<RunSettings/>'
    Put 'test/Run-ProjectTests.ps1' '# runner'
    Put 'test/actions/run-project/action.yml' 'name: Run project tests'
    Put "src/VirtualPaper/bin/Release/$framework/VirtualPaper.exe" 'product'
    Put "src/VirtualPaper/bin/Release/$framework/BuiltInWallpapers/default.png" 'built-in'
    $longAsset = "src/VirtualPaper/bin/Release/$framework/BuiltInWallpapers/$('long-' * 24)/depth-map.png"
    Put $longAsset 'long asset'
    Put 'src/VirtualPaper/Plugins/UI/VirtualPaper.UI.exe' 'plugin'
    Put "src/VirtualPaper.UI/bin/x64/Release/$framework/VirtualPaper.UI.dll" 'dependency'
    Put 'src/VirtualPaper.UI/obj/project.assets.json' 'restore metadata'
    Put "src/VirtualPaper.UI/obj/Release/$framework/Views/Page.xaml" 'generated XAML'
    Put 'src/VirtualPaper.UI/obj/Release/net8.0/old-cache.obj' 'do not distribute'
    Put "src/VirtualPaper.UI/obj/x64/Release/$framework/ref/VirtualPaper.UI.dll" 'reference assembly'
    Put "src/VirtualPaper.UI/obj/x64/Release/$framework/refint/VirtualPaper.UI.dll" 'intermediate reference assembly'
    Put 'src/VirtualPaper.UI/bin/Debug/net10.0/stale.dll' 'do not distribute'
    Put "test/VirtualPaper.UIOperationTest/bin/x64/Release/$framework/VirtualPaper.UIOperationTest.exe" 'UI host'
    Put "test/VirtualPaper.InstallerTest/bin/Release/$framework/VirtualPaper.InstallerTest.dll" 'installer host'
    $specs = @(Get-ProjectTestSpecs)
    $frameworks = @{}
    foreach ($spec in $specs) {
        $testFramework = if ($spec.Id -eq 'test-artifacts') { 'net10.0' } else { $framework }
        $frameworks[$spec.Id] = $testFramework
        Put "src/$($spec.Project)/$($spec.Project).csproj" "<Project><PropertyGroup><TargetFramework>$testFramework</TargetFramework></PropertyGroup></Project>"
        Put "src/$($spec.Project)/bin/Release/$testFramework/$($spec.Project).dll" $spec.Id
        Put "src/$($spec.Project)/bin/Release/$testFramework/native.dll" 'runtime dependency'
        Put "src/$($spec.Project)/obj/project.assets.json" '{}'
        Put "src/$($spec.Project)/obj/$($spec.Project).csproj.nuget.g.props" '<Project/>'
        Put "src/$($spec.Project)/obj/Release/unused.obj" 'do not distribute'
        if ($spec.Id -eq 'test-ml') {
            Put "src/$($spec.Project)/bin/Release/$testFramework/Plugins/ML/DepthEstimate/ai_models/model.onnx" 'runtime model'
            Put "src/$($spec.Project)/bin/Release/$testFramework/Plugins/ML/StyleTransfer/ai_models/style.onnx.data" 'runtime model data'
        }
    }
    & git -C $fixture init -q
    if ($LASTEXITCODE -ne 0) { throw 'Could not initialize isolated source fixture.' }
    & git -C $fixture add -- src test global.json .gitignore
    if ($LASTEXITCODE -ne 0) { throw 'Could not inventory isolated source fixture.' }
    & "$PSScriptRoot/Export-BuildArtifacts.ps1" -RepositoryRoot $fixture *> "$fixture/export.log"
    $output = Join-Path $fixture 'TestResults/BuildArtifacts'
    $inventory = @(Get-Content "$output/inventory.json" -Raw | ConvertFrom-Json)
    Require ($inventory.Count -eq 13) 'A selected MSIX build must have sources, product, acceptance, MSIX and nine project inputs.'
    Require (-not (Test-Path "$output/sources/src/VirtualPaper.ML/DepthEstimate/ai_models/model.onnx")) 'Source model weights must not be downloaded by every test.'
    Require (-not (Test-Path "$output/sources/src/VirtualPaper.ML/StyleTransfer/ai_models/style.onnx.data")) 'External model data leaked into shared sources.'
    Require (Test-Path "$output/sources/src/VirtualPaper.ML/DepthEstimate/ai_models/README.md") 'Authored model metadata must remain in source context.'
    $mlRuntime = "$output/test-ml/src/VirtualPaper.ML.Test/bin/Release/$framework/Plugins/ML"
    Require (Test-Path "$mlRuntime/DepthEstimate/ai_models/model.onnx") 'ML inference still needs runtime model weights.'
    Require (Test-Path "$mlRuntime/StyleTransfer/ai_models/style.onnx.data") 'ML inference still needs external model data.'
    Put 'global.json' '{"changed":true}'
    Require ((Get-Content "$output/sources/global.json" -Raw) -ceq '{}') 'The exported source snapshot must not follow later source writes.'
    Require (-not (Test-Path "$output/sources/src/VirtualPaper/bin")) 'Generated outputs leaked into source context.'
    foreach ($spec in $specs) {
        $part = Join-Path $output $spec.Id
        $testFramework = $frameworks[$spec.Id]
        Require ((Get-Content "$part/src/$($spec.Project)/bin/Release/$testFramework/$($spec.Project).dll" -Raw) -ceq $spec.Id) 'Wrong project output selected.'
        Require (Test-Path "$part/src/$($spec.Project)/bin/Release/$testFramework/native.dll") 'Runtime dependencies must remain complete.'
        Require (Test-Path "$part/src/$($spec.Project)/obj/project.assets.json") 'dotnet test needs restore metadata.'
        Require (-not (Test-Path "$part/src/$($spec.Project)/obj/Release")) 'Test compilation intermediates must not be transferred.'
        Require (@(Get-ChildItem "$part/src" -Directory).Count -eq 1) 'A test input includes another project output.'
    }
    Require (Test-Path "$output/product/src/VirtualPaper/bin/Release/$framework/VirtualPaper.exe") 'Product payload omitted Core.'
    Require ([IO.File]::Exists((Join-Path "$output/product" $longAsset))) 'Long asset paths must remain uploadable.'
    Require (Test-Path "$output/acceptance/src/VirtualPaper/bin/Release/$framework/BuiltInWallpapers/default.png") 'EXE smoke needs built-in source bytes.'
    Require (-not (Test-Path "$output/acceptance/src/VirtualPaper/bin/Release/$framework/VirtualPaper.exe")) 'Installed acceptance must not download the unpackaged Core.'
    Require (Test-Path "$output/msix/src/VirtualPaper.UI/obj/project.assets.json") 'MSIX restore metadata was lost.'
    Require (Test-Path "$output/msix/src/VirtualPaper.UI/obj/Release/$framework/Views/Page.xaml") 'MSIX needs dependency generated XAML.'
    Require (-not (Test-Path "$output/msix/src/VirtualPaper.UI/obj/Release/net8.0")) 'MSIX must not transfer historical frameworks.'
    Require (Test-Path "$output/msix/src/VirtualPaper.UI/obj/x64/Release/$framework/ref/VirtualPaper.UI.dll") 'MSIX needs dependency reference assemblies.'
    Require (Test-Path "$output/msix/src/VirtualPaper.UI/obj/x64/Release/$framework/refint/VirtualPaper.UI.dll") 'MSIX reference assembly inputs were lost.'
    Require (-not (Test-Path "$output/msix/src/VirtualPaper.UI/bin/Debug")) 'MSIX must not transfer Debug output.'
    Require (-not (Test-Path "$output/msix/src/$($specs[0].Project)")) 'MSIX must not download test output.'
    Reject { & "$PSScriptRoot/Export-BuildArtifacts.ps1" -RepositoryRoot $fixture *> "$fixture/repeat.log" }
    Require ((Get-Content "$output/product/src/VirtualPaper/bin/Release/$framework/VirtualPaper.exe" -Raw) -ceq 'product') 'A retry overwrote existing data.'
    Reject { & "$PSScriptRoot/Export-BuildArtifacts.ps1" -RepositoryRoot $fixture -OutputDirectory '../outside' *> "$fixture/outside.log" }
    & "$PSScriptRoot/Export-BuildArtifacts.ps1" -RepositoryRoot $fixture -OutputDirectory 'TestResults/exe-only' -IncludeMsix $false *> "$fixture/exe-only.log"
    Require (-not (Test-Path "$fixture/TestResults/exe-only/msix")) 'EXE-only builds must not stage MSIX intermediates.'
    Remove-Item -LiteralPath "$fixture/src/$($specs[0].Project)/obj/project.assets.json"
    Reject { & "$PSScriptRoot/Export-BuildArtifacts.ps1" -RepositoryRoot $fixture -OutputDirectory 'TestResults/missing' *> "$fixture/missing.log" }
    Remove-Item -LiteralPath "$output/product/src/VirtualPaper/bin/Release/$framework/VirtualPaper.exe"
    Require ((Get-Content "$fixture/src/VirtualPaper/bin/Release/$framework/VirtualPaper.exe" -Raw) -ceq 'product') 'Removing a staged output must preserve the original build.'
    $passed = $true
    Write-Host '[OK] Consumer build inputs retain source/runtime/restore data, isolate tests and preserve installed-app/MSIX boundaries.'
}
finally {
    if ($passed) {
        $resolved = [IO.Path]::GetFullPath($fixture)
        if (-not $resolved.StartsWith([IO.Path]::GetFullPath((Join-Path $repositoryRoot 'TestResults')) + [IO.Path]::DirectorySeparatorChar,
            [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe fixture cleanup path.' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
    else { Write-Host "Build artifact fixture retained: $fixture" }
}
