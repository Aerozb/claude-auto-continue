#requires -Version 5.1
[CmdletBinding()]
param()

# Read-only package inspection; the only output file is workspace\releases\verification.json.
# Assemblies are loaded from bytes for metadata/resources, never through their entry point.
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$workspace = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$root = [IO.Path]::GetFullPath((Split-Path -Parent $workspace))
$release = Join-Path $workspace 'releases'
$archiveName = 'AutoContinue-Windows-v2.3.0.zip'
$archivePath = Join-Path $release $archiveName
$manifestPath = Join-Path $release 'SHA256SUMS.txt'
$reportPath = Join-Path $release 'verification.json'
$expectedVersion = '2.3.0.0'
$expectedAppIconSizes = @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
$expectedRootFiles = @('.gitignore', 'CLAUDE.md', 'README.md', 'AGENTS.md', 'AutoContinue.exe')
$expectedRootDirectories = @('app', 'workspace')
$expectedFiles = @(
    'CLAUDE.md',
    'README.md',
    'AGENTS.md',
    'AutoContinue.exe',
    'app/AutoContinue.exe',
    'app/AutoContinue.exe.config',
    'app/THIRD-PARTY-NOTICES.txt',
    'workspace/scripts/start-autocontinue.cmd',
    'workspace/scripts/stop-autocontinue.cmd',
    'workspace/scripts/continue-once.cmd'
)
$iconNames = @(
    'play', 'pause', 'layout-dashboard', 'settings', 'info', 'refresh-cw',
    'folder-open', 'circle-check', 'clock', 'shield-check', 'terminal',
    'panel-bottom-close', 'pin', 'external-link'
)
$entryChecks = New-Object 'System.Collections.Generic.List[object]'
$resourceChecks = New-Object 'System.Collections.Generic.List[object]'
$report = [ordered]@{
    SchemaVersion = 4
    Passed = $false
    Status = 'Running'
    CheckedAtUtc = [DateTime]::UtcNow.ToString('o')
    CompletedAtUtc = $null
    Scope = 'release-layout-launcher-app-integrity-and-embedded-resources'
    Archive = $archivePath
    ArchiveSHA256 = $null
    PackageVersion = '2.3.0'
    ExpectedAssemblyVersion = $expectedVersion
    Version = $null
    VersionMatches = $false
    AppExecutable = (Join-Path $root 'app\AutoContinue.exe')
    AppEntryPoint = $null
    AppTargetFramework = $null
    Manifest = $manifestPath
    ManifestSHA256 = $null
    ManifestMatches = $false
    ExpectedEntryCount = $expectedFiles.Count
    EntryCount = 0
    EntryNames = @()
    ExactEntries = $false
    Entries = @()
    Layout = [ordered]@{
        Root = $root
        Workspace = $workspace
        ExpectedRootFiles = $expectedRootFiles
        RootFiles = @()
        ExactRootFiles = $false
        ExpectedRootDirectories = $expectedRootDirectories
        RootDirectories = @()
        ExactRootDirectories = $false
        RootLauncherConfigAbsent = $false
        AppConfigMatchesSource = $false
    }
    Launcher = [ordered]@{
        Executable = (Join-Path $root 'AutoContinue.exe')
        ExpectedAssemblyVersion = $expectedVersion
        Version = $null
        VersionMatches = $false
        EntryPoint = $null
        TargetFramework = $null
        ResourceNames = @()
        ExactResourceNames = $false
        IconSizes = @()
        IconSHA256 = $null
        IconBytesMatch = $false
        Passed = $false
    }
    Resources = [ordered]@{
        ExpectedPngCount = $iconNames.Count + 1
        ExpectedLucidePngCount = $iconNames.Count
        ExpectedCount = $iconNames.Count + 3
        ActualPngCount = 0
        ActualLucidePngCount = 0
        ActualCount = 0
        Names = @()
        ExactNames = $false
        ExpectedAppIconSizes = $expectedAppIconSizes
        AppIconSizes = @()
        BrandPngSize = $null
        NoticeBytesMatch = $false
        Passed = $false
        Checks = @()
    }
    Error = $null
}

