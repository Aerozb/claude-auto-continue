#requires -Version 5.1
[CmdletBinding()]
param()
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$workspace = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$project = [IO.Path]::GetFullPath((Split-Path -Parent $workspace))
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$runRoot = Join-Path $tempRoot ('AutoContinue-PublicationTests-' + [guid]::NewGuid().ToString('N'))
if ([IO.Directory]::Exists($runRoot)) { throw 'Fresh publication fixture directory already exists.' }
$productionBefore = @()
foreach ($relative in @('AutoContinue.exe', 'app\AutoContinue.exe', 'app\AutoContinue.exe.config')) {
    $path = Join-Path $project $relative
    $exists = Test-Path -LiteralPath $path -PathType Leaf
    $hash = if ($exists) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash } else { $null }
    $productionBefore += [pscustomobject]@{ Path = $path; Existed = $exists; Hash = $hash }
}
$lock = $null
$releaseWorker = $null
$releaseInvocation = $null
$script:passed = 0
$script:writeCount = 0
$script:injectWriteFailure = $false
$script:injectRollbackFailure = $false
function Assert-PublicationTest {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw "Publication assertion failed: $Message" }
    $script:passed++
    Write-Host "PASS $Message"
}
function New-PublicationFixture {
    param([string]$Name, [switch]$MissingFirst, [switch]$MissingLast)
    $directory = Join-Path $runRoot $Name
    [IO.Directory]::CreateDirectory($directory) | Out-Null
    $files = @()
    for ($index = 0; $index -lt 3; $index++) {
        $source = Join-Path $directory ("source-$index.bin")
        $destination = Join-Path $directory ("target-$index.bin")
        # 同时覆盖新内容较短、较长及原零字节文件，检查尾部截断与空文件存在性。
        $old = @('old-app-longer', '', 'old-launcher')[$index]
        $new = @('new', 'new-config-longer', 'new-launcher')[$index]
        [IO.File]::WriteAllText($source, $new)
        $exists = -not (($MissingFirst -and $index -eq 0) -or ($MissingLast -and $index -eq 2))
        if ($exists) { [IO.File]::WriteAllText($destination, $old) }
        $files += @{ Source = $source; Destination = $destination; Old = $old; New = $new; Existed = $exists }
    }
    return ,$files
}
function Assert-FixtureContents {
    param([object[]]$Files, [switch]$Published, [string]$Label)
    foreach ($file in $Files) {
        if ($Published -or $file.Existed) {
            $expected = if ($Published) { $file.New } else { $file.Old }
            Assert-PublicationTest ([IO.File]::Exists($file.Destination) -and [IO.File]::ReadAllText($file.Destination) -ceq $expected) "$Label $([IO.Path]::GetFileName($file.Destination)) bytes"
        }
        else { Assert-PublicationTest (-not [IO.File]::Exists($file.Destination)) "$Label original absent target stays absent" }
    }
}
try {
    [IO.Directory]::CreateDirectory($runRoot) | Out-Null
    $recovery = Join-Path $runRoot 'recovery'
    # 只加载函数 AST，绝不执行真实构建/发布脚本的顶层代码。
    $tokens = $null
    $parseErrors = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $workspace 'scripts\build.ps1'), [ref]$tokens, [ref]$parseErrors)
    if ($parseErrors.Count -gt 0) { throw ($parseErrors | Out-String) }
    $definitions = @($ast.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] }, $false))
    foreach ($definition in $definitions) { . ([scriptblock]::Create($definition.Extent.Text)) }
    Assert-PublicationTest ($definitions.Count -eq 5) 'Loaded publication helpers only'
    $publicationDefinition = $definitions | Where-Object { $_.Name -eq 'Invoke-FilePublication' }
    $defaultTimeout = $publicationDefinition.Body.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq 'RetryMilliseconds' }
    Assert-PublicationTest ($defaultTimeout.DefaultValue.Value -eq 8000) 'Default preflight retry budget is 8000 ms'

    $files = New-PublicationFixture 'locked'
    $lock = [IO.File]::Open($files[2].Destination, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $message = ''
    try { Invoke-FilePublication -Files $files -RetryMilliseconds 600 -RecoveryRoot $recovery }
    catch { $message = $_.Exception.Message }
    $lock.Dispose(); $lock = $null
    Write-Host "Locked fixture elapsed: $($watch.ElapsedMilliseconds) ms"
    Assert-PublicationTest ($message -like '*Publication preflight failed*original files unchanged*') 'Last target lock fails before publication'
    Assert-PublicationTest ($watch.ElapsedMilliseconds -ge 550 -and $watch.ElapsedMilliseconds -lt 3000) 'Lock failure respects bounded retry'
    Assert-FixtureContents $files -Label 'Locked preflight'
    Assert-PublicationTest (-not [IO.Directory]::Exists($recovery)) 'Preflight failure creates no recovery backup'

    $files = New-PublicationFixture 'missing-before-locked' -MissingFirst
    $lock = [IO.File]::Open($files[2].Destination, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    $message = ''
    try { Invoke-FilePublication -Files $files -RetryMilliseconds 50 -RecoveryRoot $recovery }
    catch { $message = $_.Exception.Message }
    $lock.Dispose(); $lock = $null
    Assert-PublicationTest ($message -like '*Publication preflight failed*') 'Existing locked targets preflight before missing targets'
    Assert-FixtureContents $files -Label 'Missing before locked'

    $files = New-PublicationFixture 'released'
    $lock = [IO.File]::Open($files[2].Destination, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    # 同进程独立 runspace 仅在延时后释放自己创建的句柄；不创建/终止用户进程。
    $releaseWorker = [PowerShell]::Create()
    [void]$releaseWorker.AddScript('param($stream) Start-Sleep -Milliseconds 400; $stream.Dispose()').AddArgument($lock)
    $releaseInvocation = $releaseWorker.BeginInvoke()
    Invoke-FilePublication -Files $files -RetryMilliseconds 2500 -RecoveryRoot $recovery
    [void]$releaseWorker.EndInvoke($releaseInvocation)
    $releaseWorker.Dispose(); $releaseWorker = $null; $releaseInvocation = $null
    $lock.Dispose(); $lock = $null
    Assert-FixtureContents $files -Published -Label 'Released during retry'
    Assert-PublicationTest (@(Get-ChildItem -LiteralPath $recovery -Force).Count -eq 0) 'Successful retry cleans recovery backup'

    $files = New-PublicationFixture 'normal' -MissingLast
    Invoke-FilePublication -Files $files -RecoveryRoot $recovery
    Assert-FixtureContents $files -Published -Label 'Normal publish including new target'

    # 在真实写入函数完成第二项后注入错误，覆盖发生部分写入后的原字节回滚。
    $script:publicationWriter = (Get-Command Write-PublicationBytes).ScriptBlock
    function Write-PublicationBytes {
        param([IO.FileStream]$Stream, [byte[]]$Bytes)
        $script:writeCount++
        if ($script:injectRollbackFailure -and $script:writeCount -eq 3) { throw 'Injected rollback failure.' }
        & $script:publicationWriter $Stream $Bytes
        if ($script:injectWriteFailure -and $script:writeCount -eq 2) { throw 'Injected publication failure after write.' }
    }
    $files = New-PublicationFixture 'rollback' -MissingFirst
    $script:writeCount = 0; $script:injectWriteFailure = $true
    $message = ''
    try { Invoke-FilePublication -Files $files -RecoveryRoot $recovery }
    catch { $message = $_.Exception.Message }
    Assert-PublicationTest ($message -like '*original files restored*Injected publication failure*') 'Partial publication reports verified rollback'
    Assert-FixtureContents $files -Label 'Rolled back'
    Assert-PublicationTest (@(Get-ChildItem -LiteralPath $recovery -Force).Count -eq 0) 'Complete rollback cleans backup'

    $files = New-PublicationFixture 'rollback-incomplete'
    $script:writeCount = 0; $script:injectRollbackFailure = $true
    $message = ''
    try { Invoke-FilePublication -Files $files -RecoveryRoot $recovery }
    catch { $message = $_.Exception.Message }
    $script:injectWriteFailure = $false; $script:injectRollbackFailure = $false
    Assert-PublicationTest ($message -like '*Rollback incomplete*Recovery backup retained*') 'Incomplete rollback reports retained backup'
    $retained = @(Get-ChildItem -LiteralPath $recovery -Directory)
    Assert-PublicationTest ($retained.Count -eq 1 -and $message.Contains($retained[0].FullName)) 'Recovery location is exact and retained'
    $manifest = Get-Content -LiteralPath (Join-Path $retained[0].FullName 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-PublicationTest ($manifest.Count -eq 3) 'Recovery manifest covers every target'
    foreach ($entry in $manifest) {
        $backup = Join-Path $retained[0].FullName $entry.Backup
        Assert-PublicationTest ((Get-FileHash -LiteralPath $backup -Algorithm SHA256).Hash -ceq $entry.OriginalSHA256) 'Retained original bytes pass SHA256'
        [IO.File]::WriteAllBytes($entry.Destination, [IO.File]::ReadAllBytes($backup))
    }
    Assert-FixtureContents $files -Label 'Recovered from retained backup'
    # 这里只清理本机 fixture 的已恢复测试备份；生产回滚失败备份不由测试接触。
    foreach ($entry in $productionBefore) {
        $exists = Test-Path -LiteralPath $entry.Path -PathType Leaf
        Assert-PublicationTest ($exists -eq $entry.Existed) 'Production file existence unchanged'
        if ($exists) { Assert-PublicationTest ((Get-FileHash -LiteralPath $entry.Path -Algorithm SHA256).Hash -ceq $entry.Hash) 'Production file unchanged' }
    }
    Write-Host "Publication tests passed: $script:passed checks."
}
finally {
    if ($null -ne $releaseWorker) { $releaseWorker.Stop(); $releaseWorker.Dispose() }
    if ($null -ne $lock) { $lock.Dispose() }
    $full = [IO.Path]::GetFullPath($runRoot).TrimEnd('\')
    if ([IO.Path]::GetDirectoryName($full) -ne $tempRoot -or -not [IO.Path]::GetFileName($full).StartsWith('AutoContinue-PublicationTests-')) { throw 'Publication test cleanup boundary mismatch.' }
    if ([IO.Directory]::Exists($full)) { [IO.Directory]::Delete($full, $true) }
    Write-Host 'Cleaned local publication fixtures, reports, and recovery test backups.'
}
