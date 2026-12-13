#Requires -Version 7.2
[CmdletBinding()]
param(
    [string] $RepositoryRoot = (Split-Path -Parent $PSScriptRoot),
    [string] $ResultsRoot = 'TestResults/ProjectTests',
    [ValidateRange(1, 9)][int] $MaxParallel = 3,
    [switch] $IncludeMLIntegration
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/TestReportSupport.ps1"
$RepositoryRoot = [IO.Path]::GetFullPath($RepositoryRoot)
$ResultsRoot = [IO.Path]::GetFullPath($ResultsRoot, $RepositoryRoot)
if (-not $ResultsRoot.StartsWith($RepositoryRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
    (Test-Path -LiteralPath $ResultsRoot)) { throw 'Use a fresh project-results directory inside the repository.' }
[void][IO.Directory]::CreateDirectory($ResultsRoot)
$specs = @(Get-ProjectTestSpecs)
$results = @{}
$active = [Collections.Generic.List[System.Management.Automation.Job]]::new()
foreach ($spec in $specs) {
    $results[$spec.Id] = @{ result = 'skipped' }
    [void][IO.Directory]::CreateDirectory((Join-Path $ResultsRoot $spec.Artifact))
}

function Receive-CompletedProjects {
    foreach ($job in @($active | Where-Object State -NotIn @('Running', 'NotStarted'))) {
        $spec = $specs | Where-Object Id -CEQ $job.Name
        $directory = Join-Path $ResultsRoot $spec.Artifact
        Receive-Job $job -ErrorAction Continue *> (Join-Path $directory 'runner.log')
        try {
            if ($job.State -ne 'Completed') { throw "Project worker did not complete: $($job.State)" }
            # A worker exit alone is insufficient: validate its actual canonical raw report, with no skips.
            $counts = Assert-TrxReportPassed (Join-Path $directory $spec.Report) -RequireCompleteExecution
            $results[$spec.Id] = @{ result = 'success'; Total = $counts.Total; Executed = $counts.Executed; Passed = $counts.Passed }
        } catch {
            $results[$spec.Id] = @{ result = 'failure'; Error = $_.Exception.Message }
        }
        Write-Host "$($spec.Id): $($results[$spec.Id].result)"
        [void]$active.Remove($job)
        Remove-Job $job -Force
    }
}

try {
    foreach ($spec in $specs) {
        while ($active.Count -ge $MaxParallel) {
            Wait-Job -Job $active.ToArray() -Any | Out-Null
            Receive-CompletedProjects
        }
        $results[$spec.Id] = @{ result = 'failure'; Error = 'Worker did not return a validated report.' }
        $job = Start-Job -Name $spec.Id -ArgumentList $RepositoryRoot,$ResultsRoot,$spec.Id,$spec.Artifact,$IncludeMLIntegration.IsPresent -ScriptBlock {
            param($root, $results, $jobId, $artifact, $includeML)
            $ErrorActionPreference = 'Stop'
            Set-Location -LiteralPath $root
            # Only the coordinator writes Actions outputs; workers retain their own stdout and reports.
            $env:GITHUB_OUTPUT = ''
            $env:GITHUB_STEP_SUMMARY = ''
            if ($jobId -eq 'test-ui-logic') {
                & node .github/scripts/test-atmosphere.cjs
                if ($LASTEXITCODE -ne 0) { throw 'Atmosphere script tests failed.' }
                & node .github/scripts/test-depth-player.cjs
                if ($LASTEXITCODE -ne 0) { throw 'Depth player script tests failed.' }
            }
            & ./test/Run-ProjectTests.ps1 -JobId $jobId -ResultsDirectory (Join-Path $results $artifact) `
                -IncludeMLIntegration:$includeML -RequireCompleteExecution
        }
        $active.Add($job)
    }
    while ($active.Count) {
        Wait-Job -Job $active.ToArray() -Any | Out-Null
        Receive-CompletedProjects
    }
} finally {
    foreach ($job in $active.ToArray()) { Stop-Job $job; Remove-Job $job -Force }
    $json = $results | ConvertTo-Json -Depth 5 -Compress
    [IO.File]::WriteAllText((Join-Path $ResultsRoot 'project-results.json'), $json, [Text.UTF8Encoding]::new($false))
    if ($env:GITHUB_OUTPUT) { "project_results=$json" >> $env:GITHUB_OUTPUT }
}
$failed = @($results.GetEnumerator() | Where-Object { $_.Value.result -cne 'success' })
if ($failed.Count) { throw "Required project tests did not pass: $($failed.Key -join ', '). See $ResultsRoot" }