function Write-VerificationReport {
    $report.Entries = @($entryChecks.ToArray())
    $report.Resources.Checks = @($resourceChecks.ToArray())
    $json = ConvertTo-Json -InputObject $report -Depth 10
    # Truncate the prior result in place: no extraction, moves or deletes.
    [IO.File]::WriteAllText($reportPath, $json + [Environment]::NewLine, (New-Object Text.UTF8Encoding($true)))
}

function Get-BytesSha256 {
    param([byte[]]$Bytes)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace('-', '') }
    finally { $sha.Dispose() }
}

function Get-StreamSha256 {
    param([IO.Stream]$Stream)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($Stream)).Replace('-', '') }
    finally { $sha.Dispose() }
}

function Get-AssemblyTargetFramework {
    param([Reflection.Assembly]$Assembly)
    # Read constructor metadata only, without constructing attributes or running Main.
    $attributes = @([Reflection.CustomAttributeData]::GetCustomAttributes($Assembly) | Where-Object {
        $_.Constructor.DeclaringType.FullName -ceq 'System.Runtime.Versioning.TargetFrameworkAttribute'
    })
    if ($attributes.Count -ne 1 -or $attributes[0].ConstructorArguments.Count -ne 1) {
        throw 'Assembly must declare exactly one TargetFrameworkAttribute.'
    }
    return [string]$attributes[0].ConstructorArguments[0].Value
}

function Read-ExactStreamBytes {
    param([IO.Stream]$Stream, [long]$ExpectedLength)
    # Release entries/resources are small; bound memory even for malformed ZIP metadata.
    if ($ExpectedLength -lt 0 -or $ExpectedLength -gt 64MB) { throw "Entry/resource length outside the 64 MiB verification bound: $ExpectedLength" }
    $memory = New-Object IO.MemoryStream
    try {
        $buffer = New-Object byte[] 81920
        [long]$total = 0
        while (($read = $Stream.Read($buffer, 0, $buffer.Length)) -gt 0) {
            $total += $read
            if ($total -gt $ExpectedLength) { throw 'Stream contains more bytes than its declared length.' }
            $memory.Write($buffer, 0, $read)
        }
        if ($total -ne $ExpectedLength) { throw "Stream length mismatch: expected $ExpectedLength, read $total." }
        return ,$memory.ToArray()
    }
    finally { $memory.Dispose() }
}

function Test-BytesEqual {
    param([byte[]]$Left, [byte[]]$Right)
    if ($Left.Length -ne $Right.Length) { return $false }
    for ($i = 0; $i -lt $Left.Length; $i++) {
        if ($Left[$i] -ne $Right[$i]) { return $false }
    }
    return $true
}

function Test-BytePrefix {
    param([byte[]]$Bytes, [byte[]]$Prefix, [int]$Offset = 0)
    if ($Offset -lt 0 -or ([long]$Offset + $Prefix.Length) -gt $Bytes.LongLength) { return $false }
    for ($i = 0; $i -lt $Prefix.Length; $i++) {
        if ($Bytes[$Offset + $i] -ne $Prefix[$i]) { return $false }
    }
    return $true
}

function Read-UInt32BigEndian {
    param([byte[]]$Bytes, [int]$Offset)
    return [long]$Bytes[$Offset] * 16777216 + [long]$Bytes[$Offset + 1] * 65536 +
        [long]$Bytes[$Offset + 2] * 256 + [long]$Bytes[$Offset + 3]
}

