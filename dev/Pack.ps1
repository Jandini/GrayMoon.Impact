<#
.SYNOPSIS
Creates the package GrayMoon.Impact in the folder artifacts. It publishes nothing.

.DESCRIPTION
GitVersion gives one version for the package, the assembly and "gm-impact --version". The script installs the package in
a temporary folder and compares the version of the command. It needs the complete history of the repository.
#>
[CmdletBinding()]
param([string] $Output)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$root = Split-Path $PSScriptRoot -Parent
if (-not $Output) { $Output = Join-Path $root 'artifacts' }
Push-Location $root
try {
    dotnet tool restore | Out-Host
    $version = dotnet gitversion /nofetch /verbosity quiet /showvariable SemVer
    if (-not $version) { throw 'GitVersion returned no version.' }

    dotnet pack src/GrayMoon.Impact.Cli --configuration Release --output $Output "-p:Version=$version" --nologo | Out-Host
    $package = Join-Path $Output "GrayMoon.Impact.$version.nupkg"
    if (-not (Test-Path $package)) { throw "The build did not create $package." }

    $folder = Join-Path ([IO.Path]::GetTempPath()) "gm-impact-pack-$([guid]::NewGuid())"
    try {
        dotnet tool install GrayMoon.Impact --tool-path $folder --version $version --source $Output --no-http-cache | Out-Host
        $actual = & (Join-Path $folder 'gm-impact') --version
        if ($actual -ne $version) { throw "The installed command has the version '$actual' and not '$version'." }
    }
    finally {
        if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }
    }

    Write-Host "Created $package"
}
finally {
    Pop-Location
}
