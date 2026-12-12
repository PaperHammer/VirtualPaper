# Called by validate-test-workflow.ps1 after loading its workflow/job helpers.
foreach ($text in @($workflow, $releaseWorkflow, $acceptanceWorkflow, $manualPackageWorkflow)) {
    if ($text -notmatch '(?m)^defaults:\r?\n  run:\r?\n    shell: pwsh\s*$') {
        throw 'All workflow PowerShell run blocks, including Ubuntu gates/summaries, require the pwsh default.'
    }
}
$sharedNamePairs = @{ 'build-solution' = 'build-release' }
foreach ($id in @('package-exe', 'package-msix', 'packages-ready', 'tests-passed', 'test-exe-acceptance', 'test-msix-acceptance', 'summarize-tests') + $specs.Id) {
    $sharedNamePairs[$id] = $id
}
foreach ($pair in $sharedNamePairs.GetEnumerator()) {
    $checkName = [regex]::Match((Get-WorkflowJob $pair.Key $workflow), '(?m)^    name: ([^\r\n]+)').Groups[1].Value.Trim()
    $releaseName = [regex]::Match((Get-WorkflowJob $pair.Value $releaseWorkflow), '(?m)^    name: ([^\r\n]+)').Groups[1].Value.Trim()
    if (-not $checkName -or $checkName -cne $releaseName) {
        throw "Shared stages must have matching display names: $($pair.Key) / $($pair.Value)."
    }
}
foreach ($text in @($workflow, $releaseWorkflow)) {
    if ($text -notmatch '(?m)^  workflow_dispatch:' -or $text -match '(?m)^  (push|pull_request|pull_request_target|workflow_run|schedule|workflow_call):') {
        throw 'Both workflows must remain manual PR-selected workflows.'
    }
    if ($text -match '(?m)^    environment:|continue-on-error:|UIJobResult' -or -not $text.Contains('pr_number:')) {
        throw 'Package, project and channel jobs must remain required; only extended UI steps may tolerate failures.'
    }
    $isRelease = $text -ceq $releaseWorkflow
    $metadata = if ($isRelease) { 'prepare-metadata' } else { 'validate-pr' }
    $buildId = if ($isRelease) { 'build-release' } else { 'build-solution' }
    $artifactName = if ($isRelease) { 'build-release-output' } else { 'build-output' }
    $gates = @($metadata, $buildId)
    $shaOutput = if ($isRelease) { 'main_sha' } else { 'test_sha' }
    Assert-JobNeeds $buildId @($metadata) $text
    $build = Get-WorkflowJob $buildId $text
    $cacheKeyStep = [regex]::Match($build, '(?ms)^    - name: Freeze NuGet cache key\r?\n.*?(?=^    - name:|\z)')
    $buildCache = [regex]::Match($build, '(?ms)^    - name: Cache NuGet packages\r?\n.*?(?=^    - name:|\z)')
    if (-not $cacheKeyStep.Success -or -not $buildCache.Success -or
        -not $cacheKeyStep.Value.Contains('id: nuget-cache-key') -or
        -not $cacheKeyStep.Value.Contains('"key=$env:NUGET_CACHE_KEY" >> $env:GITHUB_OUTPUT') -or
        -not $build.Contains('nuget_cache_key: ${{ steps.nuget-cache-key.outputs.key }}') -or
        -not $buildCache.Value.Contains('key: ${{ steps.nuget-cache-key.outputs.key }}') -or
        $cacheKeyStep.Index -ge $buildCache.Index -or
        ($isRelease -and $cacheKeyStep.Index -ge $build.IndexOf('    - name: Set application version', [StringComparison]::Ordinal))) {
        throw 'The shared build must freeze and export its NuGet cache key before restore and version patching.'
    }
    foreach ($input in @("'global.json'", "'src/**/*.targets'", "'!src/**/bin/**'", "'!src/**/obj/**'", "'!test/**/bin/**'", "'!test/**/obj/**'")) {
        if (-not $cacheKeyStep.Value.Contains($input)) { throw "NuGet cache key omits an SDK/source input or generated-output exclusion: $input" }
    }
    Assert-JobNeeds 'workflow-contracts' @($metadata) $text
    $contracts = Get-WorkflowJob 'workflow-contracts' $text
    if (-not $contracts.Contains('./.github/scripts/validate-test-workflow.ps1') -or
        -not $contracts.Contains('name: Check out source') -or
        -not $contracts.Contains('ref: ${{ needs.' + $metadata + '.outputs.' + $shaOutput + ' }}') -or
        (Get-WorkflowJob $buildId $text).Contains('name: Check workflow contracts')) {
        throw 'Workflow contracts must run against the same source in parallel with compilation.'
    }
    foreach ($id in @('package-exe', 'package-msix')) {
        Assert-JobNeeds $id $gates $text
        $packageUpload = [regex]::Match((Get-WorkflowJob $id $text), '(?ms)^    - name: Upload ' + $id + '\r?\n.*?(?=^    - name:|\z)')
        if (-not $packageUpload.Success -or -not $packageUpload.Value.Contains('compression-level: 0')) {
            throw 'Already compressed EXE/MSIX packages must not be recompressed during artifact upload.'
        }
    }
    $msix = Get-WorkflowJob 'package-msix' $text
    $cache = [regex]::Match($msix, '(?ms)^    - name: Cache NuGet packages\r?\n.*?(?=^    - name:|\z)')
    $checkoutIndex = $msix.IndexOf('    - name: Check out source', [StringComparison]::Ordinal)
    $downloadIndex = $msix.IndexOf('    - name: Download build output', [StringComparison]::Ordinal)
    if (-not $cache.Success -or -not $cache.Value.Contains('uses: actions/cache@') -or
        -not $cache.Value.Contains('path: ~/.nuget/packages') -or -not $cache.Value.Contains('key: nuget-msix-${{ runner.os }}-') -or
        -not $cache.Value.Contains("hashFiles('src/**/*.csproj'") -or -not $cache.Value.Contains("'global.json'") -or
        -not $cache.Value.Contains("'.github/scripts/Build-Msix.ps1'") -or
        -not $cache.Value.Contains('nuget-${{ runner.os }}-') -or
        $checkoutIndex -lt 0 -or $cache.Index -lt $checkoutIndex -or $downloadIndex -lt $cache.Index) {
        throw 'MSIX must restore its source-keyed NuGet cache after checkout and before downloading generated build output.'
    }
    Assert-JobNeeds 'packages-ready' ($gates + @('package-exe', 'package-msix')) $text
    $ready = Get-WorkflowJob 'packages-ready' $text
    if (-not $ready.Contains('if: always() && !cancelled()') -or -not $ready.Contains("'success' } else { 'skipped'")) {
        throw 'The package barrier must reject failed packages and distinguish a disabled Store channel.'
    }
    foreach ($spec in $specs) {
        $project = "src/$($spec.Project)/$($spec.Project).csproj"
        if (-not (Test-Path -LiteralPath (Join-Path $repositoryRoot $project)) -or -not $solution.Contains("$($spec.Project)\$($spec.Project).csproj")) {
            throw "Test project missing from solution: $project"
        }
        Assert-JobNeeds $spec.Id $gates $text
        $job = Get-WorkflowJob $spec.Id $text
        if ($job -match '(?m)^    if:' -or -not $job.Contains('uses: ./test/actions/run-project') -or
            -not $job.Contains('nuget-cache-key: ${{ needs.' + $buildId + '.outputs.nuget_cache_key }}') -or
            -not $job.Contains("name: $artifactName-sources") -or
            -not $job.Contains("name: $artifactName-$($spec.Id)") -or -not $job.Contains("require-complete-execution: 'true'")) {
            throw 'Project jobs must reuse the fixed build in parallel with packaging and reject skipped tests.'
        }
    }
    Assert-JobNeeds 'tests-passed' $specs.Id $text
    $testGate = Get-WorkflowJob 'tests-passed' $text
    $gateRun = [regex]::Match($testGate, '(?ms)^      run: \|\r?\n(.*)\z')
    if (-not $testGate.Contains('if: always() && !cancelled()') -or
        -not $testGate.Contains('JOB_RESULTS: ${{ toJSON(needs) }}') -or
        -not $testGate.Contains('project_results: ${{ steps.require-tests.outputs.project_results }}') -or
        -not $testGate.Contains('id: require-tests') -or -not $gateRun.Success) {
        throw 'Tests Passed must aggregate all project outcomes even when a prerequisite failed or skipped.'
    }
    $gateScript = [scriptblock]::Create([regex]::Replace($gateRun.Groups[1].Value, '(?m)^        ', ''))
    $previousJobResults = $env:JOB_RESULTS
    $previousGateOutput = $env:GITHUB_OUTPUT
    $gateOutput = [IO.Path]::GetTempFileName()
    $fixtureJobs = @{}
    foreach ($spec in $specs) { $fixtureJobs[$spec.Id] = @{ result = 'success' } }
    function Assert-ForwardedProjectResults {
        if ((Get-Content -LiteralPath $gateOutput -Tail 1) -cne "project_results=$env:JOB_RESULTS") {
            throw 'Tests Passed must forward the original project states before checking them.'
        }
    }
    try {
        $env:GITHUB_OUTPUT = $gateOutput
        $env:JOB_RESULTS = $fixtureJobs | ConvertTo-Json -Depth 4 -Compress
        & $gateScript
        Assert-ForwardedProjectResults
        foreach ($spec in $specs) {
            foreach ($result in @('failure', 'cancelled', 'skipped', $null)) {
                $fixtureJobs[$spec.Id].result = $result
                $env:JOB_RESULTS = $fixtureJobs | ConvertTo-Json -Depth 4 -Compress
                $rejected = $false
                try { & $gateScript } catch { $rejected = $true }
                if (-not $rejected) { throw "Tests Passed accepted a non-passing project: $($spec.Id) / $result" }
                Assert-ForwardedProjectResults
            }
            $fixtureJobs.Remove($spec.Id)
            $env:JOB_RESULTS = $fixtureJobs | ConvertTo-Json -Depth 4 -Compress
            $rejected = $false
            try { & $gateScript } catch { $rejected = $true }
            if (-not $rejected) { throw "Tests Passed accepted missing project results: $($spec.Id)" }
            Assert-ForwardedProjectResults
            $fixtureJobs[$spec.Id] = @{ result = 'success' }
        }
    } finally {
        $env:JOB_RESULTS = $previousJobResults
        $env:GITHUB_OUTPUT = $previousGateOutput
        [IO.File]::Delete($gateOutput)
    }
    $tests = @('test-exe-acceptance', 'test-msix-acceptance')
    foreach ($channel in @('exe', 'msix')) {
        $id = "test-$channel-acceptance"
        Assert-JobNeeds $id ($gates + @('workflow-contracts', "package-$channel", 'tests-passed')) $text
        $job = Get-WorkflowJob $id $text
        $shaOutput = if ($isRelease) { 'main_sha' } else { 'test_sha' }
        $sourceInput = 'source-sha: ${{ needs.' + $metadata + '.outputs.' + $shaOutput + ' }}'
        if (-not $job.Contains('uses: ./.github/workflows/package-acceptance.yml') -or
            -not $job.Contains("channel: $channel") -or -not $job.Contains("build-artifact: $artifactName") -or
            -not $job.Contains($sourceInput) -or $job -match '(?m)^    (runs-on|steps|strategy|secrets):' -or
            ($channel -eq 'exe' -and $job -match '(?m)^    if:')) {
            throw 'Each channel must use its own package and the project test gate without waiting for the other package, retaining the frozen build/source.'
        }
    }
    $build = Get-WorkflowJob $buildId $text
    if (-not $build.Contains('uses: ./.github/actions/publish-build') -or -not $build.Contains("name: $artifactName")) {
        throw 'The single Release build must publish consumer-specific artifacts.'
    }
    if ($build -match 'dotnet test |node .github/scripts/test-') { throw 'Application tests must remain independent of the build.' }
    $summary = Get-WorkflowJob 'summarize-tests' $text
    Assert-JobNeeds 'summarize-tests' ($gates + @('workflow-contracts', 'package-exe', 'package-msix', 'packages-ready', 'tests-passed') + $tests) $text
    if (-not $summary.Contains('./test/Summarize-PipelineTests.ps1') -or -not $summary.Contains('${{ toJSON(needs) }}') -or
        -not $summary.Contains('pattern: test-results-*') -or -not $summary.Contains('-AllowUIFailure')) {
        throw 'Summary must require raw reports and package identities while allowing reported extended UI failures.'
    }
    $summaryUpload = [regex]::Match($summary, '(?ms)^    - name: Upload test summary\r?\n.*?(?=^    - name:|\z)').Value
    if (-not $summaryUpload.Contains('TestResults/pipeline-summary.json') -or
        -not $summaryUpload.Contains('TestResults/pipeline-summary.md') -or
        $summaryUpload -match '(?m)^        path: TestResults/\s*$') {
        throw 'Summary must retain its results and original-artifact index without re-uploading all diagnostics.'
    }
    if (-not (Get-WorkflowJob 'package-exe' $text).Contains("name: $artifactName-product") -or
        -not $msix.Contains("name: $artifactName-product") -or -not $msix.Contains("name: $artifactName-msix") -or
        -not (Get-WorkflowJob 'test-artifacts' $text).Contains("name: $artifactName-product")) {
        throw 'Packaging and artifact tests must consume the original product payload; MSIX also needs its compilation inputs.'
    }
    foreach ($id in @('package-msix', 'test-msix-acceptance')) {
        $job = Get-WorkflowJob $id $text
        if ($isRelease) {
            if (-not $job.Contains("if: needs.prepare-metadata.outputs.msstore_enabled == 'true'")) { throw 'Release MSIX jobs must be selected by the frozen PR label.' }
        } elseif ($job -match '(?m)^    if:') { throw 'Pre-check must always validate both package channels.' }
    }
}
if ($acceptanceWorkflow -notmatch '(?m)^  workflow_call:' -or
    $acceptanceWorkflow -match '(?m)^  (push|pull_request|pull_request_target|workflow_run|workflow_dispatch|schedule):' -or
    $acceptanceWorkflow -match 'AllowUIFailure|UIJobResult|secrets:|New-CIMsixPackage|Build-Msix|Run-ProjectTests|dotnet test ') {
    throw 'Installed acceptance must be a required reusable workflow that only consumes existing packages/builds.'
}
$jobSection = ($acceptanceWorkflow -split '(?m)^jobs:\r?\n', 2)[1]
$jobIds = @([regex]::Matches($jobSection, '(?m)^  ([\w-]+):') | ForEach-Object { $_.Groups[1].Value })
if ((($jobIds | Sort-Object) -join ',') -cne 'smoke,ui') {
    throw 'Each channel requires separate smoke and UI jobs.'
}
$stepsByJob = @{}
foreach ($jobId in @('smoke', 'ui')) {
    $acceptance = Get-WorkflowJob $jobId $acceptanceWorkflow
    if ($acceptance -match '(?m)^    (needs|strategy):' -or
        $acceptance -notmatch '(?m)^    runs-on: windows-latest\s*$' -or
        -not $acceptance.Contains("`$env:RUNNER_ENVIRONMENT -cne 'github-hosted'") -or
        -not $acceptance.Contains('ref: ${{ inputs.source-sha }}') -or
        -not $acceptance.Contains('name: ${{ inputs.build-artifact }}-acceptance') -or
        -not $acceptance.Contains('name: package-${{ inputs.channel }}') -or
        -not $acceptance.Contains('Get-PackageArtifact "PackageArtifacts/$env:CHANNEL/package.json" $env:CHANNEL $env:SOURCE_SHA')) {
        throw 'Smoke and UI must run independently on fresh hosted VMs and validate the same frozen source/build/package.'
    }
    $stepsByJob[$jobId] = @([regex]::Matches($acceptance, '(?ms)^    - name: [^\r\n]+.*?(?=^    - name: |\z)') | ForEach-Object Value)
}
$smokeSteps = $stepsByJob.smoke; $uiSteps = $stepsByJob.ui
$acceptanceSteps = @($smokeSteps) + @($uiSteps)
if ([regex]::Matches($acceptanceWorkflow, '(?m)^    continue-on-error: true\s*$').Count -ne 1 -or
    -not (Get-WorkflowJob 'ui' $acceptanceWorkflow).Contains('    continue-on-error: true') -or
    (Get-WorkflowJob 'smoke' $acceptanceWorkflow) -match 'continue-on-error:' -or
    -not $acceptanceWorkflow.Contains('value: ${{ jobs.ui.outputs.ui_run_result }}') -or
    -not $acceptanceWorkflow.Contains('value: ${{ jobs.ui.outputs.ui_upload_result }}') -or
    -not (Get-WorkflowJob 'ui' $acceptanceWorkflow).Contains("ui_run_result: `${{ inputs.channel == 'exe' && steps.exe-ui.outcome || steps.msix-ui.outcome }}") -or
    -not (Get-WorkflowJob 'ui' $acceptanceWorkflow).Contains("ui_upload_result: `${{ inputs.channel == 'exe' && steps.upload-exe-ui.outcome || steps.upload-msix-ui.outcome }}")) {
    throw 'Expose actual UI run/upload outcomes; only the UI job may tolerate failure while retaining a failed check.'
}
foreach ($step in $acceptanceSteps) {
    if ($step -match 'continue-on-error:') {
        throw 'Step failures must remain visible; only the UI job may tolerate failure, with required uploads checked by the summary.'
    }
}
# Execute each job's actual first-step guard without touching installations or a desktop.
$guardEnvironment = @{}
foreach ($name in @('CHANNEL', 'SOURCE_SHA', 'BUILD_ARTIFACT', 'RUNNER_ENVIRONMENT')) {
    $guardEnvironment[$name] = [Environment]::GetEnvironmentVariable($name)
}
try {
    foreach ($jobId in @('smoke', 'ui')) {
        $guardMatch = [regex]::Match($stepsByJob[$jobId][0], '(?ms)^      run: \|\r?\n(.*)\z')
        if (-not $guardMatch.Success) { throw 'The runner/input guard must precede every job installation.' }
        $guard = [scriptblock]::Create([regex]::Replace($guardMatch.Groups[1].Value, '(?m)^        ', ''))
        $env:SOURCE_SHA = 'a' * 40
        $env:RUNNER_ENVIRONMENT = 'github-hosted'
        foreach ($channel in @('exe', 'msix')) {
            $env:CHANNEL = $channel
            foreach ($artifact in @('build-output', 'build-release-output')) { $env:BUILD_ARTIFACT = $artifact; & $guard }
        }
        foreach ($invalid in @(
            @{ CHANNEL = 'unknown' }, @{ SOURCE_SHA = 'main' },
            @{ BUILD_ARTIFACT = 'unrelated-build' }, @{ RUNNER_ENVIRONMENT = 'self-hosted' }
        )) {
            $env:CHANNEL = 'exe'; $env:SOURCE_SHA = 'a' * 40
            $env:BUILD_ARTIFACT = 'build-output'; $env:RUNNER_ENVIRONMENT = 'github-hosted'
            foreach ($name in $invalid.Keys) { [Environment]::SetEnvironmentVariable($name, $invalid[$name]) }
            $rejected = $false
            try { & $guard } catch { $rejected = $true }
            if (-not $rejected) { throw 'The acceptance workflow allowed an invalid input or a shared self-hosted runner.' }
        }
    }
} finally {
    foreach ($name in $guardEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name, $guardEnvironment[$name]) }
}
Write-Host '[OK] Both independent job guards accept both channels/builds and reject self-hosted or invalid inputs.'
foreach ($channel in @('exe', 'msix')) {
    $smoke = @($smokeSteps | Where-Object { $_ -match "(?m)^      id: $channel-smoke\s*$" })
    $ui = @($uiSteps | Where-Object { $_ -match "(?m)^      id: $channel-ui\s*$" })
    if ($smoke.Count -ne 1 -or $ui.Count -ne 1 -or
        @($smokeSteps | Where-Object { $_ -match '(?m)^      id: (exe|msix)-ui\s*$' }).Count -or
        @($uiSteps | Where-Object { $_ -match '(?m)^      id: (exe|msix)-smoke\s*$' }).Count -or
        -not $smoke[0].Contains("if: success() && inputs.channel == '$channel'") -or
        -not $ui[0].Contains("if: success() && inputs.channel == '$channel'") -or
        -not $ui[0].Contains("name: $($channel.ToUpperInvariant()) UI Operation Acceptance")) {
        throw 'Smoke and UI must stay in separate parallel jobs, with clear channel-specific UI operation acceptance names.'
    }
    if ($channel -eq 'exe') {
        if ($smoke[0] -notmatch 'Run-InstallerTests\.ps1[^\r\n]*-NoBuild' -or $smoke[0] -match 'ExtendedUIReportPath' -or
            $ui[0] -notmatch 'Run-InstallerTests\.ps1[^\r\n]*-NoBuild' -or -not $ui[0].Contains('-ExtendedUIReportPath')) {
            throw 'EXE smoke/UI must install separately and extended UI must use the installed Core.'
        }
    } elseif (-not $smoke[0].Contains('-PackageArtifact PackageArtifacts/msix/package.json -Mode Smoke') -or
              -not $ui[0].Contains('-PackageArtifact PackageArtifacts/msix/package.json -Mode UI')) {
        throw 'MSIX smoke/UI must install the same existing artifact separately, without rebuilding.'
    }
}
foreach ($artifact in @('installer', 'ui-operation', 'msix-smoke', 'msix-ui')) {
    $upload = @($acceptanceSteps | Where-Object { $_.Contains("name: Upload test-results-$artifact`n") -or $_.Contains("name: Upload test-results-$artifact`r`n") })
    $ownerSteps = if ($artifact -in @('installer', 'msix-smoke')) { $smokeSteps } else { $uiSteps }
    $channel = if ($artifact.StartsWith('msix-')) { 'msix' } else { 'exe' }
    if ($upload.Count -ne 1 -or -not $upload[0].Contains("if: always() && inputs.channel == '$channel'") -or
        -not $upload[0].Contains('uses: actions/upload-artifact@') -or -not $upload[0].Contains('if-no-files-found: error') -or
        ($artifact -in @('ui-operation', 'msix-ui') -and -not $upload[0].Contains("id: upload-$channel-ui")) -or
        $ownerSteps -cnotcontains $upload[0]) {
        throw 'Both raw smoke/UI uploads remain required, including when the extended UI run fails.'
    }
}
if (-not $action.Contains('uses: actions/cache/restore@') -or
    -not $action.Contains('key: ${{ inputs.nuget-cache-key }}') -or
    $action.Contains('uses: actions/cache@') -or $action.Contains('uses: actions/cache/save@') -or $action.Contains('hashFiles(')) {
    throw 'Project consumers must restore the frozen build cache without recomputing its key or saving duplicate caches.'
}
$publisher = Get-Content -LiteralPath (Join-Path $repositoryRoot '.github/actions/publish-build/action.yml') -Raw
if (-not $publisher.Contains('./test/Export-BuildArtifacts.ps1') -or
    -not $publisher.Contains("if: inputs.include-msix == 'true'")) {
    throw 'Build publication must partition the fixed outputs and honor the selected MSIX channel.'
}
foreach ($consumer in @('sources', 'product', 'acceptance', 'msix') + $specs.Id) {
    $name = 'name: ${{ inputs.name }}-' + $consumer
    $path = "path: TestResults/BuildArtifacts/$consumer/"
    if ([regex]::Matches($publisher, '(?m)^      ' + [regex]::Escape($name) + '\s*$').Count -ne 1 -or
        -not $publisher.Contains($path)) { throw "Missing or duplicate build consumer: $consumer" }
}
foreach ($text in @($workflow, $releaseWorkflow, $acceptanceWorkflow, $manualPackageWorkflow, $action, $publisher)) {
    foreach ($upload in [regex]::Matches($text, '(?ms)uses: actions/upload-artifact@[^\s]+\r?\n.*?(?=^ {2,4}- |^  [\w-]+:|\z)')) {
        if ($upload.Value -notmatch '(?m)^\s+overwrite:\s*true\s*$') { throw 'Artifact uploads must allow retry.' }
    }
}
$workflowFiles = @(Get-ChildItem "$repositoryRoot/.github/workflows" -File | Where-Object Extension -In @('.yml', '.yaml') | ForEach-Object Name | Sort-Object)
if (($workflowFiles -join ',') -ne 'manual-package.yml,package-acceptance.yml,pre-merge-check.yml,pre-release.yml') { throw 'Keep three manual entry points and one reusable channel acceptance workflow.' }
if ($releaseWorkflow -match 'force-with-lease|reset --hard') { throw 'Release synchronization must not force-push or discard branch history.' }
if (-not $action.Contains('-RequireCompleteExecution:')) { throw 'Project gates must reject skipped tests.' }
$summary = Get-WorkflowJob 'summarize-tests'
$statusExpression = [regex]::Match($summary, '(?s)const passed = (.*?);').Groups[1].Value
@{ Expression = $statusExpression; Required = @('validate-pr', 'build-solution', 'workflow-contracts', 'packages-ready', 'tests-passed', 'package-exe', 'package-msix') + @('test-exe-acceptance', 'test-msix-acceptance') } |
    ConvertTo-Json -Compress | & node -e @'
