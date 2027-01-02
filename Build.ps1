#Requires -Version 5.1
<#
.SYNOPSIS
Build the Windows companion and compile the mod against a local From the Depths installation.
.EXAMPLE
./Build.ps1 -GamePath 'D:\SteamLibrary\steamapps\common\From The Depths'
.EXAMPLE
./Build.ps1 -CompanionOnly -OutputDirectory artifacts/demo
.EXAMPLE
./Build.ps1 -Portable -OutputDirectory artifacts/portable
#>
[CmdletBinding(DefaultParameterSetName = 'Game')]
param(
    [Parameter(ParameterSetName = 'Game')]
    [string] $GamePath,
    [Parameter(ParameterSetName = 'Offline', Mandatory)]
    [switch] $CompanionOnly,
    [Parameter(ParameterSetName = 'Portable', Mandatory)]
    [switch] $Portable,
    [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    if (!$OutputDirectory) {
        $OutputDirectory = if ($CompanionOnly) { 'artifacts/demo' } elseif ($Portable) { 'artifacts/portable' } else { 'artifacts/0.8.0-rc2' }
    }
    $output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
    if (Test-Path -LiteralPath $output) {
        throw "Choose a new -OutputDirectory to avoid overwriting an existing build at $output."
    }
    if ($GamePath) {
        $GamePath = (Resolve-Path -LiteralPath $GamePath).Path
    }

    # Stage separately so a failed compile cannot be mistaken for an installable build.
    $parent = Split-Path -Parent $output
    $stage = Join-Path $parent ('.ftdmcp-build-' + [Guid]::NewGuid().ToString('N'))
    $publishArgs = @(
        'publish', 'src/FtdMcp.Host', '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
        '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
        # Compress the distribution ZIP only. Embedded compression makes every
        # relay unpack managed assemblies into private memory at startup.
        '-p:EnableCompressionInSingleFile=false', '-p:SatelliteResourceLanguages=en',
        '-p:DebugType=None', '-o', $stage
    )
    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) { throw 'Companion publish failed.' }
    Copy-Item -LiteralPath 'LICENSE' -Destination $stage

    if (!$CompanionOnly -and !$Portable) {
        Push-Location -LiteralPath $stage
        try {
            if ($GamePath) { & .\ftdmcp.exe pack $GamePath }
            else { & .\ftdmcp.exe pack }
            if ($LASTEXITCODE -ne 0) { throw "Game mod compilation failed. Staging folder: $stage" }
        } finally { Pop-Location }
    }
    if (!$CompanionOnly) {
        $files = @(
            'Install-Mod.cmd', 'Start-Voice.cmd', 'ftdmcp.example.json', 'tests/Measure-BulkEdit.ps1',
            'README.md', 'AGENTS.md', 'LLM.md', 'CONTRIBUTING.md'
        )
        Copy-Item -LiteralPath $files -Destination $stage
        # Keep the repository layout so relative links work in the package.
        $guides = @(
            'docs/USAGE.md', 'docs/ENGINEERING.md', 'docs/VEHICLES.md', 'docs/GEOMETRY.md', 'docs/ASSEMBLIES.md',
            'docs/LIVE-EDITING.md', 'docs/PLAN.md', 'docs/CLIENT-RELIABILITY.md'
        )
        $manifest = Get-Content -LiteralPath 'src/FtdMcp.Mod/plugin.json' -Raw | ConvertFrom-Json
        $releases = New-Item -ItemType Directory -Path (Join-Path $stage 'docs/releases') -Force
        Copy-Item -LiteralPath $guides -Destination $releases.Parent.FullName
        Copy-Item -LiteralPath "docs/releases/$($manifest.version).md" -Destination $releases.FullName
        $skill = New-Item -ItemType Directory -Path (Join-Path $stage '.agents/skills/ftd-builder') -Force
        Copy-Item -LiteralPath '.agents/skills/ftd-builder/SKILL.md' -Destination $skill.FullName
        $claude = New-Item -ItemType Directory -Path (Join-Path $stage '.claude/skills/ftd-builder') -Force
        Copy-Item -LiteralPath '.claude/skills/ftd-builder/SKILL.md' -Destination $claude.FullName
        $fleet = New-Item -ItemType Directory -Path (Join-Path $stage 'fleet')
        Copy-Item -LiteralPath 'fleet/designs.json','fleet/DESIGNS.md','fleet/gallery.html','fleet/Mistral.png' -Destination $fleet.FullName
    }
    [IO.Directory]::Move($stage, $output)
    Write-Host "Build ready at $output"
} finally { Pop-Location }
