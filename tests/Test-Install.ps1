#Requires -Version 5.1
# Offline only. A tiny stand-in records calls to install without accessing the game.
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Dist, [Parameter(Mandatory)][string] $Tag)
$ErrorActionPreference = 'Stop'
$installer = Join-Path $Dist 'Install.ps1'
$scratch = Join-Path ([IO.Path]::GetTempPath()) ("FtD installer " + [guid]::NewGuid())
[void][IO.Directory]::CreateDirectory($scratch)
try {
    $stub = Join-Path $scratch 'fixture.exe'
    $code = Join-Path $scratch 'fixture.cs'
    @'
using System;
using System.IO;
class Fixture {
    static int Main(string[] args) {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        File.AppendAllText(Path.Combine(Directory.GetParent(dir.TrimEnd('\\')).FullName, "calls"), args[0] + ";");
        if (args[0] == "--version") Console.WriteLine("1.2.3");
        else if (args[0] != "install" || Directory.Exists(Path.Combine(dir, "FtdMcp"))) return 1;
        return 0;
    }
}
'@ | Set-Content -LiteralPath $code
    & "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$stub" $code
    if ($LASTEXITCODE) { throw 'Failed to build installer fixture.' }
    $fixture = @{ file = $stub; downloads = 0; checks = 0; fail = ''; selector = 'latest' }
    $metadata = @{
        tag_name = 'v1.2.3'; draft = $false; immutable = $true; prerelease = $false
        assets = @(@{ name = 'ftdmcp.exe'; digest = 'sha256:' + (Get-FileHash $stub).Hash.ToLowerInvariant() })
    }
    function gh.exe {
        $global:LASTEXITCODE = 0
        $repo = 'seanmmitchell/ftdmcp'
        if ($args[0] -eq 'api') {
            if ("$args" -cne "api --hostname github.com repos/$repo/releases/$($fixture.selector)") { throw "Bad selector: $args" }
            return ($metadata | ConvertTo-Json -Depth 4)
        }
        $pin = $metadata.tag_name
        if ($args[1] -eq 'download') {
            if ("$args" -cne "release download $pin --repo github.com/$repo --pattern ftdmcp.exe --dir $($args[-1])") { throw "Bad download: $args" }
            $fixture.downloads++
            Copy-Item -LiteralPath $fixture.file -Destination (Join-Path $args[-1] 'ftdmcp.exe')
        } elseif ($args[1] -eq 'verify-asset') {
            if ("$args" -cne "release verify-asset $pin $($args[3]) --repo github.com/$repo" -or
                (Get-FileHash -LiteralPath $args[3]).Hash -ne (Get-FileHash -LiteralPath $fixture.file).Hash) {
                throw "Bad verification: $args"
            }
            $fixture.checks++
        } else { throw "Unexpected command: $args" }
        if ($fixture.fail -eq $args[1]) { $global:LASTEXITCODE = 1 }
    }
    $root = Join-Path $scratch 'program files'
    $calls = Join-Path $root 'calls'
    function Expect-Rejection([string] $Message, [string] $Requested = '') {
        try { & $installer -InstallRoot $root -Tag $Requested -CompanionOnly }
        catch {
            if ($_.Exception.Message -notlike "*$Message*") { throw }
            if ((Test-Path -LiteralPath $calls) -or (Get-ChildItem -LiteralPath $root -Force -ErrorAction SilentlyContinue)) {
                throw 'Executed or retained unverified files.'
            }
            return
        }
        throw "Expected rejection: $Message"
    }
    Expect-Rejection 'Use a tag' '../bad'
    $metadata.immutable = $false
    Expect-Rejection 'published immutable'
    $metadata.immutable = 'false'
    Expect-Rejection 'published immutable'
    $metadata.immutable = $true
    $metadata.draft = $true
    Expect-Rejection 'published immutable'
    $metadata.draft = $false
    $metadata.prerelease = $true
    Expect-Rejection 'published immutable'
    $metadata.prerelease = $false
    $metadata.tag_name = 'v1.2.3-rc1'
    Expect-Rejection 'published immutable'
    $metadata.tag_name = 'v1.2.3'
    $fixture.selector = 'tags/v1.2.4'
    Expect-Rejection 'published immutable' 'v1.2.4'
    $fixture.selector = 'latest'
    $metadata.assets[0].name = 'other.exe'
    Expect-Rejection 'Missing Windows'
    $metadata.assets[0].name = 'ftdmcp.exe'
    $digest = $metadata.assets[0].digest
    $metadata.assets[0].digest = 'sha256:' + ('0' * 64)
    Expect-Rejection 'checksum mismatch'
    $metadata.assets[0].digest = $digest
    foreach ($operation in @('download','verify-asset')) {
        $fixture.fail = $operation
        Expect-Rejection 'GitHub command failed'
    }
    $fixture.fail = ''
    $metadata.tag_name = 'v1.2.4'
    try {
        & $installer -InstallRoot $root -CompanionOnly
        throw 'Accepted a mismatched build.'
    } catch { if ($_.Exception.Message -ne 'Unexpected companion version.') { throw } }
    if (Test-Path -LiteralPath (Join-Path $root 'v1.2.4')) { throw 'Published a mismatched build.' }
    [IO.File]::WriteAllText($calls, '')
    $metadata.tag_name = 'v1.2.3'
    $fixture.downloads = $fixture.checks = 0
    & $installer -InstallRoot $root -CompanionOnly
    [void][IO.Directory]::CreateDirectory((Join-Path $root 'v1.2.3/FtdMcp'))
    & $installer -InstallRoot $root
    if ($fixture.downloads -ne 1 -or $fixture.checks -ne 2 -or
        [IO.File]::ReadAllText($calls) -cne '--version;--version;install;') { throw 'Unexpected cache or install behavior.' }
    [IO.File]::AppendAllText((Join-Path $root 'v1.2.3/ftdmcp.exe'), 'changed')
    try {
        & $installer -InstallRoot $root -CompanionOnly
        throw 'Accepted a changed cache entry.'
    } catch { if ($_.Exception.Message -notlike '*checksum mismatch*') { throw } }

    # Exercise the distributed EXE only in companion-only mode.
    $fixture.file = Join-Path $Dist 'ftdmcp.exe'
    $fixture.selector = "tags/$Tag"
    $metadata.tag_name = $Tag
    $metadata.prerelease = $Tag.Contains('-rc')
    $metadata.assets[0].digest = 'sha256:' + (Get-FileHash -LiteralPath $fixture.file).Hash.ToLowerInvariant()
    $outputRoot = Join-Path $scratch 'published'
    & $installer -Tag $Tag -InstallRoot $outputRoot -CompanionOnly
    if (!(Test-Path -LiteralPath (Join-Path $outputRoot "$Tag/ftdmcp.exe"))) { throw 'Missing companion.' }
    Write-Host 'Offline Windows installer checks passed.'
} finally { Remove-Item -LiteralPath $scratch -Recurse -Force }
