#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$PlanPath,
    [Parameter(Mandatory=$true)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_-]{0,47}$')][string]$Label
)

$ErrorActionPreference = 'Stop'
$maximumFileBytes = 16777216
$maximumLines = 50000
$maximumEvidenceItems = 128

function Get-Field($Value, [string]$Name) {
    if ($null -eq $Value) { return $null }
    $property = $Value.PSObject.Properties[$Name]
    if ($null -ne $property) { return ,$property.Value }
    return $null
}

function Get-MessageText($Content) {
    if ($Content -is [string]) { return [pscustomobject]@{ Text=$Content; TextOnly=$true } }
    $text = New-Object Text.StringBuilder
    $textOnly = $true
    if ($null -eq $Content -or $Content -isnot [Array] -or $Content.Count -eq 0) { $textOnly = $false }
    foreach ($block in $Content) {
        $value = Get-Field $block 'text'
        if ((Get-Field $block 'type') -ceq 'text' -and $value -is [string]) { [void]$text.Append($value) }
        else { $textOnly = $false }
    }
    return [pscustomobject]@{ Text=$text.ToString(); TextOnly=$textOnly }
}

function Get-PlannedFiles([string]$ProjectsRoot, $Sessions) {
    $matches = @{}
    foreach ($session in $Sessions) { $matches[$session.SessionId] = New-Object 'System.Collections.Generic.List[string]' }
    if (-not (Test-Path -LiteralPath $ProjectsRoot -PathType Container)) {
        return [pscustomobject]@{ State='projects-root-missing'; Matches=$matches; Directories=0; Entries=0; Error=$null }
    }
    $stack = New-Object 'System.Collections.Generic.Stack[string]'
    $stack.Push($ProjectsRoot)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $directories = 0; $entries = 0
    try {
        while ($stack.Count -gt 0) {
            $directory = $stack.Pop()
            if (++$directories -gt 4096 -or $watch.ElapsedMilliseconds -gt 10000) { throw 'discovery-limit' }
            $info = Get-Item -LiteralPath $directory -Force
            if (($info.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'discovery-reparse-point' }
            foreach ($item in $info.EnumerateFileSystemInfos()) {
                if (++$entries -gt 250000 -or $watch.ElapsedMilliseconds -gt 10000) { throw 'discovery-limit' }
                if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'discovery-reparse-point' }
                if (($item.Attributes -band [IO.FileAttributes]::Directory) -ne 0) { $stack.Push($item.FullName); continue }
                foreach ($session in $Sessions) {
                    if ([string]::Equals($item.Name, $session.SessionId + '.jsonl', [StringComparison]::OrdinalIgnoreCase)) {
                        $matches[$session.SessionId].Add($item.FullName)
                    }
                }
            }
        }
        foreach ($session in $Sessions) {
            if ($matches[$session.SessionId].Count -gt 1) {
                return [pscustomobject]@{ State='multiple-matches'; Matches=$matches; Directories=$directories; Entries=$entries; Error='More than one file matches a planned SessionId.' }
            }
        }
        return [pscustomobject]@{ State='complete'; Matches=$matches; Directories=$directories; Entries=$entries; Error=$null }
    }
    catch {
        $code = $_.Exception.Message
        if ($code -notin @('discovery-limit','discovery-reparse-point')) { $code = 'discovery-read-error' }
        return [pscustomobject]@{ State=$code; Matches=$matches; Directories=$directories; Entries=$entries; Error=$code }
    }
}