function Read-PngHeader {
    param([byte[]]$Bytes, [int]$Offset = 0, [int]$Length = -1)
    if ($Length -eq -1) { $Length = $Bytes.Length - $Offset }
    if ($Offset -lt 0 -or $Length -lt 33 -or ([long]$Offset + $Length) -gt $Bytes.LongLength) {
        throw 'PNG header lies outside its declared data range.'
    }
    if (-not (Test-BytePrefix -Bytes $Bytes -Offset $Offset -Prefix ([byte[]]@(137, 80, 78, 71, 13, 10, 26, 10)))) {
        throw 'PNG signature mismatch.'
    }
    if ((Read-UInt32BigEndian -Bytes $Bytes -Offset ($Offset + 8)) -ne 13 -or
        -not (Test-BytePrefix -Bytes $Bytes -Offset ($Offset + 12) -Prefix ([byte[]]@(73, 72, 68, 82)))) {
        throw 'PNG must begin with a 13-byte IHDR chunk.'
    }
    $width = Read-UInt32BigEndian -Bytes $Bytes -Offset ($Offset + 16)
    $height = Read-UInt32BigEndian -Bytes $Bytes -Offset ($Offset + 20)
    if ($width -le 0 -or $height -le 0 -or $width -gt [int]::MaxValue -or $height -gt [int]::MaxValue) {
        throw 'PNG IHDR dimensions are outside the valid range.'
    }
    $bitDepth = [int]$Bytes[$Offset + 24]
    $colorType = [int]$Bytes[$Offset + 25]
    $validDepths = @(switch ($colorType) {
        0 { 1; 2; 4; 8; 16 }
        2 { 8; 16 }
        3 { 1; 2; 4; 8 }
        4 { 8; 16 }
        6 { 8; 16 }
    })
    if ($validDepths -notcontains $bitDepth -or $Bytes[$Offset + 26] -ne 0 -or
        $Bytes[$Offset + 27] -ne 0 -or $Bytes[$Offset + 28] -gt 1) {
        throw 'PNG IHDR bit depth, color type or encoding fields are invalid.'
    }
    # Deliberately structural only: AppIconTests covers PNG chunks, CRC and pixel/alpha decoding.
    return [pscustomobject]@{ Width = $width; Height = $height; BitDepth = $bitDepth; ColorType = $colorType }
}

function Read-AppIconDirectory {
    param([byte[]]$Bytes)
    if ($Bytes.Length -lt 6 -or -not (Test-BytePrefix -Bytes $Bytes -Prefix ([byte[]]@(0, 0, 1, 0)))) {
        throw 'ICO must have a reserved-zero ICONDIR of type 1.'
    }
    $count = [BitConverter]::ToUInt16($Bytes, 4)
    $directoryEnd = 6 + 16 * $count
    if ($count -ne $expectedAppIconSizes.Count -or $directoryEnd -gt $Bytes.Length) {
        throw "ICO must contain $($expectedAppIconSizes.Count) complete directory entries; found $count."
    }
    $sizes = New-Object 'System.Collections.Generic.HashSet[int]'
    $frames = New-Object 'System.Collections.Generic.List[object]'
    for ($i = 0; $i -lt $count; $i++) {
        $entryOffset = 6 + 16 * $i
        $width = [int]$Bytes[$entryOffset]
        $height = [int]$Bytes[$entryOffset + 1]
        if ($width -eq 0) { $width = 256 }
        if ($height -eq 0) { $height = 256 }
        if ($width -ne $height -or $expectedAppIconSizes -notcontains $width -or -not $sizes.Add($width)) {
            throw "ICO entry $i has an unexpected or duplicate size: ${width}x${height}."
        }
        if ($Bytes[$entryOffset + 2] -ne 0 -or $Bytes[$entryOffset + 3] -ne 0 -or
            [BitConverter]::ToUInt16($Bytes, $entryOffset + 4) -ne 1 -or
            [BitConverter]::ToUInt16($Bytes, $entryOffset + 6) -ne 32) {
            throw "ICO entry $i must declare reserved=0, no palette, one plane and 32 bits per pixel."
        }
        [long]$length = [BitConverter]::ToUInt32($Bytes, $entryOffset + 8)
        [long]$offset = [BitConverter]::ToUInt32($Bytes, $entryOffset + 12)
        [long]$end = $offset + $length
        if ($length -le 0 -or $offset -lt $directoryEnd -or $end -gt $Bytes.LongLength) {
            throw "ICO entry $i data range is empty or outside the file/data section."
        }
        foreach ($previous in $frames) {
            if ($offset -lt ($previous.Offset + $previous.Length) -and $end -gt $previous.Offset) {
                throw "ICO entry $i overlaps another frame."
            }
        }
        $isPng = Test-BytePrefix -Bytes $Bytes -Offset ([int]$offset) -Prefix ([byte[]]@(137, 80, 78, 71, 13, 10, 26, 10))
        if ($width -eq 256) {
            if (-not $isPng) { throw 'ICO 256px frame must use PNG encoding.' }
            $png = Read-PngHeader -Bytes $Bytes -Offset ([int]$offset) -Length ([int]$length)
            if ($png.Width -ne $width -or $png.Height -ne $height -or $png.BitDepth -ne 8 -or $png.ColorType -ne 6) {
                throw 'ICO 256px PNG IHDR must describe 256x256, 8-bit RGBA (32bpp).'
            }
            $kind = 'PNG'
        }
        else {
            if ($isPng -or $length -lt 40 -or [BitConverter]::ToUInt32($Bytes, [int]$offset) -ne 40) {
                throw "ICO ${width}px frame must use a 40-byte BITMAPINFOHEADER DIB."
            }
            if ([BitConverter]::ToInt32($Bytes, [int]$offset + 4) -ne $width -or
                [BitConverter]::ToInt32($Bytes, [int]$offset + 8) -ne (2 * $height) -or
                [BitConverter]::ToUInt16($Bytes, [int]$offset + 12) -ne 1 -or
                [BitConverter]::ToUInt16($Bytes, [int]$offset + 14) -ne 32 -or
                [BitConverter]::ToUInt32($Bytes, [int]$offset + 16) -ne 0) {
                throw "ICO ${width}px DIB dimensions, planes, bit depth or BI_RGB encoding mismatch."
            }
            $maskStride = (($width + 31) -shr 5) * 4
            [long]$expectedLength = 40 + [long]$width * $height * 4 + [long]$maskStride * $height
            if ($length -ne $expectedLength) { throw "ICO ${width}px DIB pixel/mask bounds mismatch: expected $expectedLength bytes, found $length." }
            $kind = 'DIB'
        }
        $frames.Add([pscustomobject]@{ Size = $width; Kind = $kind; BitDepth = 32; Offset = $offset; Length = $length })
    }
    return [pscustomobject]@{ Sizes = @($sizes | Sort-Object); Frames = @($frames.ToArray()) }
}

