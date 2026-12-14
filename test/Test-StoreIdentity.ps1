#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/../.github/scripts/StoreIdentity.ps1"
function Require([bool] $Condition, [string] $Message) { if (-not $Condition) { throw $Message } }
function Reject([scriptblock] $Action) { try { & $Action | Out-Null } catch { return }; throw 'Invalid Store identity was accepted.' }
$names = @('APPLICATION_ID', 'IDENTITY_NAME', 'PUBLISHER', 'PUBLISHER_DISPLAY_NAME', 'TENANT_ID', 'CLIENT_ID', 'CLIENT_SECRET') |
    ForEach-Object { "MSSTORE_$_" }
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }
$root = Join-Path ([IO.Path]::GetTempPath()) "VPStoreIdentity-$([guid]::NewGuid().ToString('N'))"
$path = Join-Path $root 'identity.json'
$valid = @{ StoreId = '9NBLGGH4R315'; IdentityName = 'Contoso.Wallpaper'
    Publisher = 'CN=Contoso'; PublisherDisplayName = 'Contoso' }
function Save-Identity($Value) { $Value | ConvertTo-Json | Set-Content -LiteralPath $path -Encoding utf8NoBOM }
try {
    [void](New-Item -ItemType Directory -Path $root)
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, '') }
    foreach ($text in @('', 'bad', '1.2.3', '-1.2.3.0', '1.2.3.1', '1.65536.1.0', '0.6.1.0')) {
        Reject { Get-StoreVersionBaseline $text }
    }
    Require ((Get-StoreVersionBaseline '1.2612.9.0').BuildNumber -ceq '2612R09') 'Include uploaded Store versions in build allocation.'
    Require ($null -eq (Get-StoreVersionBaseline '1.0.0.0').BuildNumber) 'Do not invent a build number for legacy versions.'
    Require ((Get-StoreVersionBaseline '0.0.0.0').Version -eq [version]'0.0.0.0') 'Support the first manual upload explicitly.'
    Save-Identity $valid
    $identity = Get-StoreIdentity -Path $path -RequireStoreId
    foreach ($name in $valid.Keys) { Require ($identity[$name] -ceq $valid[$name]) "JSON field was not used: $name" }
    $env:MSSTORE_IDENTITY_NAME = 'Environment.Wallpaper'
    Require ((Get-StoreIdentity -Path $path).IdentityName -ceq 'Environment.Wallpaper') 'Existing environment overrides must keep working.'
    Require ((Get-StoreIdentity -Path $path -IdentityName 'Argument.Wallpaper').IdentityName -ceq 'Argument.Wallpaper') 'Explicit parameters must take precedence.'
    $env:MSSTORE_IDENTITY_NAME = ''
    foreach ($name in $valid.Keys) {
        $invalid = $valid.Clone(); $invalid[$name] = ''
        Save-Identity $invalid
        Reject { Get-StoreIdentity -Path $path -RequireStoreId }
        if ($name -eq 'StoreId') {
            Require ((Get-StoreIdentity -Path $path).IdentityName -ceq $valid.IdentityName) 'Local Store packaging does not require an API Store ID.'
        }
    }
    foreach ($name in @('PaperHammer.VirtualPaper.Preview', 'PaperHammer.VirtualPaper.Test.fixture')) {
        $invalid = $valid.Clone(); $invalid.IdentityName = $name; Save-Identity $invalid
        Reject { Get-StoreIdentity -Path $path }
    }
    $invalid = $valid.Clone(); $invalid.StoreId = 'not-a-store-id'; Save-Identity $invalid
    Reject { Get-StoreIdentity -Path $path -RequireStoreId }
    $invalid = $valid.Clone(); $invalid.PublisherDisplayName = 123; Save-Identity $invalid
    Reject { Get-StoreIdentity -Path $path }
    $invalid = $valid.Clone(); $invalid.ClientSecret = 'must-stay-outside-json'; Save-Identity $invalid
    Reject { Get-StoreIdentity -Path $path }
    foreach ($text in @('{invalid', '[]', 'null')) {
        Set-Content -LiteralPath $path $text
        Reject { Get-StoreIdentity -Path $path }
    }
    Set-Content -LiteralPath $path ('[' + ($valid | ConvertTo-Json -Compress) + ']')
    Reject { Get-StoreIdentity -Path $path }
    Reject { Get-StoreIdentity -Path (Join-Path $root 'missing.json') }
    Save-Identity $valid
    Write-Host '[OK] Store JSON identity, offline versions, parameter/environment precedence and invalid-input guards passed.'
} finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    $expected = Join-Path ([IO.Path]::GetTempPath()) ([IO.Path]::GetFileName($root))
    if ([IO.Path]::GetFullPath($root) -cne [IO.Path]::GetFullPath($expected) -or [IO.Path]::GetFileName($root) -notmatch '^VPStoreIdentity-[0-9a-f]{32}$') {
        throw 'Unexpected Store identity fixture cleanup path.'
    }
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
