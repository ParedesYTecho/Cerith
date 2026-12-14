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

## Recovery boundaries

The marker lock serializes cooperating switches, not Cerith itself or another writer changing directories during a check. A local receipt detects accidental changes, not malicious edits to both files and receipt. Work only in a trusted, private tree.

Each rename stays under the same root. The pair of renames is **not** a crash-atomic transaction. If activation fails, the tool attempts to restore the displaced copy. After interruption or failed recovery, leave the pair stopped. If `current/` is absent, identify an intact `saved-<id>/` against the known good package inventory and use `Restore` with that ID. Do not guess by date, promote an `incoming-*` folder, or overwrite an unrecognized tree. If uncertain, preserve the tree and start a fresh rehearsal under a new ID.

Restoring binaries cannot undo a schema migration. Verify compatibility or recover the pre-upgrade data backup before downgrading. [M12](ROADMAP.md) and the [release checklist](../PUBLIC_READINESS_CHECKLIST.md) still require a clean standard-user Windows VM, present and absent runtimes, first-run controls, real launch, upgrade and power-loss recovery, data retention and removal choices, provenance and signing.
