# Release checklist

Cerith has public source. Apply this checklist to a specific binary candidate before distributing it. Record the revision, environment, evidence and unresolved exceptions in its release PR. A merged feature PR alone cannot satisfy the release gates.

## User experience and data

- [ ] Verify first use on a clean standard-user Windows profile, including absent Windows App Runtime, .NET and PresentMon. Identify supported Windows versions, architectures, GPU and driver limits.
- [ ] Explain acquisition, external requests, recording, retention, session labels and optional startup before activating sensitive sources. Verify per-source control, pause, deletion, export preview and recovery.
- [ ] Exercise unavailable inputs, denied access, corrupt layouts, offline accounts, credential rotation and provider failures. No credential, transcript, private account detail or raw payload in logs, diagnostics or screenshots.
- [ ] Pass the [QA matrix](docs/TESTING_QA.md), including real gaming, accessibility and display transitions. Record the [performance protocol](docs/PERFORMANCE.md) and resolve or explicitly scope out budget misses.

## Supply chain and recovery

- [ ] Rebuild from a clean checkout. Release build clean, tests pass, independent reviews complete, CI green at the release head. Confirm Protect Main rules remain in force.
- [ ] Inspect tracked assets, history and release contents. Run redacted secret and dependency vulnerability scans. Check private reporting and response contacts. Confirm repository alert, secret scanning and push protection choices with the owner.
- [ ] Reconcile the published folder against [third-party notices](THIRD-PARTY-NOTICES.md), the [candidate resource provenance](docs/RESOURCE_PROVENANCE.md), full license texts, copyright lines, source obligations, file exceptions and [Windows linking permission](LICENSE-EXCEPTION.md). Clear the name and artwork.
- [ ] Test installation, startup, upgrade, power loss during migration, rollback and uninstall with retained and removed data. Verify recovery from a backup before downgrading an incompatible schema.
- [ ] Document artifact provenance, checksums, signing, update verification, revocation and support channels. Verify release permissions. Obtain explicit owner authorization before signing or publishing.
