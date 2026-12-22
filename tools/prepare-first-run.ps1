#Requires -Version 7.0
<#
.SYNOPSIS
Prepare an offline Windows Sandbox handoff; do not start a sandbox or Cerith.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$Sha256
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'candidate-path.ps1')

# Reject network/device paths before asking the filesystem to resolve anything.
if ($Archive -match '^[\\/]{2}') { throw 'Use a local candidate ZIP.' }
$file = [IO.FileInfo]::new([IO.Path]::GetFullPath($Archive, $PWD.ProviderPath))
if ($file.Name -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]*\.zip$') { throw 'Use a local candidate ZIP.' }
$null = Get-CandidateDirectory $file.DirectoryName
if (-not $file.Exists -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Expected a regular local candidate ZIP.'
}
$root = Get-CandidateDirectory (Join-Path $PSScriptRoot '../artifacts') -New
# Windows Sandbox expands %VARS% on supported versions; never emit an ambiguous mapping.
if ($root.FullName.Contains('%')) { throw 'Use a checkout without percent signs in its path.' }

# Hash and copy through the same locked handle; no extraction or execution on the host.
$source = [IO.File]::Open($file.FullName, 'Open', 'Read', 'Read')
try {
    if ($source.Length -eq 0) { throw 'Empty candidate ZIP.' }
    $actual = (Get-FileHash -InputStream $source -Algorithm SHA256).Hash
    if ($actual -ne $Sha256) { throw 'Candidate ZIP does not match the trusted SHA-256.' }
    if ($root.Attributes -eq -1) { $null = [IO.Directory]::CreateDirectory($root.FullName) }
    $artifacts = Get-CandidateDirectory $root.FullName
    $sandbox = Join-Path $artifacts.FullName ('first-run-' + [guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $sandbox
    $mapped = (New-Item -ItemType Directory -Path (Join-Path $sandbox 'input')).FullName
    $staged = Join-Path $mapped 'candidate.zip'
    $dest = [IO.File]::Open($staged, 'CreateNew', 'Write', 'None')
    try { $source.Position = 0; $source.CopyTo($dest) } finally { $dest.Dispose() }
} finally { $source.Dispose() }
if ((Get-FileHash -LiteralPath $staged -Algorithm SHA256).Hash -ne $Sha256) {
    throw 'Staged copy failed verification; no sandbox configuration was created.'
}

# The config sits outside the one-file share. No LogonCommand, uplink or writable host mapping.
$config = Join-Path $sandbox 'FirstRun.wsb'
$xml = [xml]@'
<Configuration>
  <Networking>Disable</Networking>
  <VGpu>Disable</VGpu>
  <AudioInput>Disable</AudioInput>
  <VideoInput>Disable</VideoInput>
  <PrinterRedirection>Disable</PrinterRedirection>
  <ClipboardRedirection>Disable</ClipboardRedirection>
  <MappedFolders>
    <MappedFolder>
      <HostFolder/>
      <SandboxFolder>C:\CerithInput</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
  </MappedFolders>
</Configuration>
'@
$xml.Configuration.MappedFolders.MappedFolder.HostFolder = $mapped
$handle = [IO.File]::Open($config, 'CreateNew', 'Write', 'None')
try { $xml.Save($handle) } finally { $handle.Dispose() }
[pscustomobject]@{ Config = $config; StagedArchive = $staged; Sha256 = $actual; Launched = $false }
