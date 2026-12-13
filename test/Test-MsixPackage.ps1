#Requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string] $PackagePath, [string] $MakePri)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot '../.github/scripts/MsixResources.ps1')
. (Join-Path $PSScriptRoot '../localization/LanguageCatalog.ps1')
. (Join-Path $PSScriptRoot 'LocalizationResourceSupport.ps1')
$expected = Get-ExpectedLocalization
$languageCatalog = $expected.Catalog
$package = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $PackagePath).Path)
try {
    $files = @{}
    foreach ($entry in $package.Entries) { $files[$entry.FullName.Replace('\', '/')] = $entry }
    function Assert-PackageFile([string] $Path) {
        if (-not $files.ContainsKey($Path) -or $files[$Path].Length -eq 0) { throw "Missing/empty MSIX payload file: $Path" }
    }
    function Read-PackageText([string] $Path) {
        Assert-PackageFile $Path
        $reader = [IO.StreamReader]::new($files[$Path].Open())
        try { $reader.ReadToEnd() } finally { $reader.Dispose() }
    }
    [xml]$manifest = Read-PackageText 'AppxManifest.xml'
    $namespaces = [Xml.XmlNamespaceManager]::new($manifest.NameTable)
    $namespaces.AddNamespace('m', 'http://schemas.microsoft.com/appx/manifest/foundation/windows10')
    $namespaces.AddNamespace('uap', 'http://schemas.microsoft.com/appx/manifest/uap/windows10')
    $namespaces.AddNamespace('desktop', 'http://schemas.microsoft.com/appx/manifest/desktop/windows10')
    if (@($manifest.SelectNodes('/m:Package/m:Capabilities/uap:Capability[@Name="picturesLibrary"]', $namespaces)).Count -ne 1) {
        throw 'Lock screen preview requires the picturesLibrary capability in the MSIX manifest.'
    }
    $app = $manifest.SelectSingleNode('/m:Package/m:Applications/m:Application', $namespaces)
    if ($app.Executable -cne 'VirtualPaper.exe' -or $app.EntryPoint -cne 'Windows.FullTrustApplication') {
        throw 'The MSIX entry point must be the full-trust Core executable.'
    }
    $startup = $app.SelectSingleNode('m:Extensions/desktop:Extension', $namespaces)
    if ($startup.Executable -cne 'VirtualPaper.exe' -or $startup.'StartupTask'.TaskId -cne 'AppStartup') {
        throw 'The MSIX startup task must match WindowsAutoStart and launch Core.'
    }
    Assert-PackageFile 'resources.pri'
    Assert-PackageFile 'VirtualPaper.dll'
    $assemblyStream = $files['VirtualPaper.dll'].Open()
    try { Assert-VirtualPaperWpfResources $assemblyStream } finally { $assemblyStream.Dispose() }
    Assert-PackageFile 'MsixAssets/StoreLogo.scale-200.png'
    Assert-PackageFile 'MsixAssets/Square150x150Logo.scale-200.png'
    Assert-PackageFile 'MsixAssets/Square44x44Logo.scale-200.png'
    Assert-PackageFile 'MsixAssets/Square44x44Logo.targetsize-32_altform-unplated.png'
    $associations = @($app.SelectNodes("m:Extensions/uap:Extension[@Category='windows.fileTypeAssociation']/*[local-name()='FileTypeAssociation']", $namespaces))
    if ($associations.Count -ne 2) { throw 'Both project file associations must be packaged.' }
    $extensions = @()
    foreach ($association in $associations) {
        $extensions += $association.SupportedFileTypes.FileType
        if ($association.Parameters -cne '--open-project "%1"' -or
            $association.SupportedVerbs.Verb.Parameters -cne '--open-project "%1"' -or
            $association.SupportedVerbs.Verb.InnerText -cne 'ms-resource:Shell_OpenWithVirtualPaper') {
            throw 'Project files and their context menu must launch Core through the same quoted argument contract.'
        }
        Assert-PackageFile ($association.Logo.Replace('\', '/'))
    }
    if (@(Compare-Object @('.vpd', '.vpw') ($extensions | Sort-Object)).Count) { throw 'Project file extensions differ from the supported formats.' }
    foreach ($process in @(
        @('', 'VirtualPaper'), @('Plugins/UI/', 'VirtualPaper.UI'),
        @('Plugins/PlayerWeb/', 'VirtualPaper.PlayerWeb'), @('Plugins/ScrSaver/', 'VirtualPaper.ScreenSaver')
    )) {
        $directory, $name = $process
        foreach ($file in @("$name.exe", "$name.dll", 'coreclr.dll', 'hostpolicy.dll')) { Assert-PackageFile "$directory$file" }
        if ($files.ContainsKey("${directory}Microsoft.WindowsAppRuntime.dll")) {
            Assert-PackageFile "${directory}Microsoft.WindowsAppRuntime.pri"
        }
        $runtime = Read-PackageText "$directory$name.runtimeconfig.json" | ConvertFrom-Json
        if (-not $runtime.runtimeOptions.PSObject.Properties['includedFrameworks']) { throw "$name is not self-contained." }
        $frameworks = @($runtime.runtimeOptions.includedFrameworks)
        if (-not @($frameworks | Where-Object name -CEQ 'Microsoft.NETCore.App').Count -or
            @($frameworks | Where-Object { [version]$_.version -lt [version]'10.0.15' -or ([version]$_.version).Major -ne 10 }).Count) {
            throw "$name must include the serviced .NET 10 runtime."
        }
    }
    $declaredLanguages = @($manifest.Package.Resources.Resource | ForEach-Object Language)
    Assert-PackageLanguageDeclarations $declaredLanguages $languageCatalog
    Assert-PackageLocalization {
        param($path)
        Assert-PackageFile $path
        $files[$path].Open()
    } $expected
    Assert-PackageFile 'Plugins/UI/PLAYER_Web/default.html'
    $legalRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../doc/legal'))
    foreach ($document in Get-ChildItem -LiteralPath $legalRoot -Recurse -File) {
        $relative = [IO.Path]::GetRelativePath($legalRoot, $document.FullName).Replace('\', '/')
        if ($relative -eq 'README.md') { continue }
        Assert-PackageFile "Plugins/UI/Legal/$relative"
    }
    foreach ($page in @('default.html', '3d_depth_map.html')) {
        Assert-PackageFile "Plugins/ScrSaver/PLAYER_Web/$page"
    }
    # Screen saver shares the player's scripts and their module dependencies.
    $playerWebRoot = 'Plugins/PlayerWeb/PLAYER_Web/'
    foreach ($path in @($files.Keys | Where-Object { $_.StartsWith($playerWebRoot, [StringComparison]::Ordinal) })) {
        Assert-PackageFile ('Plugins/ScrSaver/PLAYER_Web/' + $path.Substring($playerWebRoot.Length))
    }
    foreach ($model in @('DepthEstimate/ai_models/depth_anything_v2_vits_dynamic.onnx',
        'StyleTransfer/ai_models/adain_style_transfer.onnx', 'SuperResolution/ai_models/realesrgan_x4plus_dynamic.onnx')) {
        Assert-PackageFile "Plugins/ML/$model"
    }
    if (@($files.Keys | Where-Object { $_ -like 'Plugins/Shaders/*.bin' }).Count -eq 0) { throw 'No compiled shaders in MSIX.' }
    if (@($files.Keys | Where-Object { $_ -like '*.pdb' -or $_ -like '*installer-language.txt' -or $_ -like '*.WebView2/*' }).Count) {
        throw 'MSIX includes debug/installer files or a WebView2 user profile.'
    }
    # Inspect the actual merged index, not just the presence of a .pri file.
    if (-not $MakePri) {
        $sdkRoot = (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Microsoft SDKs\Windows\v10.0').InstallationFolder
        $MakePri = Join-Path $sdkRoot 'bin/10.0.26100.0/x64/makepri.exe'
    }
    $temporaryDirectory = Join-Path ([IO.Path]::GetTempPath()) "VirtualPaper.MsixCheck.$([guid]::NewGuid().ToString('N'))"
    [void](New-Item -ItemType Directory -Path $temporaryDirectory)
    $priPath = Join-Path $temporaryDirectory 'resources.pri'
    $dumpPath = Join-Path $temporaryDirectory 'resources.xml'
    try {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($files['resources.pri'], $priPath)
        & $MakePri dump /if $priPath /of $dumpPath /dt detailed | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Cannot read the packaged WinUI resource index.' }
        [xml]$index = Get-Content -LiteralPath $dumpPath -Raw
        Assert-PackageShellResources $index $manifest.Package.Identity.Name $expected
        foreach ($name in @('App.xbf', 'MainWindow.xbf', 'LibraryContents.xbf')) {
            if (-not $index.SelectSingleNode("//NamedResource[@name='$name']/Candidate[@type='EmbeddedData']/Base64Value")) {
                throw "The package lost compiled WinUI XAML: $name"
            }
        }
        foreach ($value in $index.SelectNodes('//Candidate[@type="Path"]/Value')) {
            Assert-PackageFile $value.InnerText.Replace('\', '/')
        }
    }
    finally {
        foreach ($temporaryFile in @($priPath, $dumpPath)) {
            if (Test-Path -LiteralPath $temporaryFile) { Remove-Item -LiteralPath $temporaryFile }
        }
        Remove-Item -LiteralPath $temporaryDirectory
    }
    Write-Output "MSIX payload checks passed: $PackagePath"
} finally { $package.Dispose() }
