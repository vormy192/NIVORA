# Third-Party Notices

NIVORA uses the following open-source libraries under their respective licenses:

1. **LibreHardwareMonitorLib**
   - Source: https://github.com/LibreHardwareMonitor/LibreHardwareMonitor
   - License: Mozilla Public License 2.0 (MPL-2.0)
   - Purpose: Low-level hardware sensor discovery and monitoring (CPU, GPU, Motherboard, Super I/O, Storage, Fans).

   - Transitive dependencies bundled with LibreHardwareMonitorLib 0.9.6:
     **DiskInfoToolkit**, **RAMSPDToolkit** (MPL-2.0, LibreHardwareMonitor organization) and **HidSharp** (Apache License 2.0, https://www.zer7.com/software/hidsharp).
   - LibreHardwareMonitorLib can use the **PawnIO** driver for ring-0 access. NIVORA never bundles or installs PawnIO; if the user installs it separately, it is used only when NIVORA runs elevated.

2. **System.Management / System.ServiceProcess.ServiceController**
   - Source: .NET Runtime / Microsoft
   - License: MIT License
   - Purpose: WMI hardware inventory and read-only Windows Service enumeration.

3. **Windows APIs** (PDH, NtQuerySystemInformation, IOCTL_STORAGE_QUERY_PROPERTY, WinVerifyTrust, SHGetFileInfo) are part of the operating system and used through P/Invoke.

4. **xUnit** (tests only)
   - Source: https://github.com/xunit/xunit
   - License: Apache License 2.0

## Notes on Drivers & Security
- NIVORA does NOT install kernel drivers automatically.
- NIVORA runs as a standard user (`asInvoker`) by default. Certain ring-0 / Super I/O / SMART / MSR sensors require explicit user elevation on Windows.
- Generated background images located in `Nivora.App/Assets/Backgrounds/` are bundled offline for local-only use.
