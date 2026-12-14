#Requires -Version 7.0
# Tiny text-only archives. Never launch their contents or touch a real installation.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../candidate-path.ps1')
$install = Join-Path $PSScriptRoot '../install-local.ps1'
$artifacts = Get-CandidateDirectory (Join-Path $PSScriptRoot '../../artifacts') -New
if ($artifacts.Attributes -eq -1) { $null = New-Item -ItemType Directory -Path $artifacts.FullName }
$base = (Get-CandidateDirectory $artifacts.FullName).FullName
$id = [guid]::NewGuid().ToString('N')
$fixture = (New-Item -ItemType Directory -Path (Join-Path $base "local-tests-$id")).FullName
$root = Join-Path $base "cerith-local-$id"
$current = Join-Path $root 'current'
$names = @(
    'Cerith.WidgetHost.exe', 'Cerith.TelemetryService.exe', 'Cerith.Core.dll', 'Cerith.WidgetHost.dll',
    'Cerith.TelemetryService.dll', 'Cerith.WidgetHost.deps.json', 'Cerith.TelemetryService.deps.json',
    'Cerith.WidgetHost.runtimeconfig.json', 'Cerith.TelemetryService.runtimeconfig.json',
    'Cerith.WidgetHost.pri', 'App.xbf', 'LICENSE', 'LICENSE-EXCEPTION.md', 'THIRD-PARTY-NOTICES.md',
    'notices/SHA256SUMS', 'notices/Sample.txt', 'PresentMonAPI2Loader.LICENSE.txt', 'Example.dll'
)
function New-Fixture([string[]]$Names, [string]$Label, [string]$Fault = '') {
    $file = Join-Path $fixture "$([guid]::NewGuid().ToString('N')).zip"
    $zip = [IO.Compression.ZipFile]::Open($file, 'Create')
    try {
        $manifest = foreach ($name in $Names) {
            $entry = $zip.CreateEntry($name)
            $entry.ExternalAttributes = if ($Fault -eq 'link') { 1024 } else { 0 }
            $bytes = [Text.Encoding]::UTF8.GetBytes("$Label/$name")
            $output = $entry.Open()
            try { $output.Write($bytes, 0, $bytes.Length) } finally { $output.Dispose() }
            $hash = (Get-FileHash -InputStream ([IO.MemoryStream]::new($bytes))).Hash.ToLowerInvariant()
            if ($Fault -eq 'wrong hash') { $hash = '0' * 64 }
            "$hash  $name"
        }
        if ($Fault -eq 'duplicate') { $null = $zip.CreateEntry($Names[0]) }
        if ($Fault -eq 'extra') { $null = $zip.CreateEntry('../outside.txt') }
    }
    finally { $zip.Dispose() }
    [IO.File]::WriteAllLines([IO.Path]::ChangeExtension($file, '.sha256'), [string[]]$manifest)
    return @{ Archive = $file; Sha256 = (Get-FileHash -LiteralPath $file).Hash }
}
function Expect-Failure([scriptblock]$Action, [string]$Reason) {
    try { & $Action } catch {
        if ($_.Exception.Message -cne $Reason) { throw }
        return
    }
    throw "Expected rejection: $Reason"
}
function Assert-Version([string]$Label, [string]$Slot = $current) {
    foreach ($name in $names) {
        if ([IO.File]::ReadAllText((Join-Path $Slot $name)) -cne "$Label/$name") { throw "Changed $name." }
    }
}

$one = New-Fixture $names 'one'
$two = New-Fixture $names 'two'
$first = & $install -Action Install -Id $id @one
if ($first.Active -cne (Join-Path $current 'Cerith.WidgetHost.exe') -or $first.Saved) { throw 'Wrong active path.' }
Assert-Version 'one'
Expect-Failure { & $install -Action Install -Id $id @two } 'Use a new fixture ID.'
$kept = Join-Path $root 'synthetic-data.txt'
[IO.File]::WriteAllText($kept, 'keep')

$update = & $install -Action Update -Id $id @two
Assert-Version 'two'
Assert-Version 'one' (Join-Path $root "saved-$($update.Saved)")
$undo = & $install -Action Restore -Id $id -Saved $update.Saved
Assert-Version 'one'
Assert-Version 'two' (Join-Path $root "saved-$($undo.Saved)")
$removed = & $install -Action Retire -Id $id
if ($removed.Active -or [IO.Directory]::Exists($current)) { throw 'Retirement left an active path.' }
$null = & $install -Action Restore -Id $id -Saved $removed.Saved
Assert-Version 'one'
Write-Host 'PASS install / update / rollback / retire / restore'

