#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Validate', 'Export')][string] $Action,
    [Parameter(Mandatory)][string] $BuildNumber,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+\.\d+$')][string] $ProductVersion,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string] $SourceSha,
    [Parameter(Mandatory)][string] $CurrentPackageVersion,
    [string] $PackageArtifact,
    [string] $MaterialsRoot = (Join-Path $PSScriptRoot '../../resources/store'),
    [string] $OutputRoot = 'TestResults/store-upload'
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/StoreIdentity.ps1"
. "$PSScriptRoot/../../test/PackageArtifactSupport.ps1"
$identity = Get-StoreIdentity -RequireStoreId
$baseline = Get-StoreVersionBaseline $CurrentPackageVersion
$version = Get-StorePackageVersion $BuildNumber
if ([version]$version -le $baseline.Version) {
    throw "Store package $version must be newer than $($baseline.Version). Check the highest uploaded version in Partner Center."
}
if ($Action -eq 'Export') {
    # Reuse the acceptance contract: source, hashes, embedded identity and upload
    # payload must match the signed side-load package tested by the installed jobs.
    $artifact = Get-PackageArtifact -ManifestPath $PackageArtifact -Channel MSIX -SourceSha $SourceSha
    if ($artifact.ProductVersion -cne $ProductVersion -or $artifact.Store -ne $true -or
        $artifact.IdentityName -cne $identity.IdentityName -or $artifact.Publisher -cne $identity.Publisher -or
        $artifact.PackageVersion -cne $version) { throw 'Store export requires the accepted formal release artifact.' }
}
$directory = & "$PSScriptRoot/../../resources/tools/Export-StoreMaterials.ps1" -Version $ProductVersion `
    -InitialRelease:($baseline.Version -eq [version]'0.0.0.0') -ValidateOnly:($Action -eq 'Validate') `
    -SourceSha $SourceSha -MaterialsRoot $MaterialsRoot -OutputRoot $OutputRoot
if ($Action -eq 'Validate') {
    if ($env:GITHUB_OUTPUT) { "msix_version=$version" >> $env:GITHUB_OUTPUT }
    Write-Host "[OK] Offline Store identity, version and materials validated: $version"
    return
}
$materials = Get-Content (Join-Path $directory 'manifest.json') -Raw | ConvertFrom-Json
[ordered]@{ FormatVersion = 1; Status = 'ReadyForManualUpload'; Uploaded = $false
    SourceSha = $SourceSha; ProductVersion = $ProductVersion; PackageVersion = $version
    PreviousPackageVersion = $baseline.Version.ToString(); StoreId = $identity.StoreId
    IdentityName = $identity.IdentityName; Publisher = $identity.Publisher
    PackageArtifact = 'package-msix'; UploadFile = $artifact.UploadFile; UploadSha256 = $artifact.UploadSha256
    TestedPackageSha256 = $artifact.PackageSha256; MaterialsSha256 = $materials.MaterialsSha256 } |
    ConvertTo-Json | Set-Content (Join-Path $directory 'store-upload.json') -Encoding utf8NoBOM
@"
# Microsoft Store manual upload / 手动上传

- Product / 产品版本: $ProductVersion
- MSIX / 商店包版本: $version (previous highest / 之前最高版本: $($baseline.Version))
- Source / 源码: $SourceSha
- Store ID: $($identity.StoreId)
- Package artifact / 安装包产物: package-msix (download separately / 单独下载)
- Upload / 上传文件: $($artifact.UploadFile)
- SHA256: $($artifact.UploadSha256)

1. Download package-msix from this same workflow run, then open this product in Partner Center and create or edit a submission.
   从同一次流水线下载 package-msix 产物，再打开 Partner Center 中的对应产品，新建或编辑提交。
2. Recheck the highest uploaded package version is lower than $version, then upload the file above under Packages.
   再确认商店已上传的最高包版本低于 $version，在“程序包”上传上述文件。
3. Copy the reviewed text from each locale's .md file and upload its referenced images/ screenshots in order.
   按各语种 .md 文件复制已审查文案，并依次上传其中引用的 images/ 截图。
   listings.json is reference data, not a Partner Center CSV import template.
   listings.json 仅供参考，不是 Partner Center CSV 导入模板。
4. Review existing ratings, privacy, pricing, markets and publication settings, then submit when ready.
   检查已有分级、隐私、价格、市场和发布设置，确认后手动提交。

No Partner Center connection or upload was performed. The workflow does not create a Store draft or request certification.
流水线没有连接或上传到 Partner Center，没有创建商店草稿，也没有请求认证。
The side-load test package and acceptance.cer remain in package-msix; they are not the Store upload file.
侧载测试包及 acceptance.cer 保留在 package-msix 产物中，不用于商店上传。
This materials bundle references the accepted upload archive instead of duplicating it. Use store-upload.json to check its version and SHA256.
本材料包引用已验收的上传包，不重复存储；可按 store-upload.json 核对版本和 SHA256。
"@ | Set-Content (Join-Path $directory 'UPLOAD.md') -Encoding utf8NoBOM
if ($env:GITHUB_STEP_SUMMARY) {
    "### Microsoft Store upload ready`n`nDownload **package-msix** and **store-upload** from this run, follow **UPLOAD.md**, and upload **$($artifact.UploadFile)** manually in Partner Center.`n`n- Product: $ProductVersion`n- MSIX: $version`n- Source: $SourceSha`n- No Store upload or certification was requested." >> $env:GITHUB_STEP_SUMMARY
}
Write-Host "[OK] Store manual upload bundle: $directory"
