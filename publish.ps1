# Publish the app and service as one pair. Never mix them with a previous build.
param([ValidateNotNullOrEmpty()][string]$Output = (Join-Path $PSScriptRoot 'publish'))
$ErrorActionPreference = 'Stop'
$provider = $drive = $null
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath(
    $Output, [ref]$provider, [ref]$drive)
if ($provider.Name -ne 'FileSystem' -or (Test-Path -LiteralPath $Output)) {
    throw 'Publish requires a new directory. Use -Output with a fresh path.'
}
$parent = [IO.DirectoryInfo]::new($destination).Parent
$stage = Join-Path $parent.FullName "cerith-$([guid]::NewGuid().ToString('N')).tmp"
$null = New-Item -ItemType Directory -Path $stage

foreach ($project in 'Cerith.TelemetryService', 'Cerith.WidgetHost') {
    # An incremental publish can reuse DLLs whose CodeView records contain local paths.
    $options = @((Join-Path $PSScriptRoot "src/$project/$project.csproj"), '-c', 'Release', '-r', 'win-x64',
        '--self-contained', 'false', '-p:DebugType=None', '-p:ContinuousIntegrationBuild=true', '-warnaserror')
    dotnet build @options --no-incremental
    if ($LASTEXITCODE -ne 0) { throw "Building $project failed." }
    dotnet publish @options --no-build -o $stage
    if ($LASTEXITCODE -ne 0) { throw "Publishing $project failed." }
}
foreach ($file in 'LICENSE', 'LICENSE-EXCEPTION.md', 'THIRD-PARTY-NOTICES.md') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $stage
}
# Never package untracked sidecars. Re-pin the manifest only after reviewing the upstream texts.
$notices = Join-Path $stage 'notices'
$null = New-Item -ItemType Directory -Path $notices
foreach ($file in 'SHA256SUMS', 'HidSharp-2.6.4.txt', 'MPL-2.0.txt', 'PawnIO.Modules-0.2.2.txt',
    'WebView2-1.0.3719.77-LICENSE.txt', 'WebView2-1.0.3719.77-NOTICE.txt',
    'dotnet-system-third-party-notices.txt', 'winappsdk-winui-2.7.2-notice.txt') {
    $source = Join-Path $PSScriptRoot "notices/$file"
    if (-not [IO.File]::Exists($source)) { throw "Missing notice: $file" }
    $target = Join-Path $notices $file
    [IO.File]::Copy($source, $target)
    $hash = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
    if ($file -eq 'SHA256SUMS') {
        if ($hash -ne 'C51BA032FEE7DCA95BFD1B863C364B0B20985DA57653D876534F9D4F2869C0A5') {
            throw 'Unexpected notice manifest.'
        }
        $checksums = [IO.File]::ReadAllLines($target)
    } elseif ($checksums -notcontains "$hash  $file") {
        throw "Notice checksum mismatch: $file"
    }
}
# A competing invocation cannot replace a completed pair. Leave interrupted stages for inspection.
[IO.Directory]::Move($stage, $destination)
