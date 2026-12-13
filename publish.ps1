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
# A competing invocation cannot replace a completed pair. Leave interrupted stages for inspection.
[IO.Directory]::Move($stage, $destination)
