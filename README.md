<div align="center">
  <img src="docs/assets/cerith-hero.webp" alt="Cerith orbital symbol and wordmark above a luminous, midnight-blue mountain landscape" width="100%" />
  <h1>Cerith</h1>
  <p>Live Windows hardware, game and AI telemetry with local history.</p>
  <p>
    <a href="https://github.com/ParedesYTecho/Cerith/actions/workflows/build.yml"><img src="https://github.com/ParedesYTecho/Cerith/actions/workflows/build.yml/badge.svg" alt="Build and Test status" /></a>
    <a href="https://github.com/ParedesYTecho/Cerith/actions/workflows/quality.yml"><img src="https://github.com/ParedesYTecho/Cerith/actions/workflows/quality.yml/badge.svg" alt="Repository Quality status" /></a>
  </p>
  <p>
    <a href="#what-is-cerith">Overview</a> &nbsp;·&nbsp;
    <a href="#architecture">Architecture</a> &nbsp;·&nbsp;
    <a href="#development-roadmap">Roadmap</a> &nbsp;·&nbsp;
    <a href="#build-from-source">Build</a> &nbsp;·&nbsp;
    <a href="#contributing">Contribute</a>
  </p>
</div>

---

## What is Cerith?

Cerith is a native Windows widget and history viewer. Check a current reading, open **History** and inspect the last 15 minutes through 30 days. The trace leaves missing intervals empty. The history view shows recorded numeric values, sample counts, extrema, sample-weighted averages and recent gaming sessions.

Choose **Gaming** for game and hardware readings or **AI** for configured
provider metrics. Switching views does not grant access or change what runs
in the background. **Compact** keeps the cards of that view in a small window; in AI,
the source closest to its limit goes first. **Dashboard** shows both views together,
larger, for example on a second monitor.
The tray's **Preview overlay on Cerith** shows sample data, not a live game overlay.

![Dashboard with a game, the PC and AI quotas, with invented readings](docs/assets/dashboard-dark.png)

![CPU history in the native Windows app](docs/assets/history-dark.png)

