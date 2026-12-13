# Called by validate-test-workflow.ps1 after loading its workflow/job helpers.
function Get-PipelineStep([string] $Job, [string] $Name) {
    $match = [regex]::Match($Job, "(?ms)^    - name: $([regex]::Escape($Name))\r?\n.*?(?=^    - name:|\z)")
    if (-not $match.Success) { throw "Missing workflow step: $Name" }
    $match.Value
}
function Get-PipelineRun([string] $Step) {
    $match = [regex]::Match($Step, '(?ms)^      run: \|\r?\n(.*)\z')
    if (-not $match.Success) { throw 'Missing inline PowerShell gate.' }
    [scriptblock]::Create([regex]::Replace($match.Groups[1].Value, '(?m)^        ', ''))
}
function Get-PipelineCondition([string] $Text, [int] $Indent) {
    [regex]::Match($Text, "(?m)^$(' ' * $Indent)if: ([^\r\n]+)").Groups[1].Value.Trim()
}
foreach ($text in @($workflow, $releaseWorkflow, $acceptanceWorkflow, $manualPackageWorkflow)) {
    if ($text -notmatch '(?m)^defaults:\r?\n  run:\r?\n    shell: pwsh\s*$') { throw 'Every workflow requires the pwsh default.' }
}
$sharedNamePairs = @{ 'build-solution' = 'build-release' }
foreach ($id in @('package-exe','package-msix','packages-ready','tests-passed','test-exe-acceptance','test-msix-acceptance','summarize-tests')) { $sharedNamePairs[$id] = $id }
foreach ($pair in $sharedNamePairs.GetEnumerator()) {
    $left = [regex]::Match((Get-WorkflowJob $pair.Key), '(?m)^    name: ([^\r\n]+)').Groups[1].Value
    $right = [regex]::Match((Get-WorkflowJob $pair.Value $releaseWorkflow), '(?m)^    name: ([^\r\n]+)').Groups[1].Value
    if (-not $left -or $left -cne $right) { throw 'Shared stages require matching display names.' }
}
foreach ($text in @($workflow, $releaseWorkflow)) {
    if ($text -notmatch '(?m)^  workflow_dispatch:' -or $text -match '(?m)^  (push|pull_request|pull_request_target|workflow_run|schedule|workflow_call):' -or
        $text -match '(?m)^    environment:|continue-on-error:|UIJobResult|cleanup-artifacts:|publish-build|Export-BuildArtifacts|run-project/action') {
        throw 'Keep manual entry points and strict gates, without intermediate build transfers or cleanup jobs.'
    }
    $isRelease = $text -ceq $releaseWorkflow
    $metadata = if ($isRelease) { 'prepare-metadata' } else { 'validate-pr' }
    $buildId = if ($isRelease) { 'build-release' } else { 'build-solution' }
    $artifactName = if ($isRelease) { 'build-release-output' } else { 'build-output' }
    $shaOutput = if ($isRelease) { 'main_sha' } else { 'test_sha' }
    $gates = @($metadata, $buildId)
    Assert-JobNeeds $buildId @($metadata) $text
    $build = Get-WorkflowJob $buildId $text
    $cacheKey = Get-PipelineStep $build 'Freeze NuGet cache key'
    $cache = Get-PipelineStep $build 'Cache NuGet packages'
    $projects = Get-PipelineStep $build 'Run all project tests'
    if ($build -match 'actions/download-artifact@' -or [regex]::Matches($build, 'run: msbuild src/VirtualPaper.sln ').Count -ne 1 -or
        -not $projects.Contains('./test/Run-AllProjectTests.ps1') -or -not $projects.Contains('id: projects') -or
        -not $build.Contains('build_result: ${{ steps.build.outcome }}') -or -not $build.Contains('project_results: ${{ steps.projects.outputs.project_results }}') -or
        $build.IndexOf('Run all project tests') -lt $build.IndexOf('Build Release solution')) { throw 'Build once and run all projects locally on the same worker.' }
    if (-not $cache.Contains('key: ${{ steps.nuget-cache-key.outputs.key }}') -or
        $build.IndexOf('Freeze NuGet cache key') -gt $build.IndexOf('Cache NuGet packages') -or
        ($isRelease -and $build.IndexOf('Freeze NuGet cache key') -gt $build.IndexOf('Set application version'))) { throw 'Freeze the cache key before restore/version patching.' }
    foreach ($input in @("'global.json'","'src/**/*.targets'","'!src/**/bin/**'","'!src/**/obj/**'","'!test/**/bin/**'","'!test/**/obj/**'","'packaging/msix/*.props'","'packaging/msix/*.wapproj'","'.github/scripts/Build-Msix.ps1'")) {
        if (-not $cacheKey.Contains($input)) { throw "Missing authored cache input/exclusion: $input" }
    }
    $integration = if ($isRelease) { "INCLUDE_ML_INTEGRATION: 'true'" } else { 'INCLUDE_ML_INTEGRATION: ${{ inputs.include_ml_integration }}' }
    if (-not $projects.Contains($integration)) { throw 'Preserve the selected real model integration policy.' }
    Assert-JobNeeds 'workflow-contracts' @($metadata) $text
    $contracts = Get-WorkflowJob 'workflow-contracts' $text
    if (-not $contracts.Contains('./.github/scripts/validate-test-workflow.ps1') -or
        -not $contracts.Contains('ref: ${{ needs.' + $metadata + '.outputs.' + $shaOutput + ' }}')) { throw 'Workflow contracts must independently validate the frozen source.' }
    foreach ($spec in $specs) {
        if ($text -match "(?m)^  $($spec.Id):" -or -not $solution.Contains("$($spec.Project)\$($spec.Project).csproj")) { throw 'Every registered suite must run once in the coordinator, not separate artifact consumer jobs.' }
        $upload = Get-PipelineStep $build "Upload $($spec.Artifact)"
        foreach ($required in @("id: upload-$($spec.Id)","name: $($spec.Artifact)","path: TestResults/ProjectTests/$($spec.Artifact)/",'if-no-files-found: error',"if: always() && steps.projects.outcome != 'skipped'")) {
            if (-not $upload.Contains($required)) { throw "Missing original report upload contract: $($spec.Id) / $required" }
        }
    }
    $uploadGate = Get-PipelineStep $build 'Require project report uploads'
    foreach ($spec in $specs) { if (-not $uploadGate.Contains('steps.upload-' + $spec.Id + '.outcome')) { throw 'Upload gate must check every report.' } }
    $uploadRun = Get-PipelineRun $uploadGate
    $previousUploads = $env:UPLOAD_RESULTS
    try {
        $env:UPLOAD_RESULTS = ConvertTo-Json -InputObject (@('success') * 9) -Compress
        & $uploadRun
        foreach ($value in @('failure','skipped','cancelled','')) {
            $env:UPLOAD_RESULTS = ConvertTo-Json -InputObject ((@('success') * 8) + $value) -Compress
            $rejected = $false; try { & $uploadRun } catch { $rejected = $true }
            if (-not $rejected) { throw 'A missing/failed upload passed the gate.' }
        }
    } finally { $env:UPLOAD_RESULTS = $previousUploads }
    $tools = Get-PipelineStep $build 'Upload installed acceptance tools'
    foreach ($required in @("name: $artifactName-acceptance",'id: upload-tools','if-no-files-found: error','retention-days: 1',
        'test/VirtualPaper.UIOperationTest/bin/x64/Release/net10.0-windows10.0.19041.0',
        'test/VirtualPaper.InstallerTest/bin/Release/net10.0-windows10.0.19041.0',
        'src/VirtualPaper/bin/Release/net10.0-windows10.0.19041.0/BuiltInWallpapers')) {
        if (-not $tools.Contains($required)) { throw "Missing installed tool input: $required" }
    }
    # No source, product, project-runtime or MSIX-intermediate artifact may be uploaded.
    $allowedUploads = @($specs.Artifact) + @("$artifactName-acceptance",'package-exe','package-msix')
    if ($isRelease) { $allowedUploads += 'app-comp-manifest' }
    $uploads = @([regex]::Matches($build, '(?ms)^    - name:.*?(?=^    - name:|\z)') | Where-Object { $_.Value.Contains('uses: actions/upload-artifact@') })
    $actualUploads = @($uploads | ForEach-Object { [regex]::Match($_.Value, '(?m)^        name: ([^\r\n]+)').Groups[1].Value.Trim() })
    if (@(Compare-Object ($allowedUploads | Sort-Object) ($actualUploads | Sort-Object)).Count) { throw 'Only packages, installed tools, raw reports and the release manifest may cross machines.' }
    foreach ($channel in @('exe','msix')) {
        $package = Get-PipelineStep $build $(if ($channel -eq 'exe') { 'Package EXE' } else { 'Package signed MSIX' })
        $upload = Get-PipelineStep $build "Upload package-$channel"
        if (-not $package.Contains('if: always() && !cancelled()') -or -not $package.Contains("steps.projects.outcome == 'success'") -or
            -not $package.Contains("steps.report-uploads.outcome == 'success'") -or -not $package.Contains('SOURCE_SHA: ${{ needs.' + $metadata + '.outputs.' + $shaOutput + ' }}') -or
            ($channel -eq 'msix' -and $package.Contains('steps.package-exe')) -or
            -not $upload.Contains('compression-level: 0') -or -not $upload.Contains("steps.package-$channel.outcome == 'success'")) { throw 'Package on the same worker only after validated projects; keep channel failures independent.' }
        $retention = if ($isRelease) { 7 } else { 1 }
        if (-not $upload.Contains("retention-days: $retention")) { throw 'Keep package retention bounded.' }
        Assert-JobNeeds "package-$channel" $gates $text
        $gate = Get-WorkflowJob "package-$channel" $text
        if ($gate -match 'actions/download-artifact|New-CI|msbuild|checkout@' -or -not $gate.Contains('runs-on: ubuntu-latest') -or
            -not $gate.Contains('outputs.' + $channel + '_result') -or -not $gate.Contains('outputs.' + $channel + '_upload_result')) { throw 'Package jobs only gate actual creation/upload outcomes.' }
        $packageRun = Get-PipelineRun $gate
        $oldPackage = $env:PACKAGE_RESULT; $oldUpload = $env:UPLOAD_RESULT
        try {
            $env:PACKAGE_RESULT = 'success'; $env:UPLOAD_RESULT = 'success'; & $packageRun
            foreach ($field in @('PACKAGE_RESULT','UPLOAD_RESULT')) {
                foreach ($value in @('failure','cancelled','skipped','')) {
                    [Environment]::SetEnvironmentVariable($field,$value)
                    $rejected = $false; try { & $packageRun } catch { $rejected = $true }
                    if (-not $rejected) { throw 'A non-passing package outcome passed its gate.' }
                }
                [Environment]::SetEnvironmentVariable($field,'success')
            }
        } finally { $env:PACKAGE_RESULT = $oldPackage; $env:UPLOAD_RESULT = $oldUpload }
        Assert-JobNeeds "test-$channel-acceptance" ($gates + @('workflow-contracts',"package-$channel",'tests-passed')) $text
        $acceptance = Get-WorkflowJob "test-$channel-acceptance" $text
        foreach ($required in @('if: always() && !cancelled()',"needs.package-$channel.result == 'success'","needs.tests-passed.result == 'success'","needs.workflow-contracts.result == 'success'",
            'outputs.tools_upload_result == ''success''','uses: ./.github/workflows/package-acceptance.yml',"build-artifact: $artifactName",'source-sha: ${{ needs.' + $metadata + '.outputs.' + $shaOutput + ' }}')) {
            if (-not $acceptance.Contains($required)) { throw "Missing per-channel acceptance guard: $required" }
        }
        if ($isRelease -and $channel -eq 'msix') {
            foreach ($stage in @($package,$gate,$acceptance)) { if (-not $stage.Contains("needs.prepare-metadata.outputs.msstore_enabled == 'true'")) { throw 'Store selection must follow the frozen release label.' } }
        }
    }
    Assert-JobNeeds 'packages-ready' ($gates + @('package-exe','package-msix')) $text
    $ready = Get-WorkflowJob 'packages-ready' $text
    if (-not $ready.Contains('if: always() && !cancelled()') -or -not $ready.Contains("'success' } else { 'skipped'")) {
        throw 'The package barrier must reject failed packages and distinguish an unselected Store channel.'
    }
    @{
        Metadata = $metadata; Build = $buildId; IsRelease = $isRelease
        Exe = Get-PipelineCondition (Get-PipelineStep $build 'Package EXE') 6
        Msix = Get-PipelineCondition (Get-PipelineStep $build 'Package signed MSIX') 6
        ExeAcceptance = Get-PipelineCondition (Get-WorkflowJob 'test-exe-acceptance' $text) 4
        MsixAcceptance = Get-PipelineCondition (Get-WorkflowJob 'test-msix-acceptance' $text) 4
    } | ConvertTo-Json -Compress | & node -e @'
const fs=require('fs'), assert=require('node:assert/strict');
const c=JSON.parse(fs.readFileSync(0,'utf8').replace(/^\uFEFF/,''));
function fixture(enabled=true) {
  return {needs:{[c.Metadata]:{result:'success',outputs:{msstore_enabled:String(enabled)}},
    [c.Build]:{result:'success',outputs:{tools_upload_result:'success'}},
    'workflow-contracts':{result:'success'},'tests-passed':{result:'success'},
    'package-exe':{result:'success'},'package-msix':{result:'success'}},
    steps:Object.fromEntries(['build','projects','report-uploads','inno','package-exe','package-msix'].map(id=>[id,{outcome:'success'}]))};
}
function check(name, expected, f=fixture(), cancelled=false) {
  const e=c[name].replace(/\b(needs|steps)\.([\w-]+)/g,(_,owner,id)=>`${owner}[${JSON.stringify(id)}]`);
  assert.equal(new Function('needs','steps','always','cancelled',`return (${e});`)(f.needs,f.steps,()=>true,()=>cancelled),expected,name);
}
for(const name of ['Exe','Msix','ExeAcceptance','MsixAcceptance']) {
  check(name,true); check(name,false,fixture(),true);
}
for(const name of ['Exe','Msix']) for(const id of ['build','projects','report-uploads',...(name==='Exe'?['inno']:[])]) {
  for(const outcome of ['failure','cancelled','skipped','']) {const f=fixture();f.steps[id].outcome=outcome;check(name,false,f);}
}
const f=fixture();f.steps['package-exe'].outcome='failure';check('Msix',true,f);
for(const [name,own,other] of [['ExeAcceptance','package-exe','package-msix'],['MsixAcceptance','package-msix','package-exe']]) {
  const f=fixture();f.needs[c.Build].result='failure';f.needs[other].result='failure';check(name,true,f);
  for(const id of [c.Metadata,'workflow-contracts','tests-passed',own]) for(const result of ['failure','cancelled','skipped','']) {
    const f=fixture();f.needs[id].result=result;check(name,false,f);
  }
  const f2=fixture();f2.needs[c.Build].outputs.tools_upload_result='failure';check(name,false,f2);
}
check('Msix',!c.IsRelease,fixture(false));check('MsixAcceptance',!c.IsRelease,fixture(false));
'@
    if ($LASTEXITCODE -ne 0) { throw 'Actual packaging/acceptance conditions violated failure isolation or required gates.' }
    Assert-JobNeeds 'tests-passed' @($buildId) $text
    $testGate = Get-WorkflowJob 'tests-passed' $text
    if ($testGate -match 'actions/download-artifact|checkout@|Run-Project' -or -not $testGate.Contains('project_results: ${{ steps.require-tests.outputs.project_results }}')) { throw 'Tests Passed only forwards and gates the nine actual worker outcomes.' }
    $gateRun = Get-PipelineRun $testGate
    $savedEnvironment = @{}
    foreach ($key in @('PROJECT_RESULTS','REPORT_UPLOAD_RESULT','GITHUB_OUTPUT')) { $savedEnvironment[$key] = [Environment]::GetEnvironmentVariable($key) }
    $gateOutput = [IO.Path]::GetTempFileName()
    $fixture = @{}; foreach ($spec in $specs) { $fixture[$spec.Id] = @{ result = 'success' } }
    try {
        $env:GITHUB_OUTPUT = $gateOutput; $env:REPORT_UPLOAD_RESULT = 'success'
        $env:PROJECT_RESULTS = $fixture | ConvertTo-Json -Compress -Depth 4; & $gateRun
        foreach ($spec in $specs) {
            foreach ($value in @('failure','cancelled','skipped',$null)) {
                $fixture[$spec.Id].result = $value
                $env:PROJECT_RESULTS = $fixture | ConvertTo-Json -Compress -Depth 4
                $rejected = $false; try { & $gateRun } catch { $rejected = $true }
                if (-not $rejected) { throw "Tests Passed accepted $($spec.Id) / $value" }
                if ((Get-Content $gateOutput -Tail 1) -cne "project_results=$env:PROJECT_RESULTS") { throw 'Forward original states before validation, even after failures.' }
            }
            $fixture.Remove($spec.Id); $env:PROJECT_RESULTS = $fixture | ConvertTo-Json -Compress -Depth 4
            $rejected = $false; try { & $gateRun } catch { $rejected = $true }
            if (-not $rejected) { throw 'Missing project passed the gate.' }
            $fixture[$spec.Id] = @{ result = 'success' }
        }
        $env:PROJECT_RESULTS = $fixture | ConvertTo-Json -Compress -Depth 4
        foreach ($value in @('failure','skipped','cancelled','')) {
            $env:REPORT_UPLOAD_RESULT = $value
            $rejected = $false; try { & $gateRun } catch { $rejected = $true }
            if (-not $rejected) { throw 'Missing/failed raw report upload passed Tests Passed.' }
        }
    } finally {
        foreach ($key in $savedEnvironment.Keys) { [Environment]::SetEnvironmentVariable($key,$savedEnvironment[$key]) }
        [IO.File]::Delete($gateOutput)
    }
    Assert-JobNeeds 'summarize-tests' ($gates + @('workflow-contracts','package-exe','package-msix','packages-ready','tests-passed','test-exe-acceptance','test-msix-acceptance')) $text
    $summary = Get-WorkflowJob 'summarize-tests' $text
    foreach ($required in @('./test/Summarize-PipelineTests.ps1','${{ toJSON(needs) }}','pattern: test-results-*','-AllowUIFailure')) { if (-not $summary.Contains($required)) { throw "Missing raw report/source/package gate: $required" } }
    $summaryUpload = Get-PipelineStep $summary 'Upload test summary'
    if (-not $summaryUpload.Contains('TestResults/pipeline-summary.json') -or -not $summaryUpload.Contains('TestResults/pipeline-summary.md') -or
        $summaryUpload -match '(?m)^        path: TestResults/\s*$') { throw 'Summary retains an index, not another copy of all diagnostics.' }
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
foreach ($text in @($workflow, $releaseWorkflow, $acceptanceWorkflow, $manualPackageWorkflow)) {
    foreach ($upload in [regex]::Matches($text, '(?ms)uses: actions/upload-artifact@[^\s]+\r?\n.*?(?=^ {2,4}- |^  [\w-]+:|\z)')) {
        if ($upload.Value -notmatch '(?m)^\s+overwrite:\s*true\s*$') { throw 'Artifact uploads must allow retry.' }
    }
}
$workflowFiles = @(Get-ChildItem "$repositoryRoot/.github/workflows" -File | Where-Object Extension -In @('.yml', '.yaml') | ForEach-Object Name | Sort-Object)
if (($workflowFiles -join ',') -ne 'manual-package.yml,package-acceptance.yml,pre-merge-check.yml,pre-release.yml') { throw 'Keep three manual entry points and one reusable channel acceptance workflow.' }
if ($releaseWorkflow -match 'force-with-lease|reset --hard') { throw 'Release synchronization must not force-push or discard branch history.' }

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
    'build-release': {result:'success',outputs:{tools_upload_result:'success'}}, 'workflow-contracts': {result:'success'}, 'tests-passed': {result:'success'},
    'draft-release': {result:'success'}, 'draft-msstore': {result:enabled ? 'success' : 'skipped'}
  };
}
function check(name, expected, needs, cancelled=false) {
  const steps = {'release-pr': {outputs:needs['prepare-metadata'].outputs}};
  const expression=conditions[name].replace(/\b(needs|steps)\.([\w-]+)/g, (_, owner, key) => `${owner}[${JSON.stringify(key)}]`);
  const actual = new Function('needs', 'steps', 'cancelled', 'always', `return (${expression});`)(needs, steps, () => cancelled, () => true);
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
