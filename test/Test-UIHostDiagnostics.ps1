$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'UIHostDiagnostics.ps1')
$fixtureRoot = Join-Path ([IO.Path]::GetTempPath()) ('VirtualPaper.UIHostDiagnostics-' + [guid]::NewGuid().ToString('N'))
$originalActions = $env:GITHUB_ACTIONS
$originalRunner = $env:RUNNER_ENVIRONMENT
try {
    [void](New-Item -ItemType Directory -Path $fixtureRoot)
    & {
        $key = 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\VirtualPaper.UIOperationTest.exe'
        $calls = [Collections.Generic.List[string]]::new()
        $existingKey = $false
        $failSetup = $false
        $failMachine = $false
        $failEvents = $false
        $failCleanup = $false
        $hostPath = Join-Path $fixtureRoot 'VirtualPaper.UIOperationTest.exe'
        # Mock only Windows/registry boundaries; execute the actual helpers.
        function Test-Path { param($LiteralPath)
            if ($LiteralPath -cne $key) { throw "Unexpected registry probe: $LiteralPath" }
            return $existingKey
        }
        function New-Item { param($Path, $ItemType, [switch] $Force)
            if ($Path -ceq $key) { $calls.Add('Create'); return }
            Microsoft.PowerShell.Management\New-Item -ItemType $ItemType -Path $Path -Force:$Force
        }
        function New-ItemProperty { param($LiteralPath, $Name, $Value, $PropertyType, [switch] $Force)
            if ($LiteralPath -cne $key) { throw 'Unexpected registry write.' }
            $calls.Add("$Name=$Value")
            if ($failSetup) { throw 'Fixture registration failure' }
        }
        function Remove-Item { param($LiteralPath, [switch] $Force, $ErrorAction)
            if ($LiteralPath -cne $key) { throw 'Unexpected registry cleanup.' }
            $calls.Add('Remove')
            if ($failCleanup) { throw 'Fixture WER cleanup failure' }
        }
        function Get-CimInstance { param($ClassName, $ErrorAction)
            if ($failMachine) { throw 'Fixture machine snapshot failure' }
            [pscustomobject]@{ Name = 'Fixture display'; DriverVersion = '1.2.3'; FreePhysicalMemory = 1234 }
        }
        function Get-UIOperationEnvironment { [pscustomobject]@{ Available = $true } }
        function Get-WinEvent { param($FilterHashtable, $ErrorAction)
            if ($failEvents) { throw 'Fixture event log access denied' }
            if ($FilterHashtable.LogName -cne 'Application' -or $null -eq $FilterHashtable.StartTime -or
                ($FilterHashtable.Id -join ',') -cne '1000,1001,1026') { throw 'Crash events must be bounded to the run.' }
            [pscustomobject]@{ Id = 1000; Message = 'Faulting application: OtherApp.exe' }
            [pscustomobject]@{ Id = 1000; Message = 'Faulting application: VirtualPaper.UIOperationTest.exe' }
        }
        foreach ($mode in @(@('', ''), @('true', 'self-hosted'), @('false', 'github-hosted'))) {
            $env:GITHUB_ACTIONS = $mode[0]; $env:RUNNER_ENVIRONMENT = $mode[1]
            if ($null -ne (Start-CIUIHostDiagnostics 'Package' $hostPath $fixtureRoot)) { throw 'Local/self-hosted execution must not configure WER.' }
        }
        $env:GITHUB_ACTIONS = 'true'; $env:RUNNER_ENVIRONMENT = 'github-hosted'
        if ($null -ne (Start-CIUIHostDiagnostics '' $hostPath $fixtureRoot) -or $calls.Count) { throw 'EXE or local execution changed diagnostic settings.' }
        if ($null -ne (Start-CIUIHostDiagnostics 'Package' (Join-Path $fixtureRoot 'OtherHost.exe') $fixtureRoot) -or $calls.Count) {
            throw 'WER configuration must target only the known isolated test executable.'
        }
        $state = Start-CIUIHostDiagnostics 'Package' $hostPath $fixtureRoot
        if (-not $state.DumpEnabled -or -not $calls.Contains('DumpType=2') -or -not $calls.Contains('DumpCount=1')) {
            throw 'The isolated host needs one full crash dump to retain stowed exception memory.'
        }
        Complete-CIUIHostDiagnostics $state ([pscustomobject]@{ Id = 123; HasExited = $true; ExitCode = -1073741189 })
        $report = Get-Content -LiteralPath (Join-Path $fixtureRoot 'host-diagnostics.json') -Raw | ConvertFrom-Json
        if ($report.ExitCode -ne -1073741189 -or $report.HostProcessId -ne 123 -or -not $report.Desktop.Available -or @($report.Events).Count -ne 1 -or
            $calls[-1] -cne 'Remove') { throw 'Crash evidence or registry cleanup was lost.' }
        $calls.Clear(); $existingKey = $true
        $state = Start-CIUIHostDiagnostics 'Package' $hostPath $fixtureRoot
        Complete-CIUIHostDiagnostics $state $null
        if ($calls.Count -or $state.DumpEnabled -or -not $state.SetupError) { throw 'Pre-existing WER settings were replaced or removed.' }
        $existingKey = $false; $failSetup = $true; $failMachine = $true; $calls.Clear()
        $state = Start-CIUIHostDiagnostics 'Package' $hostPath $fixtureRoot
        Complete-CIUIHostDiagnostics $state $null
        $report = Get-Content -LiteralPath (Join-Path $fixtureRoot 'host-diagnostics.json') -Raw | ConvertFrom-Json
        if ($state.DumpEnabled -or $calls[-1] -cne 'Remove' -or -not $report.SetupError -or -not $report.Errors.Count) {
            throw 'Partial setup/snapshot errors must retain evidence and clean up the owned registry key.'
        }
        $failSetup = $false; $failMachine = $false; $failEvents = $true; $failCleanup = $true
        $state = Start-CIUIHostDiagnostics 'Package' $hostPath $fixtureRoot
        Complete-CIUIHostDiagnostics $state ([pscustomobject]@{ Id = 123; HasExited = $true; ExitCode = -1073741189 })
        $report = Get-Content -LiteralPath (Join-Path $fixtureRoot 'host-diagnostics.json') -Raw | ConvertFrom-Json
        if ($report.ExitCode -ne -1073741189 -or @($report.Errors).Count -ne 2) {
            throw 'Event/cleanup errors must be reported without replacing the real host failure.'
        }
    }
}
finally {
    $env:GITHUB_ACTIONS = $originalActions; $env:RUNNER_ENVIRONMENT = $originalRunner
    $resolvedRoot = [IO.Path]::GetFullPath($fixtureRoot)
    if (-not $resolvedRoot.StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($resolvedRoot) -notmatch '^VirtualPaper\.UIHostDiagnostics-[0-9a-f]{32}$') { throw 'Unexpected fixture cleanup path.' }
    Remove-Item -LiteralPath $resolvedRoot -Recurse -Force
}
Write-Output 'UI host diagnostic contracts passed.'