const fs = require('fs');
const f = JSON.parse(fs.readFileSync(0, 'utf8').replace(/^\uFEFF/, ''));
if (!f.Expression) throw Error('Missing PR gate');
const evaluate = new Function('process', `return (${f.Expression});`);
const jobs = Object.fromEntries(f.Required.map(name => [name, {result:'success'}]));
function check(expected, value, ui='Passed', report='success') {
  const env={JOB_RESULTS:JSON.stringify(value),UI_OUTCOME:ui,REPORT_JOB_STATUS:report};
  if (evaluate({env}) !== expected) throw Error(`Incorrect strict PR gate: ${JSON.stringify(env)}`);
}
check(true,jobs);
for(const name of f.Required) for(const result of ['failure','cancelled','skipped']) check(false,{...jobs,[name]:{result}});
for (const name of ['test-exe-acceptance', 'test-msix-acceptance']) {
  const failed = {result:'failure', outputs:{ui_run_result:'failure',ui_upload_result:'success'}};
  check(true,{...jobs,[name]:failed},'Failed');
  for (const ui_upload_result of ['failure','cancelled','skipped',undefined]) {
    check(false,{...jobs,[name]:{...failed,outputs:{...failed.outputs,ui_upload_result}}},'Failed');
  }
  check(false,{...jobs,[name]:failed},'Failed','failure');
}
for(const ui of ['Skipped','Failed']) check(true,jobs,ui);
check(false,jobs,'');
check(false,jobs,'Passed','failure');
'@
if ($LASTEXITCODE -ne 0) { throw 'PR status gate contract failed.' }
# Execute the workflow entry/status scripts: release owns its checks and channel
# selection, while pre-merge always validates both channels.
function Get-WorkflowGitHubScript([string] $Job, [string] $StepName) {
    $step = [regex]::Match($Job, "(?ms)^    - name: $([regex]::Escape($StepName))\r?\n.*?(?=^    - name:|\z)").Value
    $script = [regex]::Match($step, '(?ms)^        script: \|\r?\n(.*)\z')
    if (-not $script.Success) { throw "Missing GitHub script: $StepName" }
    return [regex]::Replace($script.Groups[1].Value, '(?m)^          ', '').TrimEnd()
}
@{
    Release = Get-WorkflowGitHubScript (Get-WorkflowJob 'prepare-metadata' $releaseWorkflow) 'Validate release PR'
    Status = Get-WorkflowGitHubScript $summary 'Update PR status'
} | ConvertTo-Json -Compress | & node -e @'
const fs = require('fs'), assert = require('node:assert/strict');
const scripts = JSON.parse(fs.readFileSync(0, 'utf8').replace(/^\uFEFF/, ''));
const AsyncFunction = Object.getPrototypeOf(async function(){}).constructor;
const head = 'a'.repeat(40), base = 'b'.repeat(40), merge = 'c'.repeat(40);
const context = {repo:{owner:'owner',repo:'repo'},payload:{inputs:{pr_number:'39'},repository:{full_name:'owner/repo',html_url:'https://github.com/owner/repo'}},runId:1};
function pr(store=false) {
  return {merged:true,state:'open',base:{ref:'main',sha:base},head:{ref:'dev',sha:head,repo:{full_name:'owner/repo'}},
    merge_commit_sha:merge,body:'Release notes',labels:[{name:'version:build'},...(store ? [{name:'channel:msstore'}] : [])]};
}
async function release(value, statuses=[], main=merge, input='39') {
  const outputs = {}; let reads = 0;
  const github = {rest:{pulls:{get:async()=>({data:value})},git:{getRef:async()=>({data:{object:{sha:main}}})},
    repos:{getCombinedStatusForRef:async()=>{reads++; return {data:{statuses}};}}}};
  await new AsyncFunction('github','context','core',scripts.Release)(github,
    {...context,payload:{...context.payload,inputs:{pr_number:input}}},{setOutput:(key,value)=>{outputs[key]=value;}});
  assert.equal(reads,0,'Release must not consult a different workflow status.');
  return outputs;
}
async function status(value) {
  const values = {'needs.validate-pr.outputs.head_sha':head,'needs.validate-pr.outputs.base_sha':base,
    'needs.validate-pr.outputs.version_label':'version:build','context.payload.inputs.pr_number':'39'};
  const source = scripts.Status.replace(/\$\{\{\s*(.*?)\s*\}\}/g,(_,key)=>{
    assert.ok(Object.hasOwn(values,key),`Unexpected workflow expression: ${key}`); return values[key];
  });
  let written, failed = false;
  const github = {rest:{pulls:{get:async()=>({data:value})},repos:{createCommitStatus:async value=>{written=value;}}}};
  const process = {env:{REPORT_JOB_STATUS:'success',JOB_RESULTS:JSON.stringify({tests:{result:'success'}}),UI_OUTCOME:'Passed'}};
  await new AsyncFunction('github','context','core','process',source)(github,context,{setFailed:()=>{failed=true;}},process);
  assert.ok(written,'Pre-merge must still report its own result.');
  assert.equal(failed,written.state !== 'success');
  return written;
}
(async()=>{
  for (const store of [false,true]) {
    for (const prior of [[],[{context:'pre-merge-check',state:'failure'}],
      [{context:'pre-merge-check',state:'success',description:`[PR #39 | version:build | msstore:${!store}] passed`}]]) {
      const outputs = await release(pr(store),prior);
      assert.equal(outputs.msstore_enabled,String(store));
      assert.equal(outputs.increment,'build'); assert.equal(outputs.merge_sha,merge);
      assert.deepEqual(JSON.parse(outputs.selection_labels),pr(store).labels.map(x=>x.name).sort());
    }
    const written = await status(pr(store));
    assert.equal(written.state,'success','Changing a release channel must not invalidate dual-channel pre-merge checks.');
    assert.equal(written.sha,head); assert.equal(written.context,'pre-merge-check');
  }
  for (const input of ['0','bad','1.5']) await assert.rejects(()=>release(pr(),[],merge,input),/positive PR/);
  for (const edit of [p=>p.merged=false,p=>p.base.ref='dev',p=>p.head.ref='feature',p=>p.head.repo.full_name='fork/repo']) {
    const value=pr(); edit(value); await assert.rejects(()=>release(value),/merged same-repository/);
  }
  for (const labels of [[],[{name:'version:build'},{name:'version:minor'}]]) {
    const value=pr(); value.labels=labels; await assert.rejects(()=>release(value),/exactly one version label/);
  }
  await assert.rejects(()=>release(pr(),[],base),/main has advanced/);
  for (const edit of [p=>p.state='closed',p=>p.head.sha=merge,p=>p.base.sha=merge,p=>p.labels=[{name:'version:minor'}]]) {
    const value=pr(); edit(value); assert.equal((await status(value)).state,'failure','Pre-merge must reject a changed PR snapshot/version.');
  }
})().catch(error=>{console.error(error);process.exitCode=1;});
'@
if ($LASTEXITCODE -ne 0) { throw 'Independent release entry and pre-merge status contracts failed.' }
Write-Host '[OK] Release ignores prior pre-merge statuses and selects its own channels; PR/version/source guards remain required.'
Assert-JobNeeds 'sync-versions' @('prepare-metadata', 'package-exe', 'summarize-tests') $releaseWorkflow
Assert-JobNeeds 'draft-release' @('prepare-metadata', 'package-exe', 'summarize-tests', 'sync-versions') $releaseWorkflow
Assert-JobNeeds 'draft-msstore' @('prepare-metadata', 'package-msix', 'summarize-tests', 'sync-versions') $releaseWorkflow
foreach ($id in @('draft-release','draft-msstore')) {
    $job = Get-WorkflowJob $id $releaseWorkflow
    if (-not $job.Contains("needs.summarize-tests.result == 'success'") -or -not $job.Contains('Recheck release selection')) {
        throw 'Both draft channels must wait for strict acceptance and recheck the release selection.'
    }
}
$draft = Get-WorkflowJob 'draft-release' $releaseWorkflow
if (-not $draft.Contains('draft: true') -or -not $draft.Contains('-AllowDraftRetry') -or $draft -match 'dist/.*msix') {
    throw 'The GitHub EXE draft must remain retryable without adding a Store release to the update feed.'
}
if (-not (Get-WorkflowJob 'prepare-metadata' $releaseWorkflow).Contains('-Action Validate') -or
    -not (Get-WorkflowJob 'draft-msstore' $releaseWorkflow).Contains('-Action Draft')) { throw 'Validate Store configuration before building and drafting.' }
