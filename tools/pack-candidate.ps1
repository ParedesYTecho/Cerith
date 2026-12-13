#Requires -Version 7.0
# Inspect a trusted local win-x64 publish. With -Output, also stage a new unsigned QA archive.
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Source,
    [ValidateNotNullOrEmpty()][string]$Output
)
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '..'
$revision = git -C $root rev-parse --verify HEAD
if ($LASTEXITCODE -or $revision -cnotmatch '^[a-f0-9]{40}$') { throw 'Expected a Git checkout.' }
$reparse = [IO.FileAttributes]::ReparsePoint
function Get-LocalDirectory([string]$Path, [switch]$New) {
    $failure = 'Expected a local directory without links.'
    if ($Path -match '^[\\/]{2}') { throw $failure }
    $full = [IO.Path]::GetFullPath($Path, $PWD.ProviderPath)
    $drive = [IO.Path]::GetPathRoot($full)
    if ($drive -notmatch '^[a-z]:\\$' -or $full.Substring(2).Contains(':') -or
        [IO.DriveInfo]::new($drive).DriveType -notin 'Fixed', 'Removable' -or
        (Get-PSDrive -Name $drive[0]).Root -ne $drive) { throw $failure }

    # Walk from the volume down; looking up a child first can already traverse a junction.
    $entry = [IO.DirectoryInfo]::new($full)
    $cursor = if ($New) { $entry.Parent } else { $entry }
    $parents = [Collections.Generic.Stack[IO.DirectoryInfo]]::new()
    while ($cursor) { $parents.Push($cursor); $cursor = $cursor.Parent }
    foreach ($part in $parents) {
        if (-not $part.Exists -or $part.Attributes -band $reparse) { throw $failure }
    }
    return $entry
}
$directory = Get-LocalDirectory $Source
if ($PSBoundParameters.ContainsKey('Output')) {
    $target = Get-LocalDirectory $Output -New
    $destination = $target.FullName
    if ($target.Attributes -ne -1 -or
        $destination.StartsWith($directory.FullName.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Choose a new archive directory outside the publish.'
    }
}

# The two .deps.json files omit native components. Pin the actual third-party payload.
$expected = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
foreach ($line in [IO.File]::ReadAllLines((Join-Path $PSScriptRoot 'win-x64.sha256'))) {
    if ($line -cnotmatch '^([a-f0-9]{64})  ([A-Za-z0-9_.-]+\.dll)$') { throw 'Invalid win-x64 inventory.' }
    $expected.Add($Matches[2], $Matches[1])
}
$cerith = 'Cerith.Core.dll', 'Cerith.TelemetryService.dll', 'Cerith.TelemetryService.exe',
    'Cerith.WidgetHost.dll', 'Cerith.WidgetHost.exe'
foreach ($name in ($cerith + 'Cerith.WidgetHost.pri', 'Cerith.WidgetHost.deps.json',
    'Cerith.WidgetHost.runtimeconfig.json', 'Cerith.TelemetryService.deps.json',
    'Cerith.TelemetryService.runtimeconfig.json')) {
    $expected.Add($name, '')
}
foreach ($xaml in Get-ChildItem -LiteralPath (Join-Path $root 'src/Cerith.WidgetHost') -Filter '*.xaml' -File) {
    $expected.Add(($xaml.BaseName + '.xbf'), '')
}
foreach ($name in 'LICENSE', 'LICENSE-EXCEPTION.md', 'THIRD-PARTY-NOTICES.md', 'notices/SHA256SUMS',
    'notices/HidSharp-2.6.4.txt', 'notices/MPL-2.0.txt', 'notices/PawnIO.Modules-0.2.2.txt') {
    $expected.Add($name, (Get-FileHash -LiteralPath (Join-Path $root $name)).Hash)
}
$loaderNotice = 'PresentMonAPI2Loader.LICENSE.txt'
$expected.Add($loaderNotice, (Get-FileHash -LiteralPath (Join-Path $root "src/Cerith.TelemetryService/native/$loaderNotice")).Hash)

$files = [Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
$product = $null
foreach ($prefix in '', 'notices/') {
    $path = Join-Path $directory.FullName $prefix
    foreach ($item in Get-ChildItem -LiteralPath $path -Force) {
        if ($item.Attributes -band $reparse -or $item.LinkType) { throw 'Unexpected link in publish.' }
        $name = $prefix + $item.Name
        if ($name -ceq 'notices' -and $item.PSIsContainer) { continue }
        if ($item.PSIsContainer -or -not $expected.ContainsKey($name)) { throw 'Unexpected file in publish.' }
        if ($item.Length -eq 0) { throw "Empty package file: $name" }
        if ($cerith -ccontains $name) {
            $info = $item.VersionInfo
            $version = $info.ProductVersion
            if ($version -cnotlike "*+$revision" -or ($product -and $version -cne $product)) {
                throw "Wrong source revision: $name"
            }
            $product = $version
            $managed = $item.Extension -ceq '.dll'
            $pe = [System.Reflection.PortableExecutable.PEReader]::new($item.OpenRead())
            try {
                # The native apphost copies the managed assembly's version resource, including OriginalFilename.
                if ($info.OriginalFilename -cne ($item.BaseName + '.dll') -or $pe.HasMetadata -ne $managed -or
                    (-not $managed -and $pe.PEHeaders.CoffHeader.Machine -ne 'Amd64')) {
                    throw "Wrong Cerith component: $name"
                }
                if ($managed -and $pe.ReadDebugDirectory().Type -contains 'CodeView') {
                    throw "$name contains a debug path."
                }
            } finally { $pe.Dispose() }
        }
        $digest = (Get-FileHash -LiteralPath $item.FullName).Hash.ToLowerInvariant()
        if ($expected[$name] -and $expected[$name] -ne $digest) { throw "Package checksum mismatch: $name" }
        $files.Add($name, $digest)
    }
}
if ($files.Count -ne $expected.Count) { throw 'Incomplete package inventory.' }
$manifest = foreach ($name in $files.Keys) { "$($files[$name])  $name" }
if (-not $PSBoundParameters.ContainsKey('Output')) { return $manifest }

function Assert-CleanCheckout {
    $head = git -C $root rev-parse --verify HEAD
    if ($LASTEXITCODE -or $head -cne $revision) { throw 'Source revision changed.' }
    $status = git -C $root status --porcelain --untracked-files=normal
    if ($LASTEXITCODE -or $status) { throw 'Archive requires a clean checkout.' }
}
Assert-CleanCheckout
$parent = $target.Parent
$stage = Join-Path $parent.FullName "cerith-$([guid]::NewGuid().ToString('N')).tmp"
$null = New-Item -ItemType Directory -Path $stage
$base = "cerith-$($revision.Substring(0,7))-win-x64"
$zip = Join-Path $stage "$base.zip"
$archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($name in $files.Keys) {
        $entry = $archive.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
        $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
        $entry.ExternalAttributes = 0
        $stream = $entry.Open()
        try {
            $inputFile = [IO.File]::OpenRead((Join-Path $directory.FullName $name))
            try { $inputFile.CopyTo($stream) } finally { $inputFile.Dispose() }
        } finally { $stream.Dispose() }
    }
} finally { $archive.Dispose() }

# Re-read the compressed bytes before exposing the archive. A changed input must not get a fresh digest.
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    foreach ($entry in $archive.Entries) {
        $stream = $entry.Open()
        try { $digest = (Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
        if ($digest -ne $files[$entry.FullName] -or -not $files.Remove($entry.FullName)) {
            throw 'Unexpected or changed archive entry.'
        }
    }
    if ($files.Count) { throw 'Missing archive entries.' }
} finally { $archive.Dispose() }
$utf8 = [Text.UTF8Encoding]::new($false)
[IO.File]::WriteAllLines((Join-Path $stage "$base.sha256"), [string[]]$manifest, $utf8)
$checksums = foreach ($file in "$base.sha256", "$base.zip") {
    $hash = (Get-FileHash -LiteralPath (Join-Path $stage $file)).Hash.ToLowerInvariant()
    "$hash  $file"
}
[IO.File]::WriteAllLines((Join-Path $stage 'SHA256SUMS'), [string[]]$checksums, $utf8)
Assert-CleanCheckout
[IO.Directory]::Move($stage, $destination)
$checksums
