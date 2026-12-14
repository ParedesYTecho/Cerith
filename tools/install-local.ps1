#Requires -Version 7.0
# Offline prototype. Only operate on a private QA fixture in this checkout, never an installed copy.
param(
    [Parameter(Mandatory)][ValidateSet('Install','Update','Restore','Retire')][string]$Action,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-f]{32}\z')][string]$Id,
    [string]$Archive, [ValidatePattern('\A[0-9a-f]{64}\z')][string]$Sha256,
    [ValidatePattern('\A[0-9a-f]{32}\z')][string]$Saved
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Windows only.' }
$installing = $Action -in 'Install','Update'
if ($installing -ne [bool]$Archive -or $installing -ne [bool]$Sha256 -or
    ($Action -eq 'Restore') -ne [bool]$Saved) { throw 'Specify an archive and hash for Install/Update or a saved ID for Restore.' }
. (Join-Path $PSScriptRoot 'candidate-path.ps1')
$base = (Get-CandidateDirectory (Join-Path $PSScriptRoot '../artifacts')).FullName
$root = Join-Path $base "cerith-local-$Id"
$current = Join-Path $root 'current'
$receipt = '.cerith-qa.sha256'
$required = @(
    'Cerith.WidgetHost.exe', 'Cerith.TelemetryService.exe', 'Cerith.Core.dll', 'Cerith.WidgetHost.dll',
    'Cerith.TelemetryService.dll', 'Cerith.WidgetHost.deps.json', 'Cerith.TelemetryService.deps.json',
    'Cerith.WidgetHost.runtimeconfig.json', 'Cerith.TelemetryService.runtimeconfig.json',
    'Cerith.WidgetHost.pri', 'App.xbf', 'LICENSE', 'LICENSE-EXCEPTION.md', 'THIRD-PARTY-NOTICES.md',
    'notices/SHA256SUMS', 'PresentMonAPI2Loader.LICENSE.txt'
)

function Assert-File([string]$Path, [long]$Limit) {
    $file = Get-Item -LiteralPath $Path -Force
    if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint -or $file.PSIsContainer -or
        $file.LinkType -or $file.Length -lt 1 -or $file.Length -gt $Limit) { throw 'Expected a bounded file without links.' }
}

# The pin comes from outside the bundle. This companion manifest must agree with every ZIP member.
function Read-Inventory([string]$Path) {
    Assert-File $Path 32KB
    $files = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $windowsNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($line in [IO.File]::ReadAllLines($Path)) {
        if ($line -cnotmatch '\A([0-9a-f]{64})  (.{1,128})\z') { throw 'Invalid inventory.' }
        $name = $Matches[2]
        $hash = $Matches[1]
        if ((-not $required.Contains($name) -and
            $name -cnotmatch '\A(?:[a-zA-Z0-9][a-zA-Z0-9_.-]*\.(?:dll|xbf)|notices/[a-zA-Z0-9][a-zA-Z0-9_.-]*\.txt)\z') -or
            $name -match '\A(?:notices/)?(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\.' -or
            -not $windowsNames.Add($name)) { throw 'Invalid or duplicate inventory name.' }
        $files.Add($name, $hash)
    }
    foreach ($name in $required) {
        if (-not $files.ContainsKey($name)) { throw 'Incomplete Cerith inventory.' }
    }
    return $files
}

