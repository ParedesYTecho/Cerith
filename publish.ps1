# Publish the app and service as one pair. Never mix them with a previous build.
param([ValidateNotNullOrEmpty()][string]$Output = (Join-Path $PSScriptRoot 'publish'))
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Output) {
    $target = Get-Item -LiteralPath $Output -Force
    if (-not $target.PSIsContainer -or ($target.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-ChildItem -LiteralPath $Output -Force | Select-Object -First 1)) {
        throw 'Publish requires a new or empty directory. Use -Output with a fresh path.'
    }
}

foreach ($project in 'Cerith.TelemetryService', 'Cerith.WidgetHost') {
    # An incremental publish can reuse DLLs whose CodeView records contain local paths.
    $options = @((Join-Path $PSScriptRoot "src/$project/$project.csproj"), '-c', 'Release', '-r', 'win-x64',
        '--self-contained', 'false', '-p:DebugType=None', '-p:ContinuousIntegrationBuild=true', '-warnaserror')
    dotnet build @options --no-incremental
    if ($LASTEXITCODE -ne 0) { throw "Building $project failed." }
    dotnet publish @options --no-build -o $Output
    if ($LASTEXITCODE -ne 0) { throw "Publishing $project failed." }
}
foreach ($file in 'LICENSE', 'LICENSE-EXCEPTION.md', 'THIRD-PARTY-NOTICES.md') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $Output
}
