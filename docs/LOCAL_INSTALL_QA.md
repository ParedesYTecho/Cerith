# Local package rehearsal

[install-local.ps1](../tools/install-local.ps1) rehearses switching **portable files** in a private Windows checkout. It is not a Windows installer, a signed updater or a backup of application data. It never runs the contents, stops processes, installs prerequisites, changes startup or touches the application profile.

## Test without binaries

From the checkout root on Windows, run:

```powershell
pwsh -NoProfile -NonInteractive -File ./tools/tests/test_install_local.ps1
```

The test uses tiny ZIPs containing text, even for names ending in `.exe`. It checks install, update, reverse switch, retirement and restoration; rejects invalid archives, paths, look-alike names, links and modified copies; and injects a failed activation after moving the old copy. The files and local test junctions stay under ignored `artifacts/` for inspection. Never run these fixtures.

## Rehearse a trusted candidate

Use an isolated, writable checkout with an existing `artifacts/` directory on a local disk without links. Use **only** a trusted [pack-candidate.ps1](../tools/pack-candidate.ps1) ZIP with its matching `.sha256` inventory alongside it, outside the managed directory. Obtain the expected ZIP SHA-256 from the trusted build, independently of the files you are checking. This script checks the archive against that pin and every member against the inventory; it does not establish who built it or replace the packer's checks.

Keep both Cerith processes stopped across sessions and prevent automatic launch for the rehearsal. Use a disposable account for any subsequent launch. Versions share the account's data; back it up separately **before** launching an upgrade.

In PowerShell 7, with `$zip1`, `$pin1`, `$zip2` and `$pin2` supplied by the tester, run each step separately and keep the returned IDs:

```powershell
$id = [guid]::NewGuid().ToString('N')
$tool = './tools/install-local.ps1'
$first   = & $tool -Action Install -Id $id -Archive $zip1 -Sha256 $pin1
$update  = & $tool -Action Update  -Id $id -Archive $zip2 -Sha256 $pin2
$undo    = & $tool -Action Restore -Id $id -Saved $update.Saved
$retired = & $tool -Action Retire  -Id $id
$again   = & $tool -Action Restore -Id $id -Saved $retired.Saved
```

The root is `artifacts/cerith-local-<id>`. `Active` is the proposed executable path in `current/`, not evidence of launch. A displaced copy becomes `saved-<Saved>/`. Restore consumes its selected slot and returns a fresh ID for any copy it displaced. Retire only saves the active folder: no files, data or settings are deleted. Do not mix other files into these slots.

## Check prerequisites before first launch

On the **test account**, use a native x64 PowerShell shell. The commands below check the standard .NET host and the matching App Runtime framework registered for that account. They do not start Cerith, install a runtime, query other users or change Windows. Run them in Windows PowerShell if the Appx command is unavailable in your shell.

