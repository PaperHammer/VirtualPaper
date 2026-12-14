# Public Partner Center identifiers and offline package versions. No API authentication is used.
function Get-StoreIdentity {
    param(
        [string] $Path = (Join-Path $PSScriptRoot '../../packaging/msix/StoreIdentity.json'),
        [string] $StoreId,
        [string] $IdentityName,
        [string] $Publisher,
        [string] $PublisherDisplayName,
        [switch] $RequireStoreId
    )
    $fields = [ordered]@{ StoreId = 'APPLICATION_ID'; IdentityName = 'IDENTITY_NAME'
        Publisher = 'PUBLISHER'; PublisherDisplayName = 'PUBLISHER_DISPLAY_NAME' }
    try { $document = Get-Content -LiteralPath $Path -Raw -ErrorAction Stop | ConvertFrom-Json -AsHashtable -NoEnumerate -ErrorAction Stop }
    catch { throw "Cannot read Store identity JSON: $Path" }
    if ($document -isnot [System.Collections.IDictionary] -or
        @($document.Keys | Where-Object { $_ -cnotin $fields.Keys }).Count) {
        throw 'StoreIdentity.json must contain only StoreId, IdentityName, Publisher and PublisherDisplayName.'
    }
    $identity = @{}
    foreach ($name in $fields.Keys) {
        if ($document.Contains($name) -and $null -ne $document[$name] -and $document[$name] -isnot [string]) {
            throw "Store identity field $name must be text."
        }
        $value = [string]$PSBoundParameters[$name]
        if ([string]::IsNullOrWhiteSpace($value)) { $value = [Environment]::GetEnvironmentVariable("MSSTORE_$($fields[$name])") }
        if ([string]::IsNullOrWhiteSpace($value)) { $value = [string]$document[$name] }
        $identity[$name] = ([string]$value).Trim()
        if (-not $identity[$name] -and ($name -ne 'StoreId' -or $RequireStoreId)) {
            throw "Fill $name in packaging/msix/StoreIdentity.json or set MSSTORE_$($fields[$name])."
        }
    }
    if (($identity.StoreId -and $identity.StoreId -notmatch '^[A-Z0-9]{12}$') -or
        $identity.IdentityName -eq 'PaperHammer.VirtualPaper.Preview' -or
        $identity.IdentityName -like 'PaperHammer.VirtualPaper.Test.*') {
        throw 'Use the formal Partner Center Store ID and package identity.'
    }
    return $identity
}

# Store versions are separate from AssemblyVersion and also advance for plugin releases.
function Get-StorePackageVersion([string] $BuildNumber) {
    if ($BuildNumber -notmatch '^(\d{2})(0[1-9]|1[0-2])R(0[1-9]|[1-9][0-9])$') { throw 'Invalid Store build number.' }
    return "1.$([int]($Matches[1] + $Matches[2])).$([int]$Matches[3]).0"
}

function Get-StoreVersionBaseline([string] $CurrentPackageVersion) {
    # No Partner Center API is called. The operator supplies the highest package
    # version already uploaded (including pending submissions); first upload uses 0.0.0.0.
    if ($CurrentPackageVersion -notmatch '^(?:[1-9]\d*\.\d+\.\d+\.0|0\.0\.0\.0)$' -or
        @($CurrentPackageVersion.Split('.') | Where-Object { [double]$_ -gt 65535 }).Count) {
        throw 'Enter msstore_current_version as the highest package version in Partner Center (four parts, last part 0); use 0.0.0.0 only for the first upload.'
    }
    $version = [version]$CurrentPackageVersion
    $build = if ($version.ToString() -match '^1\.(\d{2})(0[1-9]|1[0-2])\.([1-9][0-9]?)\.0$') {
        '{0}{1}R{2:00}' -f $Matches[1], $Matches[2], [int]$Matches[3]
    } else { $null }
    return @{ Version = $version; BuildNumber = $build }
}
