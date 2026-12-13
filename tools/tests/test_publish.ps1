#Requires -Version 7.0
# Windows package smoke test. Keep the local output for inspection; do not launch or install it.
param([string]$Output = (Join-Path $PSScriptRoot "../../artifacts/publish-test-$([guid]::NewGuid().ToString('N'))"))
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '../..'
$publish = Join-Path $root 'publish.ps1'
$package = New-Item -ItemType Directory -Path $Output
$sentinel = Join-Path $package.FullName 'stale.dll'
[IO.File]::WriteAllText($sentinel, 'previous build')
[IO.File]::SetAttributes($sentinel, [IO.FileAttributes]::Hidden)
try {
    & $publish -Output $package.FullName
    throw 'Publish accepted a directory containing a hidden file.'
} catch {
    if ($_.Exception.Message -notlike 'Publish requires a new or empty directory*') { throw }
}
if ([IO.File]::ReadAllText($sentinel) -ne 'previous build' -or
    @(Get-ChildItem -LiteralPath $package.FullName -Force).Count -ne 1) {
    throw 'Publish modified the rejected directory.'
}
[IO.File]::Delete($sentinel)

& $publish -Output $package.FullName
$required = @('Cerith.WidgetHost.exe', 'Cerith.TelemetryService.exe', 'Cerith.WidgetHost.pri',
    'LICENSE', 'LICENSE-EXCEPTION.md', 'THIRD-PARTY-NOTICES.md', 'PresentMonAPI2Loader.LICENSE.txt')
$required += Get-ChildItem -LiteralPath (Join-Path $root 'src/Cerith.WidgetHost') -Filter '*.xaml' |
    ForEach-Object { $_.BaseName + '.xbf' }
foreach ($name in $required) {
    if ((Get-Item -LiteralPath (Join-Path $package.FullName $name)).Length -le 0) { throw "Empty file: $name" }
}
foreach ($name in 'Cerith.Core', 'Cerith.TelemetryService', 'Cerith.WidgetHost') {
    $stream = [IO.File]::OpenRead((Join-Path $package.FullName "$name.dll"))
    try {
        $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
        if ($pe.ReadDebugDirectory().Type -contains 'CodeView') { throw "$name contains a debug path." }
    } finally { $stream.Dispose() }
}
foreach ($name in 'Cerith.*.pdb', 'Mono.Posix*.dll', 'PresentMonAPI2.dll') {
    if (Get-ChildItem -LiteralPath $package.FullName -Recurse -File -Filter $name) { throw "Unexpected file: $name" }
}
$loader = Get-FileHash -LiteralPath (Join-Path $package.FullName 'PresentMonAPI2Loader.dll')
if ($loader.Hash -ne 'BA5863F35687F0A1E3A98C5E22535313CB5A37E7DDAFAF8861477BF390FF43BE') {
    throw 'Unexpected PresentMon API2 loader; check its provenance and notice.'
}
Write-Host "Package checks passed."
