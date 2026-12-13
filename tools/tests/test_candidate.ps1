#Requires -Version 7.0
# No application or installer runs. Each slot is a fresh directory inside this test's output.
param([string]$Output = (Join-Path $PSScriptRoot "../../artifacts/candidate-test-$([guid]::NewGuid().ToString('N'))"))
$ErrorActionPreference = 'Stop'
$pack = Join-Path $PSScriptRoot '../pack-candidate.ps1'
$testPublish = Join-Path $PSScriptRoot 'test_publish.ps1'
& $testPublish -Output $Output
$fixture = [IO.Path]::GetFullPath($Output, $PWD.ProviderPath)
$candidate = Join-Path $fixture 'candidate'
$second = Join-Path $fixture 'second'
$old = Join-Path $fixture 'previous-slot'
$new = Join-Path $fixture 'incoming-slot'

function Assert-Rejected([scriptblock]$action, [string]$expected) {
    try { & $action } catch {
        if ($_.Exception.Message -cne $expected) { throw }
        return
    }
    throw "Expected rejection: $expected"
}

$null = & $pack -Source (Join-Path $fixture 'publish') -Output $candidate
$zip = (Get-ChildItem -LiteralPath $candidate -Filter '*.zip' -File).FullName
$inventory = [IO.Path]::ChangeExtension($zip, '.sha256')
$manifest = [IO.File]::ReadAllLines($inventory)
function Assert-Copy($slot) {
    $observed = @(& $pack -Source $slot)
    if (Compare-Object $manifest $observed -CaseSensitive) { throw 'Copy differs from package.' }
}
function Assert-Archive($path) {
    $hashes = @(foreach ($file in $inventory, $zip) {
        $leaf = [IO.Path]::GetFileName($file)
        $hash = (Get-FileHash -LiteralPath (Join-Path $path $leaf)).Hash.ToLowerInvariant()
        "$hash  $leaf"
    })
    $expected = [IO.File]::ReadAllLines((Join-Path $candidate 'SHA256SUMS'))
    if (Compare-Object $expected $hashes -CaseSensitive) { throw 'Archive or manifest drift.' }
}

Assert-Archive $candidate
[IO.Compression.ZipFile]::ExtractToDirectory($zip, $old)
Assert-Copy $old

# Fail before resolving a share or traversing a junction, including an output grandparent.
$localOnly = 'Expected a local directory without links.'
$alias = Join-Path $fixture 'alias'
$null = New-Item -ItemType Junction -Path $alias -Target $old
& {
    function Get-Item { throw 'Unexpected path lookup.' }
    function Test-Path { throw 'Unexpected path lookup.' }
    $nested = Join-Path $fixture 'unused\parent\qa'
    function New-Item([string]$ItemType, [string]$Path) {
        if ($Path -ceq $nested) { throw 'Safe path reached creation.' }
        throw 'Unexpected path creation.'
    }
    $unc = '\\host.invalid\share\publish'
    Assert-Rejected { & $testPublish -Output $nested } 'Safe path reached creation.'
    Assert-Rejected { & $testPublish -Output $unc } $localOnly
    Assert-Rejected { & $testPublish -Output "$alias\notices\missing\qa" } $localOnly
    Assert-Rejected { & $testPublish -Output $alias } 'Expected a new test directory.'
    Assert-Rejected { & $pack -Source $unc } $localOnly
    Assert-Rejected { & $pack -Source $old -Output $unc } $localOnly
    function Get-PSDrive { [pscustomobject]@{ Root = $unc } }
    Assert-Rejected { & $testPublish -Output $nested } $localOnly
    Assert-Rejected { & $pack -Source $old } $localOnly
}
Assert-Rejected { & $pack -Source "$alias\notices" } $localOnly
Assert-Rejected { & $pack -Source $old -Output "$alias\notices\candidate" } $localOnly

[IO.File]::SetLastWriteTimeUtc((Join-Path $old 'App.xbf'), [DateTime]::UtcNow)
$null = & $pack -Source $old -Output $second
Assert-Archive $second
Assert-Rejected { & $pack -Source $old -Output $candidate } 'Choose a new archive directory outside the publish.'
Assert-Archive $candidate

# A bad incoming copy must be detectable without altering the previously checked slot.
[IO.Compression.ZipFile]::ExtractToDirectory($zip, $new)
Assert-Copy $new
[IO.File]::AppendAllText((Join-Path $new 'App.xbf'), 'copy failure')
Assert-Rejected { Assert-Copy $new } 'Copy differs from package.'
$failed = Join-Path $fixture 'failed'
[IO.File]::Copy((Join-Path $old 'App.xbf'), (Join-Path $new 'App.xbf'), $true)
$hostExe = Join-Path $new 'Cerith.WidgetHost.exe'
# Change only the COFF machine field after the PE signature. Keep the original version resources.
$bytes = [IO.File]::ReadAllBytes($hostExe)
$offset = [BitConverter]::ToInt32($bytes, 0x3c) + 4
[BitConverter]::GetBytes([uint16][System.Reflection.PortableExecutable.Machine]::Arm64).CopyTo($bytes, $offset)
[IO.File]::WriteAllBytes($hostExe, $bytes)
Assert-Rejected { & $pack -Source $new -Output $failed } 'Wrong Cerith component: Cerith.WidgetHost.exe'
foreach ($wrong in 'Cerith.TelemetryService.exe', 'Cerith.WidgetHost.dll') {
    [IO.File]::Copy((Join-Path $old $wrong), $hostExe, $true)
    Assert-Rejected { & $pack -Source $new -Output $failed } 'Wrong Cerith component: Cerith.WidgetHost.exe'
}
[IO.File]::Copy((Join-Path $old 'Cerith.WidgetHost.exe'), $hostExe, $true)
$dll = Join-Path $new 'HidSharp.dll'
$hostDll = Join-Path $new 'Cerith.WidgetHost.dll'
[IO.File]::Copy($dll, $hostDll, $true)
Assert-Rejected { & $pack -Source $new -Output $failed } 'Wrong source revision: Cerith.WidgetHost.dll'
[IO.File]::Copy((Join-Path $old 'Cerith.WidgetHost.dll'), $hostDll, $true)
[IO.File]::AppendAllText($dll, 'synthetic damage')
Assert-Rejected { & $pack -Source $new -Output $failed } 'Package checksum mismatch: HidSharp.dll'
[IO.File]::Copy((Join-Path $old 'HidSharp.dll'), $dll, $true)
[IO.File]::WriteAllText((Join-Path $new 'foreign.log'), 'not part of Cerith')
Assert-Rejected { & $pack -Source $new -Output $failed } 'Unexpected file in publish.'
if (Test-Path -LiteralPath $failed) { throw 'Invalid publish exposed as a candidate.' }
Assert-Copy $old
Write-Host "Candidate checks passed: $($manifest.Count) files. Unsigned local output: $candidate"