| Domain | Available in the developer build | Limits |
| --- | --- | --- |
| Hardware | CPU, GPU, memory, storage and network metrics | Device and driver coverage varies. Some sensors cannot be read without elevated rights. |
| Gaming | [Display interval rate (FPS) and mean (ms)](docs/METRICS.md#displayed-gaming-metrics-cer-m2-001), rolling P1 and session label | Requires compatible PresentMon. Full-screen detection is heuristic. Windowed games need an explicit target. |
| AI | Provider-specific allowances and reset windows, latest eligible OpenCode activity | Coverage depends on source version, local sign-in and routing. Polling may miss events. Usage counters cannot establish a bill. |

[Manual imports](docs/QUOTA_IMPORT_COVERAGE.md) show existing Claude, Antigravity, Muse and Kimi observations, or a private DeepSeek API balance. Each is a separate opt-in. The widget marks these readings as unverified, not live. Recording can retain the amounts after a snapshot expires.

The widget supports readouts, bars, rings, short traces and compact mode. [Light](docs/assets/overview-light.png) and [dark](docs/assets/overview-dark.png) captures show the Gaming overview with invented readings. The [visual guide](docs/UI_UX.md) distinguishes implemented surfaces from planned features.

**Before running**, review [acquisition and privacy](docs/SECURITY_PRIVACY.md) and [provider requirements](docs/PROVIDERS_AI_QUOTAS.md). Some providers use existing local sessions for authenticated requests. Cerith has no cloud backend. Local history can include game labels and AI metadata. Keep it private.

## Architecture

```text
 Hardware          Gaming            AI sources
     └────────────────┼─────────────────┘
                      ▼
           Providers / acquisition
                      ▼
           MetricSnapshot + MetricBus
                      ├────────► Local SQLite history
                      ▼                   │
               Named-pipe IPC             │
                      ▼                   ▼
              Live WinUI widget     History window
```

A widget never needs to know whether a metric came from a GPU sensor, PresentMon or an AI quota source. [Architecture](docs/ARCHITECTURE.md) · [Metric semantics](docs/METRICS.md) · [AI telemetry](docs/AI_TELEMETRY.md).

## Development roadmap

The repository is public. There is no stable installer yet. Priorities include reliable unattended recording, session analysis, better source coverage, accessibility and a tested installation path. See the [milestones and release criteria](docs/ROADMAP.md).

## Build from source

For contributors and developers on **Windows**, use the .NET 10 SDK and the Windows tooling required by WinUI 3. The commands below reflect the repository's [Build and Test workflow](.github/workflows/build.yml).

```powershell
git clone https://github.com/ParedesYTecho/Cerith.git
cd Cerith

dotnet restore Cerith.sln
dotnet build Cerith.sln --configuration Release --no-restore
```

Run the tests and publish a local x64 build:

```powershell
dotnet test Cerith.sln -c Release --no-build
./publish.ps1
```

Use a path that does not exist yet, for example `./publish.ps1 -Output ./tmp/new-build`. The script rebuilds both projects without shipping local debug paths or symbols, then renames a sibling staging directory into place. It never replaces an existing destination, even an empty one. An interrupted `cerith-*.tmp` directory is not a runnable build.

To check the package without launching it, run `pwsh -NoProfile -File ./tools/tests/test_publish.ps1` on Windows. The test keeps its output in `artifacts` for inspection.

### Run the local build

The [unpackaged, framework-dependent build](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/deploy-unpackaged-apps) does not install its prerequisites. Check the target PC for:

- [.NET Runtime 10 x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). Both processes request `Microsoft.NETCore.App` `10.0.0`; use the latest 10.0.x patch.
- [Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads), stable 2.7, framework version 2.7.2.0 or later in that line. Windows must allow deployment of the runtime's MSIX packages.
- [Visual C++ v14 Redistributable x64](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist?view=msvc-170).

**A portable folder is not an isolated profile.** Running another copy under
the same Windows account uses that account's existing [source permissions](docs/SECURITY_PRIVACY.md#choose-sources-in-the-widget),
layout and history. Replacing or retiring the folder does not reset or restore
that data. For a first-run test, use a separate disposable standard Windows
account.

Start `./publish/Cerith.WidgetHost.exe`. Missing runtimes can prevent startup; the Windows App SDK bootstrapper may show a prompt if it finds no matching framework. PresentMon is optional: only its loader ships, not the service needed for game metrics.

The [WinUI project](src/Cerith.WidgetHost/Cerith.WidgetHost.csproj) targets Windows build 19041. That is not a tested support matrix. [Release checks](PUBLIC_READINESS_CHECKLIST.md) still include a clean Windows VM with a standard user, signing and licence review.

The app starts TelemetryService with all collection off unless you have opted in. Open [Sources](docs/SECURITY_PRIVACY.md#choose-sources-in-the-widget) beside History to allow individual readings and optional recording. Start with Windows is optional. Configure the widget with exact [metric IDs](docs/METRICS.md). Open History from the widget or tray.

Before upgrading, stop both processes in **every Windows session**. Use the two executables from the same build. Older services do not honor the [writer lock](docs/ARCHITECTURE.md#processes-d-033) and must not run alongside this build.

If recording is enabled, the writer upgrades `%LOCALAPPDATA%\Cerith\history.db` to schema v5. Earlier readings remain separate as legacy series with unknown identity. For rollback, stop both processes and back up the database and sidecars before launching. Builds supporting only schemas before v5 cannot read the upgraded database. Raw samples are retained for 12 hours, minute aggregates for 90 days and hourly aggregates for 730 days. See [storage and recovery](docs/ARCHITECTURE.md).

## Contributing

Cerith aims to be open to collaboration without compromising telemetry integrity or code quality. Contributions should be small, independently understandable and reviewable, with provenance for any external code.

Start with [CONTRIBUTING.md](CONTRIBUTING.md), [CODE_QUALITY.md](CODE_QUALITY.md) and [SECURITY.md](SECURITY.md); agents follow [AGENTS.md](AGENTS.md).

Cerith is free software under [GPL-3.0-or-later](LICENSE), with [an additional permission](LICENSE-EXCEPTION.md) to combine it with Microsoft's Windows components. [Third-party components](THIRD-PARTY-NOTICES.md) keep their own licences. The Cerith name and artwork are provisional and not covered by the licence.

<div align="center">
  <img src="docs/assets/cerith-logo.webp" alt="Cerith orbital logo and typographic lockup, brand exploration" width="300" />
</div>
