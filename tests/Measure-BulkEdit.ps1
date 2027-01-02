#requires -Version 7.3
<#
.SYNOPSIS
Measures one explicit edit on a selected disposable Designer copy. Read-only by default.
.DESCRIPTION
Use the exact ID and name shown by list_ships, then select that ship in Designer.
Supply a JSON array of distinct main-grid roots for a single action, e.g.
[{"action":"replace","cell":[1,0,2],"block":"Alloy","rotation":0}]
For configuration trials use name changes on blocks that support custom names, e.g.
[{"action":"configure","cell":[1,0,2],"settings":{"name":"Trial 1"}}]
Use the same operations file, restored test copy, game speed and conditions for each run.
Do not reuse a changed copy. The script never changes ship selection or saves a blueprint.

-Preview stages and cancels its own draft. -Apply also requires -ApproveDisposableShip
and will apply only an entirely ready draft. -ConfirmSession grants ship editing for this
session when explicitly given. -CancelAfterVerified stops unsent work at the first poll
meeting the threshold. Submitted work may finish later. On timeout use verify_edit
with the reported operation ID. Never repeat a run to recover an unknown submission.

Frame timing is measured by the mod between scheduler ticks. Older companions may return
only wall times. Journal counters cover the process, including concurrent users.
.EXAMPLE
./tests/Measure-BulkEdit.ps1 -Executable ./artifacts/0.8.0-rc2/ftdmcp.exe -ShipId '<id>' -ExpectedName Trial
.EXAMPLE
./tests/Measure-BulkEdit.ps1 -Executable ./artifacts/0.8.0-rc2/ftdmcp.exe -ShipId '<id>' -ExpectedName Trial -OperationsFile ./refit.json -Preview
.EXAMPLE
./tests/Measure-BulkEdit.ps1 -Executable ./artifacts/0.8.0-rc2/ftdmcp.exe -ShipId '<id>' -ExpectedName Trial -OperationsFile ./refit.json -Apply -ApproveDisposableShip -ConfirmSession -CancelAfterVerified 41
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$ShipId,
    [Parameter(Mandatory)][string]$ExpectedName,
    [string]$OperationsFile,
    [switch]$Preview,
    [switch]$Apply,
    [switch]$ApproveDisposableShip,
    [switch]$ConfirmSession,
    [ValidateRange(0,1000000)][int]$CancelAfterVerified=0,
    [ValidateRange(25,10000)][int]$PollMs=200,
    [ValidateRange(1,7200)][int]$TimeoutSeconds=600
)
$ErrorActionPreference='Stop'
if ($Preview -and $Apply) { throw 'Choose either -Preview or -Apply.' }
if ($Apply -and !$ApproveDisposableShip) { throw 'Only use -Apply with -ApproveDisposableShip on an expendable copy.' }
if (!$Apply -and ($ApproveDisposableShip -or $ConfirmSession -or $CancelAfterVerified)) {
    throw 'Approval and cancellation options require -Apply.'
}
if ($Preview -or $Apply) {
    if (!$OperationsFile) { throw 'Supply an operations file.' }
    $bytes=[IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $OperationsFile).Path)
    $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
    $file=[Text.Encoding]::UTF8.GetString($bytes).TrimStart([char]0xfeff)
    $ops=ConvertFrom-Json -InputObject $file -AsHashtable -NoEnumerate -Depth 24
    if ($ops -isnot [array] -or !$ops.Length) { throw 'Expected a nonempty JSON array.' }
    $action=$ops[0].action
    $seen=[Collections.Generic.HashSet[string]]::new()
    foreach ($op in $ops) {
        $validSettings=if ($action -ceq 'configure') {
            $op.settings -is [Collections.IDictionary] -and $op.settings.Count -eq 1 -and
                $op.settings.Keys -ccontains 'name' -and $op.settings.name -is [string]
        } else { !$op.settings }
        if ($op.action -cne $action -or $action -cnotin @('place','replace','remove','configure') -or
            ($op.grid -and $op.grid -cne 'main') -or !$validSettings -or $op.dependsOn -or
            $op.cell -isnot [array] -or $op.cell.Length -ne 3 -or !$seen.Add(($op.cell -join ','))) {
            throw 'Use one action on distinct main-grid roots without dependencies. Only configure accepts settings, limited to name.'
        }
    }
    if ($CancelAfterVerified -ge $ops.Count) { throw 'Cancellation threshold must be below operation count.' }
}
$start=[Diagnostics.ProcessStartInfo]::new((Resolve-Path -LiteralPath $Executable).Path)
$start.UseShellExecute=$false
$start.CreateNoWindow=$true
$start.RedirectStandardInput=$true
$start.RedirectStandardOutput=$true
$start.RedirectStandardError=$true
$start.ArgumentList.Add('mcp')
$process=[Diagnostics.Process]::Start($start)
$stderr=$process.StandardError.ReadToEndAsync()
$rpcId=0
$operationId='trial-'+[Guid]::NewGuid().ToString('N')
function Invoke-TrialRpc([string]$method,[hashtable]$payload) {
    $script:rpcId++
    $request=@{jsonrpc='2.0';id=$script:rpcId;method=$method;params=$payload}
    $process.StandardInput.WriteLine((ConvertTo-Json -InputObject $request -Depth 32 -Compress))
    do {
        $line=$process.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(38)).GetAwaiter().GetResult()
        if (!$line) { throw 'Companion exited.' }
        $answer=ConvertFrom-Json -InputObject $line -Depth 80
    } while ($null -eq $answer.id -and $answer.method)
    if ($answer.id -ne $script:rpcId -or $answer.error) { throw "Unexpected RPC reply. $($answer.error.message)" }
    return $answer.result
}
function Invoke-TrialTool([string]$tool,[hashtable]$values) {
    $result=Invoke-TrialRpc 'tools/call' @{name=$tool;arguments=$values}
    $json=$result.content[0].text
    if ($result.isError) { throw "$tool rejected. $json" }
    $data=ConvertFrom-Json -InputObject $json -Depth 80
    if (!$data.Ok) { throw "$tool failed. $($data.Message)" }
    if ($data.Receipt -and ($data.Receipt.OperationId -cne $operationId -or $data.Receipt.ShipId -cne $ShipId)) {
        throw 'The receipt belongs to another trial.'
    }
    return $data
}
function Get-TrialCounts($receipt) {
    if ($receipt.Counts) { return $receipt.Counts }
    $result=@{}
    foreach ($entry in $receipt.Steps) { $result[$entry.Status]++ }
    return $result
}
function Read-TrialReceipt {
    if ($clock.Elapsed.TotalSeconds -ge $TimeoutSeconds) { throw 'Polling deadline reached.' }
    Start-Sleep -Milliseconds $PollMs
    $values=@{operationId=$operationId}
    if ($compact) { $values.summary=$true }
    $status=Invoke-TrialTool 'verify_edit' $values
    if (!$status.Receipt) { throw 'Missing operation receipt.' }
    return $status
}
try {
    $info=Invoke-TrialRpc 'initialize' @{protocolVersion='2025-11-25';capabilities=@{};clientInfo=@{name='FtDTrial';version='0.8.0'}}
    $process.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
    $tools=(Invoke-TrialRpc 'tools/list' @{}).tools
    $compact=$null -ne ($tools | Where-Object name -eq 'verify_edit').inputSchema.properties.summary
    $ship=(Invoke-TrialTool 'inspect_ship' @{shipId=$ShipId}).Ships
    if ($ship.Count -ne 1 -or $ship[0].ShipId -cne $ShipId -or $ship[0].Name -cne $ExpectedName -or !$ship[0].Selected) {
        throw 'The exact named live copy must already be selected in Designer.'
    }
    $canReport=$tools.name -contains 'edit_status'
    $before=if ($canReport) { Invoke-TrialTool 'edit_status' @{shipId=$ShipId} }
    if (!$Preview -and !$Apply) {
        return [pscustomobject]@{Server=$info.serverInfo;Selected=$ship[0];Limits=$before}
    }
    $purpose=if ($Apply) { 'Preview and apply' } else { 'Preview and cancel' }
    if (!$PSCmdlet.ShouldProcess("$ExpectedName ($ShipId)", "$purpose $($ops.Length) $action operations")) { return }
    Write-Verbose "Operation ID $operationId"
    $clock=[Diagnostics.Stopwatch]::StartNew()
    $draft=Invoke-TrialTool 'preview_edit' @{shipId=$ShipId;operationId=$operationId;operations=$ops}
    $previewId=$draft.PreviewId
    $alreadyApproved=$draft.ApprovedShipId -ceq $ShipId
    if (!$previewId -or !$draft.Receipt) { throw 'No local preview was issued.' }
    while ($draft.Receipt.Status -eq 'preparing') { $draft=Read-TrialReceipt }
    $previewMs=$clock.ElapsedMilliseconds
    $counts=Get-TrialCounts $draft.Receipt
    $ready=$draft.Receipt.Status -eq 'preview' -and $draft.PreviewId -ceq $previewId -and $counts.ready -eq $ops.Length
    if (!$Apply -or !$ready) {
        $null=Invoke-TrialTool 'cancel_preview' @{shipId=$ShipId;operationId=$operationId;previewId=$previewId}
        if ($Apply) { throw "Draft was not fully ready. Cancelled. $($draft.Message)" }
        return [pscustomobject]@{Server=$info.serverInfo;OperationId=$operationId;PreviewMs=$previewMs;Counts=$counts;Applied=$false;Preview=$draft}
    }
    if (!$ConfirmSession -and !$alreadyApproved) {
        $null=Invoke-TrialTool 'cancel_preview' @{shipId=$ShipId;operationId=$operationId;previewId=$previewId}
        throw 'Approve the disposable copy first or explicitly grant -ConfirmSession for this session.'
    }
    $clock.Restart()
    $last=Invoke-TrialTool 'apply_edit' @{shipId=$ShipId;previewId=$previewId;operationId=$operationId;editApproved=$true;confirmSession=$ConfirmSession.IsPresent}
    if (!$last.Receipt) { throw 'Missing apply receipt.' }
    $cancelledAt=$null
    $polls=0
    while ($last.Receipt.Status -in @('pending','waiting_materials')) {
        $done=(Get-TrialCounts $last.Receipt).verified
        if ($CancelAfterVerified -and $null -eq $cancelledAt -and $done -ge $CancelAfterVerified) {
            $null=Invoke-TrialTool 'cancel_preview' @{shipId=$ShipId;operationId=$operationId}
            $cancelledAt=$done
        }
        $last=Read-TrialReceipt
        $polls++
    }
    $clock.Stop()
    $counts=Get-TrialCounts $last.Receipt
    $after=if ($canReport) { Invoke-TrialTool 'edit_status' @{shipId=$ShipId} }
    [pscustomobject]@{
        Server=$info.serverInfo; Protocol=$last.Protocol; ShipId=$ShipId; Name=$ExpectedName; OperationId=$operationId
        InputHash=$hash; Action=$action; Requested=$ops.Length
        PreviewMs=$previewMs; ApplyAndPollMs=$clock.ElapsedMilliseconds; Polls=$polls; CancelRequestedAt=$cancelledAt
        Status=$last.Receipt.Status; Counts=$counts; Timing=$last.Timing
        VerifiedRootsPerSecond=if ($last.Timing.Finished -and $last.Timing.WallMs -gt 0) {
            [Math]::Round(1000.0*[int]$counts.verified/$last.Timing.WallMs,2)
        }
        JournalBefore=$before.Journal; JournalAfter=$after.Journal
    }
} catch {
    throw "Trial $operationId. $($_.Exception.Message) If submitted, query verify_edit with this ID before taking further action."
} finally {
    $process.StandardInput.Close()
    $null=$process.WaitForExit(4000)
    $process.Dispose()
}
