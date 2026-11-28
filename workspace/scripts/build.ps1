#requires -Version 5.1
[CmdletBinding()]
param([switch]$Test, [switch]$Package, [switch]$NoPublish)
$ErrorActionPreference = 'Stop'
if ($NoPublish -and $Package) { throw '-NoPublish and -Package are mutually exclusive.' }

function Get-PublicationHash {
    param([byte[]]$Bytes)
    $hash = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($hash.ComputeHash($Bytes)).Replace('-', '') }
    finally { $hash.Dispose() }
}

function Read-PublicationBytes {
    param([IO.FileStream]$Stream)
    $memory = New-Object IO.MemoryStream
    try {
        $Stream.Position = 0
        $Stream.CopyTo($memory)
        return ,$memory.ToArray()
    }
    finally { $memory.Dispose() }
}

function Write-PublicationBytes {
    param([IO.FileStream]$Stream, [byte[]]$Bytes)
    $Stream.Position = 0
    $Stream.Write($Bytes, 0, $Bytes.Length)
    $Stream.SetLength($Bytes.Length)
    $Stream.Flush($true)
    if ((Get-PublicationHash (Read-PublicationBytes $Stream)) -cne (Get-PublicationHash $Bytes)) {
        throw 'Publication content verification failed.'
    }
}

function Remove-PublicationCreatedFile {
    param([string]$Path)
    # 只清理本次 CreateNew 得到且仍为空的占位文件，不删除原有交付文件。
    if ([IO.File]::Exists($Path)) {
        if ([IO.File]::ReadAllBytes($Path).Length -ne 0) { throw "Created publication placeholder changed: $Path" }
        [IO.File]::Delete($Path)
    }
}

