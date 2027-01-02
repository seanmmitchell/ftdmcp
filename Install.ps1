#Requires -Version 5.1
<#
.SYNOPSIS
Install the latest stable Windows companion and its mod from an immutable GitHub release.
.EXAMPLE
./Install.ps1 -Tag v0.8.0-rc2 -CompanionOnly
#>
[CmdletBinding()]
param(
    [string] $Tag,
    [string] $InstallRoot = (Join-Path $env:LOCALAPPDATA 'Programs\FtdMcp'),
    [switch] $CompanionOnly
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT' -or ![Environment]::Is64BitOperatingSystem) {
    throw 'FtD MCP requires 64-bit Windows.'
}
$repo = 'seanmmitchell/ftdmcp'
$pattern = '\Av[0-9]+\.[0-9]+\.[0-9]+(-rc[1-9][0-9]*)?\z'
if ($Tag -and $Tag -cnotmatch $pattern) { throw 'Use a tag like v1.2.3 or v1.2.3-rc1.' }

function Invoke-GitHub {
    $output = & gh.exe @args
    if ($LASTEXITCODE -ne 0) {
        throw 'GitHub command failed. Check gh auth status, update gh and select a published immutable release.'
    }
    $output
}

$selector = if ($Tag) { "tags/$Tag" } else { 'latest' }
$release = Invoke-GitHub api --hostname github.com "repos/$repo/releases/$selector" | ConvertFrom-Json
$resolved = $release.tag_name
if ($resolved -cnotmatch $pattern -or ($Tag -and $resolved -cne $Tag) -or
    (!$Tag -and ($release.prerelease -or $resolved.Contains('-rc'))) -or
    $release.draft -or $true -ne $release.immutable -or $release.immutable -isnot [bool]) {
    throw 'Expected a published immutable release matching the selected version. Specify -Tag for a candidate.'
}
$asset = @($release.assets | Where-Object { $_.name -ceq 'ftdmcp.exe' })
if ($asset.Count -ne 1 -or $asset[0].digest -cnotmatch '\Asha256:[0-9a-f]{64}\z') {
    throw 'Missing Windows executable or SHA-256 digest.'
}

$root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InstallRoot)
$destination = Join-Path $root $resolved
$installed = Join-Path $destination 'ftdmcp.exe'
$stage = Join-Path $root ('.install-' + [Guid]::NewGuid().ToString('N'))
$exe = Join-Path $stage 'ftdmcp.exe'
$source = "github.com/$repo"
try {
    [void][IO.Directory]::CreateDirectory($stage)
    $cached = Test-Path -LiteralPath $installed -PathType Leaf
    if ($cached) {
        # Always compile from a clean directory, even if an older local mod is beside the EXE.
        [IO.File]::Copy($installed, $exe)
    } else {
        Invoke-GitHub release download $resolved --repo $source --pattern ftdmcp.exe --dir $stage
    }
    if ("sha256:$((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash)" -ne $asset[0].digest) {
        throw 'Windows executable checksum mismatch. Choose a fresh -InstallRoot if the local copy changed.'
    }
    Invoke-GitHub release verify-asset $resolved $exe --repo $source | Out-Host
    $version = & $exe --version
    if ($LASTEXITCODE -ne 0 -or "v$version" -cne $resolved) { throw 'Unexpected companion version.' }
    if (!$cached) {
        # Publish only a verified companion, without replacing an existing directory.
        [IO.Directory]::Move($stage, $destination)
        $exe = $installed
    }
    Write-Host "Companion ready: $installed"
    if (!$CompanionOnly) {
        & $exe install
        if ($LASTEXITCODE -ne 0) { throw 'Mod installation failed. Close the game and retry.' }
    }
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