function Open-Package {
    if ($Archive -match '^[\\/]{2}') { throw 'Expected a local directory without links.' }
    $path = [IO.Path]::GetFullPath($Archive, $PWD.ProviderPath)
    $null = Get-CandidateDirectory ([IO.Path]::GetDirectoryName($path))
    if ([IO.Path]::GetFileName($path) -cnotmatch '\A[A-Za-z0-9][A-Za-z0-9_.-]*\.zip\z' -or
        [IO.Path]::GetFileName($path) -match '\A(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\.' -or
        $path.StartsWith("$root\", [StringComparison]::OrdinalIgnoreCase)) { throw 'Expected a separate ZIP.' }
    Assert-File $path 128MB
    $stream = [IO.File]::OpenRead($path)
    $zip = $null
    try {
        if ((Get-FileHash -InputStream $stream).Hash -ne $Sha256) { throw 'Archive SHA-256 mismatch.' }
        $stream.Position = 0
        $files = Read-Inventory ([IO.Path]::ChangeExtension($path, '.sha256'))
        $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read)
        $total = 0L
        $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        if ($zip.Entries.Count -ne $files.Count) { throw 'Invalid archive entries.' }
        foreach ($entry in $zip.Entries) {
            $total += $entry.Length
            if ($entry.ExternalAttributes -ne 0 -or $entry.Length -lt 1 -or $entry.Length -gt 64MB -or
                $total -gt 128MB -or -not $files.ContainsKey($entry.FullName) -or
                -not $seen.Add($entry.FullName)) { throw 'Invalid archive entries.' }
            $data = $entry.Open()
            try { $hash = (Get-FileHash -InputStream $data).Hash } finally { $data.Dispose() }
            if ($hash -ne $files[$entry.FullName]) { throw 'Entry SHA-256 mismatch.' }
        }
        return [pscustomobject]@{ Zip = $zip; Files = $files }
    }
    catch {
        if ($zip) { $zip.Dispose() }
        $stream.Dispose()
        throw
    }
}

function Assert-Slot([string]$Path) {
    $null = Get-CandidateDirectory $Path
    $files = Read-Inventory (Join-Path $Path $receipt)
    foreach ($prefix in '', 'notices/') {
        $dir = Get-CandidateDirectory (Join-Path $Path $prefix)
        foreach ($file in Get-ChildItem -LiteralPath $dir.FullName -Force) {
            if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint -or $file.LinkType) {
                throw 'Unrecognized or changed slot.'
            }
            $name = $prefix + $file.Name
            if ($name.Equals($receipt) -or ($name.Equals('notices') -and $file.PSIsContainer)) { continue }
            if ($file.PSIsContainer -or $file.Length -gt 64MB -or -not $files.ContainsKey($name) -or
                (Get-FileHash -LiteralPath $file.FullName).Hash -ne $files[$name]) {
                throw 'Unrecognized or changed slot.'
            }
            $null = $files.Remove($name)
        }
    }
    if ($files.Count) { throw 'Unrecognized or changed slot.' }
}

# Restrict every move to direct siblings. Never overwrite, delete or move an unrecognized tree.
function Rename-Slot([string]$Source, [string]$Leaf) {
    $dir = Get-CandidateDirectory $Source
    $target = Get-CandidateDirectory (Join-Path $root $Leaf) -New
    if (-not $dir.Parent.FullName.Equals($root) -or -not $target.Parent.FullName.Equals($root) -or
        $target.Attributes -ne -1) { throw 'Expected a new sibling slot.' }
    Rename-Item -LiteralPath $dir.FullName -NewName $Leaf
}

$marker = Join-Path $root '.cerith-local'
$owner = "Cerith local QA v1 $Id"
if ($Action -eq 'Install') {
    if ((Get-CandidateDirectory $root -New).Attributes -ne -1) { throw 'Use a new fixture ID.' }
}
else {
    $null = Get-CandidateDirectory $root
    Assert-File $marker 128
    if (-not [IO.File]::ReadAllText($marker).Equals($owner)) { throw 'Not this QA fixture.' }
}

$package = $lease = $incoming = $savedId = $null
try {
    if ($installing) { $package = Open-Package }
    if ($Action -eq 'Install') {
        $null = New-Item -ItemType Directory -Path $root
        $null = New-Item -ItemType File -Path $marker -Value $owner
    }
    $lease = [IO.File]::Open($marker, 'Open', 'Read', 'None')
    $active = (Get-CandidateDirectory $current -New).Attributes -ne -1
    if ($active) { Assert-Slot $current }
    elseif ($Action -in 'Retire','Update') { throw 'Missing active slot. Restore a saved ID.' }

    if ($installing) {
        $incoming = Join-Path $root "incoming-$([guid]::NewGuid().ToString('N'))"
        $null = New-Item -ItemType Directory -Path $incoming
        $null = New-Item -ItemType Directory -Path (Join-Path $incoming 'notices')
        foreach ($entry in $package.Zip.Entries) {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $incoming $entry.FullName), $false)
        }
        $lines = foreach ($name in $package.Files.Keys) { "$($package.Files[$name])  $name" }
        [IO.File]::WriteAllLines((Join-Path $incoming $receipt), [string[]]$lines)
        Assert-Slot $incoming
    }
    elseif ($Action -eq 'Restore') {
        $incoming = Join-Path $root "saved-$Saved"
        Assert-Slot $incoming
    }

    if ($active) {
        $savedId = [guid]::NewGuid().ToString('N')
        Rename-Slot $current "saved-$savedId"
    }
    if ($incoming) {
        try { Rename-Slot $incoming 'current' }
        catch {
            if ($savedId) {
                try { Rename-Slot (Join-Path $root "saved-$savedId") 'current' }
                catch { throw "Activation and recovery failed. Inspect saved ID $savedId." }
            }
            throw
        }
    }
    [pscustomobject]@{
        Root = $root
        Active = if ($incoming) { Join-Path $current 'Cerith.WidgetHost.exe' }
        Saved = $savedId
    }
}
finally {
    if ($lease) { $lease.Dispose() }
    if ($package) { $package.Zip.Dispose() }
}