$bad = $one.Clone()
$bad.Sha256 = 'f' * 64
Expect-Failure { & $install -Action Update -Id $id @bad } 'Archive SHA-256 mismatch.'
$bad = New-Fixture ($names | Where-Object { $_ -ne 'Cerith.WidgetHost.exe' }) 'missing'
Expect-Failure { & $install -Action Update -Id $id @bad } 'Incomplete Cerith inventory.'
foreach ($unsafe in '../outside.txt', '/abs.dll', 'x\y.dll', 'x:stream.dll', 'NUL.dll',
        'notices/CoM4.txt', 'CONIN$.dll', 'x.dll.', 'start.ps1', 'UNEXPECTED.exe', 'example.dll', "LICENSE$([char]0xad)") {
    $bad = New-Fixture ($names + $unsafe) 'invalid'
    Expect-Failure { & $install -Action Update -Id $id @bad } 'Invalid or duplicate inventory name.'
}
foreach ($fault in 'duplicate','extra','link') {
    $bad = New-Fixture $names 'invalid' $fault
    Expect-Failure { & $install -Action Update -Id $id @bad } 'Invalid archive entries.'
}
$bad = New-Fixture $names 'invalid' 'wrong hash'
Expect-Failure { & $install -Action Update -Id $id @bad } 'Entry SHA-256 mismatch.'
if (Get-ChildItem -LiteralPath $root -Filter 'incoming-*') { throw 'Rejected input reached staging.' }
Assert-Version 'one'
Write-Host 'PASS path, inventory, archive, hash and link rejections before staging'

# Fail after the old current has moved. The original slot must be restored, not silently replaced.
& {
    function Rename-Item([string]$LiteralPath, [string]$NewName) {
        if ([IO.Path]::GetFileName($LiteralPath) -like 'incoming-*' -and $NewName -ceq 'current') {
            if ([IO.Directory]::Exists($current)) { throw 'Fault fired before activation.' }
            throw 'Synthetic activation failure.'
        }
        Microsoft.PowerShell.Management\Rename-Item -LiteralPath $LiteralPath -NewName $NewName
    }
    Expect-Failure { & $install -Action Update -Id $id @two } 'Synthetic activation failure.'
}
Assert-Version 'one'
$preserved = Join-Path $root "saved-$($undo.Saved)"
[IO.File]::AppendAllText((Join-Path $preserved 'App.xbf'), 'changed')
Expect-Failure { & $install -Action Restore -Id $id -Saved $undo.Saved } 'Unrecognized or changed slot.'
Assert-Version 'one'

$reparse = Join-Path $fixture 'linked'
$null = New-Item -ItemType Junction -Path $reparse -Target $root
$alias = Join-Path $reparse 'file.zip'
Expect-Failure { & $install -Action Update -Id $id -Archive $alias -Sha256 $one.Sha256 } 'Expected a local directory without links.'
Expect-Failure { & $install -Action Update -Id $id -Archive '\\host.invalid\share\file.zip' -Sha256 $one.Sha256 } 'Expected a local directory without links.'
$other = [guid]::NewGuid().ToString('N')
$otherRoot = Join-Path $base "cerith-local-$other"
$null = New-Item -ItemType Junction -Path $otherRoot -Target $root
Expect-Failure { & $install -Action Retire -Id $other } 'Expected a local directory without links.'
# PowerShell's culture-aware comparisons can ignore a soft hyphen; NTFS does not.
$lookalike = [guid]::NewGuid().ToString('N')
$instance = & $install -Action Install -Id $lookalike @one
$extra = Join-Path $instance.Root "current/notices$([char]0xad)"
$null = New-Item -ItemType Directory -Path $extra
Expect-Failure { & $install -Action Retire -Id $lookalike } 'Unrecognized or changed slot.'
if (-not [IO.Directory]::Exists($extra)) { throw 'Moved an unrelated directory.' }
[IO.File]::AppendAllText((Join-Path $instance.Root '.cerith-local'), [string][char]0xad)
Expect-Failure { & $install -Action Retire -Id $lookalike } 'Not this QA fixture.'
[IO.File]::WriteAllText((Join-Path $current 'unrelated.txt'), 'do not move')
Expect-Failure { & $install -Action Retire -Id $id } 'Unrecognized or changed slot.'
Assert-Version 'one'
if ([IO.File]::ReadAllText($kept) -cne 'keep') { throw 'Changed unrelated data.' }
Write-Host 'PASS failed activation recovery, tampered backup, linked paths and retained data'
