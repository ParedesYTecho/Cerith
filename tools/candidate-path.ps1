#Requires -Version 7.0
# Preflight for a trusted checkout, not a guard against concurrent directory replacement.
function Get-CandidateDirectory([string]$Path, [switch]$New, [switch]$AllowMissingParents) {
    $failure = 'Expected a local directory without links.'
    if ($Path -match '^[\\/]{2}') { throw $failure }
    $full = [IO.Path]::GetFullPath($Path, $PWD.ProviderPath)
    $drive = [IO.Path]::GetPathRoot($full)
    if ($drive -notmatch '^[a-z]:\\$' -or $full.Substring(2).Contains(':') -or
        [IO.DriveInfo]::new($drive).DriveType -notin 'Fixed', 'Removable' -or
        (Get-PSDrive -Name $drive[0]).Root -ne $drive) { throw $failure }

    # Walk from the volume down; looking up a child first can already traverse a junction.
    $entry = [IO.DirectoryInfo]::new($full)
    $cursor = if ($New) { $entry.Parent } else { $entry }
    $parents = [Collections.Generic.Stack[IO.DirectoryInfo]]::new()
    while ($cursor) { $parents.Push($cursor); $cursor = $cursor.Parent }
    foreach ($part in $parents) {
        if ($New -and $AllowMissingParents -and $part.Attributes -eq -1) { break }
        if (-not $part.Exists -or $part.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw $failure }
    }
    return $entry
}
