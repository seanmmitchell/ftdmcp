#Requires -Version 7.3
<#
.SYNOPSIS
Test the extracted Windows companion and stage the release assets with SHA-256 files.
This script never installs a mod, creates a tag or publishes a release.
#>
[CmdletBinding()]
param(
    [string] $OutputDirectory = 'artifacts/release-check',
    [string] $Tag,
    [switch] $Speech,
    [string] $GamePath
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Validate the win-x64 archive on Windows.' }
Push-Location -LiteralPath $PSScriptRoot
try {
    $root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
    if (Test-Path -LiteralPath $root) { throw "Choose a new -OutputDirectory. $root exists." }
    $bundle = Join-Path $root 'bundle'
    ./Build.ps1 -Portable -OutputDirectory $bundle
    $version = & (Join-Path $bundle 'ftdmcp.exe') --version
    if ($LASTEXITCODE -ne 0 -or $version -cnotmatch '^([0-9]+\.[0-9]+\.[0-9]+)(?:-rc[1-9][0-9]*)?$') {
        throw "Unexpected companion build ID: $version"
    }
    $baseVersion = $Matches[1]
    $props = [xml](Get-Content -LiteralPath 'Directory.Build.props' -Raw)
    $plugin = Get-Content -LiteralPath 'src/FtdMcp.Mod/plugin.json' -Raw | ConvertFrom-Json
    if ($baseVersion -cne $props.Project.PropertyGroup.Version -or $baseVersion -cne $plugin.version) {
        throw 'The companion, project version and game manifest must agree.'
    }
    if ($Tag -and $Tag -cne "v$version") { throw "Expected tag v$version. Received $Tag." }

    $allowed = @(
        'ftdmcp.exe', 'LICENSE', 'Install-Mod.cmd', 'Start-Voice.cmd', 'ftdmcp.example.json',
        'Measure-BulkEdit.ps1', 'fleet/designs.json', 'fleet/DESIGNS.md', 'fleet/gallery.html',
        'fleet/Mistral.png', 'README.md', 'CONTRIBUTING.md', 'AGENTS.md', 'LLM.md',
        'docs/USAGE.md', 'docs/ENGINEERING.md', 'docs/VEHICLES.md', 'docs/GEOMETRY.md', 'docs/ASSEMBLIES.md',
        'docs/LIVE-EDITING.md', 'docs/PLAN.md', 'docs/CLIENT-RELIABILITY.md', "docs/releases/$baseVersion.md",
        '.agents/skills/ftd-builder/SKILL.md', '.claude/skills/ftd-builder/SKILL.md'
    )
    $files = Get-ChildItem -LiteralPath $bundle -File -Recurse -Force | ForEach-Object {
        [IO.Path]::GetRelativePath($bundle, $_.FullName).Replace('\','/')
    }
    $difference = Compare-Object $allowed $files -CaseSensitive
    if ($difference) { throw "Unexpected or missing release files: $($difference.InputObject -join ', ')" }

    $name = "FtdMcp-$version-win-x64.zip"
    $zip = Join-Path $root $name
    $unpacked = Join-Path $root 'unpacked'
    [IO.Compression.ZipFile]::CreateFromDirectory($bundle, $zip)
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $unpacked)
    foreach ($file in $allowed) {
        $expected = (Get-FileHash -LiteralPath (Join-Path $bundle $file)).Hash
        if ($expected -ne (Get-FileHash -LiteralPath (Join-Path $unpacked $file)).Hash) {
            throw "Archive readback failed for $file"
        }
    }
    ./Test.ps1 -Executable (Join-Path $unpacked 'ftdmcp.exe') -Speech:$Speech -GamePath $GamePath
    $dist = New-Item -ItemType Directory -Path (Join-Path $root 'dist')
    [IO.File]::Move($zip, (Join-Path $dist.FullName $name))
    Copy-Item -LiteralPath (Join-Path $unpacked 'ftdmcp.exe'), 'Install.ps1', 'LICENSE' -Destination $dist.FullName
    foreach ($asset in @($name, 'ftdmcp.exe', 'Install.ps1', 'LICENSE')) {
        $path = Join-Path $dist.FullName $asset
        $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
        [IO.File]::WriteAllText("$path.sha256", "$hash  $asset`n")
    }
    ./tests/Test-Install.ps1 -Dist $dist.FullName -Tag "v$version"
    Write-Host "Verified $name ($($allowed.Count) files) and standalone installer in $dist"
} finally { Pop-Location }
