# M12: Windows x64 resource provenance

**Evidence for one local build, not release clearance.** At commit `c8e4875a733b9934295830d8753b927b7151d89b` the framework-dependent ZIP had 64 entries, including 40 DLLs. Its SHA-256 was `33a15213534de5efc5e46d9f7df4177350ae3329c8d9f66a07aff074e7eed340`. Recheck the actual distribution artifact, not just its dependency manifests: they omit the native WebView2 Core DLL and PresentMon loader.

Cerith is [GPL-3.0-or-later with a Windows linking permission](../LICENSE-EXCEPTION.md). That permission does not replace third-party terms. Use the [component inventory](../THIRD-PARTY-NOTICES.md) for attribution and pinned sources.

## Local candidate and copy check

On Windows, start in a clean, trusted Git checkout with the [build prerequisites](../README.md#build-from-source).
Use a new output directory under the ignored `artifacts` folder:

```powershell
pwsh -NoProfile -File ./tools/tests/test_candidate.ps1 -Output ./artifacts/qa-01
```

Only `qa-01/candidate` contains the unsigned ZIP, the payload's SHA-256 manifest and a
`SHA256SUMS` for both. The surrounding test directory includes deliberately broken copies:
never run or distribute those. A failed run is not a candidate. Nothing is installed,
launched, signed or uploaded. Keep each prior build in its own directory.

The [packager](../tools/pack-candidate.ps1) requires local paths without linked ancestors.
It checks the x64 apphosts and the source revision on both executables and all three Cerith
assemblies. It rejects mixed versions, missing resources, links,
unknown files and changed notices. The [binary inventory](../tools/win-x64.sha256) pins the
36 NuGet DLLs and the PresentMon loader. When dependencies change, repeat the archive
checks below against the actual candidate, review the licences and pin only verified files.
Do not regenerate the list from an unverified publish.

The test reads back every ZIP entry and compares two repacks, with changed file timestamps,
using the same payload and compression runtime. It compares an extracted file list and hashes
against the original manifest and detects a damaged incoming copy while the previous slot
still verifies. This is a side-by-side copy test, not a clean Windows install, upgrade, schema
migration, rollback or uninstall. It does not establish reproducibility across source builds,
SDKs or compressor versions. The manifest detects later changes, not corruption already
present in a compiled XBF. A revision string is not authentication. Compare the ZIP and
manifest with hashes from an independent trusted source before using them.

To inspect a trusted, unpacked copy against the matching checkout without packaging it again:

```powershell
$observed = @(./tools/pack-candidate.ps1 -Source ./artifacts/qa-01/previous-slot)
$expected = Get-Content -Path ./artifacts/qa-01/candidate/*.sha256
if (Compare-Object $expected $observed -CaseSensitive) { throw 'Copy differs from candidate.' }
```

## DLLs matched to installed NuGet archives

For each local `.nupkg`, check the ID and version in its `.nuspec`, then compare the basename and SHA-256 of each decompressed DLL with the ZIP entries. Each of the 36 matches below counts once. The last column hashes the **whole package file**, not the DLLs. A match identifies the bytes in the build; it does not verify a package signature or prove a source rebuild.

| Package | Terms or reference | Matched DLLs (suffix omitted) | Package SHA-256 |
| --- | --- | --- | --- |
| [LibreHardwareMonitorLib 0.9.6](https://www.nuget.org/packages/LibreHardwareMonitorLib/0.9.6) | MPL-2.0 | `LibreHardwareMonitorLib` | `60db5e0d9135f4658b385cae139d3b9eaeac0a8e867d322d20b5dbe4c4039197` |
| [BlackSharp.Core 1.0.7](https://www.nuget.org/packages/BlackSharp.Core/1.0.7) | MPL-2.0 | `BlackSharp.Core` | `4f713fe18ee7c85a7c49f28309adaa815714333326aa81fd4d4a81619ecaa0ab` |
| [DiskInfoToolkit 1.1.2](https://www.nuget.org/packages/DiskInfoToolkit/1.1.2) | MPL-2.0 | `DiskInfoToolkit` | `a997f0b3701e20b2ab9296e07ee4f74f877e75015277fb6bd314ade1e2c4db13` |
| [RAMSPDToolkit-NDD 1.4.2](https://www.nuget.org/packages/RAMSPDToolkit-NDD/1.4.2) | MPL-2.0 | `RAMSPDToolkit-NDD` | `57c893824a68c71538055f242586616d4205a671c300897c21b2a6f88270ce64` |
| [HidSharp 2.6.4](https://www.nuget.org/packages/HidSharp/2.6.4) | Apache-2.0 | `HidSharp` | `cf55d4b4d7b42dc1d8496b7b592ba00d1ecd48a70bc07bd8dabd3e9976d108e7` |
| [System.CodeDom 10.0.2](https://www.nuget.org/packages/System.CodeDom/10.0.2) | MIT | `System.CodeDom` | `30028b346c7b99ccdc484ea7edbdc7bd038b3c2f007e4e4cbfa3d45768651c2d` |
| [System.IO.Ports 10.0.3](https://www.nuget.org/packages/System.IO.Ports/10.0.3) | MIT | `System.IO.Ports` | `89f0d0dba1f964831c12d0d05da84cc80821568c8af682bcfc2647393e9dac0a` |
| [System.Management 10.0.2](https://www.nuget.org/packages/System.Management/10.0.2) | MIT | `System.Management` | `bb40e7e33254bd2a5fb66b6f476e1e9ea28f0f1c403172696afdbfb1f8b06221` |
| [Microsoft.Windows.SDK.NET.Ref 10.0.19041.57](https://www.nuget.org/packages/Microsoft.Windows.SDK.NET.Ref/10.0.19041.57) | SDK terms (URL) | `Microsoft.Windows.SDK.NET`, `WinRT.Runtime` | `90b18f2cf7d7a23f5b0bfe2b86d8dda45881481f677ce36eccaf6e9ab50b6b4b` |
| [Microsoft.Web.WebView2 1.0.3719.77](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.3719.77) | LICENSE.txt | `WebView2Loader`, `Microsoft.Web.WebView2.Core.Projection`, `Microsoft.Web.WebView2.Core` | `2f6be3a10a1a8d6d1fde986af4131dab344f8181fffe75590824e0f4b037ed73` |
| [Microsoft.WindowsAppSDK.Foundation 2.7.2](https://www.nuget.org/packages/Microsoft.WindowsAppSDK.Foundation/2.7.2) | Microsoft terms | 18 projections + UniversalBGTask + 2 bootstraps (21) | `a9adc6a1b868aa3ff4b726a27998f2c6d40de025ca3aa5f695d7d93b04062b38` |
| [Microsoft.WindowsAppSDK.InteractiveExperiences 2.7.2](https://www.nuget.org/packages/Microsoft.WindowsAppSDK.InteractiveExperiences/2.7.2) | Microsoft terms | `Microsoft.InteractiveExperiences.Projection` | `0c13e1aa123401481ae230b313d40304084002256013925aee96c89f372744b5` |
| [Microsoft.WindowsAppSDK.WinUI 2.7.2](https://www.nuget.org/packages/Microsoft.WindowsAppSDK.WinUI/2.7.2) | Microsoft terms | `Microsoft.WinUI` | `59eda5a550a80c0613d4ad8529b51241fbbbcec20da8a029fd9931e71f2b6435` |

The other four DLLs are the three Cerith assemblies and `PresentMonAPI2Loader.dll` (SHA-256 `ba5863f35687f0a1e3a98c5e22535313cb5a37e7ddafaf8861477bf390ff43be`). The loader and its MIT notice matched the two [tracked files](../src/Cerith.TelemetryService/native) for [PresentMon 2.6.0](https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.0). The loader is not the PresentMon service.

## Package texts and remaining checks

Five distinct root-level texts in the packages above were absent from the historical ZIP as separate files. The publisher now includes four of those texts under `notices/` with their exact bytes. The separate Windows App SDK licence remains a release review input. The presence of notices does not decide the terms for redistributing a component or accept them. Preserve exact bytes when checking the hashes.

| Package(s) above | Entry | Scope | Entry SHA-256 |
| --- | --- | --- | --- |
| All three System packages | `THIRD-PARTY-NOTICES.TXT` | [Shared System notice](../notices/dotnet-system-third-party-notices.txt), identical across all three package pins and distinct from the runtime MIT text | `6d15e10a101c6bfff2ab4429ed061bf76c456fc4b23ad6b03e0d0f8377148a21` |
| WebView2 | `LICENSE.txt` | [SDK licence](../notices/WebView2-1.0.3719.77-LICENSE.txt), BSD-form text with a binary notice clause | `0af8f1b807512aae39c2ac1aa4d0cae65cabecb6fd554b8439a5162a0d6eca55` |
| WebView2 | `NOTICE.txt` | Antlr3.Runtime 3.5.2-rc1, BSD-3-Clause | `106423785c5b7eba0a8e61d1837f2132e9c828e20ad530f565d981c1df60dd90` |
| All three WindowsAppSDK packages | `license.txt` | Identical [Microsoft terms](https://www.nuget.org/packages/Microsoft.WindowsAppSDK.Foundation/2.7.2/License); review section 3, including end-user terms and restrictions | `5b11e6347756e40fe0274bc08c97f89201b94f0d50181a09a00f1f4740840501` |
| WindowsAppSDK.WinUI | `NOTICE.txt` | [WinUI attribution](../notices/winappsdk-winui-2.7.2-notice.txt) for Newtonsoft.Json 13.0.1 (MIT); not the distinct `tools/NOTICE.txt` | `e25393c0d340a1821827b093fa4dbbfcccd8feb7bf769e7fa773e3955cd5314b` |

Two separate checks:

- The Windows SDK reference package points to the [Windows SDK licence](https://aka.ms/WinSDKLicenseURL), not a bundled licence file. Verify redistribution terms for **both** matched DLLs against the applicable SDK version.
- SDK 10.0.401 selects the [10.0.12 x64 apphost pack](https://www.nuget.org/packages/Microsoft.NETCore.App.Host.win-x64/10.0.12) (MIT) for the two generated executables. The installed pack had no notice text. The [runtime notices at the installed revision](https://github.com/dotnet/dotnet/blob/95017c711e6afc1085133d440e42b4bd78155701/src/runtime/THIRD-PARTY-NOTICES.TXT) match the first row after converting LF to CRLF. This is a text comparison, not a binary match. Neither the full .NET runtime nor Windows App Runtime is bundled.

## Remaining checks

In the historical ZIP, the three texts under `notices/` matched [their pinned checksums](../notices/SHA256SUMS). The HidSharp text also matched its package's `LICENSE.txt`. The publisher now checks the two WebView2 SDK texts and the System and WinUI attributions alongside them. File inventory checks do not cover embedded resources.

- The four MPL packages declare MPL-2.0 and repository commits, not source bundles. Verify the [four source revisions](../THIRD-PARTY-NOTICES.md#hardware-and-gaming), including [Release_NDD](https://github.com/Blacktempel/RAMSPDToolkit/blob/3b47b960e0830fef344624ad5e389675d5f0a1ce/RAMSPDToolkit/RAMSPDToolkit.csproj), headers, changes and recipient access instructions. See [Mozilla's distribution guidance](https://www.mozilla.org/en-US/MPL/2.0/FAQ/).
- Verify corresponding source, build materials and replacement options for the twelve embedded [PawnIO.Modules 0.2.2 modules](https://github.com/namazso/PawnIO.Modules/tree/e12a858d952461ee2e919897cacbff7f905fe370) (LGPL-2.1-or-later; separate 0BSD includes). Record selected terms and attributions for DiskInfoToolkit's [PCI](https://pci-ids.ucw.cz/) 2025.11.16 and [USB](https://usb-ids.gowdy.us/) 2025.09.15 data (GPL-2.0-or-later or BSD-3-Clause).
- Repeat the [release checklist](../PUBLIC_READINESS_CHECKLIST.md) on a clean Windows standard-user profile, including missing prerequisites, upgrades, rollback and uninstall. This inventory does not establish those results or authorize signing or publication.
