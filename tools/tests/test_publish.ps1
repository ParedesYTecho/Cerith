#Requires -Version 7.0
# Windows package smoke test. Keep the local output for inspection; do not launch or install it.
param([string]$Output = (Join-Path $PSScriptRoot "../../artifacts/publish-test-$([guid]::NewGuid().ToString('N'))"))
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '../..'
$publish = Join-Path $root 'publish.ps1'
$fixture = New-Item -ItemType Directory -Path $Output
$package = Join-Path $fixture.FullName 'publish'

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

& $publish -Output $package
try {
    & $publish -Output $package
    throw 'Publish accepted an existing destination.'
} catch {
    if ($_.Exception.Message -notlike 'Publish requires a new directory*') { throw }
}

$required = @('Cerith.WidgetHost.exe', 'Cerith.TelemetryService.exe', 'Cerith.WidgetHost.pri',
    'LICENSE', 'LICENSE-EXCEPTION.md', 'THIRD-PARTY-NOTICES.md', 'PresentMonAPI2Loader.LICENSE.txt')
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