For the App SDK 2.7.2 candidate, the minimum runtime framework version is `2.7.2.0`. The [stable MSIX family uses the major number](https://github.com/microsoft/WindowsAppSDK/blob/main/specs/Deployment/MSIXPackageVersioning.md), so look for `Microsoft.WindowsAppRuntime.2_8wekyb3d8bbwe`, not a package named `Microsoft.WindowsAppRuntime.2.7`.

```powershell
if (-not [Environment]::Is64BitProcess -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') {
    throw 'Use an x64 PowerShell shell on the test PC.'
}
$hostExe = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'dotnet/dotnet.exe'
$net = 'Not detected at the standard x64 path'
if ($env:DOTNET_ROOT_X64 -or $env:DOTNET_ROOT) {
    $net = 'Unverified: a runtime location override is set'
} elseif (Test-Path -LiteralPath $hostExe -PathType Leaf) {
    $versions = @(& $hostExe --list-runtimes | ForEach-Object {
        if ($_ -cmatch '^Microsoft\.NETCore\.App (10\.0\.\d+) ') { $Matches[1] }
    })
    if ($LASTEXITCODE -ne 0) { $net = 'Runtime query failed' }
    elseif ($versions.Count) { $net = $versions -join ', ' }
}
$minimum = [version]'2.7.2.0'
$framework = try {
    $latest = Get-AppxPackage -Name Microsoft.WindowsAppRuntime.2 -PackageTypeFilter Framework -ErrorAction Stop |
        Where-Object { $_.IsFramework -and $_.Architecture -eq 'X64' -and
            $_.PackageFamilyName -ceq 'Microsoft.WindowsAppRuntime.2_8wekyb3d8bbwe' } |
        ForEach-Object { [version]$_.Version } | Sort-Object -Descending | Select-Object -First 1
    if (-not $latest) { 'Not registered for this account' }
    elseif ($latest -ge $minimum) { "Registered $latest (meets minimum $minimum)" }
    else { "Registered $latest (below minimum $minimum)" }
} catch { 'Package query unavailable' }
[pscustomobject]@{ DotNet10X64 = $net; AppRuntime2X64 = $framework }
```

Detection is not a startup test. Do not reinstall a runtime already detected at the required version. A nonstandard runtime location or an unavailable query does not prove a prerequisite is missing. The Appx result describes this account's registration, not other accounts or provisioned packages. Compare against [the candidate prerequisites](../README.md#run-the-local-build), including the x64 Visual C++ redistributable, which this snippet does not test. PresentMon is optional and its service is not packaged.

On an authorized disposable Windows VM, use a standard account with no Cerith data or real provider sign-ins for the first-run gate. Without an isolated profile, leave this gate open. Compare a snapshot without prerequisites with one already provisioned with the required versions. Record the missing-runtime error or prompt; do not install anything as part of the check. With prerequisites present, start only the checked candidate. Verify the widget opens, sources and startup begin off, and enabling one source works without enabling others. Then close both processes before switching binaries. A copied portable slot, a clean first launch and the distribution installer remain separate gates.

### Prepare an offline Sandbox handoff (does not launch anything)

For a quick first-run rehearsal on a machine that **already has Windows Sandbox**, you can isolate the candidate from existing app data without sharing your home, repository, or downloads folder. From PowerShell 7 inside the checkout:

```powershell
$handoff = ./tools/prepare-first-run.ps1 -Archive 'D:\builds\cerith-win-x64.zip' -Sha256 $trustedArchiveSha256
$handoff.Config  # Path only. This command does not start Sandbox or Cerith.
```

Supply the ZIP from the packaging gate and the **archive** digest recorded for that exact candidate, not an EXE digest or a value first read from an untrusted download. The tool copies the pinned bytes into a fresh, one-file folder under `artifacts/first-run-<id>/`. Even if the source folder has private neighboring files, the [.wsb configuration](https://learn.microsoft.com/en-us/windows/security/application-security/application-isolation/windows-sandbox/windows-sandbox-sample-configuration) maps only the new folder as read-only. It requests no network, clipboard, printer, microphone, camera, or shared GPU and runs no logon command. One extra copy of the ZIP is kept per handoff. Do not put anything else in its `input/` folder.

If an operator later runs the configuration, check **inside the guest** that the digest of `C:\CerithInput\candidate.zip` still equals the recorded value. Extract it into a new guest-local directory, not into the share. Use the first-run checklist above or record the missing prerequisite; do not install dependencies, add accounts, enable network, or fall back to the personal profile. Closing Sandbox discards guest changes. If Sandbox is unavailable, the prepared file is not a startup result. Even a successful run under the Sandbox account with software graphics does not validate standard-user privileges, real hardware, game overlays or the installer.

## Recovery boundaries

The marker lock serializes cooperating switches, not Cerith itself or another writer changing directories during a check. A local receipt detects accidental changes, not malicious edits to both files and receipt. Work only in a trusted, private tree.

Each rename stays under the same root. The pair of renames is **not** a crash-atomic transaction. If activation fails, the tool attempts to restore the displaced copy. After interruption or failed recovery, leave the pair stopped. If `current/` is absent, identify an intact `saved-<id>/` against the known good package inventory and use `Restore` with that ID. Do not guess by date, promote an `incoming-*` folder, or overwrite an unrecognized tree. If uncertain, preserve the tree and start a fresh rehearsal under a new ID.

Restoring binaries cannot undo a schema migration. On the disposable profile, back up the database and any WAL sidecars with both Cerith processes stopped before the first upgrade launch. If the earlier candidate cannot read the upgraded schema, do not launch it against the migrated database. Preserve the upgraded copy and verify the pre-upgrade backup before restoring that data on the disposable profile. [M12](ROADMAP.md) and the [release checklist](../PUBLIC_READINESS_CHECKLIST.md) still require real launch and power-loss recovery, data retention and removal choices, provenance and signing.
