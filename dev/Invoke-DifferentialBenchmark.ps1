param(
    [Parameter(Mandatory)][string] $ImpactDirectory,
    [Parameter(Mandatory)][string] $OutputDirectory,
    [Parameter(Mandatory)][string] $Baseline
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$out = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path $out) { throw 'Use a new disposable directory.' }
New-Item -ItemType Directory -Force $out | Out-Null
$evidence = Join-Path $out 'evidence'
New-Item -ItemType Directory -Force $evidence | Out-Null
'{"sdk":{"version":"10.0.401","rollForward":"disable"}}' | Set-Content (Join-Path $out 'global.json')
$root = Join-Path $out 'GrayMoon'
$child = Join-Path $out 'feature'
$exe = Join-Path $ImpactDirectory $(if ($IsWindows) { 'gm-impact.exe' } else { 'gm-impact' })
function Git-Checked {
    param([string[]]$Arguments)
    & git @Arguments
    if ($LASTEXITCODE -ne 0) { throw 'Git fixture failed' }
}
Git-Checked @('clone','--no-checkout','https://github.com/Jandini/GrayMoon.git',$root)
Git-Checked @('-C',$root,'checkout','--detach',$Baseline)
if ((git -C $root rev-parse HEAD) -ne $Baseline) { throw 'Wrong baseline' }
Push-Location $root
try {
    if ((dotnet --version) -ne '10.0.401') { throw 'Wrong SDK' }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $env:GRAYMOON_IMPACT_DIAGNOSTICS = Join-Path $evidence 'recording-diagnostics'
    $env:GRAYMOON_IMPACT_TRACE_PATH = 'src/GrayMoon.App/wwwroot/js/activity/activity-layout.js'
    try {
        & $exe index --jobs 3 --progress plain --timeout 90m 2>&1 | Tee-Object -FilePath (Join-Path $evidence 'index.log')
        $indexExit = $LASTEXITCODE
    } finally {
        Remove-Item Env:GRAYMOON_IMPACT_DIAGNOSTICS -ErrorAction SilentlyContinue
        Remove-Item Env:GRAYMOON_IMPACT_TRACE_PATH -ErrorAction SilentlyContinue
    }
    $clock.Stop()
    $bootstrap = $clock.Elapsed.TotalSeconds
    if ($indexExit -ne 0) { throw 'Bootstrap failed' }
    & $exe status | Set-Content (Join-Path $evidence 'parent-before.txt')
    if ($LASTEXITCODE -ne 0) { throw 'Parent status failed' }
    Git-Checked @('worktree','add','--detach',$child,$Baseline)
} finally { Pop-Location }

