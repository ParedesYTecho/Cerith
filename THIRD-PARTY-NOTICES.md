# Third-party components

This inventory describes the framework-dependent Windows x64 build. It is not a release clearance or a complete notice bundle. Match the candidate files to the exact packages again before distribution. The two dependency manifests alone miss both the PresentMon loader and the native WebView2 Core DLL.

## Hardware and gaming

The following four NuGet packages declare [MPL-2.0](https://www.mozilla.org/MPL/2.0/). The source links use the repository commits recorded in the package metadata.

| Package | Attribution | Source |
| --- | --- | --- |
| [LibreHardwareMonitorLib 0.9.6](https://www.nuget.org/packages/LibreHardwareMonitorLib/0.9.6) | LibreHardwareMonitor and Contributors | [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/3d331e3370efb858411f19511373eff65a218701/LibreHardwareMonitorLib) |
| [BlackSharp.Core 1.0.7](https://www.nuget.org/packages/BlackSharp.Core/1.0.7) | Copyright (c) 2025 Florian K. | [BlackSharp.Core](https://github.com/Blacktempel/BlackSharp/tree/c70b735c6cec123ee8a046ac4a0bc6c606f52cf0/BlackSharp.Core) |
| [DiskInfoToolkit 1.1.2](https://www.nuget.org/packages/DiskInfoToolkit/1.1.2) | Copyright (c) 2025 Florian K. | [DiskInfoToolkit](https://github.com/Blacktempel/DiskInfoToolkit/tree/25319eae5781e75bcf141e844ceab2afe94d40ea/DiskInfoToolkit) |
| [RAMSPDToolkit-NDD 1.4.2](https://www.nuget.org/packages/RAMSPDToolkit-NDD/1.4.2) | Copyright (c) 2025 Florian K. | [RAMSPDToolkit, Release_NDD](https://github.com/Blacktempel/RAMSPDToolkit/tree/3b47b960e0830fef344624ad5e389675d5f0a1ce/RAMSPDToolkit) |

A text scan of these source snapshots found "Incompatible With Secondary Licenses" only in the four root MPL texts, including the Exhibit B template. It did not find a separate Exhibit B notice on a source file. Some files lack licence headers. This check does not establish licensing history, cover binary content or decide compatibility.

- **PawnIO.Modules** is embedded in `LibreHardwareMonitorLib.dll`. The twelve modules match [release 0.2.2](https://github.com/namazso/PawnIO.Modules/releases/tag/0.2.2) byte for byte, not the set named in the older [resource README](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/3d331e3370efb858411f19511373eff65a218701/LibreHardwareMonitorLib/Resources/PawnIo/README). See the [module sources](https://github.com/namazso/PawnIO.Modules/tree/e12a858d952461ee2e919897cacbff7f905fe370) and [COPYING](https://github.com/namazso/PawnIO.Modules/blob/e12a858d952461ee2e919897cacbff7f905fe370/COPYING). The module headers specify LGPL-2.1-or-later. Copyright (C) 2023, 2025 namazso; (C) 2025 Steve-Tech and Adam Honse. The include files have their own 0BSD notices.
- **DiskInfoToolkit** includes [CrystalDiskInfo code](https://github.com/Blacktempel/DiskInfoToolkit/blob/25319eae5781e75bcf141e844ceab2afe94d40ea/THIRD-PARTY-NOTICES) under the MIT licence reproduced below. Its [embedded ID databases](https://github.com/Blacktempel/DiskInfoToolkit/tree/25319eae5781e75bcf141e844ceab2afe94d40ea/DiskInfoToolkit/Resources) are [PCI](https://pci-ids.ucw.cz/) 2025.11.16 (compilation copyright Martin Mares and Albert Pool) and [USB](https://usb-ids.gowdy.us/) 2025.09.15 (maintained by Stephen J. Gowdy). Both projects list GPL-2.0-or-later or BSD-3-Clause.
- [HidSharp 2.6.4](https://www.nuget.org/packages/HidSharp/2.6.4), Copyright 2010-2025 James F. Bellinger, ships its Apache-2.0 text in the package's `LICENSE.txt`.
- [PresentMon 2.6.0](https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.0): only the x64 `PresentMonAPI2Loader.dll` and `PresentMonAPI2Loader.LICENSE.txt` ship. The latter matches the [MIT notice](https://github.com/GameTechDev/PresentMon/blob/e13fce6acdb55a808fd8318175a56863e532d95f/LICENSE.txt) (Copyright (C) 2017-2024 Intel Corporation). The service and `PresentMonAPI2.dll` are not bundled.

## .NET and Windows

The .NET runtime packages below declare MIT. Their source revisions share the licence reproduced below. The package metadata also credits Microsoft Corporation.

- [System.CodeDom 10.0.2 and System.Management 10.0.2](https://github.com/dotnet/dotnet/blob/44525024595742ebe09023abe709df51de65009b/src/runtime/LICENSE.TXT)
- [System.IO.Ports 10.0.3](https://github.com/dotnet/dotnet/blob/c2435c3e0f46de784341ac3ed62863ce77e117b4/src/runtime/LICENSE.TXT)
- [Microsoft.NETCore.App.Host.win-x64 10.0.12](https://github.com/dotnet/dotnet/blob/95017c711e6afc1085133d440e42b4bd78155701/src/runtime/LICENSE.TXT), used to generate the two executables with SDK 10.0.401. Check the host pack again if the SDK changes.

Microsoft's package terms apply separately. See also Cerith's [Windows linking permission](LICENSE-EXCEPTION.md).

| Package | Files in the Windows build | Terms to check |
| --- | --- | --- |
| [Microsoft.Windows.SDK.NET.Ref 10.0.19041.57](https://www.nuget.org/packages/Microsoft.Windows.SDK.NET.Ref/10.0.19041.57) | `Microsoft.Windows.SDK.NET.dll`, `WinRT.Runtime.dll` | [Windows SDK licence URL from the package](https://aka.ms/WinSDKLicenseURL) |
| [Microsoft.Web.WebView2 1.0.3719.77](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.3719.77) | `WebView2Loader.dll`, `Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.Core.Projection.dll` | [SDK licence](notices/WebView2-1.0.3719.77-LICENSE.txt) and [third-party notice](notices/WebView2-1.0.3719.77-NOTICE.txt); these are SDK package texts, not Edge WebView2 Runtime terms |
| [Microsoft.WindowsAppSDK.Foundation 2.7.2](https://www.nuget.org/packages/Microsoft.WindowsAppSDK.Foundation/2.7.2) | Windows and OAuth projections, `Microsoft.Windows.ApplicationModel.Background.UniversalBGTask.dll`, `Microsoft.WindowsAppRuntime.Bootstrap.dll`, `Microsoft.WindowsAppRuntime.Bootstrap.Net.dll` | `license.txt` |
| [Microsoft.WindowsAppSDK.InteractiveExperiences 2.7.2](https://www.nuget.org/packages/Microsoft.WindowsAppSDK.InteractiveExperiences/2.7.2) | `Microsoft.InteractiveExperiences.Projection.dll` | `license.txt` |
| [Microsoft.WindowsAppSDK.WinUI 2.7.2](https://www.nuget.org/packages/Microsoft.WindowsAppSDK.WinUI/2.7.2) | `Microsoft.WinUI.dll` | `license.txt`, `NOTICE.txt` |

No standalone `System.IO.FileSystem.AccessControl.dll` or `Mono.Posix.NETStandard.dll` is included. The installed .NET and Windows App runtimes are prerequisites, not bundled runtimes.

## Open-source notice files

Keep this file, the `notices` directory and the PresentMon loader notice together. The [SHA-256 list](notices/SHA256SUMS) covers the seven local texts, not binaries or source archives. `publish.ps1` checks the staged copies against the pinned list before exposing the build. When updating a dependency, verify the files as bytes from the pinned inputs before changing the list or its hash:

| Local copy | Source and scope |
| --- | --- |
| [Apache-2.0 and HidSharp attribution](notices/HidSharp-2.6.4.txt) | `LICENSE.txt` from [HidSharp 2.6.4](https://api.nuget.org/v3-flatcontainer/hidsharp/2.6.4/hidsharp.2.6.4.nupkg), package SHA-256 `cf55d4b4d7b42dc1d8496b7b592ba00d1ecd48a70bc07bd8dabd3e9976d108e7`. See section 4. |
| [MPL-2.0](notices/MPL-2.0.txt) | [DiskInfoToolkit LICENSE](https://github.com/Blacktempel/DiskInfoToolkit/blob/25319eae5781e75bcf141e844ceab2afe94d40ea/LICENSE), identical to RAMSPDToolkit's. BlackSharp prefixes its copyright line; LibreHardwareMonitor's Exhibit A uses HTTP instead of HTTPS. See sections 3.1–3.4. |
| [LGPL-2.1 text for PawnIO.Modules](notices/PawnIO.Modules-0.2.2.txt) | [PawnIO.Modules 0.2.2 COPYING](https://github.com/namazso/PawnIO.Modules/blob/e12a858d952461ee2e919897cacbff7f905fe370/COPYING), identical to [the embedded modules' companion file](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/3d331e3370efb858411f19511373eff65a218701/LibreHardwareMonitorLib/Resources/PawnIo/COPYING). See sections 1, 4 and 6. |
| [WebView2 SDK licence](notices/WebView2-1.0.3719.77-LICENSE.txt) and [third-party notice](notices/WebView2-1.0.3719.77-NOTICE.txt) | Unmodified `LICENSE.txt` and `NOTICE.txt` from [Microsoft.Web.WebView2 1.0.3719.77](https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/1.0.3719.77/microsoft.web.webview2.1.0.3719.77.nupkg), SHA-256 `2f6be3a10a1a8d6d1fde986af4131dab344f8181fffe75590824e0f4b037ed73`. The notice includes Antlr3.Runtime 3.5.2-rc1. |
| [Shared .NET System notice](notices/dotnet-system-third-party-notices.txt) | Unmodified `THIRD-PARTY-NOTICES.TXT` from [System.CodeDom 10.0.2](https://api.nuget.org/v3-flatcontainer/system.codedom/10.0.2/system.codedom.10.0.2.nupkg), SHA-256 `30028b346c7b99ccdc484ea7edbdc7bd038b3c2f007e4e4cbfa3d45768651c2d`. The two other System packages ship the same bytes. This notice is separate from the .NET MIT text below. |
| [WinUI third-party notice](notices/winappsdk-winui-2.7.2-notice.txt) | Unmodified root `NOTICE.txt` from [Microsoft.WindowsAppSDK.WinUI 2.7.2](https://api.nuget.org/v3-flatcontainer/microsoft.windowsappsdk.winui/2.7.2/microsoft.windowsappsdk.winui.2.7.2.nupkg), SHA-256 `59eda5a550a80c0613d4ad8529b51241fbbbcec20da8a029fd9931e71f2b6435`. It includes Newtonsoft.Json 13.0.1 and is not the Windows App SDK license. |

**Open distribution gates.** Verify these on the actual candidate, not just this repository:

- Confirm the package includes all seven texts and their checksums. Verify access to the four MPL source revisions and tell recipients how to obtain them. Check files without headers and any local modifications.
- Record how to obtain the corresponding source and build materials for the twelve PawnIO modules. Review the applicable replacement or relinking terms for their embedded form. The source links above are not a source offer.
- Select and retain the applicable terms and attributions for both ID databases. Review Windows App SDK package terms for the exact redistributed files, including section 3 and the distributor and external end-user terms. This notice bundle neither reproduces nor accepts those terms. Verify the SDK host pack and Windows SDK terms separately.

### CrystalDiskInfo via DiskInfoToolkit

```text
MIT License

Copyright (c) 2008-2023 hiyohiyo

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### .NET

```text
The MIT License (MIT)

Copyright (c) .NET Foundation and Contributors

All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
