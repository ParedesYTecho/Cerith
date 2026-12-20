# Recorded Time Spy: a native check on Displayed FPS P1

This optional, offline Windows test answers a narrow question: **does the Intel DLL produce the P1 we expect on recorded frames when asked for the same metric, statistic, window and offset as Cerith?** It does not collect machine/game telemetry, render a window or open a Cerith user profile.

## Inputs

Use 64-bit Windows, 64-bit Python 3.11+, and the standard Intel PresentMon 2.6.0 package including the console, SDK header and shared-service binaries. Intel [pins the auxiliary fixtures](https://github.com/GameTechDev/PresentMon/blob/v2.6.0/Tests/aux-data.lock.json) to commit `85b66afea8e1434858eec61080522a0dd82b9144`. Provide these two local files:

1. `P01TimeSpyDemoFS2080.etl`, extracted from [this release asset](https://github.com/planetchili/IPMAuxTestData/releases/download/etl-update-20251117152130/P01TimeSpyDemoFS2080.etl.tar.gz). Expected SHA-256 `b1f60ddf4769a0a182ffbd3b62b2d69212a50367d9e8c4229ade007fdd84482d` ([upstream manifest](https://github.com/planetchili/IPMAuxTestData/blob/85b66afea8e1434858eec61080522a0dd82b9144/etl-manifest.json)).
2. [P01TimeSpyDemoFS2080_gold.csv, original bytes](https://raw.githubusercontent.com/planetchili/IPMAuxTestData/85b66afea8e1434858eec61080522a0dd82b9144/Data/P01TimeSpyDemoFS2080_gold.csv), SHA-256 `1210a49a484a257b0b4783c3538cc0806eef6de2ae7569ce189ce9ee9f73854c`. Do not re-save the CSV; the hash covers line endings.

```powershell
python tools/tests/PresentMonTimeSpy/check_replay.py P01TimeSpyDemoFS2080.etl P01TimeSpyDemoFS2080_gold.csv
```

The test checks the SHA-256 of the installed console, middleware DLL, service executable and SDK header **before launching or loading any of them**. The two shared-service components reported file/product version 2.6.0.0, the console banner reported 2.6.0, and all three binaries had valid Intel signatures when checked. A different or independently updated build is unsupported: revalidate its ABI and the fixture results before changing the pins, rather than skipping the check. No Intel binaries are bundled.

The test itself does not download anything, requires no service installation or elevation, and refuses other ETLs/CSVs. It starts the installed Intel program as a separate, hidden, temporary **playback** process, with isolated IPC names and mock hardware telemetry. It never uses the installed live service's default pipe or starts live ETW capture. The process is stopped after the run. The CSV decoded from the ETL lives in a temporary directory, not the repo.

## What is compared

The trace has a single recorded swap chain and 2,038 present rows, no dropped frames, for 3DMark Time Spy. These are **not** readings from the current computer's game or GPU. Both queries use `PM_METRIC_DISPLAYED_FPS` and `PM_STAT_PERCENTILE_01`, with explicit timestamps in the paced recording's clock:

| Check | Control | Comparison points | Maximum absolute error in the first run |
| --- | --- | ---: | ---: |
| 1 s window, 500 ms offset | Intel's published dynamic gold at the same timestamps ([upstream test](https://github.com/GameTechDev/PresentMon/blob/v2.6.0/IntelPresentMon/PresentMonAPI2Tests/PacedPollingTests.cpp)) | 32 | 0.000010 FPS |
| **10 s window, zero offset** (Cerith's registration) | A separate decode of that ETL with the installed command-line program. For the trailing ten seconds of present-start times, interpolate the 99th percentile of display intervals, then take 1,000 divided by that interval. | 23, after warm-up | less than 0.000001 FPS |

The test fails if the population changes, a sample is absent, a gold or decoded value, a native P1 or a per-point comparison is nonfinite, the playback clock stalls, or the maximum absolute difference in either series reaches 0.001 FPS. Published gold for a **one-second** window is **not** reused as a ten-second reference. The long-window reference uses the same vendor's decoder, not a second hardware sensor.

The finite-value checks have a separate offline regression suite. It uses synthetic CSV and mock numeric answers, without Intel binaries or the recordings:

```powershell
python -B -m unittest discover -s tools/tests/PresentMonTimeSpy -p 'test_*.py'
```

**What remains untested here:** the first comparison controls replay timing. The second isolates the vendor layer of Cerith's P1 contract. It does **not** run the Cerith executable or its real PID selection, foreground detection, gates, metric bus, history or widget. It is not a test of frame generation, dropped frames, multiple chains, overlay cost, or physical gameplay on a user's machine. Do not label it as such.