function Run-Indexed {
    param([string]$Label, [switch]$NoChange, [switch]$ExpectFailure)
    $resultDir = Join-Path $evidence $Label
    New-Item -ItemType Directory -Force $resultDir | Out-Null
    $env:GRAYMOON_IMPACT_EXECUTION_EVIDENCE = Join-Path $resultDir 'trx'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    & $exe run --indexed --format json --no-color --timeout 90m > (Join-Path $resultDir 'run.json')
    $exitCode = $LASTEXITCODE
    $clock.Stop()
    $report = Get-Content (Join-Path $resultDir 'run.json') -Raw | ConvertFrom-Json
    $synced = @($report.diagnostics | Where-Object code -eq 'differential-index-synchronized').Count -gt 0
    $current = @($report.diagnostics | Where-Object code -eq 'differential-index-current').Count -gt 0
    $pending = @($report.diagnostics | Where-Object code -eq 'differential-index-pending').Count -gt 0
    $metric = [ordered]@{ label=$Label; seconds=$clock.Elapsed.TotalSeconds; exitCode=$exitCode;
        outcome=$report.outcome; counts=$report.execution.counts; projects=$report.projects;
        methodSelections=@($report.methodSelections | ForEach-Object { @{ project=$_.project; methods=@($_.methods).Count } });
        synchronized=$synced; current=$current; pending=$pending; diagnostics=@($report.diagnostics | Where-Object code -like 'differential-*') }
    $metric | ConvertTo-Json -Depth 10 | Set-Content (Join-Path $resultDir 'metrics.json')
    Write-Host "DIFFERENTIAL RUN $($metric | ConvertTo-Json -Depth 10 -Compress)"
    if ($ExpectFailure) {
        if ($exitCode -eq 0 -or $report.outcome -ne 'testsFailed' -or !$pending -or $synced) {
            throw "$Label did not preserve failure and pending evidence"
        }
    } elseif ($NoChange) {
        if ($exitCode -ne 0 -or $report.outcome -ne 'noChange' -or $report.execution -or !($synced -or $current)) {
            throw "$Label executed duplicate tests or failed to establish generation"
        }
    } else {
        if ($exitCode -ne 0 -or $report.outcome -ne 'passed' -or !$synced -or $report.execution.counts.failed -ne 0) {
            throw "$Label did not synchronize passing evidence"
        }
    }
    return $metric
}
Push-Location $child
try {
    $adopt = Run-Indexed 'inherit' -NoChange
    if (@($adopt.diagnostics | Where-Object { $_.message -like '*sibling worktree*' }).Count -eq 0) {
        throw 'No inherited baseline was demonstrated'
    }
    $file = Join-Path $child 'src/GrayMoon.App/Services/Queries/WorkspaceRepositoryLinkListQueryService.cs'
    $original = [IO.File]::ReadAllText($file)
    $before = 'Math.Max(1, request.PageSize) + 1'
    $after = '1 + Math.Max(1, request.PageSize)'
    if ([regex]::Matches($original,[regex]::Escape($before)).Count -ne 1) { throw 'Pinned leaf expression changed' }
    [IO.File]::WriteAllText($file,$original.Replace($before,$after))
    $first = Run-Indexed 'first-dirty-edit'
    if ($first.counts.total -ge 15684 -or $first.methodSelections.Count -eq 0) {
        throw 'No useful differential subset was demonstrated'
    }
    $repeat = Run-Indexed 'unchanged-dirty' -NoChange
    # Another edit while the first remains dirty: only the new delta is planned.
    $js = Join-Path $child 'src/GrayMoon.App/wwwroot/js/activity/activity-layout.js'
    $jsOriginal = [IO.File]::ReadAllText($js)
    [IO.File]::WriteAllText($js,$jsOriginal + [Environment]::NewLine + '// disposable benchmark edit' + [Environment]::NewLine)
    $second = Run-Indexed 'second-dirty-edit'
    # Same pinned repository, same leaf and JavaScript edits as V12. Method
    # counts are comparable, unlike elapsed time on different hosted runners.
    $v12Methods = if ($IsWindows) { 2814 } else { 2816 }
    $selectedMethods = [int](($second.methodSelections | Measure-Object -Property methods -Sum).Sum)
    $allFiltered = $second.methodSelections.Count -eq $second.projects.Count
    $comparison = [ordered]@{ v12Methods=$v12Methods; candidateMethods=$selectedMethods; allProjectsFiltered=$allFiltered;
        reductionPercent=if ($allFiltered) { [Math]::Round(100.0 * ($v12Methods - $selectedMethods) / $v12Methods, 2) } else { $null } }
    $comparison | ConvertTo-Json | Set-Content (Join-Path $evidence 'resource-comparison.json')
    Write-Host "RESOURCE COMPARISON $($comparison | ConvertTo-Json -Compress)"
    if (!$allFiltered -or $selectedMethods -ge $v12Methods) { throw 'Resource optimization did not reduce the V12 method selection.' }
    # Commit the already-tested contents locally; the cursor should advance
    # without executing the tests again. Nothing is pushed to GrayMoon.
    Git-Checked @('add','-A')
    Git-Checked @('-c','user.name=Impact Benchmark','-c','user.email=benchmark@example.com','-c','commit.gpgsign=false','commit','-m','Disposable equivalent edits')
    $commit = Run-Indexed 'commit-tested-contents' -NoChange
    & $exe status | Set-Content (Join-Path $evidence 'child-after.txt')
    if ($LASTEXITCODE -ne 0) { throw 'Child status failed' }
    $summary = [ordered]@{ baseline=$Baseline; bootstrapSeconds=$bootstrap; inherited=$adopt; first=$first; unchanged=$repeat; second=$second; committed=$commit }
    $summary | ConvertTo-Json -Depth 12 | Set-Content (Join-Path $evidence 'summary.json')
    Write-Host "DIFFERENTIAL BENCHMARK $($summary | ConvertTo-Json -Depth 12 -Compress)"
} finally {
    Remove-Item Env:GRAYMOON_IMPACT_EXECUTION_EVIDENCE -ErrorAction SilentlyContinue
    Pop-Location
}
Push-Location $root
try {
    & $exe status | Set-Content (Join-Path $evidence 'parent-after.txt')
    if ($LASTEXITCODE -ne 0) { throw 'Parent status failed' }
    $before = Get-Content (Join-Path $evidence 'parent-before.txt') | Where-Object { $_ -like 'Generation:*' }
    $after = Get-Content (Join-Path $evidence 'parent-after.txt') | Where-Object { $_ -like 'Generation:*' }
    if (!$before -or $before -ne $after) { throw 'Sibling worktree changed the parent generation' }
} finally { Pop-Location }
