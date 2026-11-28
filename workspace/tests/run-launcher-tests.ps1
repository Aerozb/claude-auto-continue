#requires -Version 5.1
[CmdletBinding()]
param([switch]$UseBuiltLauncher, [string]$LauncherPath, [string]$ReportDirectory)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$workspaceRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot)).TrimEnd('\')
$projectRoot = [IO.Path]::GetFullPath((Split-Path -Parent $workspaceRoot)).TrimEnd('\')
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$runRoot = Join-Path $tempRoot ('AutoContinue-LauncherTests-' + [guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $runRoot) { throw 'Fresh private launcher-test directory already exists.' }
$externalReport = -not [String]::IsNullOrWhiteSpace($ReportDirectory)
if ($externalReport) { $reportDirectory = [IO.Path]::GetFullPath($ReportDirectory) }
else { $reportDirectory = Join-Path $runRoot 'reports' }
$reportPath = Join-Path $reportDirectory 'launcher-results.json'
$textReportPath = Join-Path $reportDirectory 'launcher-results.txt'
$encoding = New-Object Text.UTF8Encoding($false)
$startedUtc = [DateTime]::UtcNow
$savedTemp = $env:TEMP
$savedTmp = $env:TMP
$failure = $null
$result = $null
$productionBefore = @()
foreach ($relative in @('AutoContinue.exe', 'app\AutoContinue.exe', 'app\AutoContinue.exe.config')) {
    $path = Join-Path $projectRoot $relative
    if (Test-Path -LiteralPath $path -PathType Leaf) { $productionBefore += [pscustomobject]@{ Path = $path; SHA256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash } }
}
try {
    New-Item -ItemType Directory -Path $runRoot | Out-Null
    New-Item -ItemType Directory -Path $reportDirectory -Force | Out-Null
    $scratch = Join-Path $runRoot 'tmp'
    New-Item -ItemType Directory -Path $scratch | Out-Null
    $env:TEMP = $scratch
    $env:TMP = $scratch
    $initial = [ordered]@{ Scope = 'private local launcher fixtures; no production GUI or real Claude'; Passed = $false; Status = 'Running'; StartedUtc = $startedUtc.ToString('o'); PrivateRunRoot = $runRoot }
    [IO.File]::WriteAllText($reportPath, ($initial | ConvertTo-Json -Depth 5), $encoding)
    [IO.File]::WriteAllText($textReportPath, "Launcher fixture run started; results pending.`r`n", $encoding)
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) { $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
    if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) { throw '.NET Framework C# compiler not found.' }
    $launcher = Join-Path $runRoot 'LauncherTemplate.exe'
    if (-not [String]::IsNullOrWhiteSpace($LauncherPath)) {
        $builtLauncher = [IO.Path]::GetFullPath($LauncherPath)
        if (-not (Test-Path -LiteralPath $builtLauncher -PathType Leaf)) { throw 'Specified -LauncherPath does not exist.' }
        Copy-Item -LiteralPath $builtLauncher -Destination $launcher
    }
    elseif ($UseBuiltLauncher) {
        $builtLauncher = Join-Path $projectRoot 'AutoContinue.exe'
        if (-not (Test-Path -LiteralPath $builtLauncher -PathType Leaf)) { throw 'Build the root launcher first, or omit -UseBuiltLauncher.' }
        Copy-Item -LiteralPath $builtLauncher -Destination $launcher
    }
    else {
        $source = Join-Path $workspaceRoot 'src\launcher\Launcher.cs'
        $icon = Join-Path $workspaceRoot 'src\AutoContinue.ico'
        $manifest = Join-Path $workspaceRoot 'src\app.manifest'
        & $compiler /nologo /utf8output /codepage:65001 /langversion:5 /optimize+ /warn:4 /target:winexe /platform:anycpu /main:AutoContinueLauncher.Program "/out:$launcher" "/win32icon:$icon" "/win32manifest:$manifest" "/resource:$icon,AutoContinue.ico" /reference:System.dll /reference:System.Windows.Forms.dll $source
        if ($LASTEXITCODE -ne 0) { throw 'Private launcher compilation failed.' }
    }
    $fixture = Join-Path $runRoot 'FixtureTemplate.exe'
    & $compiler /nologo /utf8output /codepage:65001 /langversion:5 /optimize+ /warn:4 /target:exe /platform:anycpu /main:LauncherFixture "/out:$fixture" /reference:System.dll /reference:System.Web.Extensions.dll (Join-Path $PSScriptRoot 'launcher\LauncherFixture.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Private launcher fixture compilation failed.' }
    $runner = Join-Path $runRoot 'Launcher.Tests.exe'
    & $compiler /nologo /utf8output /codepage:65001 /langversion:5 /optimize+ /warn:4 /target:exe /platform:anycpu /main:LauncherTests "/out:$runner" /reference:System.dll /reference:System.Core.dll /reference:System.Web.Extensions.dll (Join-Path $PSScriptRoot 'launcher\LauncherTests.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Launcher test harness compilation failed.' }
    & $runner $launcher $fixture $runRoot $reportDirectory
    if ($LASTEXITCODE -ne 0) { throw 'Launcher fixtures reported a failure; see printed fixture output.' }
}
catch { $failure = $_ }
finally {
    $env:TEMP = $savedTemp
    $env:TMP = $savedTmp
    try {
        $productionChecks = @()
        foreach ($entry in $productionBefore) {
            $exists = Test-Path -LiteralPath $entry.Path -PathType Leaf
            $after = if ($exists) { (Get-FileHash -LiteralPath $entry.Path -Algorithm SHA256).Hash } else { $null }
            $productionChecks += [pscustomobject]@{ Path = $entry.Path; BeforeSHA256 = $entry.SHA256; AfterSHA256 = $after; Unchanged = ($entry.SHA256 -eq $after) }
        }
        $changed = @($productionChecks | Where-Object { -not $_.Unchanged })
        $boundary = $runRoot.TrimEnd('\') + '\'
        $remaining = @(Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($boundary, [StringComparison]::OrdinalIgnoreCase) } | Select-Object ProcessId, Name, ExecutablePath)
        foreach ($process in $remaining) { try { Stop-Process -Id $process.ProcessId -Force -ErrorAction Stop } catch { } }
        if (Test-Path -LiteralPath $reportPath) { $result = Get-Content -LiteralPath $reportPath -Raw -Encoding UTF8 | ConvertFrom-Json }
        else { $result = [pscustomobject]@{ Passed = $false } }
        $result | Add-Member -NotePropertyName UseBuiltLauncher -NotePropertyValue ([bool]$UseBuiltLauncher) -Force
        $result | Add-Member -NotePropertyName ProductionFileChecks -NotePropertyValue $productionChecks -Force
        $result | Add-Member -NotePropertyName RemainingPrivateProcesses -NotePropertyValue $remaining -Force
        $result | Add-Member -NotePropertyName CompletedUtc -NotePropertyValue ([DateTime]::UtcNow.ToString('o')) -Force
        $message = $null
        if ($null -ne $failure) { $message = $failure.Exception.Message }
        elseif ($changed.Count -ne 0) { $message = 'Production file integrity changed during launcher test.' }
        elseif ($remaining.Count -ne 0) { $message = 'Private fixture process required cleanup after test completion.' }
        elseif (-not $result.Passed) { $message = 'Launcher fixtures reported failed checks.' }
        if ($null -ne $message) {
            $result | Add-Member -NotePropertyName Passed -NotePropertyValue $false -Force
            $result | Add-Member -NotePropertyName ScriptError -NotePropertyValue $message -Force
        }
        $result | Add-Member -NotePropertyName ScratchRetained -NotePropertyValue $false -Force
        $result | Add-Member -NotePropertyName Status -NotePropertyValue $(if ($result.Passed) { 'Passed' } else { 'Failed' }) -Force
        if ($externalReport) {
            [IO.File]::WriteAllText($reportPath, ($result | ConvertTo-Json -Depth 10), $encoding)
            if ($null -ne $message) { [IO.File]::AppendAllText($textReportPath, ('FAIL script verification: ' + $message + "`r`n"), $encoding) }
            Write-Host "Launcher fixture report: $reportPath"
        }
        Write-Host ('Launcher script verification: Passed=' + $result.Passed + '; productionChanged=' + $changed.Count + '; remainingOwned=' + $remaining.Count)
    }
    finally {
        $full = [IO.Path]::GetFullPath($runRoot).TrimEnd('\')
        if ([IO.Path]::GetDirectoryName($full) -ne $tempRoot -or -not [IO.Path]::GetFileName($full).StartsWith('AutoContinue-LauncherTests-')) { throw 'Launcher cleanup boundary mismatch.' }
        if (Test-Path -LiteralPath $full) { [IO.Directory]::Delete($full, $true) }
        Write-Host 'Cleaned local launcher fixture directory and default temporary reports.'
    }
}
if ($null -ne $failure) { throw $failure }
if ($null -eq $result -or -not $result.Passed) { throw $result.ScriptError }