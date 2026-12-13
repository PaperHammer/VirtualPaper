#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/TestReportSupport.ps1"
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$fixture = Join-Path $repositoryRoot ('TestResults/project-runner-contract-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory("$fixture/test")
[void][IO.Directory]::CreateDirectory("$fixture/.github/scripts")
Copy-Item -LiteralPath "$PSScriptRoot/TestReportSupport.ps1" -Destination "$fixture/test"
$old = @{}
foreach ($name in @('VP_PROJECT_FIXTURE_ROOT','VP_PROJECT_FIXTURE_MODE','VP_PROJECT_FIXTURE_MUTEX','GITHUB_OUTPUT','GITHUB_STEP_SUMMARY')) {
    $old[$name] = [Environment]::GetEnvironmentVariable($name)
}
$passed = $false
function Require([bool] $Condition, [string] $Message) { if (-not $Condition) { throw $Message } }
try {
    $worker = @'
param($JobId, $ResultsDirectory, [switch]$IncludeMLIntegration, [switch]$RequireCompleteExecution)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/TestReportSupport.ps1"
if ($env:GITHUB_OUTPUT -or $env:GITHUB_STEP_SUMMARY) { throw 'Worker inherited shared Actions output files.' }
if (-not $RequireCompleteExecution -or -not $IncludeMLIntegration) { throw 'Selection or strict report validation was not forwarded.' }
$spec = Get-ProjectTestSpecs | Where-Object Id -CEQ $JobId
$mutex = [Threading.Mutex]::new($false, $env:VP_PROJECT_FIXTURE_MUTEX)
function Update-State([int] $Delta) {
    [void]$mutex.WaitOne()
    try {
        $path = Join-Path $env:VP_PROJECT_FIXTURE_ROOT 'state.json'
        $state = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable
        $state.Active += $Delta
        $state.Maximum = [math]::Max($state.Maximum, $state.Active)
        if ($Delta -gt 0) { $state.Processes += $PID }
        [IO.File]::WriteAllText($path, ($state | ConvertTo-Json -Compress))
    } finally { $mutex.ReleaseMutex() }
}
Update-State 1
try {
    Start-Sleep -Milliseconds 150
    if ($env:VP_PROJECT_FIXTURE_MODE -eq 'invalid' -and $JobId -eq 'test-core') { throw 'Controlled worker failure.' }
    $path = Join-Path $ResultsDirectory $spec.Report
    if ($env:VP_PROJECT_FIXTURE_MODE -eq 'invalid' -and $JobId -eq 'test-ml') {
        [IO.File]::WriteAllText($path, 'not XML'); return
    }
    $total = if ($env:VP_PROJECT_FIXTURE_MODE -eq 'invalid' -and $JobId -eq 'test-screensaver') { 2 } else { 1 }
    $output = if ($env:VP_PROJECT_FIXTURE_MODE -eq 'invalid' -and $JobId -eq 'test-ui-components') { 'Unhandled exception. controlled' } else { '' }
    [IO.File]::WriteAllText($path, "<TestRun><ResultSummary outcome='Completed'><Counters total='$total' executed='1' passed='1' failed='0' aborted='0'/><Output><StdOut>$output</StdOut></Output></ResultSummary></TestRun>")
    Write-Host "Worker $JobId PID $PID"
} finally { Update-State -1; $mutex.Dispose() }
'@
    [IO.File]::WriteAllText("$fixture/test/Run-ProjectTests.ps1", $worker)
    foreach ($mode in @('pass','invalid','script-failure')) {
        $env:VP_PROJECT_FIXTURE_ROOT = $fixture
        $env:VP_PROJECT_FIXTURE_MODE = $mode
        $env:VP_PROJECT_FIXTURE_MUTEX = "Local\VirtualPaper.ProjectRunner.$([guid]::NewGuid().ToString('N'))"
        $env:GITHUB_OUTPUT = "$fixture/$mode-output.txt"
        $env:GITHUB_STEP_SUMMARY = "$fixture/unused-summary.txt"
        [IO.File]::WriteAllText("$fixture/state.json", '{"Active":0,"Maximum":0,"Processes":[]}')
        [IO.File]::WriteAllText("$fixture/.github/scripts/test-atmosphere.cjs", "process.exit($(if ($mode -eq 'script-failure') { 1 } else { 0 }));")
        [IO.File]::WriteAllText("$fixture/.github/scripts/test-depth-player.cjs", 'process.exit(0);')
        $failed = $false
        try {
            & "$PSScriptRoot/Run-AllProjectTests.ps1" -RepositoryRoot $fixture -ResultsRoot "results-$mode" -MaxParallel 3 -IncludeMLIntegration *> "$fixture/$mode.log"
        } catch { $failed = $true }
        Require ($failed -eq ($mode -ne 'pass')) 'Worker/report failures must fail the coordinator.'
        $results = Get-Content "$fixture/results-$mode/project-results.json" -Raw | ConvertFrom-Json -AsHashtable
        Require ($results.Count -eq 9) 'Every registered project must retain its actual outcome.'
        $expectedFailures = if ($mode -eq 'invalid') { @('test-core','test-ml','test-screensaver','test-ui-components') }
            elseif ($mode -eq 'script-failure') { @('test-ui-logic') } else { @() }
        foreach ($spec in Get-ProjectTestSpecs) {
            $expected = if ($spec.Id -in $expectedFailures) { 'failure' } else { 'success' }
            Require ($results[$spec.Id].result -ceq $expected) "Incorrect worker result: $($spec.Id) / $mode"
            Require (Test-Path "$fixture/results-$mode/$($spec.Artifact)/runner.log") 'Each worker must retain its own diagnostic log.'
            if ($expected -eq 'success') { Require ($results[$spec.Id].Passed -eq 1) 'Passing counts must come from the raw report.' }
        }
        $state = Get-Content "$fixture/state.json" -Raw | ConvertFrom-Json
        Require ($state.Active -eq 0 -and $state.Maximum -le 3) 'Worker concurrency was not bounded or all workers were not collected.'
        $expectedProcesses = if ($mode -eq 'script-failure') { 8 } else { 9 }
        Require (@($state.Processes | Select-Object -Unique).Count -eq $expectedProcesses) 'Project workers must use separate processes and continue after another fails.'
        Require ((Get-Content $env:GITHUB_OUTPUT).Count -eq 1) 'Only the coordinator may publish Actions project results.'
        Require ((Get-Content $env:GITHUB_OUTPUT -Raw).StartsWith('project_results=')) 'Actions output is missing after a failed run.'
    }
    $rejected = $false
    try { & "$PSScriptRoot/Run-AllProjectTests.ps1" -RepositoryRoot $fixture -ResultsRoot results-pass *> "$fixture/repeat.log" }
    catch { $rejected = $true }
    Require $rejected 'Old raw reports must not be reused.'
    $passed = $true
    Write-Host '[OK] Project coordinator bounds isolated workers, preserves all reports/outcomes and rejects failures, malformed/skipped reports and script errors.'
} finally {
    foreach ($name in $old.Keys) { [Environment]::SetEnvironmentVariable($name, $old[$name]) }
    if ($passed) {
        $root = [IO.Path]::GetFullPath((Join-Path $repositoryRoot 'TestResults')) + [IO.Path]::DirectorySeparatorChar
        if (-not [IO.Path]::GetFullPath($fixture).StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe fixture cleanup path.' }
        Remove-Item -LiteralPath $fixture -Recurse -Force
    } else { Write-Host "Project coordinator fixture retained: $fixture" }
}
