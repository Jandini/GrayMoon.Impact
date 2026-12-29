#requires -Version 7.3
<#
.SYNOPSIS
Builds and installs the current checkout as a user-wide .NET development tool.

.DESCRIPTION
Replaces the existing global GrayMoon.Impact installation, if any. Each build
has a unique prerelease version, so uncommitted edits and repeated installs do
not accidentally reuse an older cached package. Nothing is published.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot -Parent
$version = "0.0.0-dev.t$([DateTime]::UtcNow.ToString('yyyyMMddHHmmss')).g$([guid]::NewGuid().ToString('N'))"
$output = Join-Path $root "artifacts/dev/$version"
$packageId = 'GrayMoon.Impact'

Push-Location $root
try {
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    dotnet pack src/GrayMoon.Impact.Cli/GrayMoon.Impact.Cli.csproj --configuration $Configuration --output $output "-p:Version=$version" --nologo | Out-Host

    $package = Join-Path $output "$packageId.$version.nupkg"
    if (-not (Test-Path -LiteralPath $package -PathType Leaf)) {
        throw "The build did not create $package."
    }

    # Installation must only use this local package source, even after the
    # package ID exists on nuget.org. Normal build restore uses the repo config.
    $config = Join-Path $output 'NuGet.Config'
    $source = [System.Security.SecurityElement]::Escape($output)
    @"
<configuration>
  <packageSources>
    <clear />
    <add key="LocalDevelopment" value="$source" />
  </packageSources>
</configuration>
"@ | Set-Content -LiteralPath $config -Encoding utf8

    $installed = dotnet tool list --global $packageId
    if ($installed -match '^\s*GrayMoon\.Impact\s+') {
        dotnet tool update $packageId --global --version $version --allow-downgrade --configfile $config --no-cache | Out-Host
    }
    else {
        dotnet tool install $packageId --global --version $version --configfile $config --no-cache | Out-Host
    }

    $cliHome = if ($env:DOTNET_CLI_HOME) { $env:DOTNET_CLI_HOME } else { $HOME }
    $tools = Join-Path $cliHome '.dotnet/tools'
    $shim = Join-Path $tools $(if ($IsWindows) { 'gm-impact.exe' } else { 'gm-impact' })
    $actual = & $shim --version
    if ($actual -ne $version) {
        throw "The installed command reports '$actual', expected '$version'."
    }

    $resolved = Get-Command gm-impact -ErrorAction SilentlyContinue
    if (-not $resolved -or $resolved.CommandType -ne 'Application' -or
        -not [string]::Equals([IO.Path]::GetFullPath($resolved.Source), [IO.Path]::GetFullPath($shim),
            $(if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }))) {
        Write-Warning "Ensure '$tools' is in your PATH and that another gm-impact command does not shadow it."
        Write-Host "Verified executable: $shim"
    }

    Write-Host "Installed $packageId $version globally. Run gm-impact --help from any repository."
}
finally {
    Pop-Location
}
