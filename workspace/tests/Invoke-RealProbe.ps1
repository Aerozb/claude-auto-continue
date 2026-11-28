#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$RunDirectory,
    [ValidatePattern('^[a-z0-9_-]+$')][string]$Label = 'probe',
    [bool]$RequireVimInsert = $true
)
$ErrorActionPreference = 'Stop'
$workspaceRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot)).TrimEnd('\')
$projectRoot = [IO.Path]::GetFullPath((Split-Path -Parent $workspaceRoot)).TrimEnd('\')
# RunDirectory is explicit evidence input/output; do not rewrite historical paths.
$identity = Get-Content -LiteralPath (Join-Path $RunDirectory 'identity.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$cancelName = 'Local\AutoContinue.Cancel.' + [guid]::NewGuid().ToString('N')
$cancel = New-Object System.Threading.EventWaitHandle($false, [Threading.EventResetMode]::ManualReset, $cancelName)
$requestPath = Join-Path $RunDirectory ($Label + '-request.json')
$responsePath = Join-Path $RunDirectory ($Label + '-response.json')
$helper = $null
try {
    $request = @{
        Operation = 'probe'; TargetPid = [int]$identity.ClaudePid
        TargetStartTimeUtcTicks = [long]$identity.ClaudeStartTimeUtcTicks
        Message = '继续'; RequireIdleTitle = $true; RequireVimInsert = $RequireVimInsert
        CancelEventName = $cancelName
    }
    [IO.File]::WriteAllText($requestPath, ($request | ConvertTo-Json -Compress), (New-Object Text.UTF8Encoding($false)))
    $helper = Start-Process -FilePath (Join-Path $projectRoot 'app\AutoContinue.exe') -ArgumentList ('--helper "' + $requestPath + '" "' + $responsePath + '"') -WindowStyle Hidden -PassThru
    if (-not $helper.WaitForExit(8000)) { throw 'Real probe timeout.' }
    Get-Content -LiteralPath $responsePath -Raw -Encoding UTF8
} finally {
    $cancel.Set() | Out-Null
    if ($helper) { try { if (-not $helper.HasExited) { $helper.Kill(); $helper.WaitForExit(2000) | Out-Null } } finally { $helper.Dispose() } }
    $cancel.Dispose()
}