function Read-PlannedSession($Session, [string]$Path) {
    $counts = [ordered]@{ UserMessageCount=0; AssistantMessageCount=0; UserReadyMarkerOccurrences=0; UserReceiptMarkerOccurrences=0; UserExactContinueCount=0; AssistantReadyMarkerOccurrences=0; AssistantReceiptMarkerOccurrences=0; AssistantExactContinueCount=0 }
    $errors = New-Object 'System.Collections.Generic.List[string]'
    $evidence = New-Object 'System.Collections.Generic.List[object]'
    $users = New-Object 'System.Collections.Generic.List[object]'
    $result = [ordered]@{ Label=$Session.Label; SessionId=$Session.SessionId; Path=$Path; State='missing'; Complete=$false; Counts=$null; ObservedCompletePrefixCounts=$null; CompleteJsonRecords=0; VerifiedSessionIdRecords=0; MissingMessageSessionIdRecords=0; FirstMessageTimestampUtc=$null; LastMessageTimestampUtc=$null; BytesRead=0; SHA256=$null; FileEndedWithNewline=$null; ChangedDuringRead=$false; FileLastWriteTimeUtc=$null; EvidenceTruncated=$false; UserMessageIndex=@(); Evidence=@(); Errors=@() }
    if ([string]::IsNullOrEmpty($Path)) { return [pscustomobject]$result }
    $stream = $null
    try {
        $before = Get-Item -LiteralPath $Path -Force
        if (($before.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'source-reparse-point' }
        $beforeWrite = $before.LastWriteTimeUtc
        $beforeCreation = $before.CreationTimeUtc
        $stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
        $length = $stream.Length
        if ($length -gt $maximumFileBytes) { throw 'file-size-limit' }
        if ($length -eq 0) { throw 'empty-file' }
        $bytes = New-Object byte[] ([int]$length)
        $offset = 0
        while ($offset -lt $bytes.Length) {
            $read = $stream.Read($bytes, $offset, $bytes.Length - $offset)
            if ($read -eq 0) { throw 'short-read' }
            $offset += $read
        }
        $result.BytesRead = $offset
        $afterLength = $stream.Length
        $stream.Dispose(); $stream = $null
        $after = Get-Item -LiteralPath $Path -Force
        $result.FileLastWriteTimeUtc = $after.LastWriteTimeUtc.ToString('o')
        $result.ChangedDuringRead = $afterLength -ne $length -or $after.Length -ne $length -or $beforeWrite -ne $after.LastWriteTimeUtc -or $beforeCreation -ne $after.CreationTimeUtc
        if ($result.ChangedDuringRead) { $errors.Add('changed-during-read') }
        $hash = [Security.Cryptography.SHA256]::Create()
        try { $result.SHA256 = [BitConverter]::ToString($hash.ComputeHash($bytes)).Replace('-','') } finally { $hash.Dispose() }
        $result.FileEndedWithNewline = $bytes[$bytes.Length - 1] -eq 10
        $completeLength = $bytes.Length
        if (-not $result.FileEndedWithNewline) {
            $errors.Add('incomplete-final-line')
            $completeLength = 0
            for ($i=$bytes.Length - 1; $i -ge 0; $i--) { if ($bytes[$i] -eq 10) { $completeLength = $i + 1; break } }
        }
        $utf8 = New-Object Text.UTF8Encoding($false, $true)
        $text = $utf8.GetString($bytes, 0, $completeLength).TrimStart([char]0xFEFF)
        $lines = $text.Split([char]10)
        if ($lines.Count -gt $maximumLines + 1) { throw 'line-count-limit' }
        for ($i=0; $i -lt $lines.Count; $i++) {
            $line = $lines[$i].TrimEnd([char]13)
            if ([string]::IsNullOrWhiteSpace($line)) { continue }
            try { $record = ConvertFrom-Json -InputObject $line -ErrorAction Stop }
            catch { $errors.Add('invalid-json-line-' + ($i+1)); break }
            if ($null -eq $record -or $record -is [Array] -or $record -isnot [pscustomobject]) { $errors.Add('invalid-record-line-' + ($i+1)); break }
            $result.CompleteJsonRecords++
            $sessionId = Get-Field $record 'sessionId'
            if ($null -ne $sessionId) {
                if ($sessionId -isnot [string] -or -not [string]::Equals($sessionId, $Session.SessionId, [StringComparison]::OrdinalIgnoreCase)) { $errors.Add('session-id-mismatch-line-' + ($i+1)); break }
                $result.VerifiedSessionIdRecords++
            }
            $role = Get-Field $record 'type'
            if ($role -notin @('user','assistant')) { continue }
            if ($null -eq $sessionId) { $result.MissingMessageSessionIdRecords++; $errors.Add('message-session-id-missing-line-' + ($i+1)); break }
            $message = Get-Field $record 'message'
            if ($null -eq $message -or (Get-Field $message 'role') -cne $role) { $errors.Add('message-role-mismatch-line-' + ($i+1)); break }
            $content = Get-MessageText (Get-Field $message 'content')
            $readyCount = [regex]::Matches($content.Text, [regex]::Escape($Session.ReadyMarker)).Count
            $receiptCount = [regex]::Matches($content.Text, [regex]::Escape($Session.ReceiptMarker)).Count
            $exact = $content.TextOnly -and $content.Text -ceq '继续'
            $prefix = if ($role -ceq 'user') { 'User' } else { 'Assistant' }
            $counts[$prefix + 'MessageCount']++
            $counts[$prefix + 'ReadyMarkerOccurrences'] += $readyCount
            $counts[$prefix + 'ReceiptMarkerOccurrences'] += $receiptCount
            if ($exact) { $counts[$prefix + 'ExactContinueCount']++ }
            $timestamp = $null; $parsedTimestamp = [DateTimeOffset]::MinValue
            if ([DateTimeOffset]::TryParse([string](Get-Field $record 'timestamp'), [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::AssumeUniversal, [ref]$parsedTimestamp)) {
                $timestamp = $parsedTimestamp.UtcDateTime.ToString('o')
                if ($null -eq $result.FirstMessageTimestampUtc -or [string]::CompareOrdinal($timestamp,$result.FirstMessageTimestampUtc) -lt 0) { $result.FirstMessageTimestampUtc = $timestamp }
                if ($null -eq $result.LastMessageTimestampUtc -or [string]::CompareOrdinal($timestamp,$result.LastMessageTimestampUtc) -gt 0) { $result.LastMessageTimestampUtc = $timestamp }
            }
            $uuid = $null; $parsedUuid = [guid]::Empty
            if ([guid]::TryParseExact([string](Get-Field $record 'uuid'),'D',[ref]$parsedUuid)) { $uuid = $parsedUuid.ToString('D') }
            if ($role -ceq 'user') {
                if ($users.Count -lt $maximumEvidenceItems) { $users.Add([pscustomobject]@{ Line=($i+1); TimestampUtc=$timestamp; Uuid=$uuid; ExactContinue=$exact; TextOnly=$content.TextOnly }) }
                else { $result.EvidenceTruncated = $true }
            }
            if ($readyCount -gt 0 -or $receiptCount -gt 0 -or $exact) {
                $fragments = New-Object 'System.Collections.Generic.List[string]'
                if ($readyCount -gt 0) { $fragments.Add($Session.ReadyMarker) }
                if ($receiptCount -gt 0) { $fragments.Add($Session.ReceiptMarker) }
                if ($exact) { $fragments.Add('继续') }
                if ($evidence.Count -lt $maximumEvidenceItems) {
                    $evidence.Add([pscustomobject][ordered]@{ Line=($i+1); Role=$role; TimestampUtc=$timestamp; Uuid=$uuid; SafeFragments=$fragments.ToArray(); ReadyMarkerOccurrences=$readyCount; ReceiptMarkerOccurrences=$receiptCount; ExactContinue=$exact; TextOnly=$content.TextOnly; TextLength=$content.Text.Length })
                } else { $result.EvidenceTruncated = $true }
            }
        }
        if ($counts.UserMessageCount + $counts.AssistantMessageCount -eq 0) { $errors.Add('no-verified-session-messages') }
        $result.ObservedCompletePrefixCounts = [pscustomobject]$counts
        $result.Complete = $errors.Count -eq 0
        $result.State = if ($result.Complete) { 'complete' } else { $errors[0] }
        if ($result.Complete) { $result.Counts = [pscustomobject]$counts }
    }
    catch {
        $code = $_.Exception.Message
        if ($code -notin @('source-reparse-point','file-size-limit','empty-file','short-read','line-count-limit')) { $code = 'read-or-decode-error' }
        $errors.Add($code); $result.State = $code; $result.Complete = $false; $result.Counts = $null
    }
    finally { if ($null -ne $stream) { $stream.Dispose() } }
    $result.Evidence = $evidence.ToArray(); $result.UserMessageIndex = $users.ToArray(); $result.Errors = $errors.ToArray()
    return [pscustomobject]$result
}

$planFile = (Resolve-Path -LiteralPath $PlanPath).ProviderPath
$planItem = Get-Item -LiteralPath $planFile -Force
if ($planItem.PSIsContainer -or $planItem.Length -gt 1048576 -or ($planItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Invalid plan file.' }
$plan = Get-Content -LiteralPath $planFile -Raw -Encoding UTF8 | ConvertFrom-Json
$runDirectory = (Resolve-Path -LiteralPath ([string]$plan.RunDirectory)).ProviderPath
if ($runDirectory -ne (Split-Path -Parent $planFile) -or -not (Test-Path -LiteralPath $runDirectory -PathType Container)) { throw 'RunDirectory must be the existing directory containing the plan.' }
$sessions = $plan.Sessions
if ($sessions -isnot [Array] -or $sessions.Count -ne 2) { throw 'The plan must name exactly two sessions.' }
$ids = New-Object 'System.Collections.Generic.HashSet[string]'
foreach ($session in $sessions) {
    $id = [guid]::Empty
    if (-not [guid]::TryParseExact([string]$session.SessionId,'D',[ref]$id) -or -not $ids.Add($id.ToString('D'))) { throw 'SessionId must contain two distinct GUIDs.' }
    $session.SessionId = $id.ToString('D')
    if ([string]$session.Label -notmatch '^[A-Za-z0-9][A-Za-z0-9_-]{0,15}$') { throw 'Invalid planned session label.' }
    foreach ($name in @('ReadyMarker','ReceiptMarker')) { if ([string]$session.$name -notmatch '^[A-Za-z0-9_]{1,128}$') { throw 'Invalid known test marker.' } }
}
if ([string]::IsNullOrWhiteSpace($env:USERPROFILE)) { throw 'USERPROFILE is missing.' }
$projectsRoot = [IO.Path]::GetFullPath((Join-Path $env:USERPROFILE '.claude\projects'))
$outputPath = [IO.Path]::GetFullPath((Join-Path $runDirectory ('evidence-' + $Label + '.json')))
if ([IO.Path]::GetDirectoryName($outputPath) -ne $runDirectory -or (Test-Path -LiteralPath $outputPath)) { throw 'Snapshot path is outside RunDirectory or this label already has a snapshot.' }
$discovery = Get-PlannedFiles $projectsRoot $sessions
$snapshots = New-Object 'System.Collections.Generic.List[object]'
foreach ($session in $sessions) {
    $paths = $discovery.Matches[$session.SessionId]
    if ($discovery.State -in @('complete','projects-root-missing')) {
        $path = if ($paths.Count -eq 1) { $paths[0] } else { $null }
        if ($null -ne $path -and -not $path.StartsWith($projectsRoot + '\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Matched source is outside the planned projects root.' }
        $snapshot = Read-PlannedSession $session $path
    } else {
        $snapshot = [pscustomobject]@{ Label=$session.Label; SessionId=$session.SessionId; Path=$null; State=$discovery.State; Complete=$false; Counts=$null; ObservedCompletePrefixCounts=$null; CandidatePaths=$paths.ToArray() }
    }
    $snapshots.Add($snapshot)
}
$allComplete = @($snapshots | Where-Object { -not $_.Complete }).Count -eq 0
$report = [pscustomobject][ordered]@{
    SchemaVersion=1; CapturedAtUtc=[DateTime]::UtcNow.ToString('o'); Label=$Label; Complete=$allComplete
    PlanPath=$planFile; RunDirectory=$runDirectory; SnapshotPath=$outputPath; ProjectsRoot=$projectsRoot
    Discovery=[pscustomobject]@{ State=$discovery.State; Directories=$discovery.Directories; Entries=$discovery.Entries; Error=$discovery.Error }
    Limits=[pscustomobject]@{ MaximumSourceBytes=$maximumFileBytes; MaximumCompleteLines=$maximumLines; MaximumEvidenceItemsPerSession=$maximumEvidenceItems; DiscoveryMilliseconds=10000; DiscoveryDirectories=4096; DiscoveryEntries=250000 }
    CountSemantics='Counts are JSONL user/assistant message records, not inferred sends. UserMessageCount includes tool-result user records, but only text/string blocks contribute marker matches. ExactContinue requires all-text content equal to the two characters without trimming. Only complete verified snapshots have authoritative Counts; prefix counts are provisional.'
    FragmentPolicy='Only planned ReadyMarker/ReceiptMarker literals and exact continue text are exported. No surrounding message text, thinking, tool inputs/results, credentials or unrelated log bodies are copied.'
    Sessions=$snapshots.ToArray()
}
$json = $report | ConvertTo-Json -Depth 12
$outputStream = [IO.File]::Open($outputPath,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
try {
    $encoding = New-Object Text.UTF8Encoding($true)
    $preamble = $encoding.GetPreamble(); $bytes = $encoding.GetBytes($json + [Environment]::NewLine)
    $outputStream.Write($preamble,0,$preamble.Length); $outputStream.Write($bytes,0,$bytes.Length)
} finally { $outputStream.Dispose() }
[pscustomobject][ordered]@{ SnapshotPath=$outputPath; Complete=$allComplete; DiscoveryState=$discovery.State; Sessions=@($snapshots | Select-Object Label,SessionId,Path,State,Complete,Counts,ObservedCompletePrefixCounts) } | ConvertTo-Json -Depth 7 -Compress
if ($discovery.State -notin @('complete','projects-root-missing')) { exit 3 }
if (-not $allComplete) { exit 2 }