try {
    [void][IO.Directory]::CreateDirectory($release)
    # Invalidate any older Passed=true before attempting package or assembly inspection.
    Write-VerificationReport
    Add-Type -AssemblyName System.IO.Compression

    $report.Layout.RootFiles = @(Get-ChildItem -LiteralPath $root -Force -File | Sort-Object Name | ForEach-Object { $_.Name })
    if ($report.Layout.RootFiles.Count -ne $expectedRootFiles.Count) { throw "Expected exactly $($expectedRootFiles.Count) ordinary files in the project root; found $($report.Layout.RootFiles.Count)." }
    foreach ($name in $expectedRootFiles) {
        if (-not ($report.Layout.RootFiles -ccontains $name)) { throw "Missing or incorrectly named project-root file: $name" }
    }
    $report.Layout.ExactRootFiles = $true
    $report.Layout.RootDirectories = @(Get-ChildItem -LiteralPath $root -Force -Directory | Where-Object { $_.Name -ne '.git' } | Sort-Object Name | ForEach-Object { $_.Name })
    if ($report.Layout.RootDirectories.Count -ne $expectedRootDirectories.Count) { throw "Expected exactly $($expectedRootDirectories.Count) directories in the project root; found $($report.Layout.RootDirectories.Count)." }
    foreach ($name in $expectedRootDirectories) {
        if (-not ($report.Layout.RootDirectories -ccontains $name)) { throw "Missing or incorrectly named project-root directory: $name" }
    }
    $report.Layout.ExactRootDirectories = $true
    $report.Layout.RootLauncherConfigAbsent = -not (Test-Path -LiteralPath (Join-Path $root 'AutoContinue.exe.config'))
    if (-not $report.Layout.RootLauncherConfigAbsent) { throw 'The runtime config belongs in app, not beside the root launcher.' }

    if (-not (Test-Path -LiteralPath $archivePath -PathType Leaf)) { throw "Release archive missing: $archivePath" }
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw "SHA256 manifest missing: $manifestPath" }

    $manifestMatches = New-Object 'System.Collections.Generic.List[string]'
    foreach ($line in [IO.File]::ReadAllLines($manifestPath, [Text.Encoding]::UTF8)) {
        if ([String]::IsNullOrWhiteSpace($line) -or $line.TrimStart().StartsWith('#')) { continue }
        $parsed = [Text.RegularExpressions.Regex]::Match($line, '^\s*(?<hash>[0-9A-Fa-f]{64})[ \t]+\*?(?<name>[^ \t].*?)\s*$')
        if (-not $parsed.Success) { throw 'Invalid SHA256SUMS.txt line; expected SHA256 followed by a filename.' }
        if ([String]::Equals($parsed.Groups['name'].Value, $archiveName, [StringComparison]::OrdinalIgnoreCase)) {
            $manifestMatches.Add($parsed.Groups['hash'].Value.ToUpperInvariant())
        }
    }
    if ($manifestMatches.Count -ne 1) { throw "Expected exactly one SHA256SUMS.txt entry for $archiveName; found $($manifestMatches.Count)." }
    $report.ManifestSHA256 = $manifestMatches[0]

    $packageBytes = @{}
    # Hash and inspect the same open ZIP snapshot; FileShare.Read excludes concurrent writers.
    $archiveStream = [IO.File]::Open($archivePath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        $report.ArchiveSHA256 = Get-StreamSha256 -Stream $archiveStream
        $report.ManifestMatches = [String]::Equals($report.ArchiveSHA256, $report.ManifestSHA256, [StringComparison]::Ordinal)
        if (-not $report.ManifestMatches) { throw 'Archive SHA256 does not match its SHA256SUMS.txt entry.' }
        $archiveStream.Position = 0
        $zip = New-Object IO.Compression.ZipArchive($archiveStream, [IO.Compression.ZipArchiveMode]::Read, $true)
        try {
            $report.EntryCount = $zip.Entries.Count
            $report.EntryNames = @($zip.Entries | ForEach-Object { $_.FullName })
            if ($zip.Entries.Count -ne $expectedFiles.Count) { throw "Expected $($expectedFiles.Count) ZIP entries; found $($zip.Entries.Count)." }
            $expectedNames = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
            $seenNames = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
            foreach ($name in $expectedFiles) { [void]$expectedNames.Add($name) }
            foreach ($entry in $zip.Entries) {
                if (-not $expectedNames.Contains($entry.FullName)) { throw "Unexpected ZIP entry: $($entry.FullName)" }
                if (-not $seenNames.Add($entry.FullName)) { throw "Duplicate ZIP entry: $($entry.FullName)" }
            }
            $report.ExactEntries = $true

            foreach ($name in $expectedFiles) {
                $localPath = Join-Path $root $name
                if (-not (Test-Path -LiteralPath $localPath -PathType Leaf)) { throw "Delivery file missing: $localPath" }
                $entry = $zip.GetEntry($name)
                $localStream = [IO.File]::Open($localPath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
                try {
                    $localLength = $localStream.Length
                    $localHash = Get-StreamSha256 -Stream $localStream
                    if ($entry.Length -ne $localLength) { throw "ZIP/delivery length mismatch: $name" }
                    $entryStream = $entry.Open()
                    try { $bytes = Read-ExactStreamBytes -Stream $entryStream -ExpectedLength $entry.Length }
                    finally { $entryStream.Dispose() }
                    $entryHash = Get-BytesSha256 -Bytes $bytes
                    $matches = [String]::Equals($entryHash, $localHash, [StringComparison]::Ordinal)
                    $entryChecks.Add([pscustomobject]@{
                        File = $name
                        DeliveryFile = $localPath
                        Length = $entry.Length
                        SHA256 = $entryHash
                        DeliverySHA256 = $localHash
                        Matches = $matches
                    })
                    if (-not $matches) { throw "ZIP/delivery SHA256 mismatch: $name" }
                    $packageBytes[$name] = $bytes
                }
                finally { $localStream.Dispose() }
            }
        }
        finally { $zip.Dispose() }
    }
    finally { $archiveStream.Dispose() }

    # The launcher and app share a filename but have distinct entry points and roles.
    # Load the already-verified ZIP bytes without file locks or invoking either Main.
    $launcherAssembly = [Reflection.Assembly]::Load([byte[]]$packageBytes['AutoContinue.exe'])
    $report.Launcher.Version = $launcherAssembly.GetName().Version.ToString()
    $report.Launcher.VersionMatches = [String]::Equals($report.Launcher.Version, $expectedVersion, [StringComparison]::Ordinal)
    if (-not $report.Launcher.VersionMatches) { throw "Expected launcher assembly version $expectedVersion; found $($report.Launcher.Version)." }
    if ($null -eq $launcherAssembly.EntryPoint) { throw 'Launcher has no entry point.' }
    $report.Launcher.EntryPoint = $launcherAssembly.EntryPoint.DeclaringType.FullName + '.' + $launcherAssembly.EntryPoint.Name
    if ($report.Launcher.EntryPoint -cne 'AutoContinueLauncher.Program.Main') { throw "Unexpected launcher entry point: $($report.Launcher.EntryPoint)" }
    $report.Launcher.TargetFramework = Get-AssemblyTargetFramework -Assembly $launcherAssembly
    if ($report.Launcher.TargetFramework -cne '.NETFramework,Version=v4.8') { throw 'Launcher must target .NET Framework 4.8.' }
    $report.Launcher.ResourceNames = @($launcherAssembly.GetManifestResourceNames())
    $report.Launcher.ExactResourceNames = ($report.Launcher.ResourceNames.Count -eq 1 -and $report.Launcher.ResourceNames[0] -ceq 'AutoContinue.ico')
    if (-not $report.Launcher.ExactResourceNames) { throw 'Launcher must embed only its AutoContinue.ico resource.' }
    $launcherIconStream = $launcherAssembly.GetManifestResourceStream('AutoContinue.ico')
    try { $launcherIconBytes = Read-ExactStreamBytes -Stream $launcherIconStream -ExpectedLength $launcherIconStream.Length }
    finally { $launcherIconStream.Dispose() }
    $launcherIconSourceBytes = [IO.File]::ReadAllBytes((Join-Path $workspace 'src\AutoContinue.ico'))
    $report.Launcher.IconBytesMatch = Test-BytesEqual -Left $launcherIconBytes -Right $launcherIconSourceBytes
    if (-not $report.Launcher.IconBytesMatch) { throw 'Launcher icon differs from workspace\src\AutoContinue.ico.' }
    $report.Launcher.IconSHA256 = Get-BytesSha256 -Bytes $launcherIconBytes
    $launcherIconDirectory = Read-AppIconDirectory -Bytes $launcherIconBytes
    $report.Launcher.IconSizes = @($launcherIconDirectory.Sizes)
    $report.Launcher.Passed = $true

    $configSourceBytes = [IO.File]::ReadAllBytes((Join-Path $workspace 'src\AutoContinue.exe.config'))
    $report.Layout.AppConfigMatchesSource = Test-BytesEqual -Left $packageBytes['app/AutoContinue.exe.config'] -Right $configSourceBytes
    if (-not $report.Layout.AppConfigMatchesSource) { throw 'Packaged app runtime config differs from workspace\src\AutoContinue.exe.config.' }
    $assembly = [Reflection.Assembly]::Load([byte[]]$packageBytes['app/AutoContinue.exe'])
    $report.Version = $assembly.GetName().Version.ToString()
    $report.VersionMatches = [String]::Equals($report.Version, $expectedVersion, [StringComparison]::Ordinal)
    if (-not $report.VersionMatches) { throw "Expected assembly version $expectedVersion; found $($report.Version)." }
    if ($null -eq $assembly.EntryPoint) { throw 'Application has no entry point.' }
    $report.AppEntryPoint = $assembly.EntryPoint.DeclaringType.FullName + '.' + $assembly.EntryPoint.Name
    if ($report.AppEntryPoint -cne 'AutoContinueApp.Program.Main') { throw "Unexpected app entry point: $($report.AppEntryPoint)" }
    $report.AppTargetFramework = Get-AssemblyTargetFramework -Assembly $assembly
    if ($report.AppTargetFramework -cne '.NETFramework,Version=v4.8') { throw 'Application must target .NET Framework 4.8.' }
    $resourceNames = @($assembly.GetManifestResourceNames())
    $report.Resources.Names = $resourceNames
    $report.Resources.ActualCount = $resourceNames.Count
    $report.Resources.ActualPngCount = @($resourceNames | Where-Object { $_ -clike '*.png' }).Count
    $report.Resources.ActualLucidePngCount = @($resourceNames | Where-Object { $_ -clike 'AutoContinue.UiIcons.*.png' }).Count
    $specs = @($iconNames | ForEach-Object {
        [pscustomobject]@{ Name = "AutoContinue.UiIcons.$_.png"; Kind = 'PNG'; Source = (Join-Path $workspace "assets\lucide\png\$_.png") }
    })
    $specs += [pscustomobject]@{ Name = 'AutoContinue.Brand.png'; Kind = 'PNG'; Source = (Join-Path $workspace 'assets\brand\AutoContinue-256.png') }
    $specs += [pscustomobject]@{ Name = 'AutoContinue.ico'; Kind = 'ICO'; Source = (Join-Path $workspace 'src\AutoContinue.ico') }
    $specs += [pscustomobject]@{ Name = 'AutoContinue.ThirdPartyNotices'; Kind = 'Notice'; Source = (Join-Path $root 'app\THIRD-PARTY-NOTICES.txt') }
    if ($resourceNames.Count -ne $specs.Count) { throw "Expected $($specs.Count) embedded resources; found $($resourceNames.Count)." }
    foreach ($spec in $specs) {
        if (-not ($resourceNames -ccontains $spec.Name)) { throw "Embedded resource missing: $($spec.Name)" }
    }
    $report.Resources.ExactNames = $true

    foreach ($spec in $specs) {
        if (-not (Test-Path -LiteralPath $spec.Source -PathType Leaf)) { throw "Resource source missing: $($spec.Source)" }
        $resourceStream = $assembly.GetManifestResourceStream($spec.Name)
        if ($null -eq $resourceStream) { throw "Embedded resource stream missing: $($spec.Name)" }
        try { $resourceBytes = Read-ExactStreamBytes -Stream $resourceStream -ExpectedLength $resourceStream.Length }
        finally { $resourceStream.Dispose() }
        $sourceBytes = [IO.File]::ReadAllBytes($spec.Source)
        $bytesMatch = Test-BytesEqual -Left $resourceBytes -Right $sourceBytes
        $formatValid = $resourceBytes.Length -gt 0
        $formatDetails = $null
        $formatError = $null
        try {
            if ($spec.Kind -eq 'PNG') {
                $formatDetails = Read-PngHeader -Bytes $resourceBytes
                if ($spec.Name -ceq 'AutoContinue.Brand.png') {
                    $report.Resources.BrandPngSize = [ordered]@{ Width = $formatDetails.Width; Height = $formatDetails.Height }
                    if ($formatDetails.Width -ne 256 -or $formatDetails.Height -ne 256 -or
                        $formatDetails.BitDepth -ne 8 -or $formatDetails.ColorType -ne 6) {
                        throw 'Brand PNG IHDR must describe 256x256, 8-bit RGBA (32bpp).'
                    }
                }
            }
            elseif ($spec.Kind -eq 'ICO') {
                $formatDetails = Read-AppIconDirectory -Bytes $resourceBytes
                $report.Resources.AppIconSizes = @($formatDetails.Sizes)
            }
        }
        catch {
            $formatValid = $false
            $formatError = $_.Exception.Message
        }
        if ($spec.Kind -eq 'Notice') {
            # Check both the external file and the notice already hashed inside this ZIP.
            $report.Resources.NoticeBytesMatch = $bytesMatch -and (Test-BytesEqual -Left $resourceBytes -Right $packageBytes['app/THIRD-PARTY-NOTICES.txt'])
            $bytesMatch = $report.Resources.NoticeBytesMatch
        }
        $resourceChecks.Add([pscustomobject]@{
            Name = $spec.Name
            Kind = $spec.Kind
            SourceFile = $spec.Source
            Length = $resourceBytes.Length
            SHA256 = (Get-BytesSha256 -Bytes $resourceBytes)
            SourceSHA256 = (Get-BytesSha256 -Bytes $sourceBytes)
            FormatValid = $formatValid
            FormatDetails = $formatDetails
            FormatError = $formatError
            BytesMatch = $bytesMatch
            Passed = ($formatValid -and $bytesMatch)
        })
        if (-not $formatValid) { throw "Invalid embedded resource format: $($spec.Name). $formatError" }
        if (-not $bytesMatch) { throw "Embedded resource differs from its source bytes: $($spec.Name)" }
    }
    $report.Resources.Passed = $true
    $report.Passed = $true
    $report.Status = 'Passed'
    $report.CompletedAtUtc = [DateTime]::UtcNow.ToString('o')
    Write-VerificationReport
    Write-Host "Release verification passed: $reportPath"
}
catch {
    $failure = $_
    $report.Passed = $false
    $report.Status = 'Failed'
    $report.CompletedAtUtc = [DateTime]::UtcNow.ToString('o')
    $report.Error = $failure.Exception.Message
    try { Write-VerificationReport }
    catch { throw "Release verification failed ($($failure.Exception.Message)); writing the failure report also failed: $($_.Exception.Message)" }
    throw $failure
}
