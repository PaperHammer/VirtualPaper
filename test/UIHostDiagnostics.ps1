function Start-CIUIHostDiagnostics([string] $PackageFullName, [string] $HostExe, [string] $ArtifactPath) {
    # Only the disposable MSIX CI VM may configure WER; never change a local machine.
    if (-not $PackageFullName -or $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted') { return $null }
    if ([IO.Path]::GetFileName($HostExe) -cne 'VirtualPaper.UIOperationTest.exe') { return $null }
    $state = [ordered]@{ Started = [DateTime]::UtcNow; HostExe = $HostExe; ArtifactPath = $ArtifactPath
        RegistryPath = $null; DumpEnabled = $false; SetupError = $null }
    $key = 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\VirtualPaper.UIOperationTest.exe'
    try {
        # Do not replace a pre-existing crash configuration, even on a hosted VM.
        if (Test-Path -LiteralPath $key) { throw 'The UI host already has a WER configuration; it was left unchanged.' }
        $folder = Join-Path $ArtifactPath 'host-crash'
        [void](New-Item -ItemType Directory -Path $folder -Force)
        [void](New-Item -Path $key -Force)
        $state.RegistryPath = $key
        [void](New-ItemProperty -LiteralPath $key -Name DumpFolder -Value $folder -PropertyType ExpandString -Force)
        # Stowed exception data can be absent from a minidump. Keep at most one
        # full dump, generated only if this isolated test host actually crashes.
        [void](New-ItemProperty -LiteralPath $key -Name DumpType -Value 2 -PropertyType DWord -Force)
        [void](New-ItemProperty -LiteralPath $key -Name DumpCount -Value 1 -PropertyType DWord -Force)
        $state.DumpEnabled = $true
    } catch { $state.SetupError = $_.Exception.Message }
    return $state
}

function Complete-CIUIHostDiagnostics($State, $Process) {
    if ($null -eq $State) { return }
    $report = [ordered]@{ Started = $State.Started; HostExe = $State.HostExe; DumpEnabled = $State.DumpEnabled
        SetupError = $State.SetupError; HostProcessId = $null; ExitCode = $null
        RunnerImage = $env:ImageOS; RunnerImageVersion = $env:ImageVersion; OS = [Environment]::OSVersion.VersionString; CpuCount = [Environment]::ProcessorCount
        VideoControllers = @(); Memory = $null; Desktop = $null; Events = @(); Errors = @() }
    try {
        if ($null -ne $Process) {
            $report.HostProcessId = $Process.Id
            if ($Process.HasExited) { $report.ExitCode = $Process.ExitCode }
        }
        try {
            $report.Desktop = Get-UIOperationEnvironment
            $report.VideoControllers = @(Get-CimInstance Win32_VideoController -ErrorAction Stop |
                Select-Object Name, DriverVersion, VideoModeDescription, CurrentHorizontalResolution, CurrentVerticalResolution)
            $report.Memory = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop |
                Select-Object TotalVisibleMemorySize, FreePhysicalMemory, TotalVirtualMemorySize, FreeVirtualMemory
        } catch { $report.Errors += "Machine snapshot: $($_.Exception.Message)" }
        try {
            # Bound the query to this run and this executable; do not export the
            # machine's full Application log or unrelated application crashes.
            $report.Events = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $State.Started.ToLocalTime()
                    Id = @(1000, 1001, 1026) } -ErrorAction Stop |
                Where-Object { $_.Message -match '\bVirtualPaper\.UIOperationTest\.exe\b' } |
                Select-Object -First 20 TimeCreated, Id, ProviderName, Message)
        } catch {
            if ($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound*') { $report.Errors += "Crash events: $($_.Exception.Message)" }
        }
    }
    catch { $report.Errors += "Host snapshot: $($_.Exception.Message)" }
    finally {
        try {
            if ($State.RegistryPath) { Remove-Item -LiteralPath $State.RegistryPath -Force -ErrorAction Stop }
        } catch { $report.Errors += "WER cleanup: $($_.Exception.Message)" }
        try {
            $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $State.ArtifactPath 'host-diagnostics.json') -Encoding utf8
        } catch { Write-Warning "Could not save UI host diagnostics: $($_.Exception.Message)" }
    }
}
