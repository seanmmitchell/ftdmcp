#Requires -Version 7.3
<#
.SYNOPSIS
Run the complete offline suite. No live game commands or microphone access.
.PARAMETER Executable
Use this published companion for the MCP and portable compiler checks.
.PARAMETER Speech
Require an English Windows recognizer. By default emulate speech when available.
.PARAMETER GamePath
Also require a successful build against local game assemblies.
#>
[CmdletBinding()]
param(
    [string] $Executable,
    [switch] $Speech,
    [string] $GamePath
)
$ErrorActionPreference = 'Stop'
$previous = $env:FTDMCP_TEST_EXE
Push-Location -LiteralPath $PSScriptRoot
try {
    if ($Executable) {
        $env:FTDMCP_TEST_EXE = (Resolve-Path -LiteralPath $Executable).Path
    } else {
        # Empty environment variables survive on newer PowerShell versions.
        # The source tests select dotnet when this variable is absent.
        Remove-Item -LiteralPath Env:FTDMCP_TEST_EXE -ErrorAction SilentlyContinue
    }
    $build = @('build', 'FtdMcp.slnx', '-c', 'Release', '-m:1', '-p:UseSharedCompilation=false')
    if ($GamePath) {
        $managed = (Resolve-Path -LiteralPath $GamePath).Path
        if (!(Test-Path -LiteralPath (Join-Path $managed 'Ftd.dll'))) {
            $managed = Join-Path $managed 'From_The_Depths_Data/Managed'
        }
        $build += @("-p:GameManagedDir=$managed", '-p:RequireGame=true')
    }
    & dotnet @build
    if ($LASTEXITCODE -ne 0) { throw 'Solution build failed.' }

    $run = @('run', '--no-build', '-c', 'Release', '--project', 'tests/FtdMcp.Tests', '--')
    $voice = if ($Speech) { '--speech' } else { '--speech-if-available' }
    & dotnet @run --http $voice
    if ($LASTEXITCODE -ne 0) { throw 'Offline checks failed.' }
    & dotnet @run --demo-proof
    if ($LASTEXITCODE -ne 0) { throw 'Two-ship MCP scenario failed.' }
} finally {
    if ($null -eq $previous) {
        Remove-Item -LiteralPath Env:FTDMCP_TEST_EXE -ErrorAction SilentlyContinue
    } else {
        $env:FTDMCP_TEST_EXE = $previous
    }
    Pop-Location
}
