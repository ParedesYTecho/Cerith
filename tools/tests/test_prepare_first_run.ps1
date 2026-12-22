#Requires -Version 7.0
# Local synthetic ZIP and canary only. No Sandbox, Cerith or provider is started.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../candidate-path.ps1')
$prepare = Join-Path $PSScriptRoot '../prepare-first-run.ps1'
$base = Get-CandidateDirectory (Join-Path $PSScriptRoot '../../artifacts') -New
if ($base.Attributes -eq -1) { $null = [IO.Directory]::CreateDirectory($base.FullName) }
$base = (Get-CandidateDirectory $base.FullName).FullName
$scratch = (New-Item -ItemType Directory -Path (Join-Path $base ('sandbox-tests-' + [guid]::NewGuid().ToString('N')))).FullName
$sourceDir = (New-Item -ItemType Directory -Path (Join-Path $scratch 'source')).FullName
$zip = Join-Path $sourceDir 'tiny.zip'
$fixture = [IO.Compression.ZipFile]::Open($zip, 'Create')
try { $null = $fixture.CreateEntry('dummy.txt') } finally { $fixture.Dispose() }
$pin = (Get-FileHash -LiteralPath $zip).Hash
[IO.File]::WriteAllText((Join-Path $sourceDir 'not-to-share.txt'), 'sibling canary')
$script:n = 0
function Assert([bool]$Condition,[string]$Message) {
    if (-not $Condition) { throw $Message }
    $script:n++
}
function Expect-Failure([scriptblock]$Run, [string]$Explanation) {
    try { & $Run; $thrown = $false } catch { $thrown = $true }
    Assert $thrown $Explanation
}
function Count-Handoffs { @(Get-ChildItem -LiteralPath $base -Directory -Filter 'first-run-*').Count }
$before = Count-Handoffs
Expect-Failure { & $prepare -Archive $zip -Sha256 ('0' * 64) } 'Wrong SHA accepted'
Expect-Failure { & $prepare -Archive $zip -Sha256 'short' } 'Invalid pin accepted'
Expect-Failure { & $prepare -Archive (Join-Path $scratch 'missing.zip') -Sha256 $pin } 'Missing input accepted'
Expect-Failure { & $prepare -Archive (Join-Path $sourceDir 'not-to-share.txt') -Sha256 $pin } 'Non-ZIP path accepted'
Expect-Failure { & $prepare -Archive '\\.\unavailable\tiny.zip' -Sha256 $pin } 'Device path accepted'
$junction = (New-Item -ItemType Junction -Path (Join-Path $scratch 'alias') -Target $sourceDir).FullName
try { Expect-Failure { & $prepare -Archive (Join-Path $junction 'tiny.zip') -Sha256 $pin } 'Reparse-point folder accepted' }
finally { [IO.Directory]::Delete($junction, $false) }
Assert ((Count-Handoffs) -eq $before) 'Failure wrote a handoff'
$handoff = & $prepare -Archive $zip -Sha256 $pin.ToLowerInvariant()
$xml = [xml][IO.File]::ReadAllText($handoff.Config)
$mappings = $xml.SelectNodes('/Configuration/MappedFolders/MappedFolder')
Assert ($mappings.Count -eq 1) 'Expected exactly one mapped directory'
$map = $mappings[0]
Assert ($map.ReadOnly -ceq 'true') 'Writable mapping'
Assert ($map.SandboxFolder -ceq 'C:\CerithInput') 'Unexpected guest path'
Assert ($map.HostFolder -ceq (Split-Path -LiteralPath $handoff.StagedArchive)) 'Not mapping the staged copy'
Assert ($map.HostFolder -ne $sourceDir -and $map.HostFolder -ne (Split-Path -LiteralPath $handoff.Config)) 'Input directory or config is exposed'
$files = @(Get-ChildItem -LiteralPath $map.HostFolder -Force)
Assert ($files.Count -eq 1 -and $files[0].Name -ceq 'candidate.zip') 'Neighbor or unexpected file exposed'
Assert ((Get-FileHash -LiteralPath $handoff.StagedArchive).Hash -eq $pin) 'Staged copy differs'
Assert ($null -eq $xml.SelectSingleNode('//LogonCommand | //Command')) 'Unexpected execution'
foreach ($name in 'Networking','VGpu','AudioInput','VideoInput','PrinterRedirection','ClipboardRedirection') {
    Assert ($xml.SelectSingleNode("/Configuration/$name").InnerText -ceq 'Disable') "$name is not disabled"
}
Assert ($handoff.Launched -eq $false) 'Unexpected launch flag'
$old = (Get-FileHash -LiteralPath $handoff.Config).Hash
$repeat = & $prepare -Archive $zip -Sha256 $pin
Assert ($repeat.Config -ne $handoff.Config -and $repeat.StagedArchive -ne $handoff.StagedArchive) 'Rerun reused staging'
Assert ($old -eq (Get-FileHash -LiteralPath $handoff.Config).Hash) 'Rerun changed previous handoff'
"PASS: $n assertions (offline configuration only; guest not launched)."
