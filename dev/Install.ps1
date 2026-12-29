#requires -Version 7.3
<#
.SYNOPSIS
Publishes the current checkout and installs gm-impact on the user's PATH.

.DESCRIPTION
Installs a framework-dependent executable directly, without creating a NuGet
package or changing NuGet sources. Requires the .NET 10 SDK. Re-running this
script replaces the development build, including uncommitted source changes.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$root = Split-Path $PSScriptRoot -Parent
$parent = Join-Path $HOME '.graymoon/impact'
$destination = Join-Path $parent 'dev'
$token = [guid]::NewGuid().ToString('N')
$version = "0.0.0-dev.t$([DateTime]::UtcNow.ToString('yyyyMMddHHmmss')).g$token"
$staging = Join-Path $parent "staging-$token"
$backup = Join-Path $parent "backup-$token"
$executable = if ($IsWindows) { 'gm-impact.exe' } else { 'gm-impact' }
$separator = [IO.Path]::PathSeparator
$comparison = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }

function Add-FirstPathEntry([string] $CurrentPath, [string] $Directory) {
    $entries = @($CurrentPath -split [regex]::Escape([string] $separator) |
        Where-Object { $_ -and -not [string]::Equals($_.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar), $Directory, $comparison) })
    return (@($Directory) + $entries) -join $separator
}

New-Item -ItemType Directory -Path $parent -Force | Out-Null
Push-Location $root
try {
    dotnet publish src/GrayMoon.Impact.Cli/GrayMoon.Impact.Cli.csproj --configuration $Configuration --output $staging --self-contained false '-p:PackAsTool=false' '-p:UseAppHost=true' "-p:Version=$version" --nologo | Out-Host

    $candidate = Join-Path $staging $executable
    if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
        throw "Publish did not produce $candidate."
    }
    $actual = & $candidate --version
    if ($actual -ne $version) {
        throw "The published executable reports '$actual', expected '$version'."
    }

    # Preserve the existing installation until a new executable has been verified.
    if (Test-Path -LiteralPath $destination) {
        Move-Item -LiteralPath $destination -Destination $backup
    }
    try {
        Move-Item -LiteralPath $staging -Destination $destination
        $installed = Join-Path $destination $executable
        if ((& $installed --version) -ne $version) {
            throw "The installed executable did not report $version."
        }
    }
    catch {
        if (Test-Path -LiteralPath $destination) {
            Remove-Item -LiteralPath $destination -Recurse -Force
        }
        if (Test-Path -LiteralPath $backup) {
            Move-Item -LiteralPath $backup -Destination $destination
        }
        throw
    }
    if (Test-Path -LiteralPath $backup) {
        Remove-Item -LiteralPath $backup -Recurse -Force
    }

    if ($IsWindows) {
        $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
        $newPath = Add-FirstPathEntry $userPath $destination
        if ($newPath -cne $userPath) {
            [Environment]::SetEnvironmentVariable('Path', $newPath, 'User')
        }
    }
    else {
        # Persist for PowerShell on Unix. Other shells have their own startup files.
        $profilePath = $PROFILE.CurrentUserAllHosts
        $marker = '# GrayMoon.Impact development PATH'
        if (-not (Test-Path -LiteralPath $profilePath) -or
            -not (Select-String -LiteralPath $profilePath -SimpleMatch $marker -Quiet)) {
            New-Item -ItemType Directory -Path (Split-Path $profilePath -Parent) -Force | Out-Null
            @'

# GrayMoon.Impact development PATH
$gmImpactDevPath = Join-Path $HOME '.graymoon/impact/dev'
if (Test-Path -LiteralPath $gmImpactDevPath -PathType Container) {
    $env:PATH = (@($gmImpactDevPath) + @($env:PATH -split ':' | Where-Object { $_ -and $_ -cne $gmImpactDevPath })) -join ':'
}
'@ | Add-Content -LiteralPath $profilePath -Encoding utf8
        }
        Write-Host "For bash/zsh, add to your shell startup file: export PATH=`"`$HOME/.graymoon/impact/dev:`$PATH`""
    }

    $env:PATH = Add-FirstPathEntry $env:PATH $destination
    $resolved = Get-Command gm-impact -ErrorAction SilentlyContinue
    if (-not $resolved -or $resolved.CommandType -ne 'Application' -or
        -not [string]::Equals([IO.Path]::GetFullPath($resolved.Source), $installed, $comparison)) {
        Write-Warning "Another gm-impact command shadows the development installation. Verified executable: $installed"
    }
    Write-Host "Installed gm-impact $version at $destination."
    Write-Host 'If launched in a child pwsh process, open a new terminal before running gm-impact.'
}
finally {
    if (Test-Path -LiteralPath $staging) {
        Remove-Item -LiteralPath $staging -Recurse -Force
    }
    Pop-Location
}
