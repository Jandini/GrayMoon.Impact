param(
    [Parameter(Mandatory)][ValidateSet('Smoke','App','Worker')] [string] $Workload,
    [Parameter(Mandatory)][string] $OutputDirectory
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$source = Split-Path -Parent $PSScriptRoot
$out = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force $out | Out-Null
$work = Join-Path $out 'work'
New-Item -ItemType Directory -Force $work | Out-Null
$tool = Join-Path $work 'tool'
$recorders = Join-Path $work 'recorders'
$target = Join-Path $work 'target'
$evidence = Join-Path $out 'evidence'
New-Item -ItemType Directory -Force $evidence | Out-Null
function Invoke-Checked {
    param([string]$Program, [string[]]$Arguments)
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program exited with $LASTEXITCODE" }
}
Push-Location $source
try {
    if ((dotnet --version) -ne '10.0.401') { throw 'Benchmark requires SDK 10.0.401; configure a pinned global.json' }
    Invoke-Checked dotnet @('publish','dev/GrayMoon.Impact.Performance/GrayMoon.Impact.Performance.csproj','-c','Release','-o',$tool)
    foreach ($variant in @('Baseline','NoOp','DuplicateCache')) {
        $destination = Join-Path $recorders $variant
        Invoke-Checked dotnet @('build','src/GrayMoon.Impact.Recorder/GrayMoon.Impact.Recorder.csproj','-c','Release','-t:Rebuild',"-p:ImpactProbeExperiment=$variant",'-o',$destination)
    }
    # The ordinary tool and package never include experimental DLLs.
    # Only the benchmark harness replaces a private snapshot's recorder.
    '{"sdk":{"version":"10.0.401","rollForward":"disable"}}' | Set-Content (Join-Path $work 'global.json')
    if ($Workload -eq 'Smoke') {
        New-Item -ItemType Directory -Force $target | Out-Null
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup><ItemGroup><PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1"/><PackageReference Include="xunit" Version="2.9.3"/><PackageReference Include="xunit.runner.visualstudio" Version="3.1.4"/></ItemGroup></Project>' | Set-Content (Join-Path $target 'Smoke.Tests.csproj')
        @'
using Xunit;
public static class Subject
{
    public static int Value(int i) => i + 1;
}
public class SmokeTests
{
    [Fact] public void Repeated_hits()
    {
        int sum = 0;
        for (int i = 0; i < 20000; i++) sum += Subject.Value(i);
        Assert.Equal(200010000, sum);
    }
    [Theory] [InlineData(1)] [InlineData(2)] public async Task Async_hits(int value)
    {
        await Task.Yield();
        Assert.Equal(value + 1, Subject.Value(value));
    }
}
'@ | Set-Content (Join-Path $target 'Tests.cs')
        @('bin/','obj/') | Set-Content (Join-Path $target '.gitignore')
        Invoke-Checked git @('-C',$target,'init','-q')
        Invoke-Checked git @('-C',$target,'add','-A')
        Invoke-Checked git @('-C',$target,'-c','user.name=Benchmark','-c','user.email=benchmark@example.com','-c','commit.gpgsign=false','commit','-qm','fixture')
        $project = 'Smoke.Tests.csproj'
    } else {
        Invoke-Checked git @('clone','--no-checkout','https://github.com/Jandini/GrayMoon.git',$target)
        Invoke-Checked git @('-C',$target,'checkout','--detach','93f7e9742928f914980b9dd9e30616a6b634f10f')
        if ((git -C $target rev-parse HEAD) -ne '93f7e9742928f914980b9dd9e30616a6b634f10f') { throw 'Wrong baseline' }
        $project = "src/GrayMoon.$Workload.Tests/GrayMoon.$Workload.Tests.csproj"
    }
    Push-Location $target
    try {
        if ((dotnet --version) -ne '10.0.401') { throw 'Target selected a different SDK' }
        dotnet --info | Set-Content (Join-Path $evidence 'dotnet-info.txt')
        if ($IsWindows) {
            Get-CimInstance Win32_Processor | Select-Object Name, NumberOfCores, NumberOfLogicalProcessors | Format-List | Out-String | Set-Content (Join-Path $evidence 'cpu.txt')
        } else {
            lscpu | Set-Content (Join-Path $evidence 'cpu.txt')
        }
        $dll = 'GrayMoon.Impact.Recorder.dll'
        $arguments = @((Join-Path $tool 'GrayMoon.Impact.Performance.dll'),$target,$project,$evidence,
            (Join-Path (Join-Path $recorders 'Baseline') $dll),
            (Join-Path (Join-Path $recorders 'NoOp') $dll),
            (Join-Path (Join-Path $recorders 'DuplicateCache') $dll))
        & dotnet @arguments 2>&1 | Tee-Object -FilePath (Join-Path $evidence 'benchmark.log')
        if ($LASTEXITCODE -ne 0) { throw 'Performance harness failed; inspect artifacts' }
        $comparison = Get-Content (Join-Path $evidence 'comparison.json') -Raw | ConvertFrom-Json
        if ($Workload -eq 'Smoke' -and (!$comparison.rowMatches -or !$comparison.exactEvidence)) {
            throw 'Benchmark harness smoke test did not preserve test and dependency evidence'
        }
        if ($env:GITHUB_STEP_SUMMARY) {
            @("### $Workload recording experiment", '~~~json',
              (Get-Content (Join-Path $evidence 'comparison.json') -Raw), '~~~') | Add-Content $env:GITHUB_STEP_SUMMARY
        }
    } finally { Pop-Location }
} finally { Pop-Location }