# Evaluate the actual channel-selection and draft conditions, rather than relying
# only on matching text or treating a skipped optional channel as a failed draft.
function Get-ReleaseCondition([string] $Text, [int] $Indent) {
    $prefix = ' ' * $Indent
    $block = [regex]::Match($Text, "(?m)^${prefix}if: \|\r?\n((?:${prefix}  [^\r\n]+\r?\n)+)")
    if ($block.Success) { return $block.Groups[1].Value.Trim() }
    $inline = [regex]::Match($Text, "(?m)^${prefix}if: ([^\r\n]+)")
    if (-not $inline.Success) { throw 'Missing release channel condition.' }
    return $inline.Groups[1].Value.Trim()
}
$prepare = Get-WorkflowJob 'prepare-metadata' $releaseWorkflow
$storeConfig = [regex]::Match($prepare, '(?ms)^    - name: Validate Partner Center configuration\r?\n.*?(?=^    - name:|\z)').Value
@{
    Selection = [regex]::Match($prepare, 'const msstore = ([^;]+);').Groups[1].Value
    Configuration = Get-ReleaseCondition $storeConfig 6
    Package = Get-ReleaseCondition (Get-WorkflowJob 'package-msix' $releaseWorkflow) 4
    Acceptance = Get-ReleaseCondition (Get-WorkflowJob 'test-msix-acceptance' $releaseWorkflow) 4
    Sync = Get-ReleaseCondition (Get-WorkflowJob 'sync-versions' $releaseWorkflow) 4
    GitHubDraft = Get-ReleaseCondition (Get-WorkflowJob 'draft-release' $releaseWorkflow) 4
    StoreDraft = Get-ReleaseCondition (Get-WorkflowJob 'draft-msstore' $releaseWorkflow) 4
} | ConvertTo-Json -Compress | & node -e @'
const fs = require('fs');
const conditions = JSON.parse(fs.readFileSync(0, 'utf8').replace(/^\uFEFF/, ''));
const selected = new Function('pr', `return (${conditions.Selection});`);
for (const [labels, expected] of [
  [[], false], [['version:build'], false], [['channel:msstore-preview'], false],
  [['channel:msstore'], true], [['version:build', 'channel:msstore'], true]
]) {
  if (selected({labels: labels.map(name => ({name}))}) !== expected) throw Error('Select Store only by the exact PR label.');
}
function fixture(enabled=true, plugin=false) {
  return {
    'prepare-metadata': {result:'success', outputs:{msstore_enabled:String(enabled), has_plugin_update:String(plugin)}},
    'package-exe': {result:'success'}, 'package-msix': {result: enabled ? 'success' : 'skipped'},
    'summarize-tests': {result:'success'}, 'sync-versions': {result:plugin ? 'skipped' : 'success'},
    'draft-release': {result:'success'}, 'draft-msstore': {result:enabled ? 'success' : 'skipped'}
  };
}
function check(name, expected, needs, cancelled=false) {
  const steps = {'release-pr': {outputs:needs['prepare-metadata'].outputs}};
  const expression=conditions[name].replace(/\b(needs|steps)\.([\w-]+)/g, (_, owner, key) => `${owner}[${JSON.stringify(key)}]`);
  const actual = new Function('needs', 'steps', 'cancelled', `return (${expression});`)(needs, steps, () => cancelled);
  if (actual !== expected) throw Error(`Incorrect release condition: ${name} / ${JSON.stringify(needs)}`);
}
for (const enabled of [false,true]) for (const plugin of [false,true]) {
  const needs=fixture(enabled,plugin);
  for (const stage of ['Configuration','Package','Acceptance','StoreDraft']) check(stage,enabled,needs);
  check('GitHubDraft',true,needs);
  check('Sync',!plugin,needs);
  needs['test-exe-acceptance']={result:'failure',outputs:{ui_run_result:'failure',ui_upload_result:'success'}};
  check('Sync',!plugin,needs);
  needs['draft-msstore'].result='failure'; check('GitHubDraft',true,needs);
  needs['draft-release'].result='failure'; check('StoreDraft',enabled,needs);
}
for (const [stage, packageId] of [['Sync','package-exe'],['GitHubDraft','package-exe'],['StoreDraft','package-msix']]) {
  const required = ['prepare-metadata',packageId,'summarize-tests'];
  if (stage !== 'Sync') required.push('sync-versions');
  for (const prerequisite of required) {
    for (const result of ['failure','cancelled','skipped']) {
      const needs=fixture(); needs[prerequisite].result=result; check(stage,false,needs);
    }
  }
  check(stage,false,fixture(),true);
}
'@
if ($LASTEXITCODE -ne 0) { throw 'Release channel selection or independent draft conditions failed.' }
Write-Host '[OK] Store-only stages follow the exact PR label; both draft channels run independently after their required gates.'
$manualJob = Get-WorkflowJob 'package' $manualPackageWorkflow
function Get-ManualPackageStep([string] $Name) {
    $match = [regex]::Match($manualJob, "(?ms)^    - name: $([regex]::Escape($Name))\r?\n.*?(?=^    - name:|\z)")
    if (-not $match.Success) { throw "Missing manual packaging step: $Name" }
    return $match.Value
}
if ($manualPackageWorkflow -notmatch '(?m)^  workflow_dispatch:' -or
    $manualPackageWorkflow -match '(?m)^  (push|pull_request|pull_request_target|workflow_run|schedule|workflow_call):' -or
    $manualPackageWorkflow -notmatch '(?m)^permissions:\r?\n  contents: read\s*$' -or
    $manualPackageWorkflow -match 'secrets\.|pr_number|channel:msstore|continue-on-error:|contents: write|statuses: write' -or
    @( [regex]::Matches($manualPackageWorkflow, '(?m)^  [\w-]+:\r?\n    name:') ).Count -ne 1 -or
    -not $manualJob.Contains('msbuild src/VirtualPaper.sln /t:Build /p:Configuration=Release /p:Platform="Any CPU" /restore /m') -or
    -not $manualJob.Contains('ref: refs/heads/${{ inputs.source_branch }}') -or
    -not $manualJob.Contains('persist-credentials: false') -or -not $manualJob.Contains('git rev-parse HEAD')) {
    throw 'Manual packaging must use one Release build of the selected branch without PR/release credentials or writes.'
}
foreach ($channel in @('exe','msix')) {
    $step = Get-ManualPackageStep "Package $($channel.ToUpperInvariant())"
    $scriptName = if ($channel -eq 'exe') { 'New-CIExePackage.ps1' } else { 'New-CIMsixPackage.ps1' }
    if (-not $step.Contains('SOURCE_SHA: ${{ steps.source.outputs.sha }}') -or
        -not $step.Contains($scriptName + ' -SourceSha $env:SOURCE_SHA') -or
        $step -match '\s-Store\b') {
        throw 'Manual packages must reuse the existing scripts and checked-out SHA; MSIX remains a signed sideload test package.'
    }
}
$manualValidation = [regex]::Match((Get-ManualPackageStep 'Validate package inputs'), '(?ms)^      run: \|\r?\n(.*)\z').Groups[1].Value
$manualValidation = [scriptblock]::Create([regex]::Replace($manualValidation, '(?m)^        ', ''))
$oldBranch = $env:SOURCE_BRANCH; $oldFormat = $env:PACKAGE_FORMAT
try {
    foreach ($format in @('Both','EXE','MSIX')) {
        $env:SOURCE_BRANCH = 'feature/example'; $env:PACKAGE_FORMAT = $format
        & $manualValidation
    }
    foreach ($invalid in @(@('dev','invalid'), @('','Both'), @('../main','EXE'), @('bad branch','MSIX'))) {
        $env:SOURCE_BRANCH = $invalid[0]; $env:PACKAGE_FORMAT = $invalid[1]
        $rejected = $false
        try { & $manualValidation } catch { $rejected = $true }
        if (-not $rejected) { throw 'Manual packaging accepted an invalid branch or format.' }
    }
} finally { $env:SOURCE_BRANCH = $oldBranch; $env:PACKAGE_FORMAT = $oldFormat }
@{
    Exe = Get-ReleaseCondition (Get-ManualPackageStep 'Package EXE') 6
    Msix = Get-ReleaseCondition (Get-ManualPackageStep 'Package MSIX') 6
    ExeUpload = Get-ReleaseCondition (Get-ManualPackageStep 'Upload package-exe') 6
    MsixUpload = Get-ReleaseCondition (Get-ManualPackageStep 'Upload package-msix') 6
} | ConvertTo-Json -Compress | & node -e @'
const fs = require('fs'), assert = require('node:assert/strict');
const conditions = JSON.parse(fs.readFileSync(0, 'utf8').replace(/^\uFEFF/, ''));
function evaluate(name, format, build='success', exe='success', msix='success', cancelled=false) {
  return new Function('inputs','steps','cancelled','always',`return (${conditions[name]});`)(
    {package_format:format},{build:{outcome:build},exe:{outcome:exe},msix:{outcome:msix}},()=>cancelled,()=>true);
}
for (const format of ['EXE','MSIX','Both']) {
  assert.equal(evaluate('Exe',format),format !== 'MSIX');
  assert.equal(evaluate('Msix',format),format !== 'EXE');
  assert.equal(evaluate('Msix',format,'success','failure'),format !== 'EXE','EXE failure must not block a selected MSIX.');
  for (const build of ['failure','skipped','cancelled']) assert.equal(evaluate('Msix',format,build),false);
  assert.equal(evaluate('Msix',format,'success','success','success',true),false);
}
for (const outcome of ['success','failure','skipped','cancelled']) {
  assert.equal(evaluate('ExeUpload','Both','success',outcome),outcome === 'success');
  assert.equal(evaluate('MsixUpload','Both','success','success',outcome),outcome === 'success');
}
'@
if ($LASTEXITCODE -ne 0) { throw 'Manual package selection/upload conditions failed.' }
Write-Host '[OK] Manual branch packaging selects EXE/MSIX/Both, rejects invalid inputs and uploads only successfully generated packages.'
$sync = Get-WorkflowJob 'sync-versions' $releaseWorkflow
if ($sync.IndexOf('Assert-ReleaseTagAvailable') -lt 0 -or $sync.IndexOf('Assert-ReleaseTagAvailable') -gt $sync.IndexOf('Sync-ReleaseVersion')) { throw 'Check release conflicts before synchronizing versions.' }
$localRunner = Get-Content "$repositoryRoot/test/Run-Tests.ps1" -Raw
if ($localRunner.IndexOf('& ./test/Run-InstallerTests.ps1') -ge $localRunner.IndexOf('& ./test/Run-UIOperationTests.ps1') -or $localRunner -match 'AllowUIFailure') {
    throw 'Local acceptance remains strict and sequential.'
}
