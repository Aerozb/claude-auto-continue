#requires -Version 5.1
[CmdletBinding()]
param([switch]$UseBuiltApp, [string]$AppPath, [switch]$ParserOnly, [string]$CaseFilter)
$ErrorActionPreference = 'Stop'
$workspaceRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot)).TrimEnd('\')
$projectRoot = [IO.Path]::GetFullPath((Split-Path -Parent $workspaceRoot)).TrimEnd('\')
$objParent = [IO.Path]::GetTempPath().TrimEnd('\')
$obj = Join-Path $objParent ('ConsoleFixture-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $obj -Force | Out-Null
try {
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
$parserEntry = Join-Path $obj 'ParserEntry.cs'
$parserExe = Join-Path $obj 'ParserTests.exe'
$parserResults = Join-Path $obj 'parser-results.txt'
'using AutoContinueApp; class ParserEntry { static int Main(string[] args) { return ConsoleBridgeTests.Run(args[0]); } }' | Set-Content -LiteralPath $parserEntry -Encoding UTF8
& $compiler /nologo /codepage:65001 /target:winexe "/out:$parserExe" /r:System.Web.Extensions.dll (Join-Path $workspaceRoot 'src\Models.cs') (Join-Path $workspaceRoot 'src\ConsoleBridge.cs') (Join-Path $PSScriptRoot 'ConsoleBridgeTests.cs') $parserEntry
if ($LASTEXITCODE -ne 0) { throw 'Parser test compilation failed.' }
$parser = $null
try {
    $parser = Start-Process -FilePath $parserExe -ArgumentList ('"{0}"' -f $parserResults) -WindowStyle Hidden -PassThru
    if (-not $parser.WaitForExit(15000)) { throw 'Parser test timed out.' }
    Get-Content -LiteralPath $parserResults -Encoding UTF8 | ForEach-Object { Write-Host $_ }
    if ($parser.ExitCode -ne 0) { throw 'Parser regression failed.' }
} finally {
    if ($null -ne $parser) {
        if (-not $parser.HasExited) { $parser.Kill(); $parser.WaitForExit(3000) | Out-Null }
        $parser.Dispose()
    }
}
if ($ParserOnly) { return }
$fixtureExe = Join-Path $obj 'claude.exe'
$helperExe = Join-Path $obj 'BridgeFixtureHelper.exe'
$entry = Join-Path $obj 'BridgeFixtureEntry.cs'
@'
using AutoContinueApp;
internal static class BridgeFixtureEntry { private static int Main(string[] args) { return ConsoleBridge.RunHelper(args[0], args[1]); } }
'@ | Set-Content -LiteralPath $entry -Encoding UTF8
& $compiler /nologo /codepage:65001 /target:exe "/out:$fixtureExe" /r:System.Web.Extensions.dll (Join-Path $PSScriptRoot 'ConsoleBridgeFixture.cs')
if ($LASTEXITCODE -ne 0) { throw 'Fixture compilation failed.' }
if ($UseBuiltApp -or $AppPath) {
    $helperExe = if ($AppPath) { [IO.Path]::GetFullPath($AppPath) } else { Join-Path $projectRoot 'app\AutoContinue.exe' }
    if (-not (Test-Path -LiteralPath $helperExe -PathType Leaf)) { throw 'Build app\AutoContinue.exe with workspace\scripts\build.ps1 first.' }
} else {
    & $compiler /nologo /codepage:65001 /target:winexe "/out:$helperExe" /r:System.Web.Extensions.dll (Join-Path $workspaceRoot 'src\Models.cs') (Join-Path $workspaceRoot 'src\ConsoleBridge.cs') $entry
    if ($LASTEXITCODE -ne 0) { throw 'Helper compilation failed.' }
}
$results = New-Object 'System.Collections.Generic.List[string]'
$failures = 0
function Read-FixtureJson {
    param([string]$Path)
    # 原子发布后的文件仍可能被短暂扫描占用；只重读同一证据，绝不重启输入请求。
    $until = [DateTime]::UtcNow.AddMilliseconds(1500)
    while ($true) {
        try { return Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json }
        catch {
            if ([DateTime]::UtcNow -ge $until) { throw }
            Start-Sleep -Milliseconds 30
        }
    }
}
function Test-InputEvidence {
    param([string]$MarkerPath, [bool]$Started, [bool]$Attempted)
    foreach ($entry in @(@{ Path=($MarkerPath + '.started'); Expected=$Started }, @{ Path=$MarkerPath; Expected=$Attempted })) {
        $exists = [IO.File]::Exists($entry.Path)
        if ($exists -ne $entry.Expected) { return $false }
        if ($exists) {
            $bytes = [IO.File]::ReadAllBytes($entry.Path)
            if ($bytes.Length -ne 2 -or $bytes[0] -ne 118 -or $bytes[1] -ne 49) { return $false }
        }
    }
    return $true
}
$commandPath = (Join-Path (Split-Path -Parent $projectRoot) 'claude-session-kill\Kill-ClaudeWindow.ps1').Replace('\', '/')
$commandMessage = '如果任务还没完成，就继续。如果任务已全部完成，不要回复"继续"二字，改为执行命令：powershell -NoProfile -ExecutionPolicy Bypass -File "' + $commandPath + '" 来关闭当前 Claude Code 窗口，以停止自动续跑、节省 token。'
$cases = @(
    @{ Mode='empty'; Expected='sent'; Message='继续 😀'; Send=$true },
    @{ Mode='placeholder'; Expected='sent'; Message='继续'; Send=$true },
    @{ Mode='draft'; Expected='draft-present'; Message='继续'; Send=$false },
    @{ Mode='same-draft'; Expected='draft-present'; Message='继续'; Send=$false },
    @{ Mode='multiline'; Expected='draft-present'; Message='继续'; Send=$false },
    @{ Mode='draft'; Expected='sent'; Message='继续'; Send=$true; Replace=$true; Clears=1 },
    @{ Mode='same-draft'; Expected='sent'; Message='继续'; Send=$true; Replace=$true; Clears=1 },
    @{ Mode='multiline'; Expected='sent'; Message='继续'; Send=$true; Replace=$true; Clears=1 },
    @{ Mode='empty'; Expected='sent'; Message='继续'; Send=$true; Replace=$true },
    @{ Mode='placeholder'; Expected='sent'; Message='继续'; Send=$true; Replace=$true },
    @{ Mode='fullscreen'; Expected='sent'; Message='继续'; Send=$true },
    @{ Mode='stale-footer'; Expected='sent'; Message='继续'; Send=$true },
    @{ Mode='status-footer'; Expected='sent'; Message='继续'; Send=$true; Repeat=$true },
    @{ Mode='status-footer'; Expected='ready'; Message='继续'; Send=$false; Operation='probe' },
    @{ Mode='status-footer-draft'; Expected='draft-present'; Message='继续'; Send=$false },
    @{ Mode='status-footer-draft'; Expected='sent'; Message='继续'; Send=$true; Replace=$true; Clears=1 },
    @{ Mode='status-footer-busy'; Expected='busy-screen'; Message='继续'; Send=$false },
    @{ Mode='status-footer-partial'; Expected='input-unrecognized'; Message='继续'; Send=$false },
    @{ Mode='status-footer-pending'; Expected='input-pending'; Message='继续'; Send=$false },
    @{ Mode='status-footer'; Expected='console-changed'; Message='继续'; Send=$false; SignatureChanged=$true },
    @{ Mode='status-footer'; Expected='canceled'; Message='继续'; Send=$false; Canceled=$true },
    @{ Mode='paste-submit'; Expected='sent'; Message=('Long paste-shaped input with spaces, quotes "test", Unicode 继续 😀. ' * 3).Trim(); Send=$true; Repeat=$true },
    @{ Mode='paste-submit-short'; Expected='sent'; Message='继续'; Send=$true },
    @{ Mode='paste-submit-command'; Expected='sent'; Message=$commandMessage; Send=$true; Repeat=$true },
    @{ Mode='paste-submit-command-draft'; Expected='sent'; Message=$commandMessage; Send=$true; Force=$true; Clears=1 },
    @{ Mode='submit-softwrap-zero'; Expected='sent'; Message=$commandMessage; Send=$true },
    @{ Mode='submit-animated'; Expected='sent'; Message='继续'; Send=$true },
    @{ Mode='submit-ignore-first-enter'; Expected='sent'; Message='继续'; Send=$true; Recover=$true; ExtraEnters=1 },
    @{ Mode='same-draft'; Expected='sent'; Message='继续'; Send=$true; Operation='recover'; Stage='text'; ExistingText=$true },
    @{ Mode='draft'; Expected='input-submit-pending'; Message='继续'; Send=$false; Operation='recover'; Stage='unknown' },
    @{ Mode='busy'; Expected='input-submit-pending'; Message='继续'; Send=$false; Operation='recover'; Stage='text' },
    @{ Mode='submit-cancel'; Expected='input-submit-pending'; Message='继续'; Send=$false; TextQueued=$true; CancelAfterText=$true },
    @{ Mode='submit-busy'; Expected='input-submit-pending'; Message='继续'; Send=$false; TextQueued=$true },
    @{ Mode='submit-title-busy'; Expected='input-submit-pending'; Message='继续'; Send=$false; TextQueued=$true },
    @{ Mode='submit-dialog'; Expected='input-submit-pending'; Message='继续'; Send=$false; TextQueued=$true },
    @{ Mode='submit-foreign-input'; Expected='input-submit-pending'; Message='继续'; Send=$false; TextQueued=$true },
    @{ Mode='submit-queued'; Expected='input-submit-pending'; Message='继续'; Send=$false; TextQueued=$true },
    @{ Mode='submit-no-ack'; Expected='input-submit-pending'; Message='继续'; Send=$false; TextQueued=$true; EnterQueued=$true },
    @{ Mode='clear-timeout'; Expected='input-clear-pending'; Message='继续'; Send=$false; Replace=$true; Clears=1 },
    @{ Mode='clear-busy'; Expected='input-clear-pending'; Message='继续'; Send=$false; Replace=$true; Clears=1 },
    @{ Mode='clear-redraw'; Expected='sent'; Message='继续'; Send=$true; Replace=$true; Clears=1 },
    @{ Mode='clear-cancel'; Expected='input-clear-pending'; Message='继续'; Send=$false; Replace=$true; Clears=1; CancelAfterClear=$true },
    @{ Mode='empty-caret-before'; Expected='input-unrecognized'; Message='继续'; Send=$false; Replace=$true },
    @{ Mode='empty'; Expected='sent'; Message='继续'; Send=$true; Repeat=$true },
    @{ Mode='empty'; Expected='console-changed'; Message='继续'; Send=$false; SignatureChanged=$true },
    @{ Mode='dialog'; Expected='dialog'; Message='继续'; Send=$false },
    @{ Mode='busy'; Expected='busy-screen'; Message='继续'; Send=$false },
    @{ Mode='title-busy'; Expected='title-busy'; Message='继续'; Send=$false },
    @{ Mode='title-unknown'; Expected='title-unknown'; Message='继续'; Send=$false },
    @{ Mode='unknown-input'; Expected='input-unrecognized'; Message='继续'; Send=$false },
    @{ Mode='empty'; Expected='title-read'; Message='继续'; Send=$false; Operation='title' },
    @{ Mode='unknown-input'; Expected='title-read'; Message='继续'; Send=$false; Operation='title' },
    @{ Mode='unknown-input'; Expected='window-read'; Message='继续'; Send=$false; Operation='window' },
    @{ Mode='empty'; Expected='sent'; Message='继续'; Send=$true; Force=$true },
    @{ Mode='draft'; Expected='sent'; Message='继续'; Send=$true; Force=$true; Clears=1 },
    @{ Mode='multiline'; Expected='sent'; Message='继续'; Send=$true; Force=$true; Clears=1 },
    @{ Mode='vim-normal-empty'; Expected='sent'; Message='继续'; Send=$true; Force=$true; ModeSwitches=1 },
    @{ Mode='vim-normal-draft'; Expected='sent'; Message='继续'; Send=$true; Force=$true; ModeSwitches=1; Clears=1 },
    @{ Mode='vim-normal-multiline'; Expected='sent'; Message='继续'; Send=$true; Force=$true; ModeSwitches=1; Clears=1 },
    @{ Mode='vim-normal-draft-clear-redraw'; Expected='sent'; Message='继续'; Send=$true; Force=$true; ModeSwitches=1; Clears=1 },
    @{ Mode='vim-normal-draft-clear-timeout'; Expected='input-clear-pending'; Message='继续'; Send=$false; Force=$true; ModeSwitches=1; Clears=1 },
    @{ Mode='vim-normal-draft-clear-cancel'; Expected='input-clear-pending'; Message='继续'; Send=$false; Force=$true; ModeSwitches=1; Clears=1; CancelAfterClear=$true },
    @{ Mode='vim-normal-draft-clear-busy'; Expected='input-clear-pending'; Message='继续'; Send=$false; Force=$true; ModeSwitches=1; Clears=1 },
    @{ Mode='vim-visual-draft-clear-dialog'; Expected='input-clear-pending'; Message='继续'; Send=$false; Force=$true; ModeSwitches=2; Clears=1 },
    @{ Mode='vim-visual-empty'; Expected='sent'; Message='继续'; Send=$true; Force=$true; ModeSwitches=2 },
    @{ Mode='vim-visual-draft'; Expected='sent'; Message='继续'; Send=$true; Force=$true; ModeSwitches=2; Clears=1 },
    @{ Mode='vim-visual-line-draft'; Expected='sent'; Message='继续'; Send=$true; Force=$true; ModeSwitches=2; Clears=1 },
    @{ Mode='vim-visual-block-draft'; Expected='sent'; Message='继续'; Send=$true; Force=$true; ModeSwitches=2; Clears=1 },
    @{ Mode='vim-visual-draft-clear-reset-normal'; Expected='sent'; Message='继续'; Send=$true; Force=$true; ModeSwitches=3; Clears=1 },
    @{ Mode='vim-visual-draft-clear-reset-visual'; Expected='sent'; Message='继续'; Send=$true; Force=$true; ModeSwitches=4; Clears=1 },
    @{ Mode='vim-normal-draft-clear-reset-visual'; Expected='sent'; Message='继续'; Send=$true; Force=$true; ModeSwitches=3; Clears=1 },
    @{ Mode='vim-insert-empty'; Expected='sent'; Message='继续'; Send=$true; Force=$true },
    @{ Mode='vim-insert-draft'; Expected='sent'; Message='继续'; Send=$true; Force=$true; Clears=1 },
    @{ Mode='vim-normal-draft'; Expected='editor-not-insert'; Message='继续'; Send=$false; Replace=$true },
    @{ Mode='vim-normal-draft'; Expected='ready'; Message='继续'; Send=$false; Force=$true; Operation='probe' },
    @{ Mode='vim-visual-draft'; Expected='ready'; Message='继续'; Send=$false; Force=$true; Operation='probe' },
    @{ Mode='vim-normal-switch-timeout'; Expected='input-mode-pending'; Message='继续'; Send=$false; Force=$true; ModeSwitches=1 },
    @{ Mode='vim-visual-switch-timeout'; Expected='input-mode-pending'; Message='继续'; Send=$false; Force=$true; ModeSwitches=1 },
    @{ Mode='vim-normal-switch-unlabeled'; Expected='input-mode-pending'; Message='继续'; Send=$false; Force=$true; ModeSwitches=1 },
    @{ Mode='vim-normal-switch-busy'; Expected='input-mode-pending'; Message='继续'; Send=$false; Force=$true; ModeSwitches=1 },
    @{ Mode='vim-visual-switch-dialog'; Expected='sent'; Message='继续'; Send=$true; Force=$true; ModeSwitches=2 },
    @{ Mode='vim-normal-switch-cancel'; Expected='input-mode-pending'; Message='继续'; Send=$false; Force=$true; ModeSwitches=1; CancelAfterMode=$true },
    @{ Mode='vim-normal-pending'; Expected='input-pending'; Message='继续'; Send=$false; Force=$true },
    @{ Mode='vim-normal-draft'; Expected='canceled'; Message='继续'; Send=$false; Force=$true; Canceled=$true },
    @{ Mode='dialog'; Expected='sent'; Message='继续'; Send=$true; Force=$true; Clears=1 },
    @{ Mode='historical-dialog'; Expected='sent'; Message='继续'; Send=$true },
    @{ Mode='unknown-input'; Expected='sent'; Message='继续'; Send=$true; Force=$true; Clears=1 },
    @{ Mode='unknown-input'; Expected='ready'; Message='继续'; Send=$false; Force=$true; Operation='probe' },
    @{ Mode='title-unknown'; Expected='sent'; Message='继续'; Send=$true; Force=$true },
    @{ Mode='menu'; Expected='sent'; Message='继续'; Send=$true; Force=$true; Clears=1 },
    @{ Mode='menu-stuck'; Expected='input-clear-pending'; Message='继续'; Send=$false; Force=$true; Clears=1 },
    @{ Mode='unknown-clear-cancel'; Expected='input-clear-pending'; Message='继续'; Send=$false; Force=$true; Clears=1; CancelAfterClear=$true },
    @{ Mode='unknown-clear-busy'; Expected='input-clear-pending'; Message='继续'; Send=$false; Force=$true; Clears=1 },
    @{ Mode='busy'; Expected='busy-screen'; Message='继续'; Send=$false; Force=$true },
    @{ Mode='empty'; Expected='canceled'; Message='继续'; Send=$false; Canceled=$true },
    @{ Mode='empty'; Expected='target-changed'; Message='继续'; Send=$false; Changed=$true },
    @{ Mode='empty'; Expected='sent'; Message='继续'; Send=$true; LegacyEvidence=$true },
    @{ Mode='empty'; Expected='helper-error'; Message='继续'; Send=$false; InvalidEvidence=$true }
)
if ($CaseFilter) { $cases = @($cases | Where-Object { $_.Mode -like $CaseFilter }); if ($cases.Count -eq 0) { throw 'No native fixture cases matched CaseFilter.' } }
foreach ($case in $cases) {
    $id = [guid]::NewGuid().ToString('N')
    $folder = Join-Path $obj $id
    New-Item -ItemType Directory -Path $folder | Out-Null
    $readyPath = Join-Path $folder 'ready.json'
    $resultPath = Join-Path $folder 'received.json'
    $requestPath = Join-Path $folder 'request.json'
    $responsePath = Join-Path $folder 'response.json'
    $markerPath = $responsePath + '.input-attempt'
    if ($case.InvalidEvidence) { $markerPath = Join-Path $folder 'wrong-evidence-name' }
    $stopName = 'Local\AutoContinue.Fixture.Stop.' + $id
    $cancelName = 'Local\AutoContinue.Cancel.' + $id
    $stop = New-Object System.Threading.EventWaitHandle($false, [System.Threading.EventResetMode]::ManualReset, $stopName)
    $cancel = New-Object System.Threading.EventWaitHandle([bool]$case.Canceled, [System.Threading.EventResetMode]::ManualReset, $cancelName)
    $fixture = $null
    $helper = $null
    try {
        $quotedArgs = '"{0}" "{1}" "{2}" "{3}"' -f $case.Mode, $readyPath, $resultPath, $stopName
        $fixture = Start-Process -FilePath $fixtureExe -ArgumentList $quotedArgs -WindowStyle Hidden -PassThru
        $until = [DateTime]::UtcNow.AddSeconds(8)
        while (-not (Test-Path -LiteralPath $readyPath)) {
            if ($fixture.HasExited -or [DateTime]::UtcNow -gt $until) { throw 'Fixture did not create its private console.' }
            Start-Sleep -Milliseconds 30
        }
        $ready = Read-FixtureJson $readyPath
        if (-not $ready.Isolated -or $ready.Pid -ne $fixture.Id) { throw 'Fixture identity validation failed.' }
        $fixture.Refresh()
        if ($fixture.Path -ne $fixtureExe) { throw 'Fixture executable path validation failed.' }
        $ticks = [long]$ready.StartTimeUtcTicks
        if ($case.Changed) { $ticks++ }
        $request = @{ Operation='send'; TargetPid=$fixture.Id; TargetStartTimeUtcTicks=$ticks; Message=$case.Message; RequireIdleTitle=$true; RequireVimInsert=$true; ReplaceExistingInput=[bool]$case.Replace; ForceReplaceInput=[bool]$case.Force; CancelEventName=$cancelName }
        if (-not $case.LegacyEvidence) { $request.InputAttemptMarkerPath = $markerPath }
        if ($case.Operation) { $request.Operation = $case.Operation }
        if ($case.Stage) { $request.PendingInputStage = $case.Stage }
        if ($case.SignatureChanged) { $request.ExpectedActivitySignature = ('0' * 64) }
        [IO.File]::WriteAllText($requestPath, ($request | ConvertTo-Json -Compress), (New-Object Text.UTF8Encoding($false)))
        $helperArguments = '"{0}" "{1}"' -f $requestPath,$responsePath
        if ($UseBuiltApp -or $AppPath) { $helperArguments = '--helper ' + $helperArguments }
        $helper = Start-Process -FilePath $helperExe -ArgumentList $helperArguments -WindowStyle Hidden -PassThru
        if ($case.CancelAfterClear -or $case.CancelAfterMode -or $case.CancelAfterText) {
            $marker = if ($case.CancelAfterText) { '.text' } elseif ($case.CancelAfterMode) { '.mode' } else { '.cleared' }
            $until = [DateTime]::UtcNow.AddSeconds(8)
            while (-not (Test-Path -LiteralPath ($resultPath + $marker))) {
                if ($helper.HasExited -or [DateTime]::UtcNow -gt $until) { throw 'Fixture did not receive the clear event before cancellation.' }
                Start-Sleep -Milliseconds 10
            }
            $cancel.Set() | Out-Null
        }
        # 与生产引擎的 helper 总时限一致，包含共享盘冷启动和分阶段提交等待。
        if (-not $helper.WaitForExit(15000)) { throw 'Fixture helper timed out.' }
        $response = Read-FixtureJson $responsePath
        $evidenceOk = Test-InputEvidence $markerPath (-not ($case.LegacyEvidence -or $case.InvalidEvidence)) (-not $case.LegacyEvidence -and $response.EventsWritten -gt 0)
        $priorEvents = 0
        if ($case.Recover) {
            if ($response.ReasonCode -ne 'input-submit-pending' -or $response.InputStage -ne 'enter') { throw 'Expected first Enter to remain pending.' }
            $priorEvents = [int]$response.EventsWritten
            $helper.Dispose()
            $recoveryRequestPath = Join-Path $folder 'recovery-request.json'
            $recoveryResponsePath = Join-Path $folder 'recovery-response.json'
            $recoveryMarkerPath = $recoveryResponsePath + '.input-attempt'
            $request.Operation = 'recover'
            $request.PendingInputStage = $response.InputStage
            $request.ExpectedActivitySignature = $response.ActivitySignature
            $request.InputAttemptMarkerPath = $recoveryMarkerPath
            [IO.File]::WriteAllText($recoveryRequestPath, ($request | ConvertTo-Json -Compress), (New-Object Text.UTF8Encoding($false)))
            $helperArguments = '"{0}" "{1}"' -f $recoveryRequestPath,$recoveryResponsePath
            if ($UseBuiltApp -or $AppPath) { $helperArguments = '--helper ' + $helperArguments }
            $helper = Start-Process -FilePath $helperExe -ArgumentList $helperArguments -WindowStyle Hidden -PassThru
            if (-not $helper.WaitForExit(15000)) { throw 'Recovery helper timed out.' }
            $response = Read-FixtureJson $recoveryResponsePath
            $evidenceOk = $evidenceOk -and (Test-InputEvidence $recoveryMarkerPath $true $true) -and $response.EventsWritten -eq 2
        }
        $duplicateOk = $true
        if ($case.Send) { Start-Sleep -Milliseconds 80 }
        if ($case.Repeat) {
            $helper.Dispose()
            # 新一轮请求保留上一轮证据，不复用 CreateNew 的 started/attempt 文件。
            $repeatRequestPath = Join-Path $folder 'repeat-request.json'
            $repeatResponsePath = Join-Path $folder 'repeat-response.json'
            $repeatMarkerPath = $repeatResponsePath + '.input-attempt'
            $request.InputAttemptMarkerPath = $repeatMarkerPath
            [IO.File]::WriteAllText($repeatRequestPath, ($request | ConvertTo-Json -Compress), (New-Object Text.UTF8Encoding($false)))
            $helperArguments = '"{0}" "{1}"' -f $repeatRequestPath,$repeatResponsePath
            if ($UseBuiltApp -or $AppPath) { $helperArguments = '--helper ' + $helperArguments }
            $helper = Start-Process -FilePath $helperExe -ArgumentList $helperArguments -WindowStyle Hidden -PassThru
            if (-not $helper.WaitForExit(15000)) { throw 'Repeated fixture helper timed out.' }
            $duplicate = Read-FixtureJson $repeatResponsePath
            $duplicateOk = $duplicate.ReasonCode -in @('title-busy', 'busy-screen') -and -not $duplicate.Sent -and $duplicate.EventsWritten -eq 0 -and (Test-InputEvidence $repeatMarkerPath $true $false)
        }
        $stop.Set() | Out-Null
        if (-not $fixture.WaitForExit(3000)) { throw 'Fixture process did not finish.' }
        $received = Read-FixtureJson $resultPath
        $ok = ($response.ReasonCode -eq $case.Expected) -and [string]::IsNullOrEmpty($received.Error) -and $received.Isolated -and $duplicateOk -and $evidenceOk -and $received.SelectedActions -eq 0 -and $received.ClearCount -eq [int]$case.Clears -and $received.ModeSwitchCount -eq [int]$case.ModeSwitches -and $response.ModeSwitchEvents -eq ([int]$case.ModeSwitches * 2) -and ($response.EventsWritten + $priorEvents) -eq $received.EventCount
        if ($case.Operation -eq 'title' -or $case.Operation -eq 'window') { $ok = $ok -and $response.Title -ceq '✳ AutoContinue fixture' -and -not $response.Readable -and -not $response.InputRecognized }
        if ($case.Operation -eq 'window') { $ok = $ok -and $response.ConsoleWindowHandle -ne 0 }
        if ($case.Send) {
            $expectedText = if ($case.ExistingText) { '' } else { $case.Message }
            $expectedEvents = $expectedText.Length * 2 + 2 + [int]$case.ExtraEnters * 2 + [int]$case.Clears * 2 + [int]$case.ModeSwitches * 2
            $ok = $ok -and $response.Sent -and $received.Text -ceq $expectedText -and $received.Submitted -ceq $case.Message -and $received.EnterCount -eq 1 -and $received.EventCount -eq $expectedEvents -and [bool]$response.ClearedExistingInput -eq ([int]$case.Clears -gt 0)
        } else {
            $ok = $ok -and -not $response.Sent -and $received.EnterCount -eq 0 -and $received.EventCount -eq ([int]$case.Clears * 2 + [int]$case.ModeSwitches * 2 + [int][bool]$case.TextQueued * $case.Message.Length * 2 + [int][bool]$case.EnterQueued * 2)
        }
        $label = '{0} {1} replace={2} force={3} -> {4}; native events={5}; expected={6}; evidence={7}' -f $(if($ok){'PASS'}else{'FAIL'}),$case.Mode,[bool]$case.Replace,[bool]$case.Force,$response.ReasonCode,$received.EventCount,$case.Expected,$evidenceOk
        $results.Add($label)
        if (-not $ok) {
            $results.Add(('DIAGNOSTIC stage={0}; detail={1}; textLength={2}; submittedLength={3}; enters={4}; duplicate={5}; responseEvents={6}; priorEvents={7}' -f $response.InputStage,$response.Detail,$received.Text.Length,$received.Submitted.Length,$received.EnterCount,$duplicateOk,$response.EventsWritten,$priorEvents))
            $results.Add(('DIAGNOSTIC fixture initial {0}' -f $ready.InputCells))
            $failures++
        }
    } catch {
        $results.Add('FAIL ' + $case.Mode + ': ' + $_.Exception.Message)
        $failures++
    } finally {
        $cancel.Set() | Out-Null
        $stop.Set() | Out-Null
        # Only fixture process objects launched above may be terminated.
        foreach ($process in @($helper,$fixture)) {
            if ($null -ne $process) {
                try { if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit(3000) | Out-Null } } catch { }
                $process.Dispose()
            }
        }
        $cancel.Dispose()
        $stop.Dispose()
    }
}
$results.Add(('TOTAL {0} | FAILURES {1} | BUILT_APP {2}' -f $cases.Count,$failures,[bool]$UseBuiltApp))
$log = Join-Path $obj 'native-fixture-results.txt'
[IO.File]::WriteAllLines($log, $results, (New-Object Text.UTF8Encoding($false)))
$results | ForEach-Object { Write-Host $_ }
if ($failures -gt 0) { exit 1 }
} finally {
    # This unique directory contains only binaries/configuration created by this
    # run. Check its resolved boundary before deleting; preserve historical obj.
    $resolved = [IO.Path]::GetFullPath($obj)
    $boundary = [IO.Path]::GetFullPath($objParent).TrimEnd('\') + '\'
    if ($resolved.StartsWith($boundary, [StringComparison]::OrdinalIgnoreCase) -and
        (Split-Path -Leaf $resolved) -match '^ConsoleFixture-[0-9a-f]{32}$' -and (Test-Path -LiteralPath $resolved)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
