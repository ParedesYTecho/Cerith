#Requires -Version 7.0
# Windows package smoke test. Keep the local output for inspection; do not launch or install it.
param([string]$Output = (Join-Path $PSScriptRoot "../../artifacts/publish-test-$([guid]::NewGuid().ToString('N'))"))
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '../..'
$publish = Join-Path $root 'publish.ps1'
$fixture = New-Item -ItemType Directory -Path $Output
$package = Join-Path $fixture.FullName 'publish'
$licences = @('LICENSE', 'LICENSE-EXCEPTION.md', 'THIRD-PARTY-NOTICES.md')
$notices = @('SHA256SUMS', 'HidSharp-2.6.4.txt', 'MPL-2.0.txt', 'PawnIO.Modules-0.2.2.txt')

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
        if ($name -ne 'MPL-2.0.txt') {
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
    [IO.File]::WriteAllText((Join-Path $source.FullName 'extra.txt'), 'untracked')
    $clean = Join-Path $fixture.FullName 'mock-build'
    & $script -Output $clean
    if (Test-Path -LiteralPath (Join-Path $clean 'notices/extra.txt')) { throw 'Untracked notice leaked.' }
}

& $publish -Output $package
try {
    & $publish -Output $package
    throw 'Publish accepted an existing destination.'
} catch {
    if ($_.Exception.Message -notlike 'Publish requires a new directory*') { throw }
}

$included = Get-ChildItem -LiteralPath (Join-Path $package 'notices') -Force
if (Compare-Object $notices @($included.Name) -CaseSensitive) { throw 'Unexpected notice set.' }
foreach ($name in $notices) {
    $expected = Get-FileHash -LiteralPath (Join-Path $root "notices/$name")
    $actual = Get-FileHash -LiteralPath (Join-Path $package "notices/$name")
    if ($expected.Hash -ne $actual.Hash) { throw "Packaged notice differs: $name" }
}
$required = $licences + @('Cerith.WidgetHost.exe', 'Cerith.TelemetryService.exe', 'Cerith.WidgetHost.pri',
    'PresentMonAPI2Loader.LICENSE.txt')
$expectedXbf = Get-ChildItem -LiteralPath (Join-Path $root 'src/Cerith.WidgetHost') -Filter '*.xaml' |
    ForEach-Object { $_.BaseName + '.xbf' }
$actualXbf = @(Get-ChildItem -LiteralPath $package -Filter '*.xbf' -File -Recurse)
if (Compare-Object -ReferenceObject $expectedXbf -DifferenceObject @($actualXbf.Name)) {
    throw 'Published XAML resources do not match the project.'
}
foreach ($name in ($required + $expectedXbf)) {
    if ((Get-Item -LiteralPath (Join-Path $package $name)).Length -le 0) { throw "Empty file: $name" }
}
foreach ($name in 'Cerith.Core', 'Cerith.TelemetryService', 'Cerith.WidgetHost') {
    $stream = [IO.File]::OpenRead((Join-Path $package "$name.dll"))
    $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
    try {
        if ($pe.ReadDebugDirectory().Type -contains 'CodeView') { throw "$name contains a debug path." }
    } finally { $pe.Dispose() }
}
foreach ($name in 'Cerith.*.pdb', 'Mono.Posix*.dll', 'PresentMonAPI2.dll') {
    if (Get-ChildItem -LiteralPath $package -Recurse -File -Filter $name) { throw "Unexpected file: $name" }
}
$loader = Get-FileHash -LiteralPath (Join-Path $package 'PresentMonAPI2Loader.dll')
if ($loader.Hash -ne 'BA5863F35687F0A1E3A98C5E22535313CB5A37E7DDAFAF8861477BF390FF43BE') {
    throw 'Unexpected PresentMon API2 loader; check its provenance and notice.'
}
Write-Host "Package checks passed."
