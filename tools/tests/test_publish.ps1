#Requires -Version 7.0
# Windows package smoke test. Keep the local output for inspection; do not launch or install it.
param([string]$Output = (Join-Path $PSScriptRoot "../../artifacts/publish-test-$([guid]::NewGuid().ToString('N'))"))
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '../..'
$publish = Join-Path $root 'publish.ps1'
. (Join-Path $PSScriptRoot '../candidate-path.ps1')
$target = Get-CandidateDirectory $Output -New -AllowMissingParents
if ($target.Attributes -ne -1) { throw 'Expected a new test directory.' }
$fixture = New-Item -ItemType Directory -Path $target.FullName
$package = Join-Path $fixture.FullName 'publish'
$licences = @('LICENSE', 'LICENSE-EXCEPTION.md', 'THIRD-PARTY-NOTICES.md')
$runtimeNotices = 'dotnet-system-third-party-notices.txt', 'winappsdk-winui-2.7.2-notice.txt'
$notices = @('SHA256SUMS', 'HidSharp-2.6.4.txt', 'MPL-2.0.txt', 'PawnIO.Modules-0.2.2.txt',
    'WebView2-1.0.3719.77-LICENSE.txt', 'WebView2-1.0.3719.77-NOTICE.txt') + $runtimeNotices

# Fail after the service has been written, without touching either real project.
& {
    $LASTEXITCODE = 0
    function dotnet {
        if ($args[0] -ne 'publish') { return }
        if ($args[1] -like '*Cerith.WidgetHost.csproj') { throw 'Simulated host failure.' }
        $null = [IO.Directory]::CreateDirectory($args[-1])
        [IO.File]::WriteAllText((Join-Path $args[-1] 'service'), 'partial build')
    }
    try {
        & $publish -Output $package
        throw 'Publish did not report the failed host build.'
    } catch {
        if ($_.Exception.Message -ne 'Simulated host failure.') { throw }
    }
    if (Test-Path -LiteralPath $package) { throw 'Incomplete pair exposed at the destination.' }
}

# Corrupt disposable inputs only. A matching but unreviewed checksum list must not bless a change.
& {
    $LASTEXITCODE = 0
    function dotnet { return }
    $script = Join-Path $fixture.FullName 'publish.ps1'
    Copy-Item -LiteralPath $publish -Destination $script
    foreach ($name in $licences) {
        Copy-Item -LiteralPath (Join-Path $root $name) -Destination $fixture.FullName
    }
    $source = New-Item -ItemType Directory -Path (Join-Path $fixture.FullName 'notices')
    foreach ($name in $notices) {
        if ($name -ne 'MPL-2.0.txt' -and $runtimeNotices -cnotcontains $name) {
            Copy-Item -LiteralPath (Join-Path $root "notices/$name") -Destination $source.FullName
        }
    }
    function Assert-Rejected($message) {
        try {
            & $script -Output $package
            throw 'Invalid notices accepted.'
        } catch {
            if ($_.Exception.Message -ne $message) { throw }
        }
        if (Test-Path -LiteralPath $package) { throw 'Invalid notices exposed at the destination.' }
    }
    Assert-Rejected 'Missing notice: MPL-2.0.txt'
    $text = Join-Path $source.FullName 'MPL-2.0.txt'
    [IO.File]::WriteAllText($text, 'changed')
    Assert-Rejected 'Notice checksum mismatch: MPL-2.0.txt'
    $list = Join-Path $source.FullName 'SHA256SUMS'
    $changed = (Get-FileHash -LiteralPath $text).Hash.ToLowerInvariant()
    $lines = [IO.File]::ReadAllText($list) -replace '(?m)^[a-f0-9]{64}(?=  MPL-2\.0\.txt$)', $changed
    [IO.File]::WriteAllText($list, $lines)
    Assert-Rejected 'Unexpected notice manifest.'
    foreach ($name in 'MPL-2.0.txt', 'SHA256SUMS') {
        Copy-Item -LiteralPath (Join-Path $root "notices/$name") -Destination $source.FullName
    }
    foreach ($name in $runtimeNotices) {
        Assert-Rejected "Missing notice: $name"
        [IO.File]::WriteAllText((Join-Path $source.FullName $name), 'changed')
        Assert-Rejected "Notice checksum mismatch: $name"
        Copy-Item -LiteralPath (Join-Path $root "notices/$name") -Destination $source.FullName
    }
    [IO.File]::WriteAllText((Join-Path $source.FullName 'extra.txt'), 'untracked')
    $clean = Join-Path $fixture.FullName 'mock-build'
    & $script -Output $clean
    if (Test-Path -LiteralPath (Join-Path $clean 'notices/extra.txt')) { throw 'Untracked notice leaked.' }
    foreach ($name in $notices) {
        $original = (Get-FileHash -LiteralPath (Join-Path $root "notices/$name")).Hash
        $copy = (Get-FileHash -LiteralPath (Join-Path $clean "notices/$name")).Hash
        if ($copy -ne $original) { throw "Published notice changed: $name" }
    }
}

& $publish -Output $package
try {
    & $publish -Output $package
    throw 'Publish accepted an existing destination.'
} catch {
    if ($_.Exception.Message -notlike 'Publish requires a new directory*') { throw }
}

$null = & (Join-Path $PSScriptRoot '../pack-candidate.ps1') -Source $package
Write-Host "Package checks passed."