function Invoke-FilePublication {
    param(
        [Parameter(Mandatory = $true)][object[]]$Files,
        [ValidateRange(0, 60000)][int]$RetryMilliseconds = 8000,
        [string]$RecoveryRoot = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'AutoContinue\publish-recovery')
    )
    if ($Files.Count -eq 0) { throw 'Publication requires at least one file.' }
    $entries = @()
    $destinations = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $Files) {
        $source = [IO.Path]::GetFullPath($file.Source)
        $destination = [IO.Path]::GetFullPath($file.Destination)
        if (-not $destinations.Add($destination)) { throw "Duplicate publication target: $destination" }
        $bytes = [IO.File]::ReadAllBytes($source)
        $entries += [pscustomobject]@{ Source = $source; Destination = $destination; Bytes = $bytes; Hash = (Get-PublicationHash $bytes); Stream = $null; Existed = $false; Created = $false; Changed = $false; Original = $null }
    }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        try {
            # 全部原文件先用 Open 独占打开并持锁；最后一个文件被占用时，前面的文件仍不变。
            # HGFS 的跨主机锁语义取决于宿主实现；构建者仍需避免跨机同时发布。
            foreach ($entry in $entries) {
                $entry.Existed = [IO.File]::Exists($entry.Destination)
                if ($entry.Existed) {
                    $entry.Stream = [IO.File]::Open($entry.Destination, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
                }
            }
            foreach ($entry in $entries) {
                if (-not $entry.Existed) {
                    $entry.Stream = [IO.File]::Open($entry.Destination, [IO.FileMode]::CreateNew, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
                    $entry.Created = $true
                }
            }
            break
        }
        catch {
            $preflightError = $_.Exception.Message
            foreach ($entry in $entries) { if ($null -ne $entry.Stream) { $entry.Stream.Dispose(); $entry.Stream = $null } }
            foreach ($entry in $entries) { if ($entry.Created) { Remove-PublicationCreatedFile $entry.Destination; $entry.Created = $false } }
            if ($watch.ElapsedMilliseconds -ge $RetryMilliseconds) {
                throw "Publication preflight failed after $($watch.ElapsedMilliseconds) ms; original files unchanged. $preflightError"
            }
            Start-Sleep -Milliseconds ([Math]::Max(1, [Math]::Min(250, $RetryMilliseconds - [int]$watch.ElapsedMilliseconds)))
        }
    }
    $backupDirectory = $null
    $publicationError = $null
    $rollbackErrors = @()
    $success = $false
    try {
        # 持锁后才读取原字节；持久备份在 build staging 之外，进程异常退出时仍可恢复。
        foreach ($entry in $entries) { $entry.Original = Read-PublicationBytes $entry.Stream }
        $recoveryParent = [IO.Path]::GetFullPath($RecoveryRoot).TrimEnd('\')
        $backupDirectory = Join-Path $recoveryParent ('publish-' + [guid]::NewGuid().ToString('N'))
        [IO.Directory]::CreateDirectory($backupDirectory) | Out-Null
        $manifest = @()
        for ($index = 0; $index -lt $entries.Count; $index++) {
            $entry = $entries[$index]
            $backupName = ('{0:D2}.bin' -f $index)
            $originalHash = Get-PublicationHash $entry.Original
            $backupPath = Join-Path $backupDirectory $backupName
            [IO.File]::WriteAllBytes($backupPath, $entry.Original)
            if ((Get-PublicationHash ([IO.File]::ReadAllBytes($backupPath))) -cne $originalHash) { throw 'Publication backup verification failed.' }
            $manifest += [pscustomobject]@{ Destination = $entry.Destination; Existed = $entry.Existed; Backup = $backupName; OriginalSHA256 = $originalHash; PublishedSHA256 = $entry.Hash }
        }
        [IO.File]::WriteAllText((Join-Path $backupDirectory 'manifest.json'), ($manifest | ConvertTo-Json -Depth 4), (New-Object Text.UTF8Encoding($false)))
        foreach ($entry in $entries) {
            $entry.Changed = $true
            Write-PublicationBytes $entry.Stream $entry.Bytes
        }
        $success = $true
    }
    catch {
        $publicationError = $_.Exception.Message
        for ($index = $entries.Count - 1; $index -ge 0; $index--) {
            $entry = $entries[$index]
            if ($entry.Changed) {
                try { Write-PublicationBytes $entry.Stream $entry.Original }
                catch { $rollbackErrors += "$($entry.Destination): $($_.Exception.Message)" }
            }
        }
    }
    finally {
        foreach ($entry in $entries) { if ($null -ne $entry.Stream) { $entry.Stream.Dispose(); $entry.Stream = $null } }
    }
    if (-not $success) {
        foreach ($entry in $entries) {
            if ($entry.Created) {
                try { Remove-PublicationCreatedFile $entry.Destination }
                catch { $rollbackErrors += $_.Exception.Message }
            }
        }
    }
    if ($rollbackErrors.Count -gt 0) {
        throw "Publication failed: $publicationError Rollback incomplete: $($rollbackErrors -join '; ') Recovery backup retained: $backupDirectory"
    }
    if ($null -ne $backupDirectory -and [IO.Directory]::Exists($backupDirectory)) {
        $backupFull = [IO.Path]::GetFullPath($backupDirectory).TrimEnd('\')
        if ([IO.Path]::GetDirectoryName($backupFull) -ne $recoveryParent -or -not [IO.Path]::GetFileName($backupFull).StartsWith('publish-')) { throw 'Publication backup cleanup boundary mismatch.' }
        try { [IO.Directory]::Delete($backupFull, $true) }
        catch { Write-Warning "Publication recovery backup retained after cleanup error: $backupFull. $($_.Exception.Message)" }
    }
    if (-not $success) { throw "Publication failed; original files restored. $publicationError" }
}

$workspace = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$root = [IO.Path]::GetFullPath((Split-Path -Parent $workspace))
$appDirectory = Join-Path $root 'app'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path -LiteralPath $compiler)) { throw '.NET Framework 4.x compiler is required.' }
# HGFS 只保存可分发文件；编译、测试、临时报告全部位于当前机器的新 GUID 目录。
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$stage = Join-Path $tempRoot ('AutoContinue-Build-' + [guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $stage) { throw 'Fresh build staging directory already exists.' }
New-Item -ItemType Directory -Path $stage | Out-Null
$savedTemp = $env:TEMP
$savedTmp = $env:TMP
try {
    $localApp = Join-Path $stage 'app'
    $reports = Join-Path $stage 'reports'
    foreach ($directory in @($localApp, $reports)) { New-Item -ItemType Directory -Path $directory | Out-Null }
    # 各 suite 自己创建并清理本机 GUID 目录。不要将 TEMP 再嵌套到
    # stage/scratch：内容哈希缓存 + GUID 临时文件名会超过 Win32 MAX_PATH。
    # 图标是固定源资产；日常构建不重新生成或改写共享源码目录。
    $icon = Join-Path $workspace 'src\AutoContinue.ico'
    $brand = Join-Path $workspace 'assets\brand\AutoContinue-256.png'
    $notices = Join-Path $appDirectory 'THIRD-PARTY-NOTICES.txt'
    foreach ($file in @($icon, $brand, $notices)) { if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing build asset: $file" } }
    $sources = @(Get-ChildItem -LiteralPath (Join-Path $workspace 'src') -Filter '*.cs' -File | Where-Object { $_.Name -ne 'IconMaker.cs' } | ForEach-Object { $_.FullName })
    $iconNames = @('play','pause','layout-dashboard','settings','info','refresh-cw','folder-open','circle-check','clock','shield-check','terminal','panel-bottom-close','pin','external-link')
    $resources = @("/resource:$icon,AutoContinue.ico", "/resource:$brand,AutoContinue.Brand.png", "/resource:$notices,AutoContinue.ThirdPartyNotices")
    foreach ($name in $iconNames) {
        $png = Join-Path $workspace ("assets\lucide\png\" + $name + '.png')
        if (-not (Test-Path -LiteralPath $png -PathType Leaf)) { throw "Missing UI icon: $png" }
        $resources += "/resource:$png,AutoContinue.UiIcons.$name.png"
    }
    $output = Join-Path $localApp 'AutoContinue.exe'
    & $compiler /nologo /utf8output /codepage:65001 /optimize+ /warn:4 /target:winexe /platform:anycpu /main:AutoContinueApp.Program "/out:$output" "/win32icon:$icon" "/win32manifest:$(Join-Path $workspace 'src\app.manifest')" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.Management.dll @resources @sources
    if ($LASTEXITCODE -ne 0) { throw 'AutoContinue compilation failed.' }
    Copy-Item -LiteralPath (Join-Path $workspace 'src\AutoContinue.exe.config') -Destination ($output + '.config')
    Copy-Item -LiteralPath $notices -Destination (Join-Path $localApp 'THIRD-PARTY-NOTICES.txt')
    $launcherSource = Join-Path $workspace 'src\launcher\Launcher.cs'
    $launcherOutput = Join-Path $stage 'AutoContinue.exe'
    & $compiler /nologo /utf8output /codepage:65001 /optimize+ /warn:4 /target:winexe /platform:anycpu /main:AutoContinueLauncher.Program "/out:$launcherOutput" "/win32icon:$icon" "/win32manifest:$(Join-Path $workspace 'src\app.manifest')" "/resource:$icon,AutoContinue.ico" /reference:System.dll /reference:System.Windows.Forms.dll $launcherSource
    if ($LASTEXITCODE -ne 0) { throw 'Launcher compilation failed.' }
    if ($Test -or $Package) {
        $runner = Join-Path $stage 'AutoContinue.Tests.exe'
        $tests = @(Get-ChildItem -LiteralPath (Join-Path $workspace 'tests') -Filter '*.cs' -File | Where-Object { $_.Name -notlike '*Fixture*' } | ForEach-Object { $_.FullName })
        & $compiler /nologo /utf8output /codepage:65001 /optimize+ /warn:4 /target:exe /main:AutoContinueApp.TestRunner "/out:$runner" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.Management.dll @resources @sources @tests
        if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed.' }
        Copy-Item -LiteralPath (Join-Path $workspace 'src\AutoContinue.exe.config') -Destination ($runner + '.config')
        & $runner (Join-Path $reports 'last-results.txt')
        if ($LASTEXITCODE -ne 0) { throw 'Regression tests failed; details were printed above. Production files are unchanged.' }
        & (Join-Path $workspace 'tests\run-launcher-tests.ps1') -LauncherPath $launcherOutput -ReportDirectory $reports
        if ($LASTEXITCODE -ne 0) { throw 'Launcher tests failed; production files are unchanged.' }
        & (Join-Path $workspace 'tests\run-publication-tests.ps1')
    }
    if ($NoPublish) { Write-Host 'Local build and requested tests passed; -NoPublish kept production files unchanged.' }
    else {
        # 全目标预检后持锁就地写入，避免 HGFS rename-over-existing 与部分更新。
        New-Item -ItemType Directory -Path $appDirectory -Force | Out-Null
        Invoke-FilePublication -Files @(
            @{ Source = $output; Destination = (Join-Path $appDirectory 'AutoContinue.exe') },
            @{ Source = ($output + '.config'); Destination = (Join-Path $appDirectory 'AutoContinue.exe.config') },
            @{ Source = $launcherOutput; Destination = (Join-Path $root 'AutoContinue.exe') }
        )
        Write-Host "Published app and launcher after local build: $root"
    }
if ($Package) {
    $release = Join-Path $workspace 'releases'
    New-Item -ItemType Directory -Path $release -Force | Out-Null
    # Explicit entry names preserve the portable root/app/workspace/scripts layout.
    $files = @(
        'CLAUDE.md', 'README.md', 'AGENTS.md', 'AutoContinue.exe',
        'app/AutoContinue.exe', 'app/AutoContinue.exe.config', 'app/THIRD-PARTY-NOTICES.txt',
        'workspace/scripts/start-autocontinue.cmd', 'workspace/scripts/stop-autocontinue.cmd', 'workspace/scripts/continue-once.cmd'
    )
    foreach ($name in $files) {
        if (-not (Test-Path -LiteralPath (Join-Path $root $name) -PathType Leaf)) { throw "Missing package file: $name" }
    }
    $archive = Join-Path $release 'AutoContinue-Windows-v2.3.0.zip'
    # Preserve the previous deliverable and its verification before updating this version.
    if (Test-Path -LiteralPath $archive -PathType Leaf) {
        $backup = Join-Path $workspace ('artifacts\release-backups\' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $backup -Force | Out-Null
        foreach ($oldName in @('AutoContinue-Windows-v2.3.0.zip', 'SHA256SUMS.txt', 'verification.json')) {
            $oldPath = Join-Path $release $oldName
            if (Test-Path -LiteralPath $oldPath -PathType Leaf) {
                $savedPath = Join-Path $backup $oldName
                Copy-Item -LiteralPath $oldPath -Destination $savedPath
                if ((Get-FileHash -LiteralPath $oldPath -Algorithm SHA256).Hash -cne (Get-FileHash -LiteralPath $savedPath -Algorithm SHA256).Hash) {
                    throw "Release backup verification failed: $oldName"
                }
            }
        }
        Write-Host "Previous release backup: $backup"
    }
    Add-Type -AssemblyName System.IO.Compression
    $temporaryArchive = Join-Path $stage ('package-' + [guid]::NewGuid().ToString('N') + '.zip')
    $archiveStream = [IO.File]::Open($temporaryArchive, [IO.FileMode]::CreateNew, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    try {
        $zip = New-Object IO.Compression.ZipArchive($archiveStream, [IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            foreach ($name in $files) {
                $entry = $zip.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
                $entryStream = $entry.Open()
                try {
                    $sourceStream = [IO.File]::OpenRead((Join-Path $root $name))
                    try { $sourceStream.CopyTo($entryStream) }
                    finally { $sourceStream.Dispose() }
                }
                finally { $entryStream.Dispose() }
            }
        }
        finally { $zip.Dispose() }
    }
    finally { $archiveStream.Dispose() }
    # Both paths are fixed children of this project; only the generated ZIP is replaced.
    [IO.File]::Copy($temporaryArchive, $archive, $true)
    Get-ChildItem -LiteralPath $release -Filter '*.zip' -File | Sort-Object Name | ForEach-Object {
        $hash = Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256
        $hash.Hash + '  ' + $_.Name
    } | Set-Content -LiteralPath (Join-Path $release 'SHA256SUMS.txt') -Encoding ASCII
    Write-Host "Package: $archive"
    & (Join-Path $workspace 'tests\verify-release.ps1')
}

}
finally {
    $env:TEMP = $savedTemp
    $env:TMP = $savedTmp
    $full = [IO.Path]::GetFullPath($stage).TrimEnd('\')
    if ([IO.Path]::GetDirectoryName($full) -ne $tempRoot -or -not [IO.Path]::GetFileName($full).StartsWith('AutoContinue-Build-')) { throw 'Build cleanup boundary mismatch.' }
    if (Test-Path -LiteralPath $full) {
        $boundary = $full + '\'
        $owned = @(Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($boundary, [StringComparison]::OrdinalIgnoreCase) })
        foreach ($process in $owned) {
            try { Stop-Process -Id $process.ProcessId -Force -ErrorAction Stop } catch { }
        }
        [IO.Directory]::Delete($full, $true)
    }
    Write-Host 'Cleaned local build staging directory.'
}
